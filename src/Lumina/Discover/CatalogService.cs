using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using Lumina.Library;
using Lumina.Metadata;

namespace Lumina.Discover;

/// <summary>
/// Unified Discover catalog coordinator with Automatic Fallback (TMDB primary -> Cinemeta fallback).
/// Keeps sources strictly isolated: caller cancellation and invalid inputs never trigger fallback,
/// while real network/service outages fall back with a cooldown and recover automatically once TMDB returns.
/// </summary>
public static class CatalogService
{
    static readonly object StateGate = new();
    static DateTime _tmdbRetryAfterUtc = DateTime.MinValue;
    static FallbackReason _lastFallbackReason = FallbackReason.None;
    static string? _lastTmdbKey;

    static readonly TimeSpan ListCacheTtl = TimeSpan.FromMinutes(10);
    static readonly TimeSpan DetailCacheTtl = TimeSpan.FromMinutes(30);
    static readonly ConcurrentDictionary<string, (DateTime ExpiresUtc, object Value)> MemoryCache = new(StringComparer.Ordinal);
    static int _warmUpStarted;
    static Task<CatalogHome>? _inflightHomeLoad;
    static readonly object HomeFlightGate = new();

    public static void ResetStateForTests()
    {
        lock (StateGate)
        {
            _tmdbRetryAfterUtc = DateTime.MinValue;
            _lastFallbackReason = FallbackReason.None;
            _lastTmdbKey = null;
        }
        lock (HomeFlightGate) _inflightHomeLoad = null;
        Interlocked.Exchange(ref _warmUpStarted, 0);
        MemoryCache.Clear();
    }

