using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Lumina.Player;

namespace Lumina.Subtitles;

/// <summary>
/// Automatically detects whether a subtitle track is English/non-RTL, standard Unicode RTL
/// (logical order), or legacy VSFilter RTL (prefix punctuation), and configures libmpv/libass
/// so punctuation and dialogue dashes always render on the right side.
/// </summary>
public static partial class SubtitleBidi
{
    public enum Mode
    {
        Default,
        RtlLogical,
        LegacyVsFilter,
    }

    const int MaxSampleBytes = 64 * 1024;
    const int MaxSampleLines = 250;

    static readonly HashSet<string> RtlLangs = new(StringComparer.OrdinalIgnoreCase)
    {
        "fa", "fas", "per", "ar", "ara", "he", "heb", "ur", "urd", "ps", "pus", "ckb", "ku", "kur", "sd", "snd", "yi", "yid",
    };

    static readonly HashSet<string> TextExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".srt", ".vtt", ".txt",
    };

    static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    static int _codePagesRegistered;

    [GeneratedRegex(@"<[^>]+>|\{[^}]+\}")]
    private static partial Regex MarkupRegex();

    [GeneratedRegex(@"^\d+$")]
    private static partial Regex IndexRegex();

    [GeneratedRegex(@"^\d{1,2}:\d{2}:\d{2}[,.]\d{3}\s*-->")]
    private static partial Regex TimeRegex();

    /// <summary>Counts RTL cues and legacy vs logical punctuation scores from decoded subtitle text.</summary>
    public static (int RtlLines, int LegacyScore, int LogicalScore) ScoreText(string text)
    {
        if (string.IsNullOrEmpty(text)) return (0, 0, 0);

        int rtlLines = 0;
        int legacyScore = 0;
        int logicalScore = 0;
        int sampled = 0;

        using var reader = new StringReader(text);
        string? raw;
        while ((raw = reader.ReadLine()) != null && sampled < MaxSampleLines)
        {
            var line = raw.Trim();
            if (line.Length == 0 || line == "WEBVTT" || IndexRegex().IsMatch(line) || TimeRegex().IsMatch(line))
                continue;

            line = MarkupRegex().Replace(line, "").Trim();
            line = StripBidiControls(line).Trim();
            if (line.Length == 0 || !ContainsRtl(line)) continue;

            sampled++;
            rtlLines++;

            var trimmed = line.Trim('"', '\'', '«', '»', ' ');
            if (trimmed.Length == 0) continue;

            // Dialogue dashes are the strongest signal.
            bool startsWithDash = trimmed.Length >= 2 && IsDash(trimmed[0]) && (trimmed[1] == ' ' || IsRtlChar(trimmed[1]));
            bool endsWithDash = trimmed.Length >= 2 && IsDash(trimmed[^1]) && (trimmed[^2] == ' ' || IsRtlChar(trimmed[^2]));
            if (startsWithDash && !endsWithDash) logicalScore += 2;
            else if (endsWithDash && !startsWithDash) legacyScore += 2;

            // Only reversed parentheses ")...(" are unique to legacy visual-order files;
            // normal "(...)" appears in both logical and legacy Persian SRTs.
            if (trimmed.Length >= 3 && trimmed[0] == ')' && trimmed[^1] == '(')
                legacyScore += 2;

            // Single terminal/clause punctuation (ignore "..." ellipses).
            bool startsWithPunct = IsTerminalOrClausePunct(trimmed[0]) && !(trimmed[0] == '.' && trimmed.StartsWith("..", StringComparison.Ordinal));
            bool endsWithPunct = IsTerminalOrClausePunct(trimmed[^1]) && !(trimmed[^1] == '.' && trimmed.EndsWith("..", StringComparison.Ordinal));

            if (startsWithPunct && !endsWithPunct) legacyScore++;
            else if (endsWithPunct && !startsWithPunct) logicalScore++;
        }

        return (rtlLines, legacyScore, logicalScore);
    }

    /// <summary>Converts accumulated RTL cue scores into a bidi mode.</summary>
    public static Mode Decide(int rtlLines, int legacyScore, int logicalScore)
    {
        if (rtlLines == 0) return Mode.Default;
        if (legacyScore > logicalScore) return Mode.LegacyVsFilter;
        return Mode.RtlLogical;
    }

    /// <summary>Detects RTL convention from decoded subtitle text (SRT/VTT/plain text).</summary>
    public static Mode DetectText(string text)
    {
        var (rtlLines, legacyScore, logicalScore) = ScoreText(text);
        return Decide(rtlLines, legacyScore, logicalScore);
    }

    /// <summary>Reads up to 64 KB of a local text subtitle file (UTF-8, UTF-16, or Windows-1256) and detects its RTL convention.</summary>
    public static Mode DetectFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Contains("://", StringComparison.Ordinal)) return Mode.Default;
        if (!TextExts.Contains(Path.GetExtension(path))) return Mode.Default;
        try
        {
            byte[] buf;
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                var take = (int)Math.Min(fs.Length, MaxSampleBytes);
                if (take <= 0) return Mode.Default;
                buf = new byte[take];
                int read = 0;
                while (read < take)
                {
                    int n = fs.Read(buf, read, take - read);
                    if (n <= 0) break;
                    read += n;
                }
                if (read < take) Array.Resize(ref buf, read);
            }
            return DetectText(DecodeBytes(buf));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return Mode.Default;
        }
    }

    /// <summary>Detects the right mode from an mpv subtitle track's metadata (reading the external file when present).</summary>
    public static Mode DetectTrack(string? externalFilename, string? codec, string? lang)
    {
        if (!string.IsNullOrWhiteSpace(externalFilename))
        {
            var ext = Path.GetExtension(externalFilename);
            if (ext.Equals(".ass", StringComparison.OrdinalIgnoreCase) || ext.Equals(".ssa", StringComparison.OrdinalIgnoreCase))
                return Mode.Default;
            if (TextExts.Contains(ext))
                return DetectFile(externalFilename);
        }

        if (string.Equals(codec, "ass", StringComparison.OrdinalIgnoreCase) || string.Equals(codec, "ssa", StringComparison.OrdinalIgnoreCase))
            return Mode.Default;

        if (!string.IsNullOrWhiteSpace(lang) && RtlLangs.Contains(lang.Trim()))
            return Mode.RtlLogical;

        return Mode.Default;
    }

    static readonly HashSet<string> ImageCodecs = new(StringComparer.OrdinalIgnoreCase)
    {
        "hdmv_pgs_subtitle", "dvd_subtitle", "dvb_subtitle", "xsub", "vobsub", "pgssub",
    };

    /// <summary>Applies the libmpv/libass bidi options for the given mode.</summary>
    public static void SetMode(Mpv m, Mode mode)
    {
        switch (mode)
        {
            case Mode.RtlLogical:
                m.Set("sub-vsfilter-bidi-compat", "no");
                m.Set("sub-ass-style-overrides", "Encoding=-1");
                break;
            case Mode.LegacyVsFilter:
                m.Set("sub-vsfilter-bidi-compat", "yes");
                m.Set("sub-ass-style-overrides", "Encoding=0");
                break;
            default:
                m.Set("sub-vsfilter-bidi-compat", "no");
                m.Set("sub-ass-style-overrides", "");
                break;
        }
    }

    /// <summary>Reads the currently selected subtitle track from mpv, detects its mode, and applies it only when changed.</summary>
    public static Mode Apply(Mpv m, Mode? previous = null) => Apply(m, previous, out _, out _);

    /// <summary>Reads the currently selected subtitle track, applies its initial mode, and reports whether live softsub cue sampling should run.</summary>
    public static Mode Apply(Mpv m, Mode? previous, out bool isEmbeddedText, out string? sid)
    {
        isEmbeddedText = false;
        sid = null;
        string? extFile = null, codec = null, lang = null;
        if (int.TryParse(m.Get("track-list/count"), out var n))
        {
            for (int i = 0; i < n; i++)
            {
                if (m.Get($"track-list/{i}/type") != "sub") continue;
                if (m.Get($"track-list/{i}/selected") != "yes") continue;
                sid = m.Get($"track-list/{i}/id");
                extFile = m.Get($"track-list/{i}/external-filename");
                codec = m.Get($"track-list/{i}/codec");
                lang = m.Get($"track-list/{i}/lang");
                break;
            }
        }

        if (sid != null && string.IsNullOrWhiteSpace(extFile)
            && !string.Equals(codec, "ass", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(codec, "ssa", StringComparison.OrdinalIgnoreCase)
            && (codec == null || !ImageCodecs.Contains(codec)))
        {
            isEmbeddedText = true;
        }

        var mode = DetectTrack(extFile, codec, lang);
        if (previous == mode) return mode;
        SetMode(m, mode);
        return mode;
    }

    /// <summary>Decodes subtitle bytes: BOM-aware UTF-8/UTF-16, else strict UTF-8 with a Windows-1256 fallback for legacy Persian/Arabic files.</summary>
    internal static string DecodeBytes(byte[] buf)
    {
        if (buf.Length >= 3 && buf[0] == 0xEF && buf[1] == 0xBB && buf[2] == 0xBF)
            return Encoding.UTF8.GetString(buf, 3, buf.Length - 3);
        if (buf.Length >= 2 && buf[0] == 0xFF && buf[1] == 0xFE)
            return Encoding.Unicode.GetString(buf, 2, buf.Length - 2);
        if (buf.Length >= 2 && buf[0] == 0xFE && buf[1] == 0xFF)
            return Encoding.BigEndianUnicode.GetString(buf, 2, buf.Length - 2);

        try
        {
            return StrictUtf8.GetString(buf);
        }
        catch (DecoderFallbackException)
        {
            // Trim a possibly cut trailing multi-byte UTF-8 sequence at the 64 KB boundary before falling back to Windows-1256.
            if (buf.Length == MaxSampleBytes)
            {
                for (int trim = 1; trim <= 3 && buf.Length - trim > 0; trim++)
                {
                    try { return StrictUtf8.GetString(buf, 0, buf.Length - trim); }
                    catch (DecoderFallbackException) { }
                }
            }
            try
            {
                if (Interlocked.Exchange(ref _codePagesRegistered, 1) == 0)
                    Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
                return Encoding.GetEncoding(1256).GetString(buf);
            }
            catch (Exception e) when (e is ArgumentException or NotSupportedException)
            {
                return Encoding.UTF8.GetString(buf);
            }
        }
    }

    static bool ContainsRtl(string s)
    {
        foreach (var c in s)
            if (IsRtlChar(c)) return true;
        return false;
    }

    static bool IsRtlChar(char c) =>
        (c >= '\u0590' && c <= '\u05FF') || // Hebrew
        (c >= '\u0600' && c <= '\u06FF') || // Arabic / Persian
        (c >= '\u0750' && c <= '\u077F') || // Arabic Supplement
        (c >= '\u08A0' && c <= '\u08FF') || // Arabic Extended-A
        (c >= '\uFB50' && c <= '\uFDFF') || // Arabic Presentation Forms-A
        (c >= '\uFE70' && c <= '\uFEFF');   // Arabic Presentation Forms-B

    static bool IsDash(char c) => c is '-' or '–' or '—';

    // Exclude '؟' (U+061F) and '؛' (U+061B): in Unicode they have strong RTL (AL) bidi class,
    // so they belong at the logical end in both legacy VSFilter and modern Unicode SRTs.
    static bool IsTerminalOrClausePunct(char c) => c is '!' or '?' or '.' or '،' or ';' or ',';

    static string StripBidiControls(string s)
    {
        if (s.IndexOfAny(['\u200E', '\u200F', '\u202A', '\u202B', '\u202C', '\u202D', '\u202E', '\u2066', '\u2067', '\u2068', '\u2069', '\uFEFF']) < 0)
            return s;
        var sb = new StringBuilder(s.Length);
        foreach (var c in s)
        {
            if (c is '\u200E' or '\u200F' or '\u202A' or '\u202B' or '\u202C' or '\u202D' or '\u202E' or '\u2066' or '\u2067' or '\u2068' or '\u2069' or '\uFEFF')
                continue;
            sb.Append(c);
        }
        return sb.ToString();
    }
}
