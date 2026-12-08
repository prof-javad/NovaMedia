using System.IO;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using Lumina.Library;
using Lumina.Metadata;
using Lumina.Settings;
using Lumina.Subtitles;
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
}