    /// <summary>
    /// Pure async background warm-up: loads the Discover home catalog, caches the first <paramref name="perRow"/>
    /// posters of the first <paramref name="rows"/> visible rows on disk, and assigns <see cref="CatalogItem.LocalPosterPath"/>.
    /// Optional <paramref name="onPosterCached"/> lets the UI layer pre-decode the frozen bitmap off-thread during startup.
    /// Runs at most once per session unless <see cref="ResetStateForTests"/> is called.
    /// </summary>
    public static async Task WarmUpHomeAsync(
        int rows = 3,
        int perRow = 8,
        DiscoverImageCache? imageCache = null,
        Action<string>? onPosterCached = null,
        CancellationToken ct = default)
    {
        if (Interlocked.Exchange(ref _warmUpStarted, 1) != 0) return;
        try
        {
            // Short yield so the intro video starts its first frame cleanly before any network I/O runs.
            await Task.Delay(250, ct).ConfigureAwait(false);
            var home = await LoadHomeAsync(ct).ConfigureAwait(false);
            if (ct.IsCancellationRequested) return;

            var cache = imageCache ?? DiscoverImageCache.Default;
            var itemsByUrl = home.Rows
                .Take(Math.Max(0, rows))
                .SelectMany(r => r.Items.Take(Math.Max(0, perRow)))
                .Where(i => !string.IsNullOrWhiteSpace(i.PosterUrl))
                .GroupBy(i => i.PosterUrl!, StringComparer.Ordinal)
                .ToList();

            if (itemsByUrl.Count == 0) return;

            using var gate = new SemaphoreSlim(3, 3);
            var tasks = itemsByUrl.Select(async group =>
            {
                var url = group.Key;
                try
                {
                    await gate.WaitAsync(ct).ConfigureAwait(false);
                    string? path;
                    try
                    {
                        if (ct.IsCancellationRequested) return;
                        path = await cache.GetOrDownloadAsync(url, ct).ConfigureAwait(false);
                    }
                    finally { gate.Release(); }

                    if (string.IsNullOrWhiteSpace(path) || ct.IsCancellationRequested) return;
                    // Pre-decode on worker thread BEFORE setting LocalPosterPath so the very first render hits RAM cache.
                    if (onPosterCached != null)
                    {
                        try { onPosterCached(path); } catch { }
                    }
                    foreach (var item in group)
                    {
                        if (item.LocalPosterPath != path) item.LocalPosterPath = path;
                    }
                }
                catch (OperationCanceledException) { }
            });
            await Task.WhenAll(tasks).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        catch
        {
            // Silent warm-up must never surface errors or interfere with startup/intro.
        }
    }

    /// <summary>Clears any active TMDB fallback cooldown so the next request probes TMDB immediately.</summary>
    public static void ForceRetryTmdb()
    {
        lock (StateGate)
        {
            _tmdbRetryAfterUtc = DateTime.MinValue;
            _lastFallbackReason = FallbackReason.None;
        }
        MemoryCache.Clear();
    }

    public static (CatalogSource Preferred, FallbackReason Reason, bool InCooldown) GetCurrentSourceState()
    {
        var key = Config.TmdbKey;
        lock (StateGate)
        {
            if (key != _lastTmdbKey)
            {
                _lastTmdbKey = key;
                _tmdbRetryAfterUtc = DateTime.MinValue;
                _lastFallbackReason = FallbackReason.None;
            }
            if (string.IsNullOrWhiteSpace(key))
                return (CatalogSource.Cinemeta, FallbackReason.NoApiKey, false);
            if (DateTime.UtcNow < _tmdbRetryAfterUtc)
                return (CatalogSource.Cinemeta, _lastFallbackReason, true);
            return (CatalogSource.Tmdb, FallbackReason.None, false);
        }
    }

    static bool ShouldFallbackToCinemeta(Exception ex, CancellationToken callerCt, out FallbackReason reason)
    {
        reason = FallbackReason.None;
        if (callerCt.IsCancellationRequested) return false;
        if (ex is OperationCanceledException)
        {
            // Not cancelled by caller => request timed out.
            reason = FallbackReason.Timeout;
            return true;
        }
        if (ex is HttpRequestException hre)
        {
            if (hre.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                reason = FallbackReason.InvalidKey;
                return true;
            }
            if (hre.StatusCode == HttpStatusCode.TooManyRequests)
            {
                reason = FallbackReason.RateLimited;
                return true;
            }
            if (hre.StatusCode is >= HttpStatusCode.InternalServerError)
            {
                reason = FallbackReason.ServiceError;
                return true;
            }
            if (hre.StatusCode == null)
            {
                reason = FallbackReason.NetworkError;
                return true;
            }
            // Other 4xx errors (e.g. 400 Bad Request, 404 Not Found) are NOT service outages.
            return false;
        }
        if (ex is JsonException or System.IO.InvalidDataException)
        {
            reason = FallbackReason.ServiceError;
            return true;
        }
        return false;
    }

    static void RecordTmdbFailure(FallbackReason reason)
    {
        var cooldown = reason switch
        {
            FallbackReason.RateLimited => TimeSpan.FromSeconds(30),
            FallbackReason.InvalidKey => TimeSpan.FromMinutes(2),
            _ => TimeSpan.FromSeconds(60),
        };
        lock (StateGate)
        {
            _lastFallbackReason = reason;
            _tmdbRetryAfterUtc = DateTime.UtcNow.Add(cooldown);
        }
    }

    static void RecordTmdbSuccess()
    {
        lock (StateGate)
        {
            _lastFallbackReason = FallbackReason.None;
            _tmdbRetryAfterUtc = DateTime.MinValue;
        }
    }

    static bool TryGetCache<T>(string key, out T value)
    {
        if (MemoryCache.TryGetValue(key, out var entry) && DateTime.UtcNow < entry.ExpiresUtc && entry.Value is T typed)
        {
            value = typed;
            return true;
        }
        value = default!;
        return false;
    }

    static void SetCache(string key, object value, TimeSpan ttl)
    {
        if (MemoryCache.Count > 250) MemoryCache.Clear();
        MemoryCache[key] = (DateTime.UtcNow.Add(ttl), value);
    }

    public static string FallbackMessage(FallbackReason reason) => reason switch
    {
        FallbackReason.NoApiKey => "Showing English catalog from Cinemeta (no TMDB key). Add a TMDB key in Settings for Trending and localized titles.",
        FallbackReason.InvalidKey => "TMDB rejected your API key, so Cinemeta (English) is active. Check your key in Settings.",
        FallbackReason.RateLimited => "TMDB is temporarily rate-limiting requests. Showing Cinemeta (English) fallback.",
        FallbackReason.Timeout => "TMDB timed out. Showing Cinemeta (English) fallback.",
        FallbackReason.NetworkError => "Could not reach TMDB. Showing Cinemeta (English) fallback.",
        FallbackReason.ServiceError => "TMDB is temporarily unavailable. Showing Cinemeta (English) fallback.",
        _ => "",
    };

    // ---- Public Catalog Operations ----

    public static async Task<CatalogHome> LoadHomeAsync(CancellationToken ct = default)
    {
        // Single-flight coalescing: if silent warm-up is already fetching home, share the same task (zero duplicate API calls).
        Task<CatalogHome> shared;
        lock (HomeFlightGate)
        {
            if (_inflightHomeLoad is { IsCompleted: false } existing)
            {
                shared = existing;
            }
            else
            {
                shared = LoadHomeCoreAsync(CancellationToken.None);
                _inflightHomeLoad = shared;
                _ = shared.ContinueWith(_ =>
                {
                    lock (HomeFlightGate)
                    {
                        if (ReferenceEquals(_inflightHomeLoad, shared)) _inflightHomeLoad = null;
                    }
                }, TaskScheduler.Default);
            }
        }
        return ct.CanBeCanceled ? await shared.WaitAsync(ct).ConfigureAwait(false) : await shared.ConfigureAwait(false);
    }

    /// <summary>Returns true if the current source's home catalog is already warm in MemoryCache (zero network, zero blocking).</summary>
    public static bool TryGetCachedHome(out CatalogHome home)
    {
        var (source, reason, _) = GetCurrentSourceState();
        var lang = MetadataLanguage.Current;
        var cacheKey = source == CatalogSource.Tmdb ? $"home:tmdb:{lang}" : "home:cinemeta";
        if (TryGetCache<CatalogHome>(cacheKey, out var cached))
        {
            home = source == CatalogSource.Cinemeta ? cached with { FallbackReason = reason } : cached;
            return true;
        }
        home = default!;
        return false;
    }

    static async Task<CatalogHome> LoadHomeCoreAsync(CancellationToken ct)
    {
        var (source, reason, _) = GetCurrentSourceState();
        var lang = MetadataLanguage.Current;

        if (source == CatalogSource.Tmdb)
        {
            var cacheKey = $"home:tmdb:{lang}";
            if (TryGetCache<CatalogHome>(cacheKey, out var cached))
            {
                await Task.Run(() => MarkInLibrary(cached.Rows.SelectMany(r => r.Items)), ct).ConfigureAwait(false);
                return cached;
            }
            try
            {
                // Fail-fast probe: confirm TMDB accepts the key & responds before firing the remaining 7 parallel calls.
                var tmResult = await Tmdb.GetTrendingAsync(CatalogKind.Movie, 1, ct).ConfigureAwait(false);

                using var batchCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                var ts = WatchFailFast(Tmdb.GetTrendingAsync(CatalogKind.Show, 1, batchCts.Token), batchCts, ct);
                var pm = WatchFailFast(Tmdb.GetPopularAsync(CatalogKind.Movie, 1, batchCts.Token), batchCts, ct);
                var ps = WatchFailFast(Tmdb.GetPopularAsync(CatalogKind.Show, 1, batchCts.Token), batchCts, ct);
                var rm = WatchFailFast(Tmdb.GetTopRatedAsync(CatalogKind.Movie, 1, batchCts.Token), batchCts, ct);
                var rs = WatchFailFast(Tmdb.GetTopRatedAsync(CatalogKind.Show, 1, batchCts.Token), batchCts, ct);
                var gm = WatchFailFast(Tmdb.GetGenresAsync(CatalogKind.Movie, batchCts.Token), batchCts, ct);
                var gs = WatchFailFast(Tmdb.GetGenresAsync(CatalogKind.Show, batchCts.Token), batchCts, ct);
                await Task.WhenAll(ts, pm, ps, rm, rs, gm, gs).ConfigureAwait(false);

                var rows = new List<CatalogRow>
                {
                    new("Trending movies", "trending_movie", CatalogKind.Movie, MapTmdbItems(tmResult.Items), CatalogSource.Tmdb),
                    new("Trending TV shows", "trending_show", CatalogKind.Show, MapTmdbItems(ts.Result.Items), CatalogSource.Tmdb),
                    new("Popular movies", "popular_movie", CatalogKind.Movie, MapTmdbItems(pm.Result.Items), CatalogSource.Tmdb),
                    new("Popular TV shows", "popular_show", CatalogKind.Show, MapTmdbItems(ps.Result.Items), CatalogSource.Tmdb),
                    new("Top rated movies", "top_movie", CatalogKind.Movie, MapTmdbItems(rm.Result.Items), CatalogSource.Tmdb),
                    new("Top rated TV shows", "top_show", CatalogKind.Show, MapTmdbItems(rs.Result.Items), CatalogSource.Tmdb),
                }.Where(r => r.Items.Count > 0).ToList();

                MarkInLibrary(rows.SelectMany(r => r.Items));
                var home = new CatalogHome(
                    CatalogSource.Tmdb,
                    FallbackReason.None,
                    rows,
                    gm.Result.Select(g => new CatalogGenre(g.Id.ToString(), g.Name, CatalogKind.Movie, CatalogSource.Tmdb)).ToList(),
                    gs.Result.Select(g => new CatalogGenre(g.Id.ToString(), g.Name, CatalogKind.Show, CatalogSource.Tmdb)).ToList());
                RecordTmdbSuccess();
                SetCache(cacheKey, home, ListCacheTtl);
                return home;
            }
            catch (Exception ex) when (ShouldFallbackToCinemeta(ex, ct, out var fb))
            {
                RecordTmdbFailure(fb);
                reason = fb;
            }
        }

        return await LoadCinemetaHomeAsync(reason, ct).ConfigureAwait(false);
    }

    static async Task<CatalogHome> LoadCinemetaHomeAsync(FallbackReason reason, CancellationToken ct)
    {
        var cacheKey = "home:cinemeta";
        if (TryGetCache<CatalogHome>(cacheKey, out var cached))
        {
            await Task.Run(() => MarkInLibrary(cached.Rows.SelectMany(r => r.Items)), ct).ConfigureAwait(false);
            return cached with { FallbackReason = reason };
        }

        var pm = CinemetaClient.GetCatalogAsync(CatalogKind.Movie, "top", ct: ct);
        var ps = CinemetaClient.GetCatalogAsync(CatalogKind.Show, "top", ct: ct);
        var fm = CinemetaClient.GetCatalogAsync(CatalogKind.Movie, "imdbRating", ct: ct);
        var fs = CinemetaClient.GetCatalogAsync(CatalogKind.Show, "imdbRating", ct: ct);
        var genresTask = CinemetaClient.GetGenresAsync(ct);
        await Task.WhenAll(pm, ps, fm, fs, genresTask).ConfigureAwait(false);

        // No fake Trending row in Cinemeta: expose only catalogs Cinemeta genuinely provides.
        var rows = new List<CatalogRow>
        {
            new("Popular movies", "popular_movie", CatalogKind.Movie, pm.Result.Items.Take(25).ToList(), CatalogSource.Cinemeta),
            new("Popular TV shows", "popular_show", CatalogKind.Show, ps.Result.Items.Take(25).ToList(), CatalogSource.Cinemeta),
            new("Featured movies", "featured_movie", CatalogKind.Movie, fm.Result.Items.Take(25).ToList(), CatalogSource.Cinemeta),
            new("Featured TV shows", "featured_show", CatalogKind.Show, fs.Result.Items.Take(25).ToList(), CatalogSource.Cinemeta),
        }.Where(r => r.Items.Count > 0).ToList();

        MarkInLibrary(rows.SelectMany(r => r.Items));
        var home = new CatalogHome(CatalogSource.Cinemeta, reason, rows, genresTask.Result.MovieGenres, genresTask.Result.ShowGenres);
        SetCache(cacheKey, home, ListCacheTtl);
        return home;
    }

    public static async Task<CatalogPage> SearchAsync(string query, string? kind = null, int page = 1, CatalogSource? pinnedSource = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(query))
            return new CatalogPage(Array.Empty<CatalogItem>(), 1, false, pinnedSource ?? GetCurrentSourceState().Preferred);

        var (source, reason, _) = pinnedSource is { } p
            ? (p, p == CatalogSource.Cinemeta ? GetCurrentSourceState().Reason : FallbackReason.None, false)
            : GetCurrentSourceState();

        var q = query.Trim();
        var lang = MetadataLanguage.Current;

        if (source == CatalogSource.Tmdb)
        {
            var cacheKey = $"search:tmdb:{lang}:{kind ?? "all"}:{page}:{q.ToLowerInvariant()}";
            if (TryGetCache<CatalogPage>(cacheKey, out var cached))
            {
                MarkInLibrary(cached.Items);
                return cached;
            }
            try
            {
                var res = await Tmdb.SearchCatalogAsync(q, kind, page, ct).ConfigureAwait(false);
                var items = MapTmdbItems(res.Items);
                MarkInLibrary(items);
                var outPage = new CatalogPage(items, res.Page, res.Page < res.TotalPages, CatalogSource.Tmdb);
                RecordTmdbSuccess();
                SetCache(cacheKey, outPage, ListCacheTtl);
                return outPage;
            }
            catch (Exception ex) when (pinnedSource == null && ShouldFallbackToCinemeta(ex, ct, out var fb))
            {
                RecordTmdbFailure(fb);
                reason = fb;
            }
        }

        // Cinemeta search (for "All", merge movies + series cleanly).
        var cKey = $"search:cinemeta:{kind ?? "all"}:{page}:{q.ToLowerInvariant()}";
        if (TryGetCache<CatalogPage>(cKey, out var cCached))
        {
            MarkInLibrary(cCached.Items);
            return cCached with { FallbackReason = reason };
        }

        List<CatalogItem> merged;
        if (kind == CatalogKind.Movie)
            merged = (await CinemetaClient.GetCatalogAsync(CatalogKind.Movie, "top", search: q, ct: ct).ConfigureAwait(false)).Items.ToList();
        else if (kind == CatalogKind.Show)
            merged = (await CinemetaClient.GetCatalogAsync(CatalogKind.Show, "top", search: q, ct: ct).ConfigureAwait(false)).Items.ToList();
        else
        {
            var mt = CinemetaClient.GetCatalogAsync(CatalogKind.Movie, "top", search: q, ct: ct);
            var st = CinemetaClient.GetCatalogAsync(CatalogKind.Show, "top", search: q, ct: ct);
            await Task.WhenAll(mt, st).ConfigureAwait(false);
            merged = Interleave(mt.Result.Items, st.Result.Items);
        }
        MarkInLibrary(merged);
        var cPage = new CatalogPage(merged, 1, false, CatalogSource.Cinemeta, reason);
        SetCache(cKey, cPage, ListCacheTtl);
        return cPage;
    }

