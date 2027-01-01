using System.IO;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using Lumina.Library;
using Lumina.Metadata;
using Lumina.Settings;
using Lumina.Subtitles;
using Lumina.Torrent;
using Xunit;

namespace Lumina.Tests;

public class SubsourceHelperTests
{
    static JsonElement J(string s) => JsonDocument.Parse(s).RootElement;

    [Fact]
    public void MapsLanguageCodesToSubsourceAliases()
    {
        Assert.Equal("farsi_persian", Subsource.ApiLanguageCodes("fa")[0]);
        Assert.Equal("english", Subsource.ApiLanguageCodes("en")[0]);
        Assert.Equal(new[] { "ja" }, Subsource.ApiLanguageCodes("ja"));
    }

    [Fact]
    public void ParsesMoviesFromWrappedOrBareArray()
    {
        var wrapped = Subsource.ParseMovies(J("""{"data":[{"movieId":10,"title":"The Matrix","type":"movie"}]}"""));
        var bare = Subsource.ParseMovies(J("""[{"movieId":20,"title":"Severance","alternateTitle":"Severance","type":"tvseries","season":2}]"""));
        Assert.Single(wrapped);
        Assert.Equal(10, wrapped[0].MovieId);
        Assert.Single(bare);
        Assert.Equal(2, bare[0].Season);
    }

    [Fact]
    public void PickBestMoviePrefersMatchingSeasonForShows()
    {
        var movies = new List<SubsourceMovie>
        {
            new(1, "Severance", null, "tvseries", 1),
            new(2, "Severance", null, "tvseries", 2),
        };
        Assert.Equal(2, Subsource.PickBestMovie(movies, "Severance", 2)!.MovieId);
        Assert.Equal(1, Subsource.PickBestMovie(movies, "Severance", 1)!.MovieId);
    }

    [Fact]
    public void FilterSubtitlesPrefersMatchingSeasonAndEpisode()
    {
        var hits = new List<SubsourceHit>
        {
            new(1, "fa", "Show.S02E01.1080p", "", 9, 10, 100),
            new(2, "fa", "Show.S02E05.1080p", "", 5, 10, 50),
            new(3, "fa", "Show.S01E05.1080p", "", 10, 10, 500),
        };
        var filtered = Subsource.FilterSubtitles(hits, 2, 5);
        Assert.Single(filtered);
        Assert.Equal(2, filtered[0].SubtitleId);
    }

    [Fact]
    public void BulkIsFatalHandlesSubsourceErrors()
    {
        Assert.True(BulkSubtitles.IsFatal("Add a Subsource key in Settings to search for subtitles"));
        Assert.True(BulkSubtitles.IsFatal("Subsource rejected the API key"));
    }

    [Fact]
    public void RankUsesExtensionlessGroupAndIndividualReleaseEntries()
    {
        var hits = new List<SubsourceHit>
        {
            new(1, "fa", "Show.S01E01.1080p.WEB-DL", "", 10, 10, 500, new[] { "Show.S01E01.1080p.WEB-DL" }),
            new(2, "fa", "Show.S01E01.1080p.WEB-DL.H264-FLUX Show.S01E01.720p.BluRay-OTHER", "", 8, 10, 50,
                new[] { "Show.S01E01.1080p.WEB-DL.H264-FLUX", "Show.S01E01.720p.BluRay-OTHER" }),
        };
        var ranked = Subsource.Rank(hits, "Show.S01E01.1080p.WEB-DL.DDP5.1.H264-FLUX");
        Assert.Equal(2, ranked[0].SubtitleId);
    }

