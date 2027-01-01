using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Lumina.Discover;

/// <summary>One torrent stream returned by a Stremio addon (manifest.json protocol), turned into a magnet link.</summary>
public sealed record TorrentAddonStream(string Name, string Title, string InfoHash, int? FileIndex, string Magnet)
{
    // Torrentio puts this line at the end of the title, or after the release name and before extra lines.
    static readonly Regex StatsRx = new(@"👤\s*(?<seed>\d+)\s*💾\s*(?<size>[\d.]+\s*[KMGT]?B)\s*⚙️\s*(?<src>[^\r\n]+)", RegexOptions.Compiled);
    static readonly Regex SeedRx = new(@"👤\s*(?<seed>\d+)", RegexOptions.Compiled);
    // Some addons send leechers after the seeders. Torrentio does not.
    static readonly Regex LeechRx = new(@"(?:👥|⚡)\s*(?<leech>\d+)", RegexOptions.Compiled);
    static readonly Regex SizeRx = new(@"💾\s*(?<size>[\d.]+\s*[KMGT]?B)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    static readonly Regex SourceRx = new(@"⚙️\s*(?<src>[^\r\n]+)", RegexOptions.Compiled);
    static readonly Regex DateEmojiRx = new(@"(?:📅|🕒|🕓|🕑|🗓)\s*(?<date>[^\r\n]+)", RegexOptions.Compiled);
    static readonly Regex DateAgoRx = new(@"(?<n>\d+)\s*(?<unit>minute|hour|day|week|month|year)s?\s+ago", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    static readonly Regex IsoDateRx = new(@"\b(?<date>\d{4}-\d{2}-\d{2})\b", RegexOptions.Compiled);
    static readonly Regex SizePartsRx = new(@"(?<v>[\d.]+)\s*(?<u>[KMGT]?)B", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>Order the quality filter chips appear in.</summary>
    public static readonly string[] QualityOrder = { "4K", "1080p", "720p", "SD", "CAM", "Other" };

    string[] NameLines => (Name ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>Addon name on the first line of Name, for example "Torrentio".</summary>
    public string Provider => NameLines.FirstOrDefault() ?? "";

    /// <summary>Second line of Name, for example "4k HDR" or "1080p". Empty when the addon gives none.</summary>
    public string Quality => NameLines.Length > 1 ? NameLines[1] : "";

    /// <summary>Release title with the emoji stats line removed.</summary>
    public string Release
    {
        get
        {
            var t = (Title ?? "").Trim();
            var m = StatsRx.Match(t);
            if (m.Success) t = t.Remove(m.Index, m.Length);
            t = t.Replace('\n', ' ').Replace('\r', ' ');
            while (t.Contains("  ")) t = t.Replace("  ", " ");
            return t.Trim();
        }
    }

    public string SeedersText => StatsRx.Match(Title ?? "") is { Success: true } m ? m.Groups["seed"].Value
        : SeedRx.Match(Title ?? "") is { Success: true } s ? s.Groups["seed"].Value : "";

    public string SizeText => StatsRx.Match(Title ?? "") is { Success: true } m ? m.Groups["size"].Value
        : SizeRx.Match(Title ?? "") is { Success: true } s ? s.Groups["size"].Value : "";

    /// <summary>Where the addon found it, for example "1337x" or "EXT".</summary>
    public string SourceText => StatsRx.Match(Title ?? "") is { Success: true } m ? m.Groups["src"].Value.Trim()
        : SourceRx.Match(Title ?? "") is { Success: true } s ? s.Groups["src"].Value.Trim() : "";

    public string LeechersText => LeechRx.Match(Title ?? "") is { Success: true } m ? m.Groups["leech"].Value : "";

    /// <summary>Seeders as a number. Empty when the addon sends none.</summary>
    public int? Seeders => int.TryParse(SeedersText, out var n) ? n : null;

    /// <summary>Leechers as a number. Null when the addon sends none (Torrentio does not).</summary>
    public int? Leechers => int.TryParse(LeechersText, out var n) ? n : null;

    /// <summary>Size in bytes. Null when the addon sends no size.</summary>
    public long? SizeBytes
    {
        get
        {
            var m = SizePartsRx.Match(SizeText);
            if (!m.Success) return null;
            if (!double.TryParse(m.Groups["v"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) return null;
            var mul = m.Groups["u"].Value.ToUpperInvariant() switch
            {
                "K" => 1L << 10, "M" => 1L << 20, "G" => 1L << 30, "T" => 1L << 40, _ => 1L,
            };
            return (long)(v * mul);
        }
    }

    /// <summary>When the addon says the torrent was added. Null when the addon sends no date (Torrentio does not).</summary>
    public DateTime? AddedAt
    {
        get
        {
            var t = Title ?? "";
            var m = DateEmojiRx.Match(t);
            if (m.Success && TryParseDate(m.Groups["date"].Value, out var d)) return d;
            m = DateAgoRx.Match(t);
            if (m.Success && int.TryParse(m.Groups["n"].Value, out var n))
            {
                var now = DateTime.Now;
                return m.Groups["unit"].Value.ToLowerInvariant() switch
                {
                    "minute" => now.AddMinutes(-n),
                    "hour" => now.AddHours(-n),
                    "day" => now.AddDays(-n),
                    "week" => now.AddDays(-7 * n),
                    "month" => now.AddMonths(-n),
                    "year" => now.AddYears(-n),
                    _ => null,
                };
            }
            m = IsoDateRx.Match(t);
            if (m.Success && DateTime.TryParseExact(m.Groups["date"].Value, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var iso)) return iso;
            return null;
        }
    }

    static bool TryParseDate(string raw, out DateTime date)
    {
        raw = raw.Trim();
        if (DateTime.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.None, out date)) return true;
        if (DateTime.TryParse(raw, CultureInfo.CurrentCulture, DateTimeStyles.None, out date)) return true;
        date = default;
        return false;
    }

    /// <summary>One of QualityOrder: 4K, 1080p, 720p, SD, CAM, Other.</summary>
    public string QualityBucket
    {
        get
        {
            var s = ((Quality ?? "") + " " + Release).ToLowerInvariant();
            if (Regex.IsMatch(s, @"(?:^|[^a-z0-9])(2160p|4k|uhd)(?:[^a-z0-9]|$)")) return "4K";
            if (Regex.IsMatch(s, @"(?:^|[^a-z0-9])1080p(?:[^a-z0-9]|$)")) return "1080p";
            if (Regex.IsMatch(s, @"(?:^|[^a-z0-9])720p(?:[^a-z0-9]|$)")) return "720p";
            if (Regex.IsMatch(s, @"(?:^|[^a-z0-9])(hdcam|cam|telesync|ts|telecine|tc|scr|screener)(?:[^a-z0-9]|$)")) return "CAM";
            if (Regex.IsMatch(s, @"(?:^|[^a-z0-9])(480p|576p|360p|sd|dvdrip|xvid)(?:[^a-z0-9]|$)")) return "SD";
            return "Other";
        }
    }

    /// <summary>A torrent with zero seeders is dead.</summary>
    public bool IsDead => Seeders is 0;

    /// <summary>Addon, quality, source and date: the second line under the release name.</summary>
    public string DetailLine
    {
        get
        {
            var parts = new List<string>();
            if (Provider.Length > 0) parts.Add(Provider);
            if (Quality.Length > 0) parts.Add(Quality);
            else if (QualityBucket != "Other") parts.Add(QualityBucket);
            if (SourceText.Length > 0) parts.Add(SourceText);
            if (AddedAt is { } d) parts.Add(d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            return string.Join("  ·  ", parts);
        }
    }

    /// <summary>Leechers and date when the addon sends them.</summary>
    public string ExtraLine
    {
        get
        {
            var parts = new List<string>();
            if (SeedersText.Length > 0) parts.Add(SeedersText + " seeders");
            else parts.Add("seeders unknown");
            if (LeechersText.Length > 0) parts.Add(LeechersText + " leechers");
            if (IsDead) parts.Add("dead");
            return string.Join("  ·  ", parts);
        }
    }

    /// <summary>Short readable label for lists and status lines.</summary>
    public string DisplayTitle
    {
        get
        {
            var r = Release;
            if (r.Length > 140) r = r[..140] + "...";
            return r.Length > 0 ? r : InfoHash[..Math.Min(12, InfoHash.Length)];
        }
    }

    /// <summary>One muted line under the title: addon, quality, seeders, size, source.</summary>
    public string MetaLine
    {
        get
        {
            var parts = new List<string>();
            if (Provider.Length > 0) parts.Add(Provider);
            if (Quality.Length > 0) parts.Add(Quality);
            if (SeedersText.Length > 0) parts.Add(SeedersText + " seeders");
            if (LeechersText.Length > 0) parts.Add(LeechersText + " leechers");
            if (SizeText.Length > 0) parts.Add(SizeText);
            if (AddedAt is { } d) parts.Add(d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            if (SourceText.Length > 0) parts.Add(SourceText);
            return string.Join("  ·  ", parts);
        }
    }
}

/// <summary>
/// Reads torrent streams from a user-supplied Stremio addon (for example Torrentio).
/// The app ships no addon and no indexer; the user saves the addon address.
/// </summary>
public static class TorrentAddonClient
{
    static readonly HttpClient Http = CreateHttp();

    // Added to every magnet. UDP trackers are kept for other networks, but these HTTP trackers are the ones that
    // answered from this PC (2026-12-27): UDP is blocked by the VPN tunnel and bt4.t-ru.org answers HTTP 403.
    static readonly string[] DefaultTrackers =
    {
        "http://tracker.opentrackr.org:1337/announce",
        "http://open.tracker.cl:1337/announce",
        "http://tracker.dler.org:6969/announce",
        "http://tracker2.dler.org:80/announce",
        "http://tracker.qu.ax:6969/announce",
        "http://bt1.archive.org:6969/announce",
        "http://bt2.archive.org:6969/announce",
        "https://tracker.aburaya.live:443/announce",
        "udp://tracker.opentrackr.org:1337/announce",
        "udp://open.stealth.si:80/announce",
        "udp://tracker.torrent.eu.org:451/announce",
    };

    static HttpClient CreateHttp()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(25) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("NovaMedia/2.1");
        return c;
    }

    /// <summary>Turns what the user typed into a base URL: accepts the manifest link or the addon base link.</summary>
    public static string NormalizeBase(string raw)
    {
        var s = (raw ?? "").Trim();
        if (s.Length == 0) throw new ArgumentException("Addon URL is empty.");
        if (!s.Contains("://")) s = "https://" + s;
        if (!Uri.TryCreate(s, UriKind.Absolute, out var uri) || (uri.Scheme != "http" && uri.Scheme != "https"))
            throw new ArgumentException("Addon URL must start with http:// or https://.");
        var b = uri.ToString().TrimEnd('/');
        if (b.EndsWith("/manifest.json", StringComparison.OrdinalIgnoreCase))
            b = b[..^"/manifest.json".Length];
        return b.TrimEnd('/');
    }

    /// <summary>Fetches torrent streams for a movie or one series episode from the addon.</summary>
    public static async Task<IReadOnlyList<TorrentAddonStream>> FetchAsync(string addonUrl, bool isShow, string imdbId, int season, int episode, CancellationToken ct)
    {
        var baseUrl = NormalizeBase(addonUrl);
        if (string.IsNullOrWhiteSpace(imdbId)) throw new ArgumentException("This title has no IMDb ID.");
        var type = isShow ? "series" : "movie";
        var id = isShow ? $"{imdbId}:{season}:{episode}" : imdbId;
        var url = $"{baseUrl}/stream/{type}/{id}.json";

        using var resp = await Http.GetAsync(url, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException($"The addon answered HTTP {(int)resp.StatusCode}.");
        var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

        var results = new List<TorrentAddonStream>();
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("streams", out var streams) || streams.ValueKind != JsonValueKind.Array)
            return results;

        foreach (var s in streams.EnumerateArray())
        {
            var hash = Str(s, "infoHash");
            if (string.IsNullOrWhiteSpace(hash)) continue; // direct HTTP links are not torrents; skip them
            hash = hash.Trim().ToLowerInvariant();

            int? fileIdx = null;
            if (s.TryGetProperty("fileIdx", out var fi) && fi.ValueKind == JsonValueKind.Number && fi.TryGetInt32(out var idx)) fileIdx = idx;

            var name = Str(s, "name");
            var title = Str(s, "title");

            var trackers = new List<string>();
            if (s.TryGetProperty("sources", out var sources) && sources.ValueKind == JsonValueKind.Array)
            {
                foreach (var src in sources.EnumerateArray())
                {
                    if (src.GetString() is not { } raw) continue;
                    if (!raw.StartsWith("tracker:", StringComparison.OrdinalIgnoreCase)) continue; // skip dht: entries
                    var tr = raw["tracker:".Length..].Trim();
                    if (tr.Length > 0) trackers.Add(tr);
                }
            }
            foreach (var tr in DefaultTrackers)
                if (!trackers.Contains(tr, StringComparer.OrdinalIgnoreCase)) trackers.Add(tr);

            var magnet = BuildMagnet(hash, string.IsNullOrWhiteSpace(title) ? name : title, trackers);
            results.Add(new TorrentAddonStream(name ?? "", title ?? "", hash, fileIdx, magnet));
        }
        return results;
    }

    static string BuildMagnet(string infoHash, string displayName, IEnumerable<string> trackers)
    {
        var dn = displayName.Length > 80 ? displayName[..80] : displayName;
        var sb = new System.Text.StringBuilder("magnet:?xt=urn:btih:").Append(infoHash);
        if (!string.IsNullOrWhiteSpace(dn)) sb.Append("&dn=").Append(Uri.EscapeDataString(dn));
        foreach (var t in trackers)
            sb.Append("&tr=").Append(Uri.EscapeDataString(t));
        return sb.ToString();
    }

    static string Str(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
}
