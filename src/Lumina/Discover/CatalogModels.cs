using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace Lumina.Discover;

public enum CatalogSource
{
    Tmdb,
    Cinemeta,
}

public enum FallbackReason
{
    None,
    NoApiKey,
    InvalidKey,
    RateLimited,
    Timeout,
    NetworkError,
    ServiceError,
}

public static class CatalogKind
{
    public const string Movie = "movie";
    public const string Show = "show";

    public static string Normalize(string? raw) =>
        raw is "tv" or "series" or "show" ? Show : Movie;

    public static string Display(string kind) =>
        Normalize(kind) == Show ? "TV show" : "Movie";
}

/// <summary>A single Discover catalog card. Completely independent of local <c>LibraryEntry</c> / <c>MediaItem</c>.</summary>
public sealed class CatalogItem : INotifyPropertyChanged
{
    string? _localPosterPath;
    bool _inLibrary;

    public required CatalogSource Source { get; init; }
    public required string Kind { get; init; }
    public long? TmdbId { get; init; }
    public string? ImdbId { get; init; }
    public required string Title { get; init; }
    public string? Overview { get; init; }
    public string? PosterUrl { get; init; }
    public string? BackdropUrl { get; init; }
    public double Rating { get; init; }
    public int? Year { get; init; }
    public IReadOnlyList<string> Genres { get; init; } = Array.Empty<string>();

    /// <summary>Stable key scoped to the originating source so TMDB and Cinemeta entries never collide.</summary>
    public string Key => Source == CatalogSource.Tmdb
        ? $"tmdb:{Kind}:{TmdbId ?? 0}"
        : $"cinemeta:{Kind}:{ImdbId ?? Title}";

    public bool IsShow => Kind == CatalogKind.Show;
    public string YearText => Year is > 0 ? Year.Value.ToString() : "";
    public string RatingText => Rating > 0 ? $"{Rating:0.0}" : "";
    public bool HasYearAndRating => Year is > 0 && Rating > 0;
    public string Subtitle => string.Join(" · ", new[] { YearText, Rating > 0 ? $"★ {Rating:0.0}" : "" }.Where(s => s.Length > 0));
    public string SourceBadge => Source == CatalogSource.Tmdb ? "TMDB" : "Cinemeta";

    /// <summary>Local path inside the dedicated 150 MiB Discover cache once fetched asynchronously.</summary>
    public string? LocalPosterPath
    {
        get => _localPosterPath;
        set
        {
            if (_localPosterPath == value) return;
            _localPosterPath = value;
            OnPropertyChanged();
        }
    }

    public bool InLibrary
    {
        get => _inLibrary;
        set
        {
            if (_inLibrary == value) return;
            _inLibrary = value;
            OnPropertyChanged();
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed record CatalogGenre(string Id, string Name, string Kind, CatalogSource Source);

public sealed record CatalogSeason(int SeasonNumber, string Name, int EpisodeCount, string? AirDate = null);

public sealed class CatalogEpisode : INotifyPropertyChanged
{
    static readonly System.Windows.Media.Brush PillBg = MakeBrush(0xCC, 0x10, 0x13, 0x1A);
    static readonly System.Windows.Media.Brush GreenBorder = MakeBrush(0x88, 0x22, 0xC5, 0x5E);
    static readonly System.Windows.Media.Brush GreenFg = MakeBrush(0xFF, 0x4A, 0xDE, 0x80);
    static readonly System.Windows.Media.Brush AmberBorder = MakeBrush(0x88, 0xF5, 0x9E, 0x0B);
    static readonly System.Windows.Media.Brush AmberFg = MakeBrush(0xFF, 0xFB, 0xBF, 0x24);
    static readonly System.Windows.Media.Brush PurpleBorder = MakeBrush(0x88, 0xA8, 0x55, 0xF7);
    static readonly System.Windows.Media.Brush PurpleFg = MakeBrush(0xFF, 0xC0, 0x84, 0xFC);
    static readonly System.Windows.Media.Brush RedBorder = MakeBrush(0x88, 0xEF, 0x44, 0x44);
    static readonly System.Windows.Media.Brush RedFg = MakeBrush(0xFF, 0xF8, 0x71, 0x71);

    static System.Windows.Media.Brush MakeBrush(byte a, byte r, byte g, byte b)
    {
        var br = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(a, r, g, b));
        br.Freeze();
        return br;
    }

    string? _localStillPath;
    string _downloadState = "";
    int _downloadProgress;

    public int Season { get; init; }
    public int Episode { get; init; }
    public string Name { get; init; } = "";
    public string? Overview { get; init; }
    public string? StillUrl { get; init; }
    public string? AirDate { get; init; }
    public int? RuntimeMinutes { get; init; }
    public double? Rating { get; init; }

    public string Code => $"S{Season:00}E{Episode:00}";
    public string RowTitle => string.IsNullOrWhiteSpace(Name) ? $"Episode {Episode}" : $"{Episode}. {Name}";
    public string MetaLine => string.Join("  ·  ", new[]
    {
        AirDate,
        RuntimeMinutes is > 0 ? $"{RuntimeMinutes} min" : null,
        Rating is > 0 ? $"★ {Rating:0.0}" : null,
    }.Where(s => !string.IsNullOrWhiteSpace(s)));

    public string? LocalStillPath
    {
        get => _localStillPath;
        set
        {
            if (_localStillPath == value) return;
            _localStillPath = value;
            OnPropertyChanged();
        }
    }

    public string DownloadState
    {
        get => _downloadState;
        set
        {
            if (_downloadState == value) return;
            _downloadState = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasDownloadBadge));
            OnPropertyChanged(nameof(ShowDownloadProgress));
            OnPropertyChanged(nameof(DownloadBadgeText));
            OnPropertyChanged(nameof(DownloadBadgeIcon));
            OnPropertyChanged(nameof(DownloadBadgeBg));
            OnPropertyChanged(nameof(DownloadBadgeBorder));
            OnPropertyChanged(nameof(DownloadBadgeFg));
        }
    }

