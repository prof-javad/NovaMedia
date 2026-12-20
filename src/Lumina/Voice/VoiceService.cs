using System.Collections.Concurrent;
using System.IO;
using NAudio.Wave;
using Vosk;

namespace Lumina.Voice;

/// <summary>
/// Offline, low-overhead voice command engine backed by Vosk + NAudio.
/// Zero model RAM, zero microphone access, and zero hooks until explicitly enabled.
/// </summary>
public sealed class VoiceService : IDisposable
{
    public sealed record Config(bool Enabled, string Mode, string PttKey, int MicDevice, IReadOnlyList<VoiceCommand> Commands, int Sensitivity = 50);

    const int PreRollChunks = 4; // ~320ms at 80ms/chunk so word starts are not clipped in Open mode.

    readonly string _modelDir;
    readonly Action<VoiceCommand> _onCommand;
    readonly Action<bool>? _onListeningChanged;
    readonly Action<string>? _onError;
    readonly object _gate = new();
    readonly object _recGate = new();
    readonly Queue<byte[]> _preRoll = new();

    Config _cfg = new(false, "ptt", "v", 0, VoiceCommands.Defaults);
    Model? _model;
    VoskRecognizer? _recognizer;
    WaveInEvent? _waveIn;
    VoiceInput.GlobalKeyHold? _keyHold;
    BlockingCollection<AudioChunk>? _queue;
    Task? _worker;
    CancellationTokenSource? _cts;

    volatile bool _pttHeld;
    long _lastTriggerTicks;
    long _lastSpeechTicks;
    bool _hadSpeech;
    bool _disposed;

    readonly record struct AudioChunk(byte[] Data, int Bytes, bool Flush);

    public VoiceService(string modelDir, Action<VoiceCommand> onCommand, Action<bool>? onListeningChanged = null, Action<string>? onError = null)
    {
        _modelDir = modelDir;
        _onCommand = onCommand;
        _onListeningChanged = onListeningChanged;
        _onError = onError;
    }

    public void ApplyConfig(Config cfg)
    {
        lock (_gate)
        {
            if (_disposed) return;
            var prev = _cfg;
            _cfg = cfg;
            if (!cfg.Enabled)
            {
                StopLocked();
                return;
            }
            bool needsRestart = !prev.Enabled || prev.MicDevice != cfg.MicDevice || prev.Mode != cfg.Mode || prev.PttKey != cfg.PttKey;
            if (needsRestart)
            {
                StopLocked();
                StartLocked(cfg);
            }
            else if (prev.Commands != cfg.Commands)
            {
                RebuildRecognizerLocked(cfg.Commands);
            }
        }
    }

    void StartLocked(Config cfg)
    {
        if (!Directory.Exists(_modelDir))
        {
            _onError?.Invoke("Voice model folder not found.");
            return;
        }
        int devCount;
        try { devCount = WaveInEvent.DeviceCount; } catch { devCount = 0; }
        if (devCount <= 0)
        {
            _onError?.Invoke("No microphone detected.");
            return;
        }

        _cts = new CancellationTokenSource();
        _queue = new BlockingCollection<AudioChunk>(boundedCapacity: 32);
        var token = _cts.Token;
        _worker = Task.Run(() => WorkerLoop(token), token);

        if (cfg.Mode == "ptt")
        {
            _pttHeld = false;
            _keyHold = new VoiceInput.GlobalKeyHold(cfg.PttKey, held =>
            {
                _pttHeld = held;
                _onListeningChanged?.Invoke(held);
                if (!held) _queue?.TryAdd(new AudioChunk(Array.Empty<byte>(), 0, Flush: true));
            });
        }

        int devIndex = Math.Clamp(cfg.MicDevice, 0, devCount - 1);
        var wi = new WaveInEvent
        {
            DeviceNumber = devIndex,
            WaveFormat = new WaveFormat(16000, 16, 1),
            BufferMilliseconds = 80,
            NumberOfBuffers = 3,
        };
        wi.DataAvailable += OnAudioData;
        try
        {
            wi.StartRecording();
            _waveIn = wi;
        }
        catch (Exception ex)
        {
            wi.Dispose();
            StopLocked();
            _onError?.Invoke($"Microphone unavailable: {ex.Message}");
        }
    }

    void StopLocked()
    {
        _pttHeld = false;
        _onListeningChanged?.Invoke(false);
        _keyHold?.Dispose();
        _keyHold = null;

        if (_waveIn != null)
        {
            _waveIn.DataAvailable -= OnAudioData;
            try { _waveIn.StopRecording(); } catch { }
            _waveIn.Dispose();
            _waveIn = null;
        }

        _hadSpeech = false;
        _preRoll.Clear();
        _cts?.Cancel();
        _queue?.CompleteAdding();
        try { _worker?.Wait(800); } catch { }
        _worker = null;
        _queue?.Dispose();
        _queue = null;
        _cts?.Dispose();
        _cts = null;

        lock (_recGate)
        {
            _recognizer?.Dispose();
            _recognizer = null;
            _model?.Dispose();
            _model = null;
        }
    }

    void RebuildRecognizerLocked(IReadOnlyList<VoiceCommand> commands)
    {
        lock (_recGate)
        {
            if (_model == null) return;
            _recognizer?.Dispose();
            _recognizer = CreateRecognizer(_model, commands);
        }
    }

