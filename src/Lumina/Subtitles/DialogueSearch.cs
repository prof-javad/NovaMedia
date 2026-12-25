using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Lumina.Player;

namespace Lumina.Subtitles;

/// <summary>
/// "Ctrl+F for dialogue": parses an external subtitle file (SRT, WebVTT or ASS/SSA) into timed
/// plain-text cues and finds the lines matching a typed phrase, so playback can jump to one.
/// Embedded subtitle tracks are out of scope for now: mpv exposes no reliable way to read a whole
/// embedded track's text, only the cue currently on screen.
/// </summary>
public static partial class DialogueSearch
{
    public sealed record Cue(double Start, double End, string Text);

    [GeneratedRegex(@"(\d{1,2}:\d{2}(?::\d{2})?[,.]\d{1,3})\s*-->\s*(\d{1,2}:\d{2}(?::\d{2})?[,.]\d{1,3})")]
    private static partial Regex TimingRegex();

    [GeneratedRegex(@"<[^>]+>|\{[^}]+\}")]
    private static partial Regex MarkupRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();

    /// <summary>
    /// The external file behind the selected subtitle track, or null when the selected track is
    /// embedded (or no subtitle is selected). <paramref name="hasSelectedTrack"/> tells those apart
    /// so the caller can explain the right thing.
    /// </summary>
    public static string? SelectedExternalFile(Mpv m, out bool hasSelectedTrack)
    {
        hasSelectedTrack = false;
        if (!int.TryParse(m.Get("track-list/count"), out var n)) return null;
        for (int i = 0; i < n; i++)
        {
            if (m.Get($"track-list/{i}/type") != "sub") continue;
            if (m.Get($"track-list/{i}/selected") != "yes") continue;
            hasSelectedTrack = true;
            var file = m.Get($"track-list/{i}/external-filename");
            return string.IsNullOrWhiteSpace(file) || file.Contains("://", StringComparison.Ordinal) ? null : file;
        }
        return null;
    }

    /// <summary>Reads and parses a subtitle file, decoding UTF-8, UTF-16 and legacy Windows-1256 like <see cref="SubtitleBidi"/>.</summary>
    public static List<Cue> ParseFile(string path) => Parse(SubtitleBidi.DecodeBytes(File.ReadAllBytes(path)));

    /// <summary>Parses subtitle text, detecting ASS/SSA and WebVTT by content and treating the rest as SRT.</summary>
    public static List<Cue> Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return new List<Cue>();
        var cues = text.Contains("[Events]", StringComparison.OrdinalIgnoreCase) || text.Contains("\nDialogue:", StringComparison.OrdinalIgnoreCase)
            ? ParseAss(text)
            : ParseTimedBlocks(text);
        cues.Sort((a, b) => a.Start.CompareTo(b.Start));
        return cues;
    }

    /// <summary>Cues whose text contains the phrase, ignoring case and Persian/Arabic letter variants. Empty query, no results.</summary>
    public static List<Cue> Search(IReadOnlyList<Cue> cues, string? query, int limit = 200)
    {
        var needle = Normalize(query);
        if (needle.Length == 0) return new List<Cue>();
        var needleTight = needle.Replace(" ", "");   // ZWNJ vs space vs nothing: "می‌خوام" must match however it was typed
        var hits = new List<Cue>();
        foreach (var cue in cues)
        {
            var text = Normalize(cue.Text);
            if (!text.Contains(needle, StringComparison.Ordinal) && !text.Replace(" ", "").Contains(needleTight, StringComparison.Ordinal)) continue;
            hits.Add(cue);
            if (hits.Count >= limit) break;
        }
        return hits;
    }

    /// <summary>
    /// Folds text for matching: lower case, Arabic ي/ك/ى/ة to their Persian forms, and drops the
    /// zero-width non-joiner, tatweel and vowel marks, so "مي‌خوام" typed either way still matches.
    /// </summary>
    public static string Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var sb = new StringBuilder(text.Length);
        foreach (var raw in text)
        {
            var c = raw switch
            {
                '\u064A' or '\u0649' => '\u06CC',   // ي ى -> ی
                '\u0643' => '\u06A9',               // ك -> ک
                '\u0629' => '\u0647',               // ة -> ه
                _ => char.ToLowerInvariant(raw),
            };
            if (c is '\u200C' or '\u200D') { sb.Append(' '); continue; }
            if (c is '\u0640' or '\u0670' || (c >= '\u064B' && c <= '\u0652')) continue;
            sb.Append(c);
        }
        return WhitespaceRegex().Replace(sb.ToString(), " ").Trim();
    }

    // SRT and WebVTT share the block shape: an optional index/identifier line, a timing line, then text lines.
    static List<Cue> ParseTimedBlocks(string text)
    {
        var cues = new List<Cue>();
        using var reader = new StringReader(text);
        string? line;
        double start = 0, end = 0;
        bool inCue = false;
        var body = new List<string>();
        void Flush()
        {
            if (body.Count == 0) return;
            var plain = PlainText(string.Join(" ", body));
            if (plain.Length > 0) cues.Add(new Cue(start, end, plain));
            body.Clear();
        }
        while ((line = reader.ReadLine()) != null)
        {
            var timing = TimingRegex().Match(line);
            if (timing.Success)
            {
                Flush();
                start = ParseTime(timing.Groups[1].Value);
                end = ParseTime(timing.Groups[2].Value);
                inCue = true;
                continue;
            }
            if (line.Trim().Length == 0) { Flush(); inCue = false; continue; }
            if (!inCue) continue;   // WEBVTT header, NOTE/STYLE blocks, cue index/identifier lines
            body.Add(line.Trim());
        }
        Flush();
        return cues;
    }

    static List<Cue> ParseAss(string text)
    {
        var cues = new List<Cue>();
        string[] format = { "Layer", "Start", "End", "Style", "Name", "MarginL", "MarginR", "MarginV", "Effect", "Text" };
        using var reader = new StringReader(text);
        string? line;
        while ((line = reader.ReadLine()) != null)
        {
            var trimmed = line.Trim();
            if (trimmed.StartsWith("Format:", StringComparison.OrdinalIgnoreCase))
            {
                format = trimmed[7..].Split(',').Select(f => f.Trim()).ToArray();
                continue;
            }
            if (!trimmed.StartsWith("Dialogue:", StringComparison.OrdinalIgnoreCase)) continue;
            var parts = trimmed[9..].Split(',', format.Length);
            if (parts.Length < format.Length) continue;
            string Field(string name)
            {
                var i = Array.FindIndex(format, f => f.Equals(name, StringComparison.OrdinalIgnoreCase));
                return i >= 0 ? parts[i].Trim() : "";
            }
            var plain = PlainText(Field("Text").Replace("\\N", " ").Replace("\\n", " ").Replace("\\h", " "));
            if (plain.Length == 0) continue;
            cues.Add(new Cue(ParseTime(Field("Start")), ParseTime(Field("End")), plain));
        }
        return cues;
    }

    static string PlainText(string text) =>
        WhitespaceRegex().Replace(WebUtility.HtmlDecode(MarkupRegex().Replace(text, "")), " ").Trim();

    /// <summary>"1:02:03,500", "02:03.500" and ASS "0:02:03.50" to seconds. Unparseable reads as 0.</summary>
    static double ParseTime(string text)
    {
        var parts = text.Trim().Replace(',', '.').Split(':');
        double total = 0;
        foreach (var part in parts)
        {
            if (!double.TryParse(part, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) return 0;
            total = total * 60 + v;
        }
        return total;
    }
}
