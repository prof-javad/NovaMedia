using System.IO;
using System.Media;

namespace Lumina.Torrent;

/// <summary>
/// Generates small, pleasant, self-contained WAV notification chimes offline (zero external audio files needed)
/// and plays them on a background thread so UI never stalls.
/// </summary>
public static class TorrentNotifySound
{
    public const int SampleRate = 44100;

    readonly record struct Tone(double FreqHz, double StartSec, double DurationSec, double Gain);

    public static readonly string[] Presets =
    {
        "chime", "crystal", "pulse", "classic", "rise",
        "bell", "marimba", "spark", "breeze", "drop", "fanfare",
    };

    static Tone[] NotesFor(string preset) => (preset ?? "").Trim().ToLowerInvariant() switch
    {
        "crystal" => new[]
        {
            new Tone(659.25, 0.00, 0.42, 0.22), // E5
            new Tone(830.61, 0.09, 0.42, 0.20), // G#5
            new Tone(987.77, 0.18, 0.52, 0.20), // B5
        },
        "pulse" => new[]
        {
            new Tone(440.00, 0.00, 0.14, 0.25), // A4
            new Tone(554.37, 0.16, 0.22, 0.25), // C#5
        },
        "classic" => new[]
        {
            new Tone(783.99, 0.00, 0.28, 0.24), // G5
            new Tone(587.33, 0.18, 0.42, 0.24), // D5
        },
        "rise" => new[]
        {
            new Tone(523.25, 0.00, 0.22, 0.20), // C5
            new Tone(659.25, 0.09, 0.24, 0.20), // E5
            new Tone(783.99, 0.18, 0.26, 0.20), // G5
            new Tone(1046.50, 0.27, 0.48, 0.22), // C6
        },
        "bell" => new[]
        {
            new Tone(440.00, 0.00, 0.65, 0.24), // A4
            new Tone(659.25, 0.04, 0.72, 0.16), // E5
            new Tone(880.00, 0.04, 0.50, 0.10), // A5 shimmer
        },
        "spark" => new[]
        {
            new Tone(1046.50, 0.00, 0.28, 0.16), // C6
            new Tone(1567.98, 0.08, 0.42, 0.14), // G6
        },
        "breeze" => new[]
        {
            new Tone(587.33, 0.00, 0.52, 0.16), // D5
            new Tone(739.99, 0.11, 0.50, 0.16), // F#5
            new Tone(880.00, 0.22, 0.48, 0.15), // A5
            new Tone(1174.66, 0.33, 0.58, 0.15), // D6
        },
        "drop" => new[]
        {
            new Tone(698.46, 0.00, 0.14, 0.22), // F5
            new Tone(880.00, 0.08, 0.34, 0.22), // A5
        },
        "fanfare" => new[]
        {
            new Tone(523.25, 0.00, 0.18, 0.20), // C5
            new Tone(659.25, 0.10, 0.18, 0.20), // E5
            new Tone(783.99, 0.20, 0.20, 0.20), // G5
            new Tone(987.77, 0.30, 0.55, 0.18), // B5
            new Tone(1046.50, 0.30, 0.58, 0.18), // C6
        },
        "chime" => new[] // Soft Chime
        {
            new Tone(523.25, 0.00, 0.48, 0.24), // C5
            new Tone(659.25, 0.13, 0.55, 0.22), // E5
        },
        _ => new[] // "marimba" (default)
        {
            new Tone(392.00, 0.00, 0.16, 0.26), // G4
            new Tone(493.88, 0.09, 0.16, 0.26), // B4
            new Tone(587.33, 0.18, 0.28, 0.24), // D5
        },
    };

    /// <summary>Builds a valid 16-bit mono PCM WAV byte buffer for the given preset.</summary>
    public static byte[] BuildWav(string preset)
    {
        var notes = NotesFor(preset);
        double totalSec = notes.Max(n => n.StartSec + n.DurationSec) + 0.05;
        int sampleCount = (int)(totalSec * SampleRate);
        var mix = new double[sampleCount];

        foreach (var note in notes)
        {
            int start = (int)(note.StartSec * SampleRate);
            int len = (int)(note.DurationSec * SampleRate);
            for (int i = 0; i < len && start + i < sampleCount; i++)
            {
                double t = i / (double)SampleRate;
                double attack = Math.Min(1.0, t / 0.012);
                double decay = Math.Exp(-t * (4.2 / Math.Max(0.1, note.DurationSec)));
                double env = attack * decay;
                // Fundamental + subtle warm second harmonic.
                double wave = Math.Sin(2.0 * Math.PI * note.FreqHz * t)
                            + 0.22 * Math.Sin(4.0 * Math.PI * note.FreqHz * t);
                mix[start + i] += wave * env * note.Gain;
            }
        }

        using var ms = new MemoryStream(44 + sampleCount * 2);
        using var bw = new BinaryWriter(ms);
        int dataLen = sampleCount * 2;
        bw.Write(System.Text.Encoding.ASCII.GetBytes("RIFF"));
        bw.Write(36 + dataLen);
        bw.Write(System.Text.Encoding.ASCII.GetBytes("WAVE"));
        bw.Write(System.Text.Encoding.ASCII.GetBytes("fmt "));
        bw.Write(16);
        bw.Write((short)1); // PCM
        bw.Write((short)1); // mono
        bw.Write(SampleRate);
        bw.Write(SampleRate * 2);
        bw.Write((short)2);
        bw.Write((short)16);
        bw.Write(System.Text.Encoding.ASCII.GetBytes("data"));
        bw.Write(dataLen);
        for (int i = 0; i < sampleCount; i++)
        {
            double clamped = Math.Clamp(mix[i], -0.95, 0.95);
            bw.Write((short)(clamped * short.MaxValue));
        }
        return ms.ToArray();
    }

    public static void Play(string preset)
    {
        var bytes = BuildWav(preset);
        _ = Task.Run(() =>
        {
            try
            {
                using var ms = new MemoryStream(bytes, writable: false);
                using var player = new SoundPlayer(ms);
                player.PlaySync();
            }
            catch { /* audio device unavailable */ }
        });
    }
}
