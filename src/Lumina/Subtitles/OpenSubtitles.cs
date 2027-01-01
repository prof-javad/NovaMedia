using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Lumina.Library;
using Lumina.Metadata;

namespace Lumina.Subtitles;

public record SubHit(long FileId, string Language, string Release, int Downloads, bool HashMatch, bool Trusted, bool HearingImpaired, bool Machine);

public record SubResult(string? Path, string Message, string? Language = null);

/// <summary>OpenSubtitles.com REST API v1: hash search, title fallback, download to a local cache.</summary>
public static class OpenSubtitles
{
    // LUMINA_OPENSUBTITLES_API points tests at a local fake server.
    static string Api => Environment.GetEnvironmentVariable("LUMINA_OPENSUBTITLES_API") ?? "https://api.opensubtitles.com/api/v1/";
    static readonly HttpClient Http = CreateClient();

    static HttpClient CreateClient()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("NovaMedia v1.0"); // the API rejects vague user agents
        return h;
    }

    public static string SubsDir => Environment.GetEnvironmentVariable("LUMINA_SUBS") ?? Path.Combine(
        Lumina.Windows.AppPaths.Cache, "subs");

    // ---- pure helpers (unit tested) ----

    /// <summary>OpenSubtitles hash: file size plus the 64-bit little-endian words of the first and last 64 KiB, mod 2^64. Null if under 64 KiB.</summary>
    public static string? Hash(string path)
    {
        const int Chunk = 65536;
        using var f = File.OpenRead(path);
        if (f.Length < Chunk) return null;
        ulong sum = (ulong)f.Length;
        var buf = new byte[Chunk];
        foreach (var offset in new[] { 0L, f.Length - Chunk })
        {
            f.Seek(offset, SeekOrigin.Begin);
            f.ReadExactly(buf);
            for (int i = 0; i < Chunk; i += 8) sum += BitConverter.ToUInt64(buf, i);
        }
        return sum.ToString("x16");
    }

    static readonly string[] VideoExtensions =
    {
        ".mkv", ".mp4", ".avi", ".mov", ".webm", ".m4v", ".ts", ".m2ts", ".wmv", ".flv", ".mpg", ".mpeg", ".ogv", ".iso",
    };

    /// <summary>True for network streams and synthetic cache keys (e.g. "torrent:&lt;hash&gt;:&lt;idx&gt;") that have no local file.</summary>
    public static bool IsVirtualPath(string path) =>
        path.Contains("://") || path.StartsWith("torrent:", StringComparison.OrdinalIgnoreCase);

    /// <summary>Strips only known video extensions so dot-separated torrent/release names like "Show.S01E01.1080p.WEB-DL.H264-FLUX" stay intact.</summary>
    public static string StripVideoExtension(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "";
        var baseName = name.IndexOfAny(new[] { '/', '\\' }) >= 0 ? Path.GetFileName(name) : name;
        if (string.IsNullOrEmpty(baseName)) baseName = name;
        var ext = Path.GetExtension(baseName);
        return VideoExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase)
            ? baseName[..^ext.Length]
            : baseName;
    }

    /// <summary>Hash for a local file; a stream (http://, https://) has no file to hash. Null if missing or a stream.</summary>
    public static string? HashIfFile(string videoPath) =>
        IsVirtualPath(videoPath) || !File.Exists(videoPath) ? null : Hash(videoPath);

    /// <summary>The API 301-redirects any query that is not sorted by key, lowercase, with + for spaces.</summary>
    public static string CanonicalQuery(IEnumerable<KeyValuePair<string, string>> p) =>
        string.Join("&", p.Where(kv => kv.Value.Length > 0).OrderBy(kv => kv.Key, StringComparer.Ordinal)
            .Select(kv => kv.Key + "=" + Uri.EscapeDataString(kv.Value.ToLowerInvariant()).Replace("%20", "+")));

    public static List<SubHit> ParseSearch(JsonElement root)
    {
        var l = new List<SubHit>();
        if (!root.TryGetProperty("data", out var data)) return l;
        foreach (var d in data.EnumerateArray())
        {
            var a = d.GetProperty("attributes");
            if (!a.TryGetProperty("files", out var files) || files.GetArrayLength() == 0) continue;
            l.Add(new SubHit(
                files[0].GetProperty("file_id").GetInt64(), Str(a, "language") ?? "",
                Str(a, "release") ?? "", a.TryGetProperty("download_count", out var dc) && dc.ValueKind == JsonValueKind.Number ? dc.GetInt32() : 0,
                Bool(a, "moviehash_match"), Bool(a, "from_trusted"), Bool(a, "hearing_impaired"),
                Bool(a, "machine_translated") || Bool(a, "ai_translated")));
        }
        return l;
    }

    static string? Str(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    static bool Bool(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.True;

    static readonly string[] ReleaseTags =
    {
        "2160p", "1080p", "720p", "480p", "bluray", "webdl", "webrip", "hdtv", "dvdrip",
        "remux", "x264", "x265", "hevc", "h264", "10bit", "hdr", "extended", "unrated", "proper", "repack",
    };

    static readonly string[] KeyTags = { "2160p", "1080p", "720p", "bluray", "webdl", "webrip", "hdtv" };

    static readonly HashSet<string> HyphenatedTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "web-dl", "web-rip", "blu-ray", "bd-rip", "br-rip", "dvd-rip", "hd-tv", "hd-cam", "hd-rip",
        "dual-audio", "multi-audio", "true-hd", "dts-hd", "dts-x", "h-264", "h-265", "x-264", "x-265",
    };

    static string Squash(string? s) =>
        string.IsNullOrEmpty(s) ? "" : new string(s.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

    static string GroupName(string name)
    {
        var clean = StripVideoExtension(name).Trim();
        clean = System.Text.RegularExpressions.Regex.Replace(clean, @"\s*\[[^\]]*\]\s*$", "").Trim();
        var i = clean.LastIndexOf('-');
        if (i <= 0 || i == clean.Length - 1) return "";
        var tail = clean[(i + 1)..];
        if (tail.Length == 0 || char.IsWhiteSpace(tail[0]) || tail.Any(char.IsWhiteSpace)) return "";
        var dot = tail.IndexOf('.');
        if (dot > 0) tail = tail[..dot];
        if (tail.Length == 0) return "";
        // Ignore hyphenated technical tags like "WEB-DL" or "Blu-Ray" so they never masquerade as release groups.
        var prevStart = i - 1;
        while (prevStart > 0 && char.IsLetterOrDigit(clean[prevStart - 1])) prevStart--;
        var prev = clean[prevStart..i];
        if (HyphenatedTags.Contains($"{prev}-{tail}")) return "";
        return Squash(tail);
    }

    /// <summary>How well a subtitle release fits the video file name, so a stream (no hash) gets the right release: same release group and same tags score higher, a different resolution or source scores lower.</summary>
    public static int ReleaseFit(string? release, string? videoName)
    {
        if (string.IsNullOrWhiteSpace(release) || string.IsNullOrWhiteSpace(videoName)) return 0;
        var cleanRel = StripVideoExtension(release);
        var cleanVid = StripVideoExtension(videoName);
        var rel = Squash(cleanRel);
        var vid = Squash(cleanVid);
        var points = 0;
        foreach (var tag in ReleaseTags)
        {
            var inRel = rel.Contains(tag);
            var inVid = vid.Contains(tag);
            if (inRel && inVid) points += 4_000;
            else if (inRel != inVid && KeyTags.Contains(tag)) points -= 3_000;
        }
        var rg = GroupName(cleanRel);
        var vg = GroupName(cleanVid);
        if (rg.Length > 0 && rg == vg) points += 12_000;
        return points;
    }

    /// <summary>Best ReleaseFit score across a subtitle's individual release names (e.g. Subsource releaseInfo array).</summary>
    public static int BestReleaseFit(IEnumerable<string> releases, string? videoName)
    {
        if (string.IsNullOrWhiteSpace(videoName)) return 0;
        var hasAny = false;
        var best = int.MinValue;
        foreach (var r in releases)
        {
            if (string.IsNullOrWhiteSpace(r)) continue;
            var fit = ReleaseFit(r, videoName);
            if (!hasAny || fit > best) { best = fit; hasAny = true; }
        }
        return hasAny ? best : 0;
    }

    /// <summary>First preferred language that has any hit; within it, hash match beats everything, then human over machine, release fit, trusted, not hearing-impaired, downloads.</summary>
    public static SubHit? Pick(IReadOnlyList<SubHit> hits, IReadOnlyList<string> langs, string? videoName = null)
    {
        foreach (var lang in langs)
        {
            var best = hits.Where(h => h.Language.Equals(lang, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(h => Score(h, videoName)).FirstOrDefault();
            if (best != null) return best;
        }
        return null;
    }

    static long Score(SubHit h, string? videoName = null) =>
        (h.HashMatch ? 1_000_000 : 0) + (h.Machine ? 0 : 100_000) + ReleaseFit(h.Release, videoName)
        + (h.Trusted ? 15_000 : 0) + (h.HearingImpaired ? 0 : 10_000) + Math.Min(h.Downloads, 9_999);

    /// <summary>The name used to pick a matching release: the torrent file name for a stream, the file path for a local video.</summary>
    static string? SourceName(string videoPath, string? releaseName) =>
        releaseName ?? (IsVirtualPath(videoPath) ? null : videoPath);

    // ---- network ----

    /// <summary>A free request that still checks the key: the Welcome tour's Test button.</summary>
    public static async Task PingAsync() { using var _ = await Call(HttpMethod.Get, "infos/formats"); }

    static async Task<JsonDocument> Call(HttpMethod method, string pathAndQuery, string? json = null)
    {
        for (var attempt = 0; ; attempt++)
        {
            using var req = new HttpRequestMessage(method, Api + pathAndQuery);
            req.Headers.Add("Api-Key", Config.OpenSubtitlesKey);
            req.Headers.Accept.ParseAdd("application/json");
            if (json != null) req.Content = new StringContent(json, Encoding.UTF8, "application/json");
            using var res = await Http.SendAsync(req);
            if (res.StatusCode == HttpStatusCode.TooManyRequests && attempt == 0)
            {
                await Task.Delay(res.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(1.5)); // 5 requests/second limit
                continue;
            }
            var body = await res.Content.ReadAsStringAsync();
            if (!res.IsSuccessStatusCode) throw new SubsException(Friendly((int)res.StatusCode, body));
            return JsonDocument.Parse(body);
        }
    }

    static string Friendly(int status, string body)
    {
        string? msg = null;
        try { msg = Str(JsonDocument.Parse(body).RootElement, "message"); } catch (JsonException) { }
        return status switch
        {
            401 or 403 => "OpenSubtitles rejected the API key",
            406 => "OpenSubtitles daily download limit reached" + (msg != null ? ": " + msg.Trim() : ""),
            _ => $"OpenSubtitles error {status}" + (msg != null ? ": " + msg.Trim() : ""),
        };
    }

    public class SubsException(string message) : Exception(message);

    public static string Describe(SubHit h) =>
        $"{h.Language.ToUpperInvariant()}  {h.Release}" + (h.HashMatch ? "  (exact match)" : "") + (h.HearingImpaired ? "  (hearing impaired)" : "") + (h.Machine ? "  (machine translated)" : "") + (h.Downloads > 0 ? $"  {h.Downloads:N0} downloads" : "");

    static async Task<List<SubHit>> Search(string langs, string? hash, string? title, int? year, int? season, int? episode)
    {
        var p = new Dictionary<string, string> { ["languages"] = langs };
        if (hash != null) p["moviehash"] = hash;
        if (title != null) p["query"] = title;
        if (year != null) p["year"] = year.ToString()!;
        if (season != null) p["season_number"] = season.ToString()!;
        if (episode != null) p["episode_number"] = episode.ToString()!;
        using var doc = await Call(HttpMethod.Get, "subtitles?" + CanonicalQuery(p));
        return ParseSearch(doc.RootElement);
    }

    static async Task<string> Download(SubHit hit)
    {
        var dest = Path.Combine(SubsDir, hit.FileId + ".srt");
        if (File.Exists(dest)) return dest; // already fetched: no quota spent
        using var doc = await Call(HttpMethod.Post, "download", "{\"file_id\":" + hit.FileId + "}");
        var link = Str(doc.RootElement, "link") ?? throw new SubsException("OpenSubtitles returned no download link");
        var bytes = await Http.GetByteArrayAsync(link);
        Directory.CreateDirectory(SubsDir);
        await File.WriteAllBytesAsync(dest + ".part", bytes);
        File.Move(dest + ".part", dest, true);
        return dest;
    }

    static readonly string[] SidecarExtensions = { ".srt", ".ass", ".ssa", ".sub", ".vtt" };

    /// <summary>True when a subtitle file sits next to the video: "Movie.srt", "Movie.en.srt", "Movie.English.forced.srt".</summary>
    public static bool HasSidecar(string videoPath) => HasSidecarFor(videoPath, null);

    /// <summary>
    /// True when a matching sidecar sits next to the video. When <paramref name="languages"/> is set,
    /// an untagged sidecar ("Movie.srt") or a sidecar matching one of those languages counts; a different
    /// language (e.g. "Movie.en.srt" when searching for "fa") does not block downloading.
    /// </summary>
    public static bool HasSidecarFor(string videoPath, string? languages)
    {
        try
        {
            var dir = Path.GetDirectoryName(videoPath);
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return false;
            var stem = Path.GetFileNameWithoutExtension(videoPath);
            var wanted = string.IsNullOrWhiteSpace(languages)
                ? null
                : languages.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Select(l => l.ToLowerInvariant()).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var f in Directory.EnumerateFiles(dir))
            {
                if (!SidecarExtensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase)) continue;
                var name = Path.GetFileNameWithoutExtension(f);
                if (name.Equals(stem, StringComparison.OrdinalIgnoreCase)) return true;
                if (!name.StartsWith(stem + ".", StringComparison.OrdinalIgnoreCase)) continue;
                if (wanted == null) return true;
                var tags = name[(stem.Length + 1)..].Split('.', StringSplitOptions.RemoveEmptyEntries);
                if (tags.Any(t => wanted.Contains(t))) return true;
            }
            return false;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Every candidate for a file, best first: exact hash matches, then title matches, in the user's languages.</summary>
    public static async Task<List<SubHit>> SearchAsync(string videoPath, string title, int? year, int? season, int? episode, string? releaseName = null)
    {
        if (string.IsNullOrEmpty(Config.OpenSubtitlesKey)) throw new SubsException("Add an OpenSubtitles key in Settings to search for subtitles");
        var langs = Config.SubtitleLanguages.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var langParam = string.Join(",", langs.Order(StringComparer.Ordinal));
        var hash = await Task.Run(() => HashIfFile(videoPath));
        var source = SourceName(videoPath, releaseName);
        var all = new List<SubHit>();
        if (hash != null) all.AddRange((await Search(langParam, hash, null, null, null, null)).Where(h => h.HashMatch));
        all.AddRange((await Search(langParam, null, title, year, season, episode)).Where(h => all.All(a => a.FileId != h.FileId)));
        if (all.Count == 0 && year != null)
            all.AddRange((await Search(langParam, null, title, null, season, episode)).Where(h => all.All(a => a.FileId != h.FileId)));
        var rank = langs.Select((l, i) => (l, i)).ToDictionary(x => x.l, x => x.i, StringComparer.OrdinalIgnoreCase);
        return all.OrderBy(h => rank.TryGetValue(h.Language, out var i) ? i : 99).ThenByDescending(h => Score(h, source)).ToList();
    }

    /// <summary>Downloads a chosen candidate and remembers it as this file's subtitle, so it loads by itself next time.</summary>
    public static async Task<string> ChooseAsync(string videoPath, SubHit hit, bool remember = true)
    {
        var path = await Download(hit);
        if (remember) Db.KvSet(CacheKey(videoPath, await Task.Run(() => HashIfFile(videoPath))), path);
        return path;
    }

    /// <summary>Cached subtitle path for this file if one was downloaded before.</summary>
    public static string? Cached(string videoPath, string? hash)
    {
        var p = Db.KvGet(CacheKey(videoPath, hash));
        return p != null && File.Exists(p) ? p : null;
    }

    static string CacheKey(string videoPath, string? hash) => "sub:" + (hash ?? videoPath) + ":" + Config.SubtitleLanguages;

    /// <summary>
    /// Find and download the best subtitle for a file. Hash match first; title, year, season and episode as the fallback.
    /// ponytail: query fallback guesses from the title, so it can pick a wrong release; the on-screen text names what was chosen.
    /// </summary>
    public static async Task<SubResult> FetchAsync(string videoPath, string title, int? year, int? season, int? episode, string? releaseName = null)
    {
        if (string.IsNullOrEmpty(Config.OpenSubtitlesKey))
            return new SubResult(null, "Add an OpenSubtitles key in Settings to search for subtitles");
        try
        {
            var langs = Config.SubtitleLanguages.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var langParam = string.Join(",", langs.Order(StringComparer.Ordinal));
            var hash = await Task.Run(() => HashIfFile(videoPath));
            var source = SourceName(videoPath, releaseName);

            SubHit? pick = null;
            if (hash != null)
            {
                var byHash = (await Search(langParam, hash, null, null, null, null)).Where(h => h.HashMatch).ToList();
                pick = Pick(byHash, langs, source);
            }
            if (pick == null)
            {
                var hits = await Search(langParam, null, title, year, season, episode);
                if (hits.Count == 0 && year != null) hits = await Search(langParam, null, title, null, season, episode);
                pick = Pick(hits, langs, source);
            }
            if (pick == null) return new SubResult(null, "No subtitles found on OpenSubtitles");

            var path = await Download(pick);
            Db.KvSet(CacheKey(videoPath, hash), path);
            return new SubResult(path, $"Subtitles: {pick.Language} - {pick.Release}" + (pick.HashMatch ? " (exact match)" : ""), pick.Language);
        }
        catch (SubsException e) { return new SubResult(null, e.Message); }
        catch (HttpRequestException) { return new SubResult(null, "OpenSubtitles unreachable"); }
        catch (TaskCanceledException) { return new SubResult(null, "OpenSubtitles timed out"); }
    }
}