    public static async Task<CatalogPage> BrowseGenreAsync(CatalogGenre genre, int page = 1, CancellationToken ct = default)
    {
        // Always pin genre paging to the genre's own source so TMDB and Cinemeta pages never mix.
        if (genre.Source == CatalogSource.Tmdb && long.TryParse(genre.Id, out var gid))
        {
            var lang = MetadataLanguage.Current;
            var cacheKey = $"genre:tmdb:{lang}:{genre.Kind}:{gid}:{page}";
            if (TryGetCache<CatalogPage>(cacheKey, out var cached))
            {
                MarkInLibrary(cached.Items);
                return cached;
            }
            var res = await Tmdb.DiscoverByGenreAsync(genre.Kind, gid, page, ct).ConfigureAwait(false);
            var items = MapTmdbItems(res.Items);
            MarkInLibrary(items);
            var outPage = new CatalogPage(items, res.Page, res.Page < res.TotalPages, CatalogSource.Tmdb);
            RecordTmdbSuccess();
            SetCache(cacheKey, outPage, ListCacheTtl);
            return outPage;
        }

        int skip = Math.Max(0, page - 1) * 100;
        var cKey = $"genre:cinemeta:{genre.Kind}:{genre.Name}:{skip}";
        if (TryGetCache<CatalogPage>(cKey, out var cCached))
        {
            MarkInLibrary(cCached.Items);
            return cCached;
        }
        var cRes = await CinemetaClient.GetCatalogAsync(genre.Kind, "top", genre: genre.Name, skip: skip, ct: ct).ConfigureAwait(false);
        MarkInLibrary(cRes.Items);
        var outC = cRes with { Page = page, FallbackReason = GetCurrentSourceState().Reason };
        SetCache(cKey, outC, ListCacheTtl);
        return outC;
    }