    [Fact]
    public void TorrentSubtitleHintsPrefersSelectedFileAndCatalogMetadata()
    {
        // Multi-file season pack: res.Name lacks E04, selected file has full release + episode.
        var pack = new TorrentAddResult(
            "abcdef123456",
            "Maul.Shadow.Lord.S01.1080p.WEB-DL",
            "stream",
            3,
            new[]
            {
                new TorrentFileInfo(0, "Maul/Maul.Shadow.Lord.S01E01.1080p.WEB-DL.H264-FLUX.mkv", 100),
                new TorrentFileInfo(3, "Maul/Maul.Shadow.Lord.S01E04.1080p.WEB-DL.H264-FLUX.mkv", 200),
            });
        var req = TorrentSubtitleHints.Build("http://127.0.0.1:9999/v1/stream/abcdef123456/3?t=tok", "Maul S01E04", pack, "show", "Star Wars: Maul - Shadow Lord", 2026, 1, 1);
        Assert.Equal("Maul.Shadow.Lord.S01E04.1080p.WEB-DL.H264-FLUX.mkv", req.ReleaseName);
        Assert.Equal("Star Wars: Maul - Shadow Lord", req.Title);
        Assert.Equal("show", req.Kind);
        Assert.Equal(1, req.Season);
        Assert.Equal(4, req.Episode); // file wins over stale episode box
        Assert.Equal("torrent:abcdef123456:3", req.CacheKey);

        // Generic inner filename ("02.mkv"): keeps torrent pack tags for ReleaseFit and episode box for S/E.
        var genericPack = new TorrentAddResult(
            "deadbeef",
            "Show.S02.1080p.WEB-DL.H264-NTb",
            "stream",
            1,
            new[] { new TorrentFileInfo(1, "Season 2/02.mkv", 300) });
        var req2 = TorrentSubtitleHints.Build("http://127.0.0.1:9999/v1/stream/deadbeef/1?t=tok", "Show S02E02", genericPack, "show", "Show", 2024, 2, 2);
        Assert.Equal("Show.S02.1080p.WEB-DL.H264-NTb", req2.ReleaseName);
        Assert.Equal(2, req2.Season);
        Assert.Equal(2, req2.Episode);
        Assert.Equal("torrent:deadbeef:1", req2.CacheKey);
    }
}

