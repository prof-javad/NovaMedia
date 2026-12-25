using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Lumina.Updates;

public sealed record NoteItem(string Lead, string Detail);

public sealed record NoteSection(string Kind, string Title, IReadOnlyList<NoteItem> Items);

/// <summary>Parses release notes markdown into structured sections for the update dialog, and persists discovered updates cleanly.</summary>
public static partial class ReleaseNotes
{
    [GeneratedRegex(@"^#{2,3}\s+(.+?)\s*$")]
    private static partial Regex HeadingRegex();

    [GeneratedRegex(@"^\s*[-*•]\s+(.+?)\s*$")]
    private static partial Regex BulletRegex();

    [GeneratedRegex(@"^\*\*(.+?)\*\*\s*(?:[:—–-]\s*)?(.*)$")]
    private static partial Regex BoldLeadRegex();

    /// <summary>Groups markdown bullets under Added/New, Improved/Changed, Fixed, or General sections.</summary>
    public static List<NoteSection> Parse(string? markdown)
    {
        var result = new List<NoteSection>();
        if (string.IsNullOrWhiteSpace(markdown)) return result;

        string curKind = "other";
        string curTitle = "What's new";
        var curItems = new List<NoteItem>();

        void Flush()
        {
            if (curItems.Count > 0)
            {
                result.Add(new NoteSection(curKind, curTitle, curItems.ToList()));
                curItems.Clear();
            }
        }

        using var reader = new System.IO.StringReader(markdown);
        string? raw;
        while ((raw = reader.ReadLine()) != null)
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;

            var h = HeadingRegex().Match(line);
            if (h.Success)
            {
                Flush();
                var text = h.Groups[1].Value.Trim();
                (curKind, curTitle) = ClassifyHeading(text);
                continue;
            }

            var b = BulletRegex().Match(raw);
            if (b.Success)
            {
                var body = b.Groups[1].Value.Trim();
                curItems.Add(ParseItem(body));
            }
            else if (curItems.Count == 0)
            {
                curItems.Add(ParseItem(line));
            }
            else
            {
                var prev = curItems[^1];
                curItems[^1] = string.IsNullOrEmpty(prev.Detail)
                    ? new NoteItem(prev.Lead, line)
                    : new NoteItem(prev.Lead, prev.Detail + " " + line);
            }
        }
        Flush();
        return result;
    }

    static (string Kind, string Title) ClassifyHeading(string heading)
    {
        var lower = heading.ToLowerInvariant();
        if (lower.Contains("add") || lower.Contains("new") || lower.Contains("feature"))
            return ("new", "New");
        if (lower.Contains("improv") || lower.Contains("chang") || lower.Contains("enhanc") || lower.Contains("updat"))
            return ("improved", "Improved");
        if (lower.Contains("fix") || lower.Contains("bug") || lower.Contains("patch"))
            return ("fixed", "Fixed");
        if (lower.Contains("secur"))
            return ("improved", "Security");
        return ("other", heading);
    }

    static NoteItem ParseItem(string text)
    {
        var m = BoldLeadRegex().Match(text);
        if (m.Success)
        {
            var lead = StripBackticks(m.Groups[1].Value.Trim().TrimEnd(':'));
            var detail = StripInlineMarkdown(m.Groups[2].Value.Trim());
            return new NoteItem(lead, detail);
        }
        return new NoteItem("", StripInlineMarkdown(text));
    }

    static string StripBackticks(string s) => s.Replace("`", "");

    static string StripInlineMarkdown(string s) => s.Replace("**", "").Replace("`", "");

    /// <summary>Formats installer byte count into a short human-readable string.</summary>
    public static string FormatSize(long bytes)
    {
        if (bytes <= 0) return "";
        if (bytes < 1024 * 1024) return $"{Math.Max(1, bytes / 1024.0):0.#} KB";
        return string.Create(CultureInfo.InvariantCulture, $"{bytes / (1024.0 * 1024.0):0.#} MB");
    }

    /// <summary>Serializes a discovered UpdateInfo to store across app restarts.</summary>
    public static string Serialize(UpdateInfo info) => JsonSerializer.Serialize(new
    {
        version = info.Version,
        url = info.Download.AbsoluteUri,
        sha256 = info.Sha256,
        size = info.Size,
        notes = info.Notes,
    });

    /// <summary>Restores a previously persisted UpdateInfo, or null if malformed or unsafe.</summary>
    public static UpdateInfo? Deserialize(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object) return null;
            string? Str(string n) => r.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            var version = Str("version");
            var url = Str("url");
            var sha = Str("sha256")?.Trim().ToLowerInvariant();
            if (!Windows.AppInfo.TryParse(version, out _)) return null;
            if (!Uri.TryCreate(url, UriKind.Absolute, out var dl) || !UpdateCheck.IsAcceptable(dl)) return null;
            if (sha is not { Length: 64 } || !sha.All(Uri.IsHexDigit)) return null;
            var size = r.TryGetProperty("size", out var sv) && sv.ValueKind == JsonValueKind.Number && sv.TryGetInt64(out var n) ? n : 0;
            return new UpdateInfo(version!.Trim().TrimStart('v', 'V'), dl, sha, size, Str("notes") ?? "");
        }
        catch (JsonException) { return null; }
    }
}