    public static async Task<CatalogPage> BrowseRowAsync(string rowKey, string kind, CatalogSource source, int page = 1, CancellationToken ct = default)
    {
        if (source == CatalogSource.Tmdb)
        {
            var lang = MetadataLanguage.Current;
            var cacheKey = $"row:tmdb:{lang}:{rowKey}:{page}";
            if (TryGetCache<CatalogPage>(cacheKey, out var cached))
            {
                MarkInLibrary(cached.Items);
                return cached;
            }
            var res = rowKey switch
            {
                "trending_movie" or "trending_show" => await Tmdb.GetTrendingAsync(kind, page, ct).ConfigureAwait(false),
                "top_movie" or "top_show" => await Tmdb.GetTopRatedAsync(kind, page, ct).ConfigureAwait(false),
                _ => await Tmdb.GetPopularAsync(kind, page, ct).ConfigureAwait(false),
            };
            var items = MapTmdbItems(res.Items);
            MarkInLibrary(items);
            var outPage = new CatalogPage(items, res.Page, res.Page < res.TotalPages, CatalogSource.Tmdb);
            RecordTmdbSuccess();
            SetCache(cacheKey, outPage, ListCacheTtl);
            return outPage;
        }

        var catId = rowKey.StartsWith("featured_", StringComparison.Ordinal) ? "imdbRating" : "top";
        int skip = Math.Max(0, page - 1) * 100;
        var cKey = $"row:cinemeta:{catId}:{kind}:{skip}";
        if (TryGetCache<CatalogPage>(cKey, out var cCached))
        {
            MarkInLibrary(cCached.Items);
            return cCached;
        }
        var cRes = await CinemetaClient.GetCatalogAsync(kind, catId, skip: skip, ct: ct).ConfigureAwait(false);
        MarkInLibrary(cRes.Items);
        var outC = cRes with { Page = page, FallbackReason = GetCurrentSourceState().Reason };
        SetCache(cKey, outC, ListCacheTtl);
        return outC;
    }