    public int DownloadProgress
    {
        get => _downloadProgress;
        set
        {
            if (_downloadProgress == value) return;
            _downloadProgress = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(DownloadBadgeText));
        }
    }

    public System.Windows.Visibility HasDownloadBadge =>
        string.IsNullOrEmpty(_downloadState) ? System.Windows.Visibility.Collapsed : System.Windows.Visibility.Visible;

    public System.Windows.Visibility ShowDownloadProgress =>
        _downloadState is "downloading" or "paused" ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;

    public string DownloadBadgeText => _downloadState switch
    {
        "downloading" => $"{_downloadProgress}%",
        "paused" => $"Paused · {_downloadProgress}%",
        "completed" => "Downloaded",
        "error" => "Error",
        _ => "",
    };

    public Wpf.Ui.Controls.SymbolRegular DownloadBadgeIcon => _downloadState switch
    {
        "downloading" => Wpf.Ui.Controls.SymbolRegular.ArrowDownload16,
        "paused" => Wpf.Ui.Controls.SymbolRegular.Pause16,
        "completed" => Wpf.Ui.Controls.SymbolRegular.Checkmark12,
        "error" => Wpf.Ui.Controls.SymbolRegular.Warning16,
        _ => Wpf.Ui.Controls.SymbolRegular.ArrowDownload16,
    };

    public System.Windows.Media.Brush DownloadBadgeBg => PillBg;

    public System.Windows.Media.Brush DownloadBadgeBorder => _downloadState switch
    {
        "downloading" => GreenBorder,
        "paused" => AmberBorder,
        "completed" => PurpleBorder,
        "error" => RedBorder,
        _ => GreenBorder,
    };

    public System.Windows.Media.Brush DownloadBadgeFg => _downloadState switch
    {
        "downloading" => GreenFg,
        "paused" => AmberFg,
        "completed" => PurpleFg,
        "error" => RedFg,
        _ => GreenFg,
    };

    public event PropertyChangedEventHandler? PropertyChanged;
    void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed class CatalogCastMember : INotifyPropertyChanged
{
    string? _localPhotoPath;

    public CatalogCastMember(string name, string role, string? photoUrl, long? tmdbPersonId = null)
    {
        Name = name;
        Role = role;
        PhotoUrl = photoUrl;
        TmdbPersonId = tmdbPersonId;
    }

    public string Name { get; }
    public string Role { get; }
    public string? PhotoUrl { get; }
    public long? TmdbPersonId { get; }

    public string Initials
    {
        get
        {
            var parts = Name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return parts.Length == 0 ? "?" : parts.Length == 1
                ? char.ToUpperInvariant(parts[0][0]).ToString()
                : $"{char.ToUpperInvariant(parts[0][0])}{char.ToUpperInvariant(parts[^1][0])}";
        }
    }

    public System.Windows.Visibility InitialsShown =>
        string.IsNullOrEmpty(_localPhotoPath) ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;

    public string? LocalPhotoPath
    {
        get => _localPhotoPath;
        set
        {
            if (_localPhotoPath == value) return;
            _localPhotoPath = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(InitialsShown));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed record CatalogDetail(
    CatalogItem Item,
    string? Tagline,
    int? RuntimeMinutes,
    string? Certification,
    string? LogoUrl,
    string? TrailerKey,
    IReadOnlyList<CatalogCastMember> Cast,
    IReadOnlyList<CatalogSeason> Seasons,
    IReadOnlyDictionary<int, IReadOnlyList<CatalogEpisode>>? PreloadedEpisodes = null);

public sealed record CatalogPage(
    IReadOnlyList<CatalogItem> Items,
    int Page,
    bool HasMore,
    CatalogSource Source,
    FallbackReason FallbackReason = FallbackReason.None);

public sealed record CatalogRow(string Title, string RowKey, string Kind, IReadOnlyList<CatalogItem> Items, CatalogSource Source);

public sealed record CatalogHome(
    CatalogSource Source,
    FallbackReason FallbackReason,
    IReadOnlyList<CatalogRow> Rows,
    IReadOnlyList<CatalogGenre> MovieGenres,
    IReadOnlyList<CatalogGenre> ShowGenres);