[Collection("db")]
public class SubsourceIntegrationTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "lumina-ss-" + Guid.NewGuid().ToString("N"));
    readonly string? _oldCfg = Environment.GetEnvironmentVariable("LUMINA_CONFIG");
    readonly string? _oldDb = Environment.GetEnvironmentVariable("LUMINA_DB");
    readonly string? _oldSubs = Environment.GetEnvironmentVariable("LUMINA_SUBS");
    readonly string? _oldSs = Environment.GetEnvironmentVariable("LUMINA_SUBSOURCE_API");
    readonly string? _oldOs = Environment.GetEnvironmentVariable("LUMINA_OPENSUBTITLES_API");
    readonly HttpListener _http = new();
    readonly Task _loop;

    public Func<HttpListenerRequest, (int Code, byte[] Body, string ContentType)>? Handler { get; set; }
    public List<string> Urls { get; } = new();

    public SubsourceIntegrationTests()
    {
        Directory.CreateDirectory(_dir);
        Environment.SetEnvironmentVariable("LUMINA_CONFIG", Path.Combine(_dir, "cfg.json"));
        Environment.SetEnvironmentVariable("LUMINA_DB", Path.Combine(_dir, "lib.db"));
        Environment.SetEnvironmentVariable("LUMINA_SUBS", Path.Combine(_dir, "subs"));
        Db.Init();

        using var sock = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        sock.Start();
        var port = ((IPEndPoint)sock.LocalEndpoint).Port;
        sock.Stop();
        var baseUrl = $"http://127.0.0.1:{port}/";
        _http.Prefixes.Add(baseUrl);
        _http.Start();
        _loop = Task.Run(Serve);

        Environment.SetEnvironmentVariable("LUMINA_SUBSOURCE_API", baseUrl + "ss/");
        Environment.SetEnvironmentVariable("LUMINA_OPENSUBTITLES_API", baseUrl + "os/");
    }

    async Task Serve()
    {
        while (_http.IsListening)
        {
            HttpListenerContext ctx;
            try { ctx = await _http.GetContextAsync(); }
            catch (HttpListenerException) { break; }
            Urls.Add(ctx.Request.RawUrl ?? "");
            var (code, body, ct) = Handler != null
                ? Handler(ctx.Request)
                : (404, Encoding.UTF8.GetBytes("{}"), "application/json");
            ctx.Response.StatusCode = code;
            ctx.Response.ContentType = ct;
            ctx.Response.ContentLength64 = body.Length;
            await ctx.Response.OutputStream.WriteAsync(body);
            ctx.Response.Close();
        }
    }

    public void Dispose()
    {
        _http.Stop();
        _http.Close();
        try { _loop.Wait(1000); } catch { }
        Environment.SetEnvironmentVariable("LUMINA_CONFIG", _oldCfg);
        Environment.SetEnvironmentVariable("LUMINA_DB", _oldDb);
        Environment.SetEnvironmentVariable("LUMINA_SUBS", _oldSubs);
        Environment.SetEnvironmentVariable("LUMINA_SUBSOURCE_API", _oldSs);
        Environment.SetEnvironmentVariable("LUMINA_OPENSUBTITLES_API", _oldOs);
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, true);
    }

    static byte[] MakeZip(params (string Name, string Content)[] files)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in files)
            {
                var entry = zip.CreateEntry(name);
                using var w = new StreamWriter(entry.Open(), Encoding.UTF8);
                w.Write(content);
            }
        }
        return ms.ToArray();
    }

    [Fact]
    public async Task FetchAsyncDownloadsAndExtractsMatchingEpisodeFromZip()
    {
        Config.Save(new Dictionary<string, string>
        {
            ["subsourceKey"] = "ss-good",
            ["subtitleLanguages"] = "fa",
            ["subtitles.source"] = "subsource",
        });

        var zipBytes = MakeZip(
            ("Show.S01E01.srt", "1\n00:00:01,000 --> 00:00:02,000\nEp1\n"),
            ("Show.S01E03.srt", "1\n00:00:01,000 --> 00:00:02,000\nEp3\n"));

        Handler = r =>
        {
            Assert.Equal("ss-good", r.Headers["X-API-Key"]);
            var url = r.RawUrl ?? "";
            if (url.StartsWith("/ss/movies/search"))
                return (200, Encoding.UTF8.GetBytes("""{"data":[{"movieId":42,"title":"Show","type":"tvseries","season":1}]}"""), "application/json");
            if (url.StartsWith("/ss/subtitles?"))
                return (200, Encoding.UTF8.GetBytes("""{"data":[{"subtitleId":777,"releaseInfo":["Show.S01.SeasonPack"],"rating":{"good":8,"total":10},"downloads":250}]}"""), "application/json");
            if (url == "/ss/subtitles/777/download")
                return (200, zipBytes, "application/zip");
            return (404, Encoding.UTF8.GetBytes("{}"), "application/json");
        };

        var video = Path.Combine(_dir, "Show.S01E03.mkv");
        File.WriteAllBytes(video, new byte[100]);

        var res = await SubtitleSource.FetchAsync(video, "Show", 2024, 1, 3);
        Assert.NotNull(res.Path);
        Assert.Equal(Path.Combine(_dir, "Show.S01E03.fa.srt"), res.Path);
        Assert.True(File.Exists(res.Path));
        Assert.Contains("Ep3", File.ReadAllText(res.Path));
        Assert.True(OpenSubtitles.HasSidecar(video));
        Assert.NotNull(SubtitleSource.Cached(video, null));
    }

    [Fact]
    public async Task OnlyActiveSourceIsCalledAndCached()
    {
        Config.Save(new Dictionary<string, string>
        {
            ["openSubtitlesKey"] = "os-good",
            ["subsourceKey"] = "ss-good",
            ["subtitleLanguages"] = "en",
            ["subtitles.source"] = "subsource",
        });

        var zipBytes = MakeZip(("Movie.srt", "1\n00:00:01,000 --> 00:00:02,000\nSubsourceText\n"));
        Handler = r =>
        {
            var url = r.RawUrl ?? "";
            if (url.StartsWith("/ss/movies/search"))
                return (200, Encoding.UTF8.GetBytes("""{"data":[{"movieId":5,"title":"Inception","type":"movie"}]}"""), "application/json");
            if (url.StartsWith("/ss/subtitles?"))
                return (200, Encoding.UTF8.GetBytes("""{"data":[{"subtitleId":501,"releaseInfo":["Inception.1080p"],"rating":{"good":10,"total":10},"downloads":99}]}"""), "application/json");
            if (url == "/ss/subtitles/501/download")
                return (200, zipBytes, "application/zip");
            return (500, Encoding.UTF8.GetBytes("{}"), "application/json");
        };

        var video = Path.Combine(_dir, "Inception.mkv");
        File.WriteAllBytes(video, new byte[100]);

        var candidates = await SubtitleSource.SearchCandidatesAsync(video, "Inception", 2010, null, null);
        Assert.Single(candidates);
        Assert.All(Urls, u => Assert.StartsWith("/ss/", u));
        Assert.DoesNotContain(Urls, u => u.StartsWith("/os/"));

        var downloaded = await SubtitleSource.ChooseCandidateAsync(video, candidates[0], null);
        Assert.True(File.Exists(downloaded));
        Assert.NotNull(SubtitleSource.Cached(video, null));

        // Switching active source to OpenSubtitles isolates cache and active state.
        AppSettings.Set("subtitles.source", "opensubtitles");
        Assert.Equal("OpenSubtitles", SubtitleSource.ActiveName);
        Assert.Null(SubtitleSource.Cached(video, null));
    }

    [Fact]
    public async Task DeletingBothSidecarAndCacheAllowsRedownloadAndIgnoresOtherLanguages()
    {
        Config.Save(new Dictionary<string, string>
        {
            ["subsourceKey"] = "ss-good",
            ["subtitleLanguages"] = "fa",
            ["subtitles.source"] = "subsource",
        });

        var zipBytes = MakeZip(("Movie.srt", "1\n00:00:01,000 --> 00:00:02,000\nFarsiSub\n"));
        Handler = r =>
        {
            var url = r.RawUrl ?? "";
            if (url.StartsWith("/ss/movies/search"))
                return (200, Encoding.UTF8.GetBytes("""{"data":[{"movieId":9,"title":"Dune","type":"movie"}]}"""), "application/json");
            if (url.StartsWith("/ss/subtitles?"))
                return (200, Encoding.UTF8.GetBytes("""{"data":[{"subtitleId":901,"releaseInfo":["Dune.2160p"],"rating":{"good":9,"total":10},"downloads":50}]}"""), "application/json");
            if (url == "/ss/subtitles/901/download")
                return (200, zipBytes, "application/zip");
            return (404, Encoding.UTF8.GetBytes("{}"), "application/json");
        };

        var video = Path.Combine(_dir, "Dune.mkv");
        File.WriteAllBytes(video, new byte[100]);
        // Existing English sidecar should NOT block downloading "fa" subtitles.
        File.WriteAllText(Path.Combine(_dir, "Dune.en.srt"), "en");
        Assert.False(OpenSubtitles.HasSidecarFor(video, "fa"));
        Assert.True(OpenSubtitles.HasSidecarFor(video, "en"));

        var res1 = await SubtitleSource.FetchAsync(video, "Dune", 2021, null, null);
        Assert.NotNull(res1.Path);
        Assert.True(OpenSubtitles.HasSidecarFor(video, "fa"));
        var cached1 = SubtitleSource.Cached(video, null);
        Assert.NotNull(cached1);

        // Delete both the sidecar next to the video and the cached file in SubsDir.
        File.Delete(res1.Path!);
        File.Delete(cached1!);
        Assert.False(OpenSubtitles.HasSidecarFor(video, "fa"));
        Assert.Null(SubtitleSource.Cached(video, null));

        // Now BulkSubtitles should download it again rather than skipping as "already had them".
        var bulk = await BulkSubtitles.RunAsync(
            new[] { new BulkItem(video, "Dune", 2021, null, null) },
            i => SubtitleSource.FetchAsync(i.Path, i.Title, i.Year, i.Season, i.Episode),
            p => OpenSubtitles.HasSidecarFor(p, Config.SubtitleLanguages) || SubtitleSource.Cached(p, null) != null);
        Assert.Equal(1, bulk.Found);
        Assert.Equal(0, bulk.AlreadyHad);
        Assert.True(File.Exists(Path.Combine(_dir, "Dune.fa.srt")));
    }

    [Fact]
    public async Task FindMovieRetriesWithoutYearWhenFilteredResultDoesNotMatch()
    {
        Config.Save(new Dictionary<string, string>
        {
            ["subsourceKey"] = "ss-good",
            ["subtitleLanguages"] = "fa",
            ["subtitles.source"] = "subsource",
        });

        Handler = r =>
        {
            var url = r.RawUrl ?? "";
            if (url.StartsWith("/ss/movies/search") && url.Contains("year="))
                return (200, Encoding.UTF8.GetBytes("""{"data":[{"movieId":1,"title":"Unrelated Film","type":"movie"}]}"""), "application/json");
            if (url.StartsWith("/ss/movies/search"))
                return (200, Encoding.UTF8.GetBytes("""{"data":[{"movieId":77,"title":"Star Wars: Maul - Shadow Lord","type":"tvseries","season":1}]}"""), "application/json");
            if (url.StartsWith("/ss/subtitles?movieId=77"))
                return (200, Encoding.UTF8.GetBytes("""{"data":[{"subtitleId":888,"releaseInfo":["Maul.Shadow.Lord.S01E02.1080p.WEB-DL.H264-FLUX"],"rating":{"good":9,"total":10},"downloads":120}]}"""), "application/json");
            return (404, Encoding.UTF8.GetBytes("{}"), "application/json");
        };

        var hits = await SubtitleSource.SearchCandidatesAsync("torrent:abc:1", "Star Wars: Maul - Shadow Lord", 2025, 1, 2, "Maul.Shadow.Lord.S01E02.1080p.WEB-DL.H264-FLUX");
        Assert.Single(hits);
        Assert.Equal(888, hits[0].SsHit!.SubtitleId);
    }

    [Fact]
    public void TorrentDownloadStorePersistsUpsertAndRemove()
    {
        TorrentDownloadStore.Upsert(new TorrentDownloadRecord("abc123", "Movie 1", "magnet:?xt=urn:btih:abc123", "downloading", 50, 100, @"C:\Downloads", 1));
        TorrentDownloadStore.Upsert(new TorrentDownloadRecord("def456", "Movie 2", "magnet:?xt=urn:btih:def456", "paused", 25, 100, @"C:\Downloads", 2));
        Assert.Equal(2, TorrentDownloadStore.Load().Count);

        TorrentDownloadStore.Upsert(new TorrentDownloadRecord("abc123", "Movie 1", "magnet:?xt=urn:btih:abc123", "completed", 100, 100, @"C:\Downloads", 3));
        var loaded = TorrentDownloadStore.Load();
        Assert.Equal(2, loaded.Count);
        Assert.Equal("completed", loaded.Single(r => r.Id == "abc123").State);

        TorrentDownloadStore.Remove("abc123");
        Assert.Single(TorrentDownloadStore.Load());
        Assert.Equal("def456", TorrentDownloadStore.Load()[0].Id);

        // Incomplete / paused downloads are excluded from Library until completed.
        var saveDir = Path.Combine(_dir, "dl");
        TorrentDownloadStore.Upsert(new TorrentDownloadRecord("part1", "Show.S01E01.mp4", "magnet:?xt=urn:btih:part1", "paused", 10, 100, saveDir, 4));
        TorrentDownloadStore.Upsert(new TorrentDownloadRecord("done1", "Show.S01E02.mp4", "magnet:?xt=urn:btih:done1", "completed", 100, 100, saveDir, 5));
        Assert.True(TorrentDownloadStore.IsIncompleteFile(Path.Combine(saveDir, "Show.S01E01.mp4")));
        Assert.False(TorrentDownloadStore.IsIncompleteFile(Path.Combine(saveDir, "Show.S01E02.mp4")));
    }

    [Fact]
    public void TorrentDownloadFoldersBuildsOrganizedPaths()
    {
        Assert.Equal("The Dark Knight", TorrentDownloadFolders.BuildSubDir("movie", "The Dark Knight", null));
        Assert.Equal("Star Wars - Maul", TorrentDownloadFolders.BuildSubDir("movie", "Star Wars: Maul", null));
        Assert.Equal("Breaking Bad/Season 01", TorrentDownloadFolders.BuildSubDir("show", "Breaking Bad", 1));
        Assert.Equal("Breaking Bad/Season 12", TorrentDownloadFolders.BuildSubDir("show", "Breaking Bad", 12));
        Assert.Equal("Breaking Bad/Specials", TorrentDownloadFolders.BuildSubDir("show", "Breaking Bad", 0));
        Assert.Null(TorrentDownloadFolders.BuildSubDir("movie", "   ", null));
    }

    [Fact]
    public void TorrentDownloadStoreSidecarIncompleteBlocksOrphanedFiles()
    {
        var tmp = Path.Combine(Path.GetTempPath(), "lumina-inc-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmp);
        try
        {
            var json = Path.Combine(tmp, "incomplete_files.json");
            var orphan = Path.Combine(tmp, "The Day", "Season 01", "The.Day.S01E01.mkv");
            var complete = Path.Combine(tmp, "Dexter", "Season 01", "Dexter.S01E01.mp4");
            File.WriteAllText(json, System.Text.Json.JsonSerializer.Serialize(new[] { orphan }));

            Assert.True(TorrentDownloadStore.IsInSidecarIncomplete(Path.GetFullPath(orphan), json));
            Assert.False(TorrentDownloadStore.IsInSidecarIncomplete(Path.GetFullPath(complete), json));
            Assert.True(TorrentDownloadStore.IsInSidecarIncomplete(Path.GetFullPath(orphan).ToUpperInvariant(), json));

            // Removing the path from JSON immediately unblocks it once cache invalidates.
            File.WriteAllText(json, "[]");
            Assert.False(TorrentDownloadStore.IsInSidecarIncomplete(Path.GetFullPath(orphan), json));
        }
        finally
        {
            try { Directory.Delete(tmp, true); } catch { }
        }
    }

    [Fact]
    public void TorrentDownloadManagerHelpersComputeEtaAndSummary()
    {
        Assert.Equal("", TorrentDownloadManager.FormatEta(0, 5.0));
        Assert.Equal("", TorrentDownloadManager.FormatEta(10_000_000, 0));
        Assert.Equal("10s", TorrentDownloadManager.FormatEta(10L * 1024 * 1024, 1.0));
        Assert.Equal("2m", TorrentDownloadManager.FormatEta(120L * 1024 * 1024, 1.0));
        Assert.Equal("1h 01m", TorrentDownloadManager.FormatEta(3660L * 1024 * 1024, 1.0));

        var items = new[]
        {
            new TorrentDownloadItem("a") { State = "downloading", DownloadSpeedMBps = 2.5, UploadSpeedMBps = 0.2, ProgressBytes = 50, TotalBytes = 100 },
            new TorrentDownloadItem("b") { State = "paused", ProgressBytes = 20, TotalBytes = 100 },
            new TorrentDownloadItem("c") { State = "completed", ProgressBytes = 100, TotalBytes = 100 },
            new TorrentDownloadItem("d") { State = "error", Error = "disk full" },
        };
        var summary = TorrentDownloadManager.ComputeSummary(items);
        Assert.Equal(1, summary.ActiveCount);
        Assert.Equal(1, summary.PausedCount);
        Assert.Equal(1, summary.CompletedCount);
        Assert.Equal(1, summary.ErrorCount);
        Assert.Equal(2.5, summary.TotalDownloadMBps, 2);
        Assert.True(summary.HasActive);
        Assert.True(summary.HasPaused);
        Assert.True(summary.HasErrors);
        Assert.Equal(50, items[0].ProgressPct);
        Assert.Equal(100, items[2].ProgressPct);
    }

    [Fact]
    public void TorrentLimitKbpsParserHandlesEmptyZeroAndPositiveValues()
    {
        Assert.Null(TorrentService.ParseLimitKbps(""));
        Assert.Null(TorrentService.ParseLimitKbps("   "));
        Assert.Null(TorrentService.ParseLimitKbps("0"));
        Assert.Null(TorrentService.ParseLimitKbps("-50"));
        Assert.Null(TorrentService.ParseLimitKbps("abc"));
        Assert.Equal(512, TorrentService.ParseLimitKbps("512"));
        Assert.Equal(2048, TorrentService.ParseLimitKbps(" 2048 "));
    }

    [Fact]
    public void TorrentQueuePlannerEnforcesLimitsInPriorityOrderAndSkipsUserPaused()
    {
        var items = new[]
        {
            new TorrentDownloadItem("1") { State = "paused" },      // manually paused
            new TorrentDownloadItem("2") { State = "downloading" }, // priority 1
            new TorrentDownloadItem("3") { State = "downloading" }, // priority 2 -> should queue (maxDl=2? no, 1 slot left)
            new TorrentDownloadItem("4") { State = "queued" },      // priority 3 -> stays queued
        };
        var userPaused = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "1" };
        var queuePaused = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "4" };

        var (pause, resume) = TorrentDownloadManager.PlanQueueActions(
            items, userPaused, queuePaused,
            maxDownloads: 1, maxUploads: null, maxTorrents: null, allowPostDownloadSeed: true);

        Assert.Single(pause);
        Assert.Equal("3", pause[0]);
        Assert.Empty(resume);

        // When item 2 finishes, item 3 (queued) should auto-resume before item 4.
        items[1].State = "completed";
        items[2].State = "queued";
        queuePaused.Add("3");
        (pause, resume) = TorrentDownloadManager.PlanQueueActions(
            items, userPaused, queuePaused,
            maxDownloads: 1, maxUploads: null, maxTorrents: null, allowPostDownloadSeed: true);

        Assert.Empty(pause);
        Assert.Single(resume);
        Assert.Equal("3", resume[0]);
    }

    [Fact]
    public void TorrentNotifySoundBuildsValidWavForEveryPreset()
    {
        foreach (var preset in TorrentNotifySound.Presets)
        {
            var wav = TorrentNotifySound.BuildWav(preset);
            Assert.True(wav.Length > 44);
            Assert.Equal("RIFF", System.Text.Encoding.ASCII.GetString(wav, 0, 4));
            Assert.Equal("WAVE", System.Text.Encoding.ASCII.GetString(wav, 8, 4));
            Assert.Equal("data", System.Text.Encoding.ASCII.GetString(wav, 36, 4));
        }
    }

    [Fact]
    public void TorrentLowBatteryCheckTriggersOnlyWhenUnpluggedWithBatteryBelowThreshold()
    {
        Assert.True(TorrentDownloadManager.ShouldPauseForBattery(true, true, true, 15, 20));
        Assert.True(TorrentDownloadManager.ShouldPauseForBattery(true, true, true, 20, 20));
        Assert.False(TorrentDownloadManager.ShouldPauseForBattery(true, true, true, 25, 20));
        Assert.False(TorrentDownloadManager.ShouldPauseForBattery(true, true, false, 10, 20)); // plugged in
        Assert.False(TorrentDownloadManager.ShouldPauseForBattery(true, false, true, 10, 20)); // desktop
        Assert.False(TorrentDownloadManager.ShouldPauseForBattery(false, true, true, 5, 20));  // disabled
        Assert.False(TorrentDownloadManager.ShouldPauseForBattery(true, true, true, 255, 20)); // unknown
    }

    [Fact]
    public void HeaderLayoutParsesOrdersHidesAndKeepsAtLeastOneVisible()
    {
        var (defOrder, defHidden) = HeaderLayout.Parse("");
        Assert.Equal(HeaderLayout.Known.Select(k => k.Id), defOrder);
        Assert.Empty(defHidden);
        Assert.True(HeaderLayout.IsDefault(""));

        var (order, hidden) = HeaderLayout.Parse("tdm+discover+-snapshots+bogus+-movies");
        Assert.Equal("tdm", order[0]);
        Assert.Equal("discover", order[1]);
        Assert.Contains("snapshots", hidden);
        Assert.Contains("movies", hidden);
        Assert.DoesNotContain("bogus", order);
        Assert.Contains("home", order); // missing tabs appended cleanly
        Assert.Equal(HeaderLayout.Known.Count, order.Count);

        var formatted = HeaderLayout.Format(order, hidden);
        Assert.False(HeaderLayout.IsDefault(formatted));

        // Hiding every single tab must keep at least the first tab visible.
        var allHidden = string.Join("+", HeaderLayout.Known.Select(k => "-" + k.Id));
        var (_, clampedHidden) = HeaderLayout.Parse(allHidden);
        Assert.True(clampedHidden.Count < HeaderLayout.Known.Count);
    }
}