    public static async Task<CatalogDetail?> LoadDetailAsync(CatalogItem item, CancellationToken ct = default)
    {
        // Keep detail lookups strictly pinned to the item's source so season numbers never mix across sources.
        if (item.Source == CatalogSource.Tmdb && item.TmdbId is > 0)
        {
            var lang = MetadataLanguage.Current;
            var cacheKey = $"detail:tmdb:{lang}:{item.Kind}:{item.TmdbId.Value}";
            if (TryGetCache<CatalogDetail>(cacheKey, out var cached))
            {
                cached.Item.InLibrary = IsInLibrary(cached.Item);
                return cached;
            }
            var res = await Tmdb.FetchCatalogDetailAsync(item.Kind, item.TmdbId.Value, ct).ConfigureAwait(false);
            var fullItem = new CatalogItem
            {
                Source = CatalogSource.Tmdb,
                Kind = res.Meta.Kind,
                TmdbId = res.Meta.TmdbId,
                ImdbId = res.Detail.ImdbId,
                Title = res.Meta.Title,
                Overview = res.Meta.Overview,
                PosterUrl = Tmdb.BuildImageUrl(res.Meta.PosterPath, "w500"),
                BackdropUrl = Tmdb.BuildImageUrl(res.Meta.BackdropPath, "w1280"),
                Rating = res.Meta.Rating,
                Year = res.Meta.Year,
                Genres = res.Detail.Genres,
            };
            TrySaveExternalId(fullItem.Kind, fullItem.TmdbId, fullItem.ImdbId);
            fullItem.InLibrary = IsInLibrary(fullItem);
            var detail = new CatalogDetail(
                fullItem,
                res.Detail.Tagline,
                res.Detail.Runtime,
                res.Detail.Certification,
                string.IsNullOrEmpty(res.Detail.Logo) ? null : Tmdb.BuildImageUrl(res.Detail.Logo, "w500"),
                res.Detail.TrailerKey,
                res.Detail.Cast.Select(c => new CatalogCastMember(c.Person, c.Role, string.IsNullOrEmpty(c.Photo) ? null : Tmdb.BuildImageUrl(c.Photo, "w185"), c.PersonId)).ToList(),
                res.Seasons.Select(s => new CatalogSeason(s.SeasonNumber, s.Name, s.EpisodeCount, s.AirDate)).ToList());
            RecordTmdbSuccess();
            SetCache(cacheKey, detail, DetailCacheTtl);
            return detail;
        }

        if (!string.IsNullOrWhiteSpace(item.ImdbId))
        {
            var cKey = $"detail:cinemeta:{item.Kind}:{item.ImdbId}";
            if (TryGetCache<CatalogDetail>(cKey, out var cached))
            {
                cached.Item.InLibrary = IsInLibrary(cached.Item);
                return cached;
            }
            var detail = await CinemetaClient.GetDetailAsync(item.Kind, item.ImdbId!, ct).ConfigureAwait(false);
            if (detail != null)
            {
                TrySaveExternalId(detail.Item.Kind, detail.Item.TmdbId, detail.Item.ImdbId);
                detail.Item.InLibrary = IsInLibrary(detail.Item);
                SetCache(cKey, detail, DetailCacheTtl);
            }
            return detail;
        }

        return null;
    }

