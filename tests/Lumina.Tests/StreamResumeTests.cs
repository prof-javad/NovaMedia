using System.IO;
using Lumina.Library;

namespace Lumina.Tests;

[Collection("db")]
public class StreamResumeTests : IDisposable
{
    readonly string _dbPath;
    readonly string? _prevDb;

    public StreamResumeTests()
    {
        _prevDb = Environment.GetEnvironmentVariable("LUMINA_DB");
        _dbPath = Path.Combine(Path.GetTempPath(), $"lumina-stream-resume-{Guid.NewGuid():N}.db");
        Environment.SetEnvironmentVariable("LUMINA_DB", _dbPath);
        Db.Init();
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("LUMINA_DB", _prevDb);
        try { if (File.Exists(_dbPath)) File.Delete(_dbPath); } catch { }
    }

    [Fact]
    public void SaveListUpdateWatchDeleteAndClearWork()
    {
        var row = new Db.StreamResume(
            "torrent:abc123:0",
            "magnet:?xt=urn:btih:abc123",
            0,
            "Example Film",
            "movie",
            2026,
            null,
            null,
            "Example.Film.2026.1080p",
            @"C:\cache\poster.jpg",
            420.5,
            5400,
            false,
            1000);

        Db.SaveStreamResume(row);
        var loaded = Db.GetStreamResume(row.CacheKey);
        Assert.NotNull(loaded);
        Assert.Equal("Example Film", loaded!.Title);
        Assert.Equal(420.5, loaded.PositionSec);
        Assert.False(loaded.Watched);
        Assert.Equal(@"C:\cache\poster.jpg", loaded.PosterPath);

        // Updating progress keeps existing poster when null is passed
        Db.SaveStreamResume(row with { PositionSec = 910, PosterPath = null, PlayedAt = 2000 });
        var updated = Db.GetStreamResume(row.CacheKey)!;
        Assert.Equal(910, updated.PositionSec);
        Assert.Equal(@"C:\cache\poster.jpg", updated.PosterPath);
        Assert.Single(Db.ListStreamResumes());

        // Mark watched clears position and keeps row out of active resume
        Db.SetStreamResumeWatched(row.CacheKey, true);
        var watched = Db.GetStreamResume(row.CacheKey)!;
        Assert.True(watched.Watched);
        Assert.Equal(0, watched.PositionSec);

        // Delete removes row
        Db.DeleteStreamResume(row.CacheKey);
        Assert.Null(Db.GetStreamResume(row.CacheKey));

        // ClearWatch also clears stream_resume
        Db.SaveStreamResume(row);
        Db.ClearWatch();
        Assert.Empty(Db.ListStreamResumes());
    }
}
