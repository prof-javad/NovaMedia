using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using Lumina.Library;
using Lumina.Metadata;

namespace Lumina.Subtitles;

public record SubsourceMovie(int MovieId, string Title, string? AlternateTitle, string? Type, int? Season);

public record SubsourceHit(int SubtitleId, string Language, string Release, string Commentary, int Good, int Total, int Downloads, IReadOnlyList<string>? ReleaseList = null);

/// <summary>Subsource.net REST API v1: title search, movie/season matching, ZIP download &amp; extraction to local cache.</summary>
public static partial class Subsource
{
    // LUMINA_SUBSOURCE_API points tests at a local fake server.
    static string Api => Environment.GetEnvironmentVariable("LUMINA_SUBSOURCE_API") ?? "https://api.subsource.net/api/v1/";
    static readonly HttpClient Http = CreateClient();

    static HttpClient CreateClient()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("NovaMedia v1.0");
        return h;
    }

    static readonly Dictionary<string, string[]> LangAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["fa"] = new[] { "farsi_persian", "farsi", "persian", "fa" },
        ["en"] = new[] { "english", "en" },
        ["ar"] = new[] { "arabic", "ar" },
        ["fr"] = new[] { "french", "fr" },
        ["de"] = new[] { "german", "de" },
        ["es"] = new[] { "spanish", "es" },
        ["ru"] = new[] { "russian", "ru" },
        ["tr"] = new[] { "turkish", "tr" },
        ["ur"] = new[] { "urdu", "ur" },
        ["ku"] = new[] { "kurdish", "ku" },
        ["it"] = new[] { "italian", "it" },
        ["pt"] = new[] { "portuguese", "pt" },
        ["nl"] = new[] { "dutch", "nl" },
        ["zh"] = new[] { "chinese", "zh" },
        ["hi"] = new[] { "hindi", "hi" },
        ["bn"] = new[] { "bengali", "bn" },
        ["ps"] = new[] { "pashto", "ps" },
        ["az"] = new[] { "azerbaijani", "az" },
        ["ckb"] = new[] { "sorani_kurdish", "ckb" },
    };

    static readonly string[] SubExtensions = { ".srt", ".ass", ".ssa", ".sub", ".vtt" };

    // ---- pure helpers (unit tested) ----

    public static IReadOnlyList<string> ApiLanguageCodes(string code) =>
        LangAliases.TryGetValue(code.Trim(), out var codes) ? codes : new[] { code.Trim().ToLowerInvariant() };

    static JsonElement UnwrapArray(JsonElement root)
    {
        if (root.ValueKind == JsonValueKind.Array) return root;
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
            return data;
        return default;
    }

    static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    static int? Int(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : null;

    public static List<SubsourceMovie> ParseMovies(JsonElement root)
    {
        var list = new List<SubsourceMovie>();
        var arr = UnwrapArray(root);
        if (arr.ValueKind != JsonValueKind.Array) return list;
        foreach (var item in arr.EnumerateArray())
        {
            if (Int(item, "movieId") is not int id) continue;
            list.Add(new SubsourceMovie(
                id,
                Str(item, "title") ?? "",
                Str(item, "alternateTitle"),
                Str(item, "type"),
                Int(item, "season")));
        }
        return list;
    }

    public static List<SubsourceHit> ParseSubtitles(JsonElement root, string lang)
    {
        var list = new List<SubsourceHit>();
        var arr = UnwrapArray(root);
        if (arr.ValueKind != JsonValueKind.Array) return list;
        foreach (var item in arr.EnumerateArray())
        {
            if (Int(item, "subtitleId") is not int id) continue;
            var releaseList = new List<string>();
            if (item.TryGetProperty("releaseInfo", out var rel) && rel.ValueKind == JsonValueKind.Array)
                foreach (var x in rel.EnumerateArray())
                    if (x.ValueKind == JsonValueKind.String && x.GetString() is { Length: > 0 } rs)
                        releaseList.Add(rs);
            var release = string.Join(" ", releaseList);
            int good = 0, total = 0;
            if (item.TryGetProperty("rating", out var r) && r.ValueKind == JsonValueKind.Object)
            {
                good = Int(r, "good") ?? 0;
                total = Int(r, "total") ?? 0;
            }
            list.Add(new SubsourceHit(
                id,
                lang,
                release,
                Str(item, "commentary") ?? "",
                good,
                total,
                Int(item, "downloads") ?? 0,
                releaseList.Count > 0 ? releaseList : null));
        }
        return list;
    }

    /// <summary>Jaro-Winkler string similarity in [0, 1].</summary>
    public static double JaroWinkler(string a, string b)
    {
        if (a == b) return 1.0;
        if (a.Length == 0 || b.Length == 0) return 0.0;
        var maxDist = Math.Max(0, Math.Max(a.Length, b.Length) / 2 - 1);
        var aMatch = new bool[a.Length];
        var bMatch = new bool[b.Length];
        int matches = 0;
        for (int i = 0; i < a.Length; i++)
        {
            int start = Math.Max(0, i - maxDist);
            int end = Math.Min(b.Length - 1, i + maxDist);
            for (int j = start; j <= end; j++)
            {
                if (bMatch[j] || a[i] != b[j]) continue;
                aMatch[i] = bMatch[j] = true;
                matches++;
                break;
            }
        }
        if (matches == 0) return 0.0;
        int k = 0, transpositions = 0;
        for (int i = 0; i < a.Length; i++)
        {
            if (!aMatch[i]) continue;
            while (!bMatch[k]) k++;
            if (a[i] != b[k]) transpositions++;
            k++;
        }
        double jaro = ((double)matches / a.Length + (double)matches / b.Length + (matches - transpositions / 2.0) / matches) / 3.0;
        int prefix = 0;
        for (int i = 0; i < Math.Min(4, Math.Min(a.Length, b.Length)); i++)
        {
            if (a[i] == b[i]) prefix++;
            else break;
        }
        return jaro + prefix * 0.1 * (1.0 - jaro);
    }

    public static SubsourceMovie? PickBestMovie(IReadOnlyList<SubsourceMovie> movies, string title, int? season)
    {
        SubsourceMovie? best = null;
        double bestScore = 0.0;
        var normTitle = title.Trim().ToLowerInvariant();
        var isEpisode = season != null;
        foreach (var m in movies)
        {
            foreach (var candidate in new[] { m.Title, m.AlternateTitle })
            {
                if (string.IsNullOrWhiteSpace(candidate)) continue;
                var score = JaroWinkler(candidate.Trim().ToLowerInvariant(), normTitle);
                if (isEpisode)
                {
                    if (m.Type is "tvseries" or "series") score += 0.15;
                    if (m.Season is int ms) score += ms == season ? 0.30 : -0.50;
                }
                if (score > bestScore && score > 0.6)
                {
                    bestScore = score;
                    best = m;
                }
            }
        }
        return best;
    }

    [GeneratedRegex(@"(?:Season\s*(\d{1,2})|\bS(\d{1,2})\b|S(\d{1,2})E\d{1,3})", RegexOptions.IgnoreCase)]
    private static partial Regex SeasonTag();

    static int? ExtractSeason(string text)
    {
        var m = SeasonTag().Match(text);
        if (!m.Success) return null;
        var val = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value;
        return int.TryParse(val, out var s) ? s : null;
    }

    public static List<SubsourceHit> FilterSubtitles(IReadOnlyList<SubsourceHit> hits, int? season, int? episode)
    {
        if (hits.Count == 0) return new List<SubsourceHit>();
        var pool = hits.ToList();
        if (season is int s)
        {
            var seasonMatched = pool.Where(h => ExtractSeason(h.Release) is not int rs || rs == s).ToList();
            if (seasonMatched.Count > 0) pool = seasonMatched;
        }
        if (season is int sNum && episode is int eNum)
        {
            var sPad = sNum.ToString("00");
            var ePad = eNum.ToString("00");
            var tags = new[] { $"S{sPad}E{ePad}", $"S{sNum}E{eNum}", $"{sNum}x{eNum}", $"{sNum}x{ePad}" };
            var epMatched = pool.Where(h =>
            {
                var combined = $"{h.Release} {h.Commentary}";
                return tags.Any(t => combined.Contains(t, StringComparison.OrdinalIgnoreCase));
            }).ToList();
            if (epMatched.Count > 0) pool = epMatched;
        }
        return pool;
    }

    public static (double Ratio, int Downloads) Score(SubsourceHit h) =>
        ((double)h.Good / Math.Max(1, h.Total), h.Downloads);

    public static string Describe(SubsourceHit h)
    {
        var rel = string.IsNullOrWhiteSpace(h.Release) ? $"Subtitle #{h.SubtitleId}" : h.Release;
        var rating = h.Total > 0 ? $"  {(int)Math.Round(100.0 * h.Good / h.Total)}% ({h.Good}/{h.Total})" : "";
        var dl = h.Downloads > 0 ? $"  {h.Downloads:N0} downloads" : "";
        return $"{h.Language.ToUpperInvariant()}  {rel}{rating}{dl}";
    }

    // ---- network ----

    /// <summary>Checks the Subsource API key: used by Welcome tour / KeyCheck Test button.</summary>
    public static async Task PingAsync()
    {
        using var _ = await CallJson(HttpMethod.Get, "movies/search?searchType=text&q=Matrix&type=all");
    }

    static async Task<HttpResponseMessage> SendWithRetry(Func<HttpRequestMessage> makeReq)
    {
        for (var attempt = 0; ; attempt++)
        {
            using var req = makeReq();
            req.Headers.Add("X-API-Key", Config.SubsourceKey);
            var res = await Http.SendAsync(req);
            if (res.StatusCode == HttpStatusCode.TooManyRequests && attempt == 0)
            {
                var wait = res.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(1.5);
                res.Dispose();
                await Task.Delay(wait);
                continue;
            }
            return res;
        }
    }

    static async Task<JsonDocument> CallJson(HttpMethod method, string pathAndQuery)
    {
        using var res = await SendWithRetry(() =>
        {
            var r = new HttpRequestMessage(method, Api + pathAndQuery);
            r.Headers.Accept.ParseAdd("application/json");
            return r;
        });
        var body = await res.Content.ReadAsStringAsync();
        if (!res.IsSuccessStatusCode) throw new OpenSubtitles.SubsException(Friendly((int)res.StatusCode, body));
        return JsonDocument.Parse(body);
    }

    static string Friendly(int status, string body)
    {
        string? msg = null;
        try { msg = Str(JsonDocument.Parse(body).RootElement, "message") ?? Str(JsonDocument.Parse(body).RootElement, "error"); } catch (JsonException) { }
        return status switch
        {
            401 or 403 => "Subsource rejected the API key",
            429 => "Subsource rate limit reached",
            _ => $"Subsource error {status}" + (msg != null ? ": " + msg.Trim() : ""),
        };
    }

    static async Task<SubsourceMovie?> FindMovie(string title, int? year, int? season)
    {
        var q = "movies/search?searchType=text&q=" + Uri.EscapeDataString(title) + "&type=all";
        if (year != null) q += "&year=" + year.Value;
        using var doc = await CallJson(HttpMethod.Get, q);
        var movies = ParseMovies(doc.RootElement);
        var best = PickBestMovie(movies, title, season);
        if (best == null && year != null)
        {
            // Retry without year when year-filtered search returned nothing or no matching title/season.
            using var docNoYear = await CallJson(HttpMethod.Get, "movies/search?searchType=text&q=" + Uri.EscapeDataString(title) + "&type=all");
            movies = ParseMovies(docNoYear.RootElement);
            best = PickBestMovie(movies, title, season);
        }
        return best;
    }

    static async Task<List<SubsourceHit>> GetSubtitlesForLang(int movieId, string userLang)
    {
        foreach (var apiCode in ApiLanguageCodes(userLang))
        {
            var q = $"subtitles?movieId={movieId}&language={Uri.EscapeDataString(apiCode)}&sort=rating&limit=100";
            using var doc = await CallJson(HttpMethod.Get, q);
            var hits = ParseSubtitles(doc.RootElement, userLang);
            if (hits.Count > 0) return hits;
        }
        return new List<SubsourceHit>();
    }

    /// <summary>Orders hits so the release that fits the video file name comes first (same group, resolution, source), then rating and downloads.</summary>
    public static List<SubsourceHit> Rank(IEnumerable<SubsourceHit> hits, string? releaseName)
    {
        if (string.IsNullOrWhiteSpace(releaseName)) return hits.ToList();
        var name = OpenSubtitles.StripVideoExtension(releaseName);
        return hits.OrderByDescending(h => h.ReleaseList is { Count: > 0 }
                ? OpenSubtitles.BestReleaseFit(h.ReleaseList, name)
                : OpenSubtitles.ReleaseFit(h.Release, name))
            .ThenByDescending(h => Score(h).Ratio)
            .ThenByDescending(h => Score(h).Downloads)
            .ToList();
    }

    public static async Task<List<SubsourceHit>> SearchAsync(string title, int? year, int? season, int? episode, string? releaseName = null)
    {
        if (string.IsNullOrEmpty(Config.SubsourceKey))
            throw new OpenSubtitles.SubsException("Add a Subsource key in Settings to search for subtitles");
        var movie = await FindMovie(title, year, season);
        if (movie == null) return new List<SubsourceHit>();

        var langs = Config.SubtitleLanguages.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (langs.Length == 0) langs = new[] { "en" };

        var all = new List<SubsourceHit>();
        foreach (var lang in langs)
        {
            var raw = await GetSubtitlesForLang(movie.MovieId, lang);
            var filtered = Rank(FilterSubtitles(raw, season, episode), releaseName);
            foreach (var h in filtered)
                if (all.All(x => x.SubtitleId != h.SubtitleId)) all.Add(h);
        }
        return all;
    }

    static ZipArchiveEntry? PickZipEntry(ZipArchive archive, int? episode)
    {
        var entries = archive.Entries
            .Where(e => !string.IsNullOrEmpty(e.Name) && SubExtensions.Contains(Path.GetExtension(e.Name), StringComparer.OrdinalIgnoreCase))
            .ToList();
        if (entries.Count == 0) return null;
        if (entries.Count == 1 || episode is not int ep) return entries[0];

        var epPad = ep.ToString("00");
        var pats = new[]
        {
            new Regex($@"[eE][pP]?0*{ep}\b", RegexOptions.IgnoreCase),
            new Regex($@"episode[\s._-]*0*{ep}\b", RegexOptions.IgnoreCase),
            new Regex($@"\b{epPad}\b"),
        };
        return entries.FirstOrDefault(e => pats.Any(p => p.IsMatch(e.Name))) ?? entries[0];
    }

    static async Task<string> Download(SubsourceHit hit, int? episode)
    {
        var tag = episode is int ep ? $"-ep{ep}" : "";
        var existing = SubExtensions.Select(ext => Path.Combine(OpenSubtitles.SubsDir, $"subsource-{hit.SubtitleId}{tag}{ext}"))
            .FirstOrDefault(File.Exists);
        if (existing != null) return existing;

        using var res = await SendWithRetry(() => new HttpRequestMessage(HttpMethod.Get, Api + $"subtitles/{hit.SubtitleId}/download"));
        if (!res.IsSuccessStatusCode)
        {
            var errBody = await res.Content.ReadAsStringAsync();
            throw new OpenSubtitles.SubsException(Friendly((int)res.StatusCode, errBody));
        }
        var bytes = await res.Content.ReadAsByteArrayAsync();
        if (bytes.Length == 0) throw new OpenSubtitles.SubsException("Subsource returned an empty file");

        string ext = ".srt";
        byte[] outBytes = bytes;
        // Subsource download endpoint normally returns a ZIP archive ("PK").
        if (bytes.Length >= 2 && bytes[0] == (byte)'P' && bytes[1] == (byte)'K')
        {
            using var ms = new MemoryStream(bytes);
            using var zip = new ZipArchive(ms, ZipArchiveMode.Read);
            var entry = PickZipEntry(zip, episode)
                ?? throw new OpenSubtitles.SubsException("Subsource archive contained no subtitle files");
            ext = Path.GetExtension(entry.Name).ToLowerInvariant();
            if (string.IsNullOrEmpty(ext)) ext = ".srt";
            using var es = entry.Open();
            using var copy = new MemoryStream();
            await es.CopyToAsync(copy);
            outBytes = copy.ToArray();
        }

        Directory.CreateDirectory(OpenSubtitles.SubsDir);
        var dest = Path.Combine(OpenSubtitles.SubsDir, $"subsource-{hit.SubtitleId}{tag}{ext}");
        await File.WriteAllBytesAsync(dest + ".part", outBytes);
        File.Move(dest + ".part", dest, true);
        return dest;
    }

    public static async Task<string> ChooseAsync(string videoPath, SubsourceHit hit, int? episode, bool remember = true)
    {
        var path = await Download(hit, episode);
        if (remember) Db.KvSet(CacheKey(videoPath), path);
        return path;
    }

    public static string? Cached(string videoPath)
    {
        var p = Db.KvGet(CacheKey(videoPath));
        return p != null && File.Exists(p) ? p : null;
    }

    static string CacheKey(string videoPath) => "sub:subsource:" + videoPath + ":" + Config.SubtitleLanguages;

    public static async Task<SubResult> FetchAsync(string videoPath, string title, int? year, int? season, int? episode, string? releaseName = null)
    {
        if (string.IsNullOrEmpty(Config.SubsourceKey))
            return new SubResult(null, "Add a Subsource key in Settings to search for subtitles");
        try
        {
            var source = releaseName ?? (OpenSubtitles.IsVirtualPath(videoPath) ? null : OpenSubtitles.StripVideoExtension(videoPath));
            var hits = await SearchAsync(title, year, season, episode, source);
            var pick = hits.FirstOrDefault();
            if (pick == null) return new SubResult(null, "No subtitles found on Subsource");

            var path = await Download(pick, episode);
            Db.KvSet(CacheKey(videoPath), path);
            var rel = string.IsNullOrWhiteSpace(pick.Release) ? $"#{pick.SubtitleId}" : pick.Release;
            return new SubResult(path, $"Subtitles: {pick.Language} - {rel}", pick.Language);
        }
        catch (OpenSubtitles.SubsException e) { return new SubResult(null, e.Message); }
        catch (HttpRequestException) { return new SubResult(null, "Subsource unreachable"); }
        catch (TaskCanceledException) { return new SubResult(null, "Subsource timed out"); }
    }
}