    public static async Task<IReadOnlyList<CatalogEpisode>> LoadSeasonEpisodesAsync(CatalogDetail detail, int seasonNumber, CancellationToken ct = default)
    {
        if (detail.PreloadedEpisodes != null && detail.PreloadedEpisodes.TryGetValue(seasonNumber, out var preloaded))
            return preloaded;

        if (detail.Item.Source == CatalogSource.Tmdb && detail.Item.TmdbId is > 0)
        {
            var lang = MetadataLanguage.Current;
            var cacheKey = $"season:tmdb:{lang}:{detail.Item.TmdbId.Value}:{seasonNumber}";
            if (TryGetCache<IReadOnlyList<CatalogEpisode>>(cacheKey, out var cached))
                return cached;
            var eps = await Tmdb.FetchSeasonEpisodesAsync(detail.Item.TmdbId.Value, seasonNumber, ct).ConfigureAwait(false);
            var mapped = eps.Select(e => new CatalogEpisode
            {
                Season = seasonNumber,
                Episode = e.Number,
                Name = string.IsNullOrWhiteSpace(e.Name) ? $"Episode {e.Number}" : e.Name,
                Overview = e.Overview,
                StillUrl = string.IsNullOrEmpty(e.StillPath) ? null : Tmdb.BuildImageUrl(e.StillPath, "w300"),
                AirDate = e.AirDate,
                RuntimeMinutes = e.Runtime,
                Rating = e.Rating,
            }).ToList();
            SetCache(cacheKey, mapped, DetailCacheTtl);
            return mapped;
        }

        return Array.Empty<CatalogEpisode>();
    }

