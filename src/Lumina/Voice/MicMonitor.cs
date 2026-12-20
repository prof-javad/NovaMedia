using NAudio.Wave;

namespace Lumina.Voice;

/// <summary>
/// Plays live microphone audio back to the default output device while active so the user can hear
/// their microphone while adjusting sensitivity. Off by default and always safe to stop repeatedly.
/// </summary>
public sealed class MicMonitor : IDisposable
{
    readonly object _gate = new();
    WaveInEvent? _waveIn;
    WaveOutEvent? _waveOut;
    BufferedWaveProvider? _buffer;
    int _activeDevice = -1;
    bool _disposed;

    public bool IsRunning { get { lock (_gate) return _waveIn != null; } }
    public event Action<bool>? StateChanged;

    public bool Toggle(int micDevice, out string? error)
    {
        if (IsRunning)
        {
            Stop();
            error = null;
            return false;
        }
        return Start(micDevice, out error);
    }

    public bool Start(int micDevice, out string? error)
    {
        error = null;
        bool started = false;
        lock (_gate)
        {
            if (_disposed) { error = "Microphone monitor is closed."; return false; }
            StopLocked();

            int devCount;
            try { devCount = WaveInEvent.DeviceCount; }
            catch { devCount = 0; }
            if (devCount <= 0)
            {
                error = "No microphone detected.";
                return false;
            }

            int devIndex = Math.Clamp(micDevice, 0, devCount - 1);
            var format = new WaveFormat(16000, 16, 1);
            var buffer = new BufferedWaveProvider(format)
            {
                DiscardOnBufferOverflow = true,
                BufferDuration = TimeSpan.FromMilliseconds(250),
            };
            var waveIn = new WaveInEvent
            {
                DeviceNumber = devIndex,
                WaveFormat = format,
                BufferMilliseconds = 40,
                NumberOfBuffers = 3,
            };
            var waveOut = new WaveOutEvent
            {
                DesiredLatency = 80,
                NumberOfBuffers = 2,
            };

            waveIn.DataAvailable += OnDataAvailable;
            try
            {
                waveOut.Init(buffer);
                waveOut.Play();
                waveIn.StartRecording();
                _buffer = buffer;
                _waveOut = waveOut;
                _waveIn = waveIn;
                _activeDevice = devIndex;
                started = true;
            }
            catch (Exception ex)
            {
                waveIn.DataAvailable -= OnDataAvailable;
                try { waveIn.StopRecording(); } catch { }
                try { waveOut.Stop(); } catch { }
                waveIn.Dispose();
                waveOut.Dispose();
                _buffer = null;
                _waveIn = null;
                _waveOut = null;
                _activeDevice = -1;
                error = $"Could not start microphone preview: {ex.Message}";
                return false;
            }
        }
        if (started) StateChanged?.Invoke(true);
        return true;
    }

    public void SwitchDeviceIfRunning(int micDevice)
    {
        lock (_gate)
        {
            if (_waveIn == null || _activeDevice == micDevice) return;
        }
        Start(micDevice, out _);
    }

    public void Stop()
    {
        bool stopped;
        lock (_gate)
        {
            stopped = _waveIn != null || _waveOut != null;
            StopLocked();
        }
        if (stopped) StateChanged?.Invoke(false);
    }

    void OnDataAvailable(object? sender, WaveInEventArgs e)
    {
        if (e.BytesRecorded <= 0) return;
        _buffer?.AddSamples(e.Buffer, 0, e.BytesRecorded);
    }

    void StopLocked()
    {
        if (_waveIn != null)
        {
            _waveIn.DataAvailable -= OnDataAvailable;
            try { _waveIn.StopRecording(); } catch { }
            _waveIn.Dispose();
            _waveIn = null;
        }
        if (_waveOut != null)
        {
            try { _waveOut.Stop(); } catch { }
            _waveOut.Dispose();
            _waveOut = null;
        }
        _buffer = null;
        _activeDevice = -1;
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