    static VoskRecognizer CreateRecognizer(Model model, IReadOnlyList<VoiceCommand> commands)
    {
        var grammar = VoiceCommands.BuildGrammarJson(commands);
        return grammar != "[]" ? new VoskRecognizer(model, 16000.0f, grammar) : new VoskRecognizer(model, 16000.0f);
    }

    void OnAudioData(object? sender, WaveInEventArgs e)
    {
        if (e.BytesRecorded <= 0) return;
        var q = _queue;
        if (q == null || q.IsAddingCompleted) return;

        bool isPtt = _cfg.Mode == "ptt";
        if (isPtt)
        {
            if (!_pttHeld) return;
            var copy = new byte[e.BytesRecorded];
            Buffer.BlockCopy(e.Buffer, 0, copy, 0, e.BytesRecorded);
            q.TryAdd(new AudioChunk(copy, e.BytesRecorded, Flush: false));
            return;
        }

        // Open mode: manual sensitivity energy gate with a pre-roll buffer so word starts are preserved.
        long now = Environment.TickCount64;
        int threshold = SensitivityToThreshold(_cfg.Sensitivity);
        if (HasVoiceEnergy(e.Buffer, e.BytesRecorded, threshold))
        {
            if (!_hadSpeech)
            {
                while (_preRoll.Count > 0)
                {
                    var pre = _preRoll.Dequeue();
                    q.TryAdd(new AudioChunk(pre, pre.Length, Flush: false));
                }
            }
            _lastSpeechTicks = now;
            _hadSpeech = true;
            var copy = new byte[e.BytesRecorded];
            Buffer.BlockCopy(e.Buffer, 0, copy, 0, e.BytesRecorded);
            q.TryAdd(new AudioChunk(copy, e.BytesRecorded, Flush: false));
        }
        else if (_hadSpeech && now - _lastSpeechTicks < 750)
        {
            var copy = new byte[e.BytesRecorded];
            Buffer.BlockCopy(e.Buffer, 0, copy, 0, e.BytesRecorded);
            q.TryAdd(new AudioChunk(copy, e.BytesRecorded, Flush: false));
        }
        else if (_hadSpeech)
        {
            _hadSpeech = false;
            _preRoll.Clear();
            q.TryAdd(new AudioChunk(Array.Empty<byte>(), 0, Flush: true));
        }
        else
        {
            var copy = new byte[e.BytesRecorded];
            Buffer.BlockCopy(e.Buffer, 0, copy, 0, e.BytesRecorded);
            if (_preRoll.Count >= PreRollChunks) _preRoll.Dequeue();
            _preRoll.Enqueue(copy);
        }
    }

    /// <summary>Maps manual sensitivity (0..100, default 50) to an absolute-sample energy threshold (700..220..40).</summary>
    public static int SensitivityToThreshold(int sensitivity)
    {
        int s = Math.Clamp(sensitivity, 0, 100);
        if (s <= 50) return (int)Math.Round(700 - (s / 50.0) * (700 - 220));
        return (int)Math.Round(220 - ((s - 50) / 50.0) * (220 - 40));
    }

    static bool HasVoiceEnergy(byte[] buf, int bytes, int threshold)
    {
        int samples = bytes / 2;
        if (samples == 0) return false;
        long sumAbs = 0;
        for (int i = 0; i + 1 < bytes; i += 2)
        {
            short s = (short)(buf[i] | (buf[i + 1] << 8));
            sumAbs += s < 0 ? -s : s;
        }
        return (sumAbs / samples) > threshold;
    }

    void WorkerLoop(CancellationToken ct)
    {
        try
        {
            Vosk.Vosk.SetLogLevel(-1);
            var model = new Model(_modelDir);
            lock (_recGate)
            {
                if (_disposed || ct.IsCancellationRequested) { model.Dispose(); return; }
                _model = model;
                _recognizer = CreateRecognizer(model, _cfg.Commands);
            }

            var q = _queue;
            if (q == null) return;
            foreach (var chunk in q.GetConsumingEnumerable(ct))
            {
                lock (_recGate)
                {
                    var rec = _recognizer;
                    var cmds = _cfg.Commands;
                    if (rec == null) continue;

                    if (chunk.Flush)
                    {
                        var text = VoiceCommands.ExtractVoskText(rec.FinalResult(), "text");
                        TryTrigger(text, cmds);
                        rec.Reset();
                    }
                    else if (chunk.Bytes > 0 && rec.AcceptWaveform(chunk.Data, chunk.Bytes))
                    {
                        var text = VoiceCommands.ExtractVoskText(rec.Result(), "text");
                        TryTrigger(text, cmds);
                    }
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _onError?.Invoke($"Voice engine error: {ex.Message}");
        }
    }

    void TryTrigger(string text, IReadOnlyList<VoiceCommand> cmds)
    {
        if (VoiceCommands.Match(text, cmds) is not { } cmd) return;
        long now = Environment.TickCount64;
        if (now - Interlocked.Read(ref _lastTriggerTicks) < 600) return;
        Interlocked.Exchange(ref _lastTriggerTicks, now);
        _onCommand(cmd);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            StopLocked();
        }
    }
}