    public static LibraryEntry? FindLocalMatch(CatalogItem item)
    {
        try
        {
            var match = Db.FindLocalEntry(item.Kind, item.TmdbId, item.ImdbId, item.Title, item.Year);
            if (match == null) return null;
            var completeItems = match.Items.Where(i => !Lumina.Torrent.TorrentDownloadStore.IsIncompleteFile(i.Path)).ToList();
            return completeItems.Count == 0 ? null : match;
        }
        catch { return null; }
    }

    /// <summary>Refreshes <see cref="CatalogItem.InLibrary"/> badges on a background thread without blocking UI rendering.</summary>
    public static Task RefreshInLibraryAsync(IEnumerable<CatalogItem> items, CancellationToken ct = default)
    {
        var snapshot = items.ToList();
        return Task.Run(() =>
        {
            if (ct.IsCancellationRequested || snapshot.Count == 0) return;
            MarkInLibrary(snapshot);
        }, ct);
    }

    static bool IsInLibrary(CatalogItem item) => FindLocalMatch(item) != null;

    static void MarkInLibrary(IEnumerable<CatalogItem> items)
    {
        List<LibraryEntry> library;
        try
        {
            var completed = Db.List().Where(i => !Lumina.Torrent.TorrentDownloadStore.IsIncompleteFile(i.Path));
            library = LibraryEntry.Build(completed);
        }
        catch { return; }
        if (library.Count == 0) return;

        foreach (var item in items)
        {
            var normKind = CatalogKind.Normalize(item.Kind);
            long? resolvedTmdb = item.TmdbId is > 0 ? item.TmdbId : (item.ImdbId != null ? SafeFindTmdbId(normKind, item.ImdbId) : null);
            bool found = resolvedTmdb is > 0 && library.Any(e => e.Kind == normKind && e.TmdbId == resolvedTmdb.Value);
            if (!found && !string.IsNullOrWhiteSpace(item.Title))
            {
                found = library.Any(e => e.Kind == normKind &&
                    string.Equals(e.Title, item.Title.Trim(), StringComparison.OrdinalIgnoreCase) &&
                    (item.Year == null || e.Year == null || e.Year == item.Year));
            }
            item.InLibrary = found;
        }
    }

