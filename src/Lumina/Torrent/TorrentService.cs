using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Lumina.Library;
using Lumina.Settings;
using Lumina.Subtitles;
using Lumina.Windows;

namespace Lumina.Torrent;

public sealed record TorrentFileInfo(int Index, string Name, long Length);

public sealed record TorrentAddResult(string Id, string Name, string Mode, int? Selected, IReadOnlyList<TorrentFileInfo> Files, string? OutputFolder = null, bool Paused = false);

public sealed record TorrentStatus(
    string Id,
    string Name,
    string Mode,
    long ProgressBytes,
    long TotalBytes,
    double DownloadSpeedMBps,
    bool Done,
    string State = "",
    bool Paused = false,
    int LivePeers = 0,
    int LiveSeeders = 0,
    double UploadSpeedMBps = 0,
    string? Error = null,
    string? OutputFolder = null);

/// <summary>Builds clean, Windows-safe relative folder paths for downloaded movies and shows.</summary>
public static class TorrentDownloadFolders
{
    static readonly HashSet<char> InvalidChars = Path.GetInvalidFileNameChars().ToHashSet();

    public static string SanitizeFolderName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var sb = new StringBuilder(raw.Length);
        foreach (var ch in raw.Trim())
        {
            if (InvalidChars.Contains(ch)) sb.Append(ch == ':' ? " -" : " ");
            else sb.Append(ch);
        }
        return System.Text.RegularExpressions.Regex.Replace(sb.ToString(), @"\s+", " ").Trim().TrimEnd('.');
    }

    /// <summary>
    /// Movie: "The Dark Knight"
    /// Series: "Breaking Bad/Season 01" (or "Specials" for season 0).
    /// </summary>
    public static string? BuildSubDir(string? kind, string? title, int? season)
    {
        var safeTitle = SanitizeFolderName(title);
        if (safeTitle.Length == 0) return null;
        if (string.Equals(kind, "show", StringComparison.OrdinalIgnoreCase))
        {
            var sNum = Math.Max(0, season ?? 1);
            var seasonName = sNum == 0 ? "Specials" : $"Season {sNum:00}";
            return $"{safeTitle}/{seasonName}";
        }
        return safeTitle;
    }
}

/// <summary>Persistent metadata for a download torrent so its status survives app restarts.</summary>
public sealed record TorrentDownloadRecord(
    string Id,
    string Name,
    string Magnet,
    string State,
    long ProgressBytes,
    long TotalBytes,
    string SaveFolder,
    long UpdatedAtUnix);

/// <summary>Persists downloaded/paused/completed torrent records in SQLite kv storage (no schema migration required).</summary>
public static class TorrentDownloadStore
{
    const string Key = "torrent:downloads";
    static readonly object Gate = new();

    public static List<TorrentDownloadRecord> Load()
    {
        lock (Gate)
        {
            var raw = Db.KvGet(Key);
            if (string.IsNullOrWhiteSpace(raw)) return new List<TorrentDownloadRecord>();
            try
            {
                return JsonSerializer.Deserialize<List<TorrentDownloadRecord>>(raw) ?? new List<TorrentDownloadRecord>();
            }
            catch (JsonException)
            {
                return new List<TorrentDownloadRecord>();
            }
        }
    }