    static long? SafeFindTmdbId(string kind, string imdbId)
    {
        try { return Db.FindTmdbId(kind, imdbId); }
        catch { return null; }
    }

    static void TrySaveExternalId(string kind, long? tmdbId, string? imdbId)
    {
        try { Db.SaveExternalId(kind, tmdbId, imdbId); }
        catch { }
    }

    static List<CatalogItem> MapTmdbItems(IReadOnlyList<Meta> metas) => metas.Select(m => new CatalogItem
    {
        Source = CatalogSource.Tmdb,
        Kind = m.Kind,
        TmdbId = m.TmdbId,
        Title = m.Title,
        Overview = m.Overview,
        PosterUrl = string.IsNullOrEmpty(m.PosterPath) ? null : Tmdb.BuildImageUrl(m.PosterPath, "w342"),
        BackdropUrl = string.IsNullOrEmpty(m.BackdropPath) ? null : Tmdb.BuildImageUrl(m.BackdropPath, "w1280"),
        Rating = m.Rating,
        Year = m.Year,
    }).ToList();

    static async Task<T> WatchFailFast<T>(Task<T> task, CancellationTokenSource batchCts, CancellationToken callerCt)
    {
        try { return await task.ConfigureAwait(false); }
        catch
        {
            if (!callerCt.IsCancellationRequested)
            {
                try { batchCts.Cancel(); } catch { }
            }
            throw;
        }
    }

    static List<CatalogItem> Interleave(IReadOnlyList<CatalogItem> a, IReadOnlyList<CatalogItem> b)
    {
        var result = new List<CatalogItem>(a.Count + b.Count);
        int max = Math.Max(a.Count, b.Count);
        for (int i = 0; i < max; i++)
        {
            if (i < a.Count) result.Add(a[i]);
            if (i < b.Count) result.Add(b[i]);
        }
        return result;
    }
}