    public static void Upsert(TorrentDownloadRecord record)
    {
        lock (Gate)
        {
            var list = Load();
            var idx = list.FindIndex(r => string.Equals(r.Id, record.Id, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0) list[idx] = record;
            else list.Add(record);
            SaveInternal(list);
        }
    }

    public static void Remove(string id)
    {
        lock (Gate)
        {
            var list = Load();
            if (list.RemoveAll(r => string.Equals(r.Id, id, StringComparison.OrdinalIgnoreCase)) > 0)
                SaveInternal(list);
        }
    }

    static (long Ticks, long Len, HashSet<string> Paths)? _sidecarCache;

    /// <summary>Path to the sidecar's authoritative list of incomplete download file paths.</summary>
    public static string SidecarIncompletePath =>
        Path.Combine(AppPaths.Cache, "torrent-cache", "session", "incomplete_files.json");

    /// <summary>True when <paramref name="filePath"/> belongs to a torrent download that has not finished yet.</summary>
    public static bool IsIncompleteFile(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return false;
        string normFile;
        try { normFile = Path.GetFullPath(filePath); }
        catch { return false; }

        if (IsInSidecarIncomplete(normFile, SidecarIncompletePath))
            return true;

        var list = Load();
        if (list.Count == 0) return false;
        foreach (var r in list)
        {
            if (string.Equals(r.State, "completed", StringComparison.OrdinalIgnoreCase)
                || string.Equals(r.State, "seeding", StringComparison.OrdinalIgnoreCase))
                continue;
            if (string.IsNullOrWhiteSpace(r.SaveFolder) || string.IsNullOrWhiteSpace(r.Name)) continue;
            string target;
            try { target = Path.GetFullPath(Path.Combine(r.SaveFolder, r.Name)); }
            catch { continue; }
            if (string.Equals(normFile, target, StringComparison.OrdinalIgnoreCase)) return true;
            var prefix = target.EndsWith(Path.DirectorySeparatorChar) ? target : target + Path.DirectorySeparatorChar;
            if (normFile.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    public static bool IsInSidecarIncomplete(string normFile, string jsonPath)
    {
        try
        {
            var fi = new FileInfo(jsonPath);
            if (!fi.Exists) return false;
            var ticks = fi.LastWriteTimeUtc.Ticks;
            var len = fi.Length;
            HashSet<string> paths;
            lock (Gate)
            {
                if (_sidecarCache is { } c && c.Ticks == ticks && c.Len == len && _sidecarCachePath == jsonPath)
                {
                    paths = c.Paths;
                }
                else
                {
                    paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    var raw = File.ReadAllText(jsonPath);
                    var arr = JsonSerializer.Deserialize<List<string>>(raw);
                    if (arr != null)
                    {
                        foreach (var p in arr)
                        {
                            if (string.IsNullOrWhiteSpace(p)) continue;
                            try { paths.Add(Path.GetFullPath(p)); } catch { }
                        }
                    }
                    _sidecarCachePath = jsonPath;
                    _sidecarCache = (ticks, len, paths);
                }
            }
            if (paths.Contains(normFile)) return true;
            foreach (var p in paths)
            {
                var prefix = p.EndsWith(Path.DirectorySeparatorChar) ? p : p + Path.DirectorySeparatorChar;
                if (normFile.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }
        catch { return false; }
    }

    static string? _sidecarCachePath;

    static void SaveInternal(List<TorrentDownloadRecord> list) =>
        Db.KvSet(Key, JsonSerializer.Serialize(list));
}

/// <summary>Metadata passed when starting a torrent stream so subtitle search knows the exact title, episode, release, and stable cache key.</summary>
public sealed record TorrentPlayRequest(
    string Url,
    string DisplayTitle,
    string ReleaseName,
    string CacheKey,
    string? Kind = null,
    string? Title = null,
    int? Year = null,
    int? Season = null,
    int? Episode = null,
    string? TorrentRef = null,
    int FileIndex = 0,
    string? PosterPath = null,
    double? StartSeconds = null);

/// <summary>Pure helper that builds accurate subtitle hints from a torrent add result and optional Discover catalog metadata.</summary>
public static class TorrentSubtitleHints
{
    static readonly string[] TagMarkers =
    {
        "2160p", "1080p", "720p", "480p", "4k", "uhd",
        "bluray", "blu-ray", "bdrip", "brrip", "web-dl", "webdl", "webrip", "web-rip",
        "hdtv", "dvdrip", "remux", "x264", "x265", "h264", "h265", "hevc",
    };

    static bool HasReleaseTags(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        var low = name.ToLowerInvariant();
        return TagMarkers.Any(low.Contains);
    }

    public static TorrentPlayRequest Build(
        string url,
        string displayTitle,
        TorrentAddResult res,
        string? catalogKind = null,
        string? catalogTitle = null,
        int? catalogYear = null,
        int? selectedSeason = null,
        int? selectedEpisode = null)
    {
        var rawFile = res.Selected is int selIdx
            ? res.Files.FirstOrDefault(f => f.Index == selIdx)?.Name
            : null;
        var fileName = !string.IsNullOrWhiteSpace(rawFile) ? Path.GetFileName(rawFile) : null;
        var torrentName = string.IsNullOrWhiteSpace(res.Name) ? null : res.Name.Trim();

        // Prefer the actual selected video file name when it has release tags; otherwise fall back to the torrent/pack name
        // (e.g. a season pack whose inner file is just "01.mkv" or "Show.S01E01.mkv").
        var releaseName = HasReleaseTags(fileName) ? fileName!
            : HasReleaseTags(torrentName) ? torrentName!
            : fileName ?? torrentName ?? "";

        var fileParsed = !string.IsNullOrWhiteSpace(fileName)
            ? NameParser.Parse(OpenSubtitles.StripVideoExtension(fileName))
            : null;
        var torrentParsed = !string.IsNullOrWhiteSpace(torrentName)
            ? NameParser.Parse(OpenSubtitles.StripVideoExtension(torrentName))
            : null;

        string? kind;
        string? title;
        int? year;
        int? season;
        int? episode;

        if (!string.IsNullOrWhiteSpace(catalogTitle))
        {
            kind = !string.IsNullOrWhiteSpace(catalogKind) ? catalogKind : fileParsed?.Kind ?? torrentParsed?.Kind;
            title = catalogTitle.Trim();
            year = catalogYear;
            if (string.Equals(kind, "show", StringComparison.OrdinalIgnoreCase))
            {
                if (fileParsed is { Kind: "show", Season: not null, Episode: not null })
                {
                    season = fileParsed.Season;
                    episode = fileParsed.Episode;
                }
                else if (selectedSeason != null && selectedEpisode != null)
                {
                    season = selectedSeason;
                    episode = selectedEpisode;
                }
                else if (torrentParsed is { Kind: "show", Season: not null, Episode: not null })
                {
                    season = torrentParsed.Season;
                    episode = torrentParsed.Episode;
                }
                else
                {
                    season = selectedSeason ?? fileParsed?.Season ?? torrentParsed?.Season;
                    episode = selectedEpisode ?? fileParsed?.Episode ?? torrentParsed?.Episode;
                }
            }
            else
            {
                season = null;
                episode = null;
            }
        }
        else
        {
            var best = fileParsed is { Title.Length: > 0 } ? fileParsed : torrentParsed;
            kind = best?.Kind;
            title = best?.Title;
            year = best?.Year ?? torrentParsed?.Year;
            season = best?.Season ?? torrentParsed?.Season;
            episode = best?.Episode ?? torrentParsed?.Episode;
        }

        var cacheKey = !string.IsNullOrWhiteSpace(res.Id)
            ? $"torrent:{res.Id}:{res.Selected ?? 0}"
            : url;

        return new TorrentPlayRequest(url, displayTitle, releaseName, cacheKey, kind, title, year, season, episode);
    }
}

/// <summary>
/// Owns the nova-torrent.exe sidecar: starts it on demand on a random loopback port with a per-run token,
/// sends API calls, and stops it when the app closes. The sidecar dies by itself when this process ends.
/// </summary>
public sealed class TorrentService : IDisposable
{
    public static TorrentService Shared { get; } = new();

    readonly SemaphoreSlim _startGate = new(1, 1);
    Process? _proc;
    HttpClient? _http;
    string? _token;
    int _port;
    volatile bool _disposed;

    public static int? ParseLimitKbps(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        return int.TryParse(raw.Trim(), out var v) && v > 0 ? v : null;
    }

    public static bool AllowSeeding =>
        !string.Equals(AppSettings.Get("torrent.allowSeeding").Trim(), "false", StringComparison.OrdinalIgnoreCase);

    public static bool SeedOnlyWhileDownloading => AppSettings.Bool("torrent.seedOnlyWhileDownloading");

    public async Task ApplyLimitsAsync(CancellationToken ct = default)
    {
        if (!IsRunning) return;
        try
        {
            var (http, _, _) = await EnsureStartedAsync(ct).ConfigureAwait(false);
            var payload = new
            {
                download_kbps = ParseLimitKbps(AppSettings.Get("torrent.maxDownloadKbps")),
                upload_kbps = ParseLimitKbps(AppSettings.Get("torrent.maxUploadKbps")),
                allow_seeding = AllowSeeding,
                seed_only_while_downloading = SeedOnlyWhileDownloading,
            };
            using var content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
            using var _ = await http.PostAsync("v1/limits", content, ct).ConfigureAwait(false);
        }
        catch { /* best-effort live update; sidecar also reads env vars on next start */ }
    }

    /// <summary>Where full downloads go: the user's setting, or Videos\Nova Media.</summary>
    public string DownloadFolder
    {
        get
        {
            var configured = AppSettings.Get("torrent.downloadFolder").Trim();
            if (configured.Length > 0) return configured;
            var videos = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
            if (videos.Length == 0) videos = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Videos");
            return Path.Combine(videos, "Nova Media");
        }
    }

    public async Task<(HttpClient Http, string Token, int Port)> EnsureStartedAsync(CancellationToken ct = default)
    {
        if (_http != null && _proc is { HasExited: false }) return (_http, _token!, _port);
        if (_disposed) throw new ObjectDisposedException(nameof(TorrentService));
        await _startGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_http != null && _proc is { HasExited: false }) return (_http, _token!, _port);
            Cleanup();
            var exe = Path.Combine(AppPaths.ProgramDir, "nova-torrent.exe");
            if (!File.Exists(exe))
                throw new InvalidOperationException("nova-torrent.exe was not found next to Nova Media.");

            _token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
            var cache = Path.Combine(AppPaths.Cache, "torrent-cache");
            Directory.CreateDirectory(cache);
            Directory.CreateDirectory(DownloadFolder);

            var psi = new ProcessStartInfo(exe)
            {
                WorkingDirectory = Path.GetTempPath(),
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            psi.Environment["NOVA_TORRENT_TOKEN"] = _token;
            psi.Environment["NOVA_TORRENT_CACHE"] = cache;
            psi.Environment["NOVA_TORRENT_DOWNLOAD"] = DownloadFolder;
            if (ParseLimitKbps(AppSettings.Get("torrent.maxDownloadKbps")) is int maxDown)
                psi.Environment["NOVA_TORRENT_MAX_DOWN_KBPS"] = maxDown.ToString();
            if (ParseLimitKbps(AppSettings.Get("torrent.maxUploadKbps")) is int maxUp)
                psi.Environment["NOVA_TORRENT_MAX_UP_KBPS"] = maxUp.ToString();
            psi.Environment["NOVA_TORRENT_ALLOW_SEEDING"] = AllowSeeding ? "true" : "false";
            psi.Environment["NOVA_TORRENT_SEED_ONLY_DL"] = SeedOnlyWhileDownloading ? "true" : "false";

            var proc = Process.Start(psi) ?? throw new InvalidOperationException("Could not start nova-torrent.exe.");
            _ = Task.Run(async () =>
            {
                try
                {
                    while (await proc.StandardError.ReadLineAsync().ConfigureAwait(false) is { } line)
                        Lumina.Diagnostics.Log.Info("nova-torrent: " + line);
                }
                catch { /* sidecar exited */ }
            });

            string ready;
            try
            {
                ready = await ReadReadyLineAsync(proc, TimeSpan.FromSeconds(30), ct).ConfigureAwait(false);
            }
            catch
            {
                try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
                proc.Dispose();
                throw;
            }

            using var doc = JsonDocument.Parse(ready);
            _port = doc.RootElement.GetProperty("port").GetInt32();
            proc.EnableRaisingEvents = true;
            proc.Exited += (_, _) => { if (ReferenceEquals(_proc, proc)) Cleanup(); };
            _proc = proc;

            var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{_port}/"), Timeout = TimeSpan.FromSeconds(100) };
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _token);
            _http = http;
            return (http, _token, _port);
        }
        finally
        {
            _startGate.Release();
        }
    }

    static async Task<string> ReadReadyLineAsync(Process proc, TimeSpan timeout, CancellationToken ct)
    {
        var read = Task.Run(async () =>
        {
            while (await proc.StandardOutput.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
            {
                if (line.StartsWith("READY ", StringComparison.Ordinal)) return line["READY ".Length..];
            }
            throw new InvalidOperationException("nova-torrent.exe closed before it was ready.");
        }, ct);
        var done = await Task.WhenAny(read, Task.Delay(timeout, ct)).ConfigureAwait(false);
        if (done != read) throw new TimeoutException("nova-torrent.exe did not start in time.");
        return await read.ConfigureAwait(false);
    }

    public static bool PauseMagnetAfterMetadata => AppSettings.Bool("torrent.pauseMagnetAfterMetadata");

    /// <summary>Adds a torrent. mode is "stream" (play one file) or "download" (keep everything inside optional <paramref name="subDir"/>).</summary>
    public async Task<TorrentAddResult> AddAsync(string? source, byte[]? torrentBytes, string mode, int? fileIndex = null, CancellationToken ct = default, string? subDir = null)
    {
        var (http, _, _) = await EnsureStartedAsync(ct).ConfigureAwait(false);
        bool pauseMeta = string.Equals(mode, "download", StringComparison.OrdinalIgnoreCase)
            && PauseMagnetAfterMetadata
            && source != null
            && source.TrimStart().StartsWith("magnet:", StringComparison.OrdinalIgnoreCase);
        object payload = torrentBytes != null
            ? new { torrent_base64 = Convert.ToBase64String(torrentBytes), mode, file_index = fileIndex, sub_dir = subDir }
            : new { source, mode, file_index = fileIndex, sub_dir = subDir, pause_after_metadata = pauseMeta };
        using var content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
        using var resp = await http.PostAsync("v1/torrents", content, ct).ConfigureAwait(false);
        var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) throw new InvalidOperationException(ErrorText(text, (int)resp.StatusCode));

        using var doc = JsonDocument.Parse(text);
        var root = doc.RootElement;
        var files = new List<TorrentFileInfo>();
        if (root.TryGetProperty("files", out var fa) && fa.ValueKind == JsonValueKind.Array)
            foreach (var f in fa.EnumerateArray())
                files.Add(new TorrentFileInfo(f.GetProperty("index").GetInt32(), f.GetProperty("name").GetString() ?? "", f.GetProperty("length").GetInt64()));
        int? selected = root.TryGetProperty("selected", out var sel) && sel.ValueKind == JsonValueKind.Number ? sel.GetInt32() : null;
        string? outputFolder = root.TryGetProperty("output_folder", out var of) && of.ValueKind == JsonValueKind.String ? of.GetString() : null;
        bool paused = root.TryGetProperty("paused", out var pa) && pa.ValueKind == JsonValueKind.True;
        return new TorrentAddResult(
            root.GetProperty("id").GetString() ?? "",
            root.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "",
            root.TryGetProperty("mode", out var m) ? m.GetString() ?? mode : mode,
            selected,
            files,
            outputFolder,
            paused);
    }

    public string StreamUrl(string id, int fileIndex)
    {
        if (_port == 0 || _token == null) throw new InvalidOperationException("Torrent service is not running.");
        return $"http://127.0.0.1:{_port}/v1/stream/{Uri.EscapeDataString(id)}/{fileIndex}?t={_token}";
    }

    static TorrentStatus ParseStatus(JsonElement r, string fallbackId = "") =>
        new(
            r.TryGetProperty("id", out var i) ? i.GetString() ?? fallbackId : fallbackId,
            r.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "",
            r.TryGetProperty("mode", out var m) ? m.GetString() ?? "" : "",
            r.TryGetProperty("progress_bytes", out var p) ? p.GetInt64() : 0,
            r.TryGetProperty("total_bytes", out var t) ? t.GetInt64() : 0,
            r.TryGetProperty("download_mb_per_s", out var s) ? s.GetDouble() : 0,
            r.TryGetProperty("done", out var d) && d.ValueKind == JsonValueKind.True,
            r.TryGetProperty("state", out var st) ? st.GetString() ?? "" : "",
            r.TryGetProperty("paused", out var pa) && pa.ValueKind == JsonValueKind.True,
            r.TryGetProperty("live_peers", out var lp) && lp.TryGetInt32(out var lpv) ? lpv : 0,
            r.TryGetProperty("live_seeders", out var ls) && ls.TryGetInt32(out var lsv) ? lsv : 0,
            r.TryGetProperty("upload_mb_per_s", out var up) ? up.GetDouble() : 0,
            r.TryGetProperty("error", out var er) && er.ValueKind == JsonValueKind.String ? er.GetString() : null,
            r.TryGetProperty("output_folder", out var of) && of.ValueKind == JsonValueKind.String ? of.GetString() : null);

    public bool IsRunning => _http != null && _proc is { HasExited: false };

    public static bool IsActivelyDownloading(TorrentStatus s) =>
        string.Equals(s.Mode, "download", StringComparison.OrdinalIgnoreCase)
        && !s.Done
        && !s.Paused
        && !string.Equals(s.State, "completed", StringComparison.OrdinalIgnoreCase)
        && !string.Equals(s.State, "seeding", StringComparison.OrdinalIgnoreCase)
        && !string.Equals(s.State, "paused", StringComparison.OrdinalIgnoreCase)
        && !string.Equals(s.State, "error", StringComparison.OrdinalIgnoreCase);

    /// <summary>Returns the number of real downloads currently active in the running sidecar (0 if stopped or timed out).</summary>
    public int CountActiveDownloads(int timeoutMs = 800)
    {
        if (!IsRunning) return 0;
        try
        {
            using var cts = new CancellationTokenSource(timeoutMs);
            var list = Task.Run(() => ListStatusesAsync(cts.Token), cts.Token).GetAwaiter().GetResult();
            return list.Count(IsActivelyDownloading);
        }
        catch { return 0; }
    }

    /// <summary>Marks any in-progress records as paused when the user explicitly chooses to stop downloads and exit.</summary>
    public static void MarkIncompleteAsPaused()
    {
        var list = TorrentDownloadStore.Load();
        bool changed = false;
        for (int i = 0; i < list.Count; i++)
        {
            var r = list[i];
            if (string.Equals(r.State, "downloading", StringComparison.OrdinalIgnoreCase)
                || string.Equals(r.State, "initializing", StringComparison.OrdinalIgnoreCase)
                || string.Equals(r.State, "live", StringComparison.OrdinalIgnoreCase)
                || string.Equals(r.State, "queued", StringComparison.OrdinalIgnoreCase))
            {
                list[i] = r with { State = "paused", UpdatedAtUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds() };
                changed = true;
            }
        }
        if (changed)
            Db.KvSet("torrent:downloads", JsonSerializer.Serialize(list));
    }

    public async Task<IReadOnlyList<TorrentStatus>> ListStatusesAsync(CancellationToken ct = default)
    {
        if (!IsRunning) return Array.Empty<TorrentStatus>();
        var (http, _, _) = await EnsureStartedAsync(ct).ConfigureAwait(false);
        using var resp = await http.GetAsync("v1/torrents?mode=download", ct).ConfigureAwait(false);
        var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) throw new InvalidOperationException(ErrorText(text, (int)resp.StatusCode));
        using var doc = JsonDocument.Parse(text);
        var list = new List<TorrentStatus>();
        if (doc.RootElement.TryGetProperty("torrents", out var arr) && arr.ValueKind == JsonValueKind.Array)
            foreach (var item in arr.EnumerateArray())
                list.Add(ParseStatus(item));
        return list;
    }

    public async Task<TorrentStatus?> GetStatusAsync(string id, CancellationToken ct = default, string mode = "download")
    {
        var (http, _, _) = await EnsureStartedAsync(ct).ConfigureAwait(false);
        using var resp = await http.GetAsync($"v1/torrents/{Uri.EscapeDataString(id)}?mode={Uri.EscapeDataString(mode)}", ct).ConfigureAwait(false);
        if (resp.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) throw new InvalidOperationException(ErrorText(text, (int)resp.StatusCode));
        using var doc = JsonDocument.Parse(text);
        return ParseStatus(doc.RootElement, id);
    }

    public async Task<TorrentStatus?> PauseAsync(string id, CancellationToken ct = default, string mode = "download")
    {
        var (http, _, _) = await EnsureStartedAsync(ct).ConfigureAwait(false);
        using var resp = await http.PostAsync($"v1/torrents/{Uri.EscapeDataString(id)}/pause?mode={Uri.EscapeDataString(mode)}", null, ct).ConfigureAwait(false);
        if (resp.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) throw new InvalidOperationException(ErrorText(text, (int)resp.StatusCode));
        using var doc = JsonDocument.Parse(text);
        return ParseStatus(doc.RootElement, id);
    }

    public async Task<TorrentStatus?> ResumeAsync(string id, CancellationToken ct = default, string mode = "download")
    {
        var (http, _, _) = await EnsureStartedAsync(ct).ConfigureAwait(false);
        using var resp = await http.PostAsync($"v1/torrents/{Uri.EscapeDataString(id)}/resume?mode={Uri.EscapeDataString(mode)}", null, ct).ConfigureAwait(false);
        if (resp.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) throw new InvalidOperationException(ErrorText(text, (int)resp.StatusCode));
        using var doc = JsonDocument.Parse(text);
        return ParseStatus(doc.RootElement, id);
    }

    public async Task RemoveAsync(string id, bool deleteFiles, CancellationToken ct = default, string mode = "download")
    {
        var (http, _, _) = await EnsureStartedAsync(ct).ConfigureAwait(false);
        using var resp = await http.DeleteAsync($"v1/torrents/{Uri.EscapeDataString(id)}?delete={(deleteFiles ? "1" : "0")}&mode={Uri.EscapeDataString(mode)}", ct).ConfigureAwait(false);
    }

    static string ErrorText(string body, int code)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("error", out var e) && e.GetString() is { Length: > 0 } msg) return msg;
        }
        catch (JsonException) { }
        return $"Torrent service error (HTTP {code}).";
    }

    void Cleanup()
    {
        var proc = _proc;
        _proc = null;
        try { _http?.Dispose(); } catch { }
        _http = null;
        _port = 0;
        _token = null;
        if (proc != null)
        {
            try
            {
                if (!proc.HasExited)
                {
                    // Closing stdin tells the sidecar to exit; kill if it does not.
                    try { proc.StandardInput.Close(); } catch { }
                    if (!proc.WaitForExit(2500)) proc.Kill(entireProcessTree: true);
                }
            }
            catch { }
            try { proc.Dispose(); } catch { }
        }
    }

    public void Dispose()
    {
        _disposed = true;
        Cleanup();
    }
}
