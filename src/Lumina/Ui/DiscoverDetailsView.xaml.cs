using System.ComponentModel;
using System.IO;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Lumina.Discover;
using Lumina.Library;
using Lumina.Settings;
using Lumina.Torrent;

namespace Lumina;

/// <summary>
/// Completely independent detail view for Discover items (no dependency on local file-centric DetailsPage logic).
/// Designed with an extensible ActionsPanel so Phase 2/3 can plug in Play Online / Download cleanly.
/// </summary>
public partial class DiscoverDetailsView : UserControl
{
    public event Action? BackRequested;
    public event Action? HeaderFocusRequested;
    public event Action<LibraryEntry>? PlayFromLibraryRequested;
    public event Action<string, string>? TrailerRequested;
    public event Action? TrailerCancelRequested;
    /// <summary>Play a torrent stream URL in Nova Media's player with accurate file, metadata, and cache key hints for subtitles.</summary>
    public event Action<TorrentPlayRequest>? PlayTorrentStreamRequested;
    /// <summary>Open Settings on the Torrents page (the addon link lives there).</summary>
    public event Action? OpenSettingsRequested;

    bool _trailerLoading;
    bool _detailLoaded;

    CatalogItem? _seedItem;
    CatalogDetail? _detail;
    LibraryEntry? _localMatch;
    CancellationTokenSource? _cts;
    CancellationTokenSource? _epCts;
    bool _castExpanded;
    bool _episodesExpanded;
    bool _hasSeasons;
    bool _hasCast;
    int _selectedSeason = 1;
    UIElement? _torrentReturnFocus;
    bool _torrentOpen;
    sealed class TorrentRowVm : INotifyPropertyChanged
    {
        static readonly Brush GreenBg = MakeBrush(0x1E, 0x22, 0xC5, 0x5E);
        static readonly Brush GreenBorder = MakeBrush(0x55, 0x22, 0xC5, 0x5E);
        static readonly Brush GreenFg = MakeBrush(0xFF, 0x4A, 0xDE, 0x80);
        static readonly Brush BlueBg = MakeBrush(0x1E, 0x3B, 0x82, 0xF6);
        static readonly Brush BlueBorder = MakeBrush(0x55, 0x3B, 0x82, 0xF6);
        static readonly Brush BlueFg = MakeBrush(0xFF, 0x60, 0xA5, 0xFA);
        static readonly Brush AmberBg = MakeBrush(0x1E, 0xF5, 0x9E, 0x0B);
        static readonly Brush AmberBorder = MakeBrush(0x55, 0xF5, 0x9E, 0x0B);
        static readonly Brush AmberFg = MakeBrush(0xFF, 0xFB, 0xBF, 0x24);
        static readonly Brush PurpleBg = MakeBrush(0x20, 0xA8, 0x55, 0xF7);
        static readonly Brush PurpleBorder = MakeBrush(0x58, 0xA8, 0x55, 0xF7);
        static readonly Brush PurpleFg = MakeBrush(0xFF, 0xC0, 0x84, 0xFC);

        static Brush MakeBrush(byte a, byte r, byte g, byte b)
        {
            var br = new SolidColorBrush(Color.FromArgb(a, r, g, b));
            br.Freeze();
            return br;
        }

        string _status = "";
        int _progressPct;
        string? _activeId;
        bool _isPlaying;
        string _playStatus = "Playing";

        public TorrentRowVm(TorrentAddonStream stream) => Stream = stream;

        public TorrentAddonStream Stream { get; }
        public string InfoHash => Stream.InfoHash;
        public string Release => Stream.Release;
        public string DetailLine => Stream.DetailLine;
        public string SizeDisplay => string.IsNullOrWhiteSpace(Stream.SizeText) ? "—" : Stream.SizeText;
        public string SeedsDisplay => string.IsNullOrWhiteSpace(Stream.SeedersText) ? "—" : Stream.SeedersText;
        public string PeersDisplay => string.IsNullOrWhiteSpace(Stream.LeechersText) ? "—" : Stream.LeechersText;
        public bool IsDead => Stream.IsDead;

        public string? ActiveId { get => _activeId; set { if (_activeId == value) return; _activeId = value; OnChanged(); } }
        public string Status
        {
            get => _status;
            set
            {
                if (_status == value) return;
                _status = value;
                OnChanged();
                OnChanged(nameof(StatusLabel));
                OnChanged(nameof(StatusVisibility));
                OnChanged(nameof(StatusBgBrush));
                OnChanged(nameof(StatusBorderBrush));
                OnChanged(nameof(StatusFgBrush));
                OnChanged(nameof(StatusIcon));
                OnChanged(nameof(ProgressVisibility));
                OnChanged(nameof(PrimaryActionIcon));
                OnChanged(nameof(PrimaryActionTip));
                OnChanged(nameof(DownloadActionIcon));
                OnChanged(nameof(DownloadActionTip));
            }
        }
        public int ProgressPct
        {
            get => _progressPct;
            set
            {
                if (_progressPct == value) return;
                _progressPct = value;
                OnChanged();
                OnChanged(nameof(ProgressText));
                OnChanged(nameof(ProgressVisibility));
            }
        }
        public bool IsPlaying
        {
            get => _isPlaying;
            set
            {
                if (_isPlaying == value) return;
                _isPlaying = value;
                if (!value) _playStatus = "Playing";
                OnChanged();
                OnChanged(nameof(StatusLabel));
                OnChanged(nameof(StatusVisibility));
                OnChanged(nameof(StatusBgBrush));
                OnChanged(nameof(StatusBorderBrush));
                OnChanged(nameof(StatusFgBrush));
                OnChanged(nameof(StatusIcon));
                OnChanged(nameof(PrimaryActionIcon));
                OnChanged(nameof(PrimaryActionTip));
            }
        }
        public string PlayStatus
        {
            get => _playStatus;
            set
            {
                if (_playStatus == value) return;
                _playStatus = value;
                OnChanged();
                if (_isPlaying) OnChanged(nameof(StatusLabel));
            }
        }

        public string StatusLabel => _isPlaying ? _playStatus : _status;
        public Visibility StatusVisibility => (_isPlaying || !string.IsNullOrEmpty(_status)) ? Visibility.Visible : Visibility.Collapsed;
        public Visibility ProgressVisibility => (_status is "Downloading" or "Seeding" || (_status == "Paused" && _progressPct > 0)) ? Visibility.Visible : Visibility.Collapsed;
        public string ProgressText => $"{_progressPct}%";

        public Brush StatusBgBrush => _isPlaying ? BlueBg : _status switch
        {
            "Downloading" or "Seeding" => GreenBg,
            "Completed" => PurpleBg,
            "Paused" => AmberBg,
            _ => BlueBg,
        };
        public Brush StatusBorderBrush => _isPlaying ? BlueBorder : _status switch
        {
            "Downloading" or "Seeding" => GreenBorder,
            "Completed" => PurpleBorder,
            "Paused" => AmberBorder,
            _ => BlueBorder,
        };
        public Brush StatusFgBrush => _isPlaying ? BlueFg : _status switch
        {
            "Downloading" or "Seeding" => GreenFg,
            "Completed" => PurpleFg,
            "Paused" => AmberFg,
            _ => BlueFg,
        };
        public Wpf.Ui.Controls.SymbolRegular StatusIcon => _isPlaying ? Wpf.Ui.Controls.SymbolRegular.Play16 : _status switch
        {
            "Downloading" => Wpf.Ui.Controls.SymbolRegular.ArrowDownload16,
            "Seeding" => Wpf.Ui.Controls.SymbolRegular.ArrowUpload16,
            "Completed" => Wpf.Ui.Controls.SymbolRegular.Checkmark12,
            "Paused" => Wpf.Ui.Controls.SymbolRegular.Pause16,
            _ => Wpf.Ui.Controls.SymbolRegular.Clock16,
        };
        public Wpf.Ui.Controls.SymbolRegular PrimaryActionIcon =>
            _isPlaying ? Wpf.Ui.Controls.SymbolRegular.Dismiss20
            : Wpf.Ui.Controls.SymbolRegular.Play16;
        public string PrimaryActionTip =>
            _isPlaying ? "Cancel playback" : "Play online";

        public Wpf.Ui.Controls.SymbolRegular DownloadActionIcon => _status switch
        {
            "Downloading" => Wpf.Ui.Controls.SymbolRegular.Pause16,
            "Completed" or "Seeding" => Wpf.Ui.Controls.SymbolRegular.Checkmark16,
            _ => Wpf.Ui.Controls.SymbolRegular.ArrowDownload20,
        };
        public string DownloadActionTip => _status switch
        {
            "Downloading" => "Pause download",
            "Paused" => "Resume download",
            "Completed" or "Seeding" => "Downloaded",
            _ => "Download torrent",
        };

        public event PropertyChangedEventHandler? PropertyChanged;
        void OnChanged([CallerMemberName] string? name = null) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    List<TorrentRowVm> _torrentResults = new();
    List<TorrentRowVm> _torrentVisible = new();
    CancellationTokenSource? _torrentCts;
    string? _downloadId;
    string? _downloadInfoHash;
    string _downloadTitle = "";
    bool _torrentTabAddon = true;
    bool _torrentTabSync;
    TorrentOp _torrentOp = TorrentOp.None;
    CancellationTokenSource? _torrentOpCts;
    string _torrentSortKey = "seeders";
    bool _torrentSortDesc = true;
    bool _torrentHideDead = true;
    string _torrentFilterText = "";
    readonly HashSet<string> _torrentQualities = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> _addingHashes = new(StringComparer.OrdinalIgnoreCase);
    bool _torrentSearchBusy;
    bool _torrentEpisodeSync;
    FrameworkElement? _torrentLastRowElement;

    public DiscoverDetailsView()
    {
        InitializeComponent();
        DataObject.AddPastingHandler(TorrentSeasonBox, OnTorrentEpisodePaste);
        DataObject.AddPastingHandler(TorrentEpisodeBox, OnTorrentEpisodePaste);
        TorrentDownloadManager.Shared.SnapshotChanged += OnManagerSnapshotChanged;
    }

    /// <summary>Silently warms detail metadata, backdrop, and logo in cache so opening a poster feels instant.</summary>
    public static void PrefetchItem(CatalogItem item)
    {
        if (item == null) return;
        _ = Task.Run(async () =>
        {
            try
            {
                var bgTask = !string.IsNullOrWhiteSpace(item.BackdropUrl)
                    ? DiscoverImageCache.Default.GetOrDownloadAsync(item.BackdropUrl)
                    : Task.FromResult<string?>(null);
                var detail = await CatalogService.LoadDetailAsync(item).ConfigureAwait(false);
                if (detail?.LogoUrl is { Length: > 0 } logoUrl)
                    _ = DiscoverImageCache.Default.GetOrDownloadAsync(logoUrl);
                await bgTask.ConfigureAwait(false);
            }
            catch { }
        });
    }

    public async Task ShowAsync(CatalogItem item)
    {
        CancelAll();
        bool isNewTitle = _seedItem?.Key != item.Key;
        _seedItem = item;
        _detail = null;
        _detailLoaded = false;
        _localMatch = null;
        SmoothScroll.SnapTo(Scroller, 0);

        if (isNewTitle)
        {
            PosterImg.Source = null;
            PosterImg.Tag = null;
            BackdropImg.Source = null;
            BackdropImg.Tag = null;
            LogoImg.Source = null;
            LogoImg.Tag = null;
            TitleText.Visibility = Visibility.Hidden;
            LogoImg.Visibility = Visibility.Collapsed;
            TaglineText.Visibility = Visibility.Hidden;
            GenresLine.Visibility = Visibility.Hidden;
            MetaLineHost.Children.Clear();
            OverviewText.Text = "";
            TrailerBtn.Visibility = Visibility.Collapsed;
            TorrentBtn.Visibility = Visibility.Collapsed;
            PlayLocalBtn.Visibility = Visibility.Collapsed;
            _hasSeasons = false;
            _hasCast = false;
            DetailsToggleBtn.Visibility = Visibility.Collapsed;
            ResetTorrentPanel();
        }

        // Start poster immediately (cached from Discover card) — zero blank flash.
        if (!string.IsNullOrWhiteSpace(item.LocalPosterPath) && File.Exists(item.LocalPosterPath))
        {
            ApplyBitmap(PosterImg, item.LocalPosterPath, 440, () => PosterFallback.Visibility = Visibility.Collapsed);
            PosterImg.Tag = item.PosterUrl;
        }
        else
        {
            PosterFallback.Text = item.Title;
            PosterFallback.Visibility = Visibility.Visible;
            LoadImageInto(PosterImg, item.PosterUrl, 440, () => PosterFallback.Visibility = Visibility.Collapsed, clearPrevious: false);
        }

        _cts = new CancellationTokenSource();
        var ct = _cts.Token;

        // Start Backdrop download RIGHT NOW in parallel with detail metadata (don't wait 400ms to start it!).
        if (!string.IsNullOrWhiteSpace(item.BackdropUrl))
        {
            LoadImageInto(BackdropImg, item.BackdropUrl, 1280, clearPrevious: false);
        }

        // Hide right column until metadata + logo are ready so everything appears together in ONE cohesive frame.
        InfoColumnFade(0);
        LoadingView.Visibility = Visibility.Visible;
        ErrorView.Visibility = Visibility.Collapsed;
        ContentHost.Visibility = Visibility.Visible;
        _castExpanded = false;
        _episodesExpanded = false;
        CastDrawer.Visibility = Visibility.Collapsed;
        SeasonsSection.Visibility = Visibility.Collapsed;
        SeasonTabs.Children.Clear();
        EpisodesList.ItemsSource = null;

        try
        {
            var detail = await CatalogService.LoadDetailAsync(item, ct);
            if (ct.IsCancellationRequested) return;
            if (detail == null)
            {
                LoadingView.Visibility = Visibility.Collapsed;
                ErrorText.Text = "Could not load details for this title.";
                ErrorView.Visibility = Visibility.Visible;
                return;
            }

            // If this title has a logo, wait briefly (up to 1.2s) for it so logo + tagline + buttons reveal together with ZERO pop-in.
            string? logoPath = null;
            if (!string.IsNullOrWhiteSpace(detail.LogoUrl))
            {
                logoPath = DiscoverImageCache.Default.TryGetExisting(detail.LogoUrl);
                if (logoPath == null)
                {
                    try
                    {
                        using var logoCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        logoCts.CancelAfter(TimeSpan.FromMilliseconds(1200));
                        logoPath = await DiscoverImageCache.Default.GetOrDownloadAsync(detail.LogoUrl, logoCts.Token);
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
                }
            }
            if (ct.IsCancellationRequested) return;

            _detail = detail;
            _localMatch = CatalogService.FindLocalMatch(detail.Item);
            PopulateHeader(detail.Item, detail, logoPath);
            _detailLoaded = true;
            PopulateCast(detail.Cast, ct);
            _ = PopulateSeasonsAsync(detail, ct); // episodes are collapsed by default — don't delay hero reveal!

            LoadingView.Visibility = Visibility.Collapsed;
            InfoColumnFade(1, animate: true);
            if (Window.GetWindow(this) is { } w && FocusMode.GetKeyboard(w))
            {
                _ = Dispatcher.BeginInvoke(FocusPrimaryAction, DispatcherPriority.Loaded);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (ct.IsCancellationRequested) return;
            LoadingView.Visibility = Visibility.Collapsed;
            _detailLoaded = true;
            ErrorText.Text = ex is HttpRequestException hre && hre.StatusCode != null
                ? $"Could not load details (HTTP {(int)hre.StatusCode})."
                : "Could not load details right now. Check your connection.";
            ErrorView.Visibility = Visibility.Visible;
        }
    }

    /// <summary>
    /// Deterministic D-Pad / arrow navigation for DiscoverDetailsView:
    /// BackBtn <-> Actions (PlayLocalBtn / TrailerBtn) <-> Toggle buttons (Episodes / Cast) <-> SeasonTabs <-> EpisodesList <-> CastList.
    /// Clamps cleanly at the bottom and top so pressing Down on the last row never scrolls needlessly.
    /// </summary>
    public bool HandleArrowNavigation(System.Windows.Input.Key key, UIElement focused)
    {
        if (key is not (System.Windows.Input.Key.Up or System.Windows.Input.Key.Down or System.Windows.Input.Key.Left or System.Windows.Input.Key.Right))
            return false;

        var actions = new[] { PlayLocalBtn, TrailerBtn, TorrentBtn, DetailsToggleBtn }.Where(b => b.IsVisible && b.IsEnabled).Cast<FrameworkElement>().ToList();
        var seasons = SeasonTabs.IsVisible
            ? SeasonTabs.Children.OfType<RadioButton>().Where(r => r.IsVisible && r.IsEnabled).Cast<FrameworkElement>().ToList()
            : new List<FrameworkElement>();
        bool epsOpen = _episodesExpanded && SeasonsSection.Visibility == Visibility.Visible && EpisodesList.Items.Count > 0;
        bool castOpen = _castExpanded && CastDrawer.Visibility == Visibility.Visible && CastList.Items.Count > 0;

        // Helper: focus element and smoothly scroll ONLY when actually moving vertically.
        bool MoveTo(FrameworkElement? el)
        {
            if (el == null) return true; // clamp cleanly without scrolling!
            el.Focus();
            System.Windows.Input.Keyboard.Focus(el);
            ScrollTargetIntoView(el);
            return true;
        }

        // 1b. Torrent panel has its own row-based navigation.
        if (TorrentPanel.IsKeyboardFocusWithin)
            return HandleTorrentPanelNav(key, focused);

        // 1. BackBtn
        if (ReferenceEquals(focused, BackBtn) || BackBtn.IsKeyboardFocusWithin)
        {
            if (key == System.Windows.Input.Key.Up) { HeaderFocusRequested?.Invoke(); return true; }
            if (key == System.Windows.Input.Key.Down && actions.Count > 0) return MoveTo(actions[0]);
            return true;
        }

        // 2. Unified actions row (PlayLocalBtn / TrailerBtn / EpisodesToggleBtn / CastToggleBtn)
        int actIdx = actions.FindIndex(a => ReferenceEquals(a, focused) || a.IsKeyboardFocusWithin);
        if (actIdx >= 0)
        {
            if (key == System.Windows.Input.Key.Left) return MoveTo(actions[Math.Max(0, actIdx - 1)]);
            if (key == System.Windows.Input.Key.Right) return MoveTo(actions[Math.Min(actions.Count - 1, actIdx + 1)]);
            if (key == System.Windows.Input.Key.Up) return MoveTo(BackBtn);
            if (key == System.Windows.Input.Key.Down)
            {
                if (_torrentOpen && TorrentModalOverlay.Visibility == Visibility.Visible) return MoveTo(TorrentEpisodeRow.Visibility == Visibility.Visible ? TorrentSeasonBox : TorrentSearchBtn);
                if (epsOpen && seasons.Count > 0) return MoveTo(seasons.FirstOrDefault(s => s is RadioButton { IsChecked: true }) ?? seasons[0]);
                if (epsOpen) return FocusListItem(EpisodesList, EpisodesList.SelectedIndex >= 0 ? EpisodesList.SelectedIndex : 0);
                if (castOpen) return FocusListItem(CastList, CastList.SelectedIndex >= 0 ? CastList.SelectedIndex : 0);
                return true; // clamp at bottom — no scroll!
            }
            return true;
        }

        // 3. Season tabs row
        int sIdx = seasons.FindIndex(s => ReferenceEquals(s, focused) || s.IsKeyboardFocusWithin);
        if (sIdx >= 0)
        {
            if (key == System.Windows.Input.Key.Left) return MoveTo(seasons[Math.Max(0, sIdx - 1)]);
            if (key == System.Windows.Input.Key.Right) return MoveTo(seasons[Math.Min(seasons.Count - 1, sIdx + 1)]);
            if (key == System.Windows.Input.Key.Up) return MoveTo(actions.FirstOrDefault() ?? (FrameworkElement)BackBtn);
            if (key == System.Windows.Input.Key.Down)
            {
                if (epsOpen) return FocusListItem(EpisodesList, EpisodesList.SelectedIndex >= 0 ? EpisodesList.SelectedIndex : 0);
                if (castOpen) return FocusListItem(CastList, CastList.SelectedIndex >= 0 ? CastList.SelectedIndex : 0);
                return true;
            }
            return true;
        }

        // 4. Episodes horizontal list
        if (EpisodesList.IsKeyboardFocusWithin || ReferenceEquals(focused, EpisodesList))
        {
            if (key == System.Windows.Input.Key.Up)
                return MoveTo(seasons.FirstOrDefault(s => s is RadioButton { IsChecked: true }) ?? seasons.FirstOrDefault() ?? actions.FirstOrDefault());
            if (key == System.Windows.Input.Key.Down)
            {
                if (castOpen) return FocusListItem(CastList, CastList.SelectedIndex >= 0 ? CastList.SelectedIndex : 0);
                return true; // clamp at bottom — DO NOT scroll!
            }
            if (key is System.Windows.Input.Key.Left or System.Windows.Input.Key.Right)
            {
                int cur = Math.Max(0, EpisodesList.SelectedIndex);
                int next = Math.Clamp(cur + (key == System.Windows.Input.Key.Right ? 1 : -1), 0, EpisodesList.Items.Count - 1);
                if (next != cur) FocusListItem(EpisodesList, next);
                return true;
            }
        }

        // 5. Cast horizontal list (lowest section — Down ALWAYS clamps with zero scroll!)
        if (CastList.IsKeyboardFocusWithin || ReferenceEquals(focused, CastList))
        {
            if (key == System.Windows.Input.Key.Down)
                return true; // already at bottom — NEVER scroll!
            if (key == System.Windows.Input.Key.Up)
            {
                if (epsOpen) return FocusListItem(EpisodesList, EpisodesList.SelectedIndex >= 0 ? EpisodesList.SelectedIndex : 0);
                return MoveTo(actions.LastOrDefault() ?? (FrameworkElement)BackBtn);
            }
            if (key is System.Windows.Input.Key.Left or System.Windows.Input.Key.Right)
            {
                int cur = Math.Max(0, CastList.SelectedIndex);
                int next = Math.Clamp(cur + (key == System.Windows.Input.Key.Right ? 1 : -1), 0, CastList.Items.Count - 1);
                if (next != cur) FocusListItem(CastList, next);
                return true;
            }
        }

        return false;
    }

    bool FocusListItem(ListBox list, int index)
    {
        if (list.Items.Count == 0) return true;
        index = Math.Clamp(index, 0, list.Items.Count - 1);
        list.SelectedIndex = index;
        list.UpdateLayout();
        if (list.ItemContainerGenerator.ContainerFromIndex(index) is ListBoxItem lbi)
        {
            lbi.IsSelected = true;
            lbi.Focus();
            System.Windows.Input.Keyboard.Focus(lbi);
            ScrollTargetIntoView(lbi);
            // Also keep horizontal scroll synced smoothly.
            if (FindDescendant<ScrollViewer>(list) is { ScrollableWidth: > 0 } hsv)
            {
                try
                {
                    double tgtX = SmoothScroll.TargetOffset(hsv, horizontal: true);
                    double left = lbi.TranslatePoint(new Point(0, 0), hsv).X - 16 - (tgtX - hsv.HorizontalOffset);
                    double right = left + lbi.ActualWidth + 32;
                    if (right > hsv.ViewportWidth) SmoothScroll.To(hsv, tgtX + (right - hsv.ViewportWidth), horizontal: true, speed: 15.0);
                    else if (left < 0) SmoothScroll.To(hsv, tgtX + left, horizontal: true, speed: 15.0);
                }
                catch { }
            }
            return true;
        }
        list.ScrollIntoView(list.Items[index]);
        return true;
    }

    void ScrollTargetIntoView(FrameworkElement fe)
    {
        if (Scroller.ScrollableHeight <= 0) return;
        if (ReferenceEquals(fe, BackBtn))
        {
            SmoothScroll.To(Scroller, 0, horizontal: false, speed: 15.0);
            return;
        }
        try
        {
            double curY = Scroller.VerticalOffset;
            double tgtY = SmoothScroll.TargetOffset(Scroller, horizontal: false);
            double remY = tgtY - curY;
            double top = fe.TranslatePoint(new Point(0, 0), Scroller).Y - 20 - remY;
            double bottom = fe.TranslatePoint(new Point(0, fe.ActualHeight), Scroller).Y + 28 - remY;
            if (bottom > Scroller.ViewportHeight)
                SmoothScroll.To(Scroller, tgtY + (bottom - Scroller.ViewportHeight), horizontal: false, speed: 15.0);
            else if (top < 0)
                SmoothScroll.To(Scroller, tgtY + top, horizontal: false, speed: 15.0);
        }
        catch { }
    }

    /// <summary>Focuses Watch Trailer when available, otherwise Play from Library, or Back once details have loaded.</summary>
    public bool FocusPrimaryAction()
    {
        if (TrailerBtn.IsVisible && TrailerBtn.IsEnabled)
        {
            TrailerBtn.Focus();
            System.Windows.Input.Keyboard.Focus(TrailerBtn);
            return true;
        }
        if (PlayLocalBtn.IsVisible && PlayLocalBtn.IsEnabled)
        {
            PlayLocalBtn.Focus();
            System.Windows.Input.Keyboard.Focus(PlayLocalBtn);
            return true;
        }
        // Avoid flashing focus on "Back to Discover" while details/TrailerKey are still loading.
        if (!_detailLoaded) return false;
        BackBtn.Focus();
        System.Windows.Input.Keyboard.Focus(BackBtn);
        return true;
    }

    public void SetTrailerLoading(bool loading)
    {
        _trailerLoading = loading;
        TrailerIcon.Visibility = loading ? Visibility.Collapsed : Visibility.Visible;
        TrailerSpinner.Visibility = loading ? Visibility.Visible : Visibility.Collapsed;
        TrailerBtnText.Text = loading ? "Cancel" : "Watch Trailer";
    }

    public void CancelAll()
    {
        if (_trailerLoading)
        {
            SetTrailerLoading(false);
            TrailerCancelRequested?.Invoke();
        }
        try { _cts?.Cancel(); } catch { }
        _cts?.Dispose();
        _cts = null;
        try { _epCts?.Cancel(); } catch { }
        _epCts?.Dispose();
        _epCts = null;
        // Never kill an active real download just because the user navigated away or closed the view.
        if (_torrentOp == TorrentOp.Play)
            CancelTorrentOperation(deleteFiles: false);
        try { _torrentCts?.Cancel(); } catch { }
        _torrentCts = null;
    }

    void PopulateHeader(CatalogItem item, CatalogDetail? detail, string? readyLogoPath = null)
    {
        TitleText.Text = item.Title;
        PosterFallback.Text = item.Title;
        PosterFallback.Visibility = Visibility.Visible;
        SourceBadge.Visibility = item.Source == CatalogSource.Cinemeta ? Visibility.Visible : Visibility.Collapsed;
        SourceBadgeText.Text = item.Source == CatalogSource.Cinemeta ? "Cinemeta · English" : "";
        OverviewText.Text = string.IsNullOrWhiteSpace(item.Overview) ? "No overview available." : item.Overview;
        TaglineText.Text = detail?.Tagline ?? "";
        TaglineText.Visibility = string.IsNullOrWhiteSpace(detail?.Tagline) ? Visibility.Hidden : Visibility.Visible;

        // Clean inline metadata line (no noisy bordered chips): 2026  ·  2h 25m  ·  PG-13  ·  ★ 8.4
        MetaLineHost.Children.Clear();
        var parts = new List<string>();
        if (item.Year is > 0) parts.Add(item.Year.Value.ToString());
        if (detail?.RuntimeMinutes is > 0)
        {
            var rm = detail.RuntimeMinutes.Value;
            parts.Add(rm >= 60 ? $"{rm / 60}h {rm % 60}m" : $"{rm}m");
        }
        if (!string.IsNullOrWhiteSpace(detail?.Certification)) parts.Add(detail.Certification!);

        void AddSep()
        {
            var sep = new TextBlock { Text = "·", FontSize = 14, Margin = new Thickness(8, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center, Opacity = 0.6 };
            sep.SetResourceReference(TextBlock.ForegroundProperty, "Lumina.Brush.TextMuted");
            MetaLineHost.Children.Add(sep);
        }

        for (int i = 0; i < parts.Count; i++)
        {
            if (i > 0) AddSep();
            var tb = new TextBlock { Text = parts[i], FontSize = 14, FontWeight = FontWeights.Medium, VerticalAlignment = VerticalAlignment.Center };
            tb.SetResourceReference(TextBlock.ForegroundProperty, "Lumina.Brush.Text");
            MetaLineHost.Children.Add(tb);
        }

        if (item.Rating > 0)
        {
            if (MetaLineHost.Children.Count > 0) AddSep();
            var star = new System.Windows.Shapes.Path
            {
                Data = System.Windows.Media.Geometry.Parse("M 5,0 L 6.45,3.25 L 10,3.6 L 7.3,6.05 L 8.05,9.55 L 5,7.75 L 1.95,9.55 L 2.7,6.05 L 0,3.6 L 3.55,3.25 Z"),
                Fill = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xF5, 0xC5, 0x18)),
                Width = 13,
                Height = 13,
                Stretch = System.Windows.Media.Stretch.Uniform,
                Margin = new Thickness(0, -0.5, 5, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            var ratingTb = new TextBlock
            {
                Text = $"{item.Rating:0.0}",
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                LineHeight = 16,
                LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                VerticalAlignment = VerticalAlignment.Center,
            };
            ratingTb.SetResourceReference(TextBlock.ForegroundProperty, "Lumina.Brush.Text");
            MetaLineHost.Children.Add(star);
            MetaLineHost.Children.Add(ratingTb);
        }

        var genreText = string.Join("  ·  ", item.Genres.Take(4));
        GenresLine.Text = genreText;
        GenresLine.Visibility = genreText.Length > 0 ? Visibility.Visible : Visibility.Hidden;

        // Action area: real Play from Library when present locally; otherwise honest status only (no fake buttons).
        bool inLib = _localMatch != null || item.InLibrary;
        LibraryBadge.Visibility = inLib ? Visibility.Visible : Visibility.Collapsed;
        PlayLocalBtn.Visibility = _localMatch != null ? Visibility.Visible : Visibility.Collapsed;
        NotInLibraryNotice.Visibility = _localMatch == null ? Visibility.Visible : Visibility.Collapsed;
        TrailerBtn.Visibility = !string.IsNullOrWhiteSpace(detail?.TrailerKey) ? Visibility.Visible : Visibility.Collapsed;
        // For TV shows, torrents open as a dialog when clicking an episode card; keep the button only for movies.
        TorrentBtn.Visibility = item.IsShow ? Visibility.Collapsed : Visibility.Visible;

        // Upgrade poster/backdrop cleanly in place WITHOUT clearing the already-visible cached poster.
        LoadImageInto(PosterImg, item.PosterUrl, 440, () => PosterFallback.Visibility = Visibility.Collapsed, clearPrevious: false);
        LoadImageInto(BackdropImg, item.BackdropUrl ?? item.PosterUrl, 1280, clearPrevious: false);
        if (readyLogoPath != null && File.Exists(readyLogoPath))
        {
            TitleText.Visibility = Visibility.Hidden;
            LogoImg.Visibility = Visibility.Visible;
            ApplyBitmap(LogoImg, readyLogoPath, 420, null, onFailed: () =>
            {
                LogoImg.Visibility = Visibility.Collapsed;
                TitleText.Visibility = Visibility.Visible;
            });
            LogoImg.Tag = detail?.LogoUrl;
        }
        else if (detail == null)
        {
            TitleText.Visibility = Visibility.Hidden;
            LogoImg.Visibility = Visibility.Collapsed;
            LogoImg.Source = null;
        }
        else if (!string.IsNullOrWhiteSpace(detail.LogoUrl))
        {
            TitleText.Visibility = Visibility.Hidden;
            LogoImg.Visibility = Visibility.Visible;
            LoadImageInto(LogoImg, detail.LogoUrl, 420, onFailed: () =>
            {
                LogoImg.Visibility = Visibility.Collapsed;
                TitleText.Visibility = Visibility.Visible;
            }, clearPrevious: false);
        }
        else
        {
            TitleText.Visibility = Visibility.Visible;
            LogoImg.Visibility = Visibility.Collapsed;
            LogoImg.Source = null;
        }
    }

    void PopulateCast(IReadOnlyList<CatalogCastMember> cast, CancellationToken ct)
    {
        _castExpanded = false;
        CastDrawer.Visibility = Visibility.Collapsed;
        CastDrawer.Opacity = 0;
        CastDrawerShift.Y = -10;

        if (cast.Count == 0)
        {
            _hasCast = false;
            UpdateDetailsToggleButton();
            return;
        }
        _hasCast = true;
        CastList.ItemsSource = cast;
        UpdateDetailsToggleButton();

        var pending = new List<CatalogCastMember>();
        foreach (var member in cast)
        {
            if (string.IsNullOrWhiteSpace(member.PhotoUrl)) continue;
            var hit = DiscoverImageCache.Default.TryGetExisting(member.PhotoUrl);
            if (hit != null) member.LocalPhotoPath = hit;
            else pending.Add(member);
        }
        if (pending.Count == 0) return;

        _ = Task.Run(async () =>
        {
            using var gate = new SemaphoreSlim(4, 4);
            await Task.WhenAll(pending.Select(async member =>
            {
                try
                {
                    await gate.WaitAsync(ct).ConfigureAwait(false);
                    try
                    {
                        var path = await DiscoverImageCache.Default.GetOrDownloadAsync(member.PhotoUrl, ct).ConfigureAwait(false);
                        if (path != null && !ct.IsCancellationRequested)
                            _ = Dispatcher.BeginInvoke(() => member.LocalPhotoPath = path, DispatcherPriority.Background);
                    }
                    finally { gate.Release(); }
                }
                catch (OperationCanceledException) { }
            })).ConfigureAwait(false);
        }, ct);
    }

    void UpdateDetailsToggleButton()
    {
        if (!_hasSeasons && !_hasCast)
        {
            DetailsToggleBtn.Visibility = Visibility.Collapsed;
            return;
        }
        DetailsToggleLabel.Text = _hasSeasons
            ? "Watch & Download"
            : "Cast & Crew";
        DetailsToggleIcon.Symbol = _hasSeasons
            ? Wpf.Ui.Controls.SymbolRegular.ArrowDownload20
            : Wpf.Ui.Controls.SymbolRegular.People20;
        DetailsToggleBtn.Visibility = Visibility.Visible;
    }

    void OnToggleDetails(object sender, RoutedEventArgs e)
    {
        bool expand = !(_episodesExpanded || _castExpanded);
        if (_hasSeasons) SetEpisodesExpanded(expand);
        if (_hasCast) SetCastExpanded(expand);
    }

    void SetEpisodesExpanded(bool expand)
    {
        _episodesExpanded = expand;
        SetDrawerExpanded(SeasonsSection, EpisodesDrawerShift, expand, () => _episodesExpanded);
    }

    void SetCastExpanded(bool expand)
    {
        _castExpanded = expand;
        SetDrawerExpanded(CastDrawer, CastDrawerShift, expand, () => _castExpanded);
    }

    static void SetDrawerExpanded(Border drawer, System.Windows.Media.TranslateTransform shift, bool expand, Func<bool> stillMatches)
    {
        drawer.BeginAnimation(MaxHeightProperty, null);
        drawer.BeginAnimation(OpacityProperty, null);
        shift.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty, null);
        drawer.MaxHeight = double.PositiveInfinity;
        shift.Y = 0;

        if (expand)
        {
            drawer.Visibility = Visibility.Visible;
            var fadeIn = new System.Windows.Media.Animation.DoubleAnimation(drawer.Opacity, 1, TimeSpan.FromMilliseconds(220))
            { EasingFunction = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut } };
            drawer.BeginAnimation(OpacityProperty, fadeIn);
        }
        else
        {
            var fadeOut = new System.Windows.Media.Animation.DoubleAnimation(drawer.Opacity, 0, TimeSpan.FromMilliseconds(160))
            { EasingFunction = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseIn } };
            fadeOut.Completed += (_, _) => { if (!stillMatches()) drawer.Visibility = Visibility.Collapsed; };
            drawer.BeginAnimation(OpacityProperty, fadeOut);
        }
    }

    void OnCastWheel(object sender, System.Windows.Input.MouseWheelEventArgs e)
    {
        if (sender is DependencyObject d && FindDescendant<ScrollViewer>(d) is { } sv && sv.ScrollableWidth > 0)
        {
            SmoothScroll.By(sv, -e.Delta, horizontal: true);
            e.Handled = true;
        }
    }

    static T? FindDescendant<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (child is T match) return match;
            if (FindDescendant<T>(child) is { } nested) return nested;
        }
        return null;
    }

    async Task PopulateSeasonsAsync(CatalogDetail detail, CancellationToken ct)
    {
        _episodesExpanded = false;
        SeasonsSection.Visibility = Visibility.Collapsed;
        SeasonsSection.Opacity = 0;
        EpisodesDrawerShift.Y = -10;

        if (!detail.Item.IsShow || detail.Seasons.Count == 0)
        {
            _hasSeasons = false;
            UpdateDetailsToggleButton();
            return;
        }

        _hasSeasons = true;
        UpdateDetailsToggleButton();
        SeasonTabs.Children.Clear();
        RadioButton? firstBtn = null;
        foreach (var s in detail.Seasons)
        {
            var rb = new RadioButton
            {
                Content = s.EpisodeCount > 0 ? $"{s.Name} ({s.EpisodeCount})" : s.Name,
                GroupName = "discSeasons",
                Margin = new Thickness(0, 0, 8, 8),
                Tag = s.SeasonNumber,
                Style = TryFindResource("Lumina.Seg.Item") as Style,
            };
            rb.Click += async (_, _) => await LoadSeasonAsync(detail, s.SeasonNumber);
            SeasonTabs.Children.Add(rb);
            firstBtn ??= rb;
        }

        if (firstBtn != null)
        {
            firstBtn.IsChecked = true;
            await LoadSeasonAsync(detail, (int)firstBtn.Tag);
        }
    }

    async Task LoadSeasonAsync(CatalogDetail detail, int seasonNumber)
    {
        try { _epCts?.Cancel(); } catch { }
        _epCts?.Dispose();
        _epCts = new CancellationTokenSource();
        var ct = _epCts.Token;

        SeasonLoading.Visibility = Visibility.Visible;
        _selectedSeason = seasonNumber;
        EpisodesList.ItemsSource = null;
        try
        {
            var eps = await CatalogService.LoadSeasonEpisodesAsync(detail, seasonNumber, ct);
            if (ct.IsCancellationRequested) return;
            SeasonLoading.Visibility = Visibility.Collapsed;
            EpisodesList.ItemsSource = eps;
            UpdateEpisodeStatuses();
            if (TorrentService.Shared.IsRunning || _downloadId != null)
                TorrentDownloadManager.Shared.NotifySidecarActive();
            PrefetchEpisodeStills(eps, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch
        {
            if (ct.IsCancellationRequested) return;
            SeasonLoading.Visibility = Visibility.Collapsed;
        }
    }

    void PrefetchEpisodeStills(IReadOnlyList<CatalogEpisode> eps, CancellationToken ct)
    {
        var pending = new List<CatalogEpisode>();
        foreach (var ep in eps)
        {
            if (string.IsNullOrWhiteSpace(ep.StillUrl)) continue;
            var hit = DiscoverImageCache.Default.TryGetExisting(ep.StillUrl);
            if (hit != null) ep.LocalStillPath = hit;
            else pending.Add(ep);
        }
        if (pending.Count == 0) return;

        _ = Task.Run(async () =>
        {
            using var gate = new SemaphoreSlim(3, 3);
            await Task.WhenAll(pending.Select(async ep =>
            {
                try
                {
                    await gate.WaitAsync(ct).ConfigureAwait(false);
                    try
                    {
                        var path = await DiscoverImageCache.Default.GetOrDownloadAsync(ep.StillUrl, ct).ConfigureAwait(false);
                        if (path != null && !ct.IsCancellationRequested)
                            _ = Dispatcher.BeginInvoke(() => ep.LocalStillPath = path, DispatcherPriority.Background);
                    }
                    finally { gate.Release(); }
                }
                catch (OperationCanceledException) { }
            })).ConfigureAwait(false);
        }, ct);
    }

    void InfoColumnFade(double to, bool animate = false)
    {
        if (FindName("MetaLineHost") is FrameworkElement meta && meta.Parent is FrameworkElement infoCol)
        {
            if (!animate || !SystemParameters.ClientAreaAnimation)
            {
                infoCol.BeginAnimation(OpacityProperty, null);
                infoCol.Opacity = to;
            }
            else
            {
                infoCol.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(infoCol.Opacity, to, TimeSpan.FromMilliseconds(180))
                {
                    EasingFunction = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut },
                });
            }
        }
    }

    void LoadImageInto(Image target, string? url, int decodeWidth, Action? onLoaded = null, Action? onFailed = null, bool clearPrevious = true)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            if (clearPrevious) { target.Source = null; target.Tag = null; }
            onFailed?.Invoke();
            return;
        }
        // If this exact URL is already shown, do nothing (zero flicker!).
        if (target.Source != null && string.Equals(target.Tag as string, url, StringComparison.Ordinal))
        {
            onLoaded?.Invoke();
            return;
        }
        if (clearPrevious)
        {
            target.Source = null;
            target.Tag = null;
        }
        var existing = DiscoverImageCache.Default.TryGetExisting(url);
        if (existing != null)
        {
            ApplyBitmap(target, existing, decodeWidth, onLoaded, onFailed);
            target.Tag = url;
            return;
        }
        var ct = _cts?.Token ?? CancellationToken.None;
        _ = Task.Run(async () =>
        {
            var path = await DiscoverImageCache.Default.GetOrDownloadAsync(url, ct).ConfigureAwait(false);
            if (ct.IsCancellationRequested) return;
            if (path != null)
            {
                _ = Dispatcher.BeginInvoke(() =>
                {
                    ApplyBitmap(target, path, decodeWidth, onLoaded, onFailed);
                    target.Tag = url;
                }, DispatcherPriority.Background);
            }
            else if (onFailed != null)
            {
                _ = Dispatcher.BeginInvoke(onFailed, DispatcherPriority.Background);
            }
        }, ct);
    }

    static void ApplyBitmap(Image target, string path, int maxWidth, Action? onLoaded, Action? onFailed = null)
    {
        try
        {
            var bytes = File.ReadAllBytes(path);
            if (bytes.Length == 0) { onFailed?.Invoke(); return; }

            int srcWidth = 0;
            if (maxWidth > 0)
            {
                try
                {
                    using var headerMs = new MemoryStream(bytes, writable: false);
                    var decoder = BitmapDecoder.Create(headerMs, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
                    if (decoder.Frames.Count > 0) srcWidth = decoder.Frames[0].PixelWidth;
                }
                catch { }
            }

            var img = new BitmapImage();
            img.BeginInit();
            img.CacheOption = BitmapCacheOption.OnLoad;
            if (maxWidth > 0 && srcWidth > maxWidth) img.DecodePixelWidth = maxWidth;
            using var ms = new MemoryStream(bytes, writable: false);
            img.StreamSource = ms;
            img.EndInit();
            img.Freeze();

            target.Source = NormalizeDpiIfNeeded(img);
            onLoaded?.Invoke();
        }
        catch { onFailed?.Invoke(); }
    }

    /// <summary>
    /// Some TMDB PNG logos have mismatched DpiX/DpiY metadata (pHYs chunk). Browsers ignore it,
    /// while WPF stretches the logo. Re-wrap with square 96x96 DPI when needed.
    /// </summary>
    public static BitmapSource NormalizeDpiIfNeeded(BitmapSource source)
    {
        if (Math.Abs(source.DpiX - source.DpiY) <= 0.5) return source;
        try
        {
            int w = source.PixelWidth;
            int h = source.PixelHeight;
            int stride = (w * source.Format.BitsPerPixel + 7) / 8;
            var pixels = new byte[h * stride];
            source.CopyPixels(pixels, stride, 0);
            var fixedImg = BitmapSource.Create(w, h, 96, 96, source.Format, source.Palette, pixels, stride);
            fixedImg.Freeze();
            return fixedImg;
        }
        catch { return source; }
    }

    void OnBackClick(object sender, RoutedEventArgs e)
    {
        CancelAll();
        BackRequested?.Invoke();
    }

    async void OnRetryClick(object sender, RoutedEventArgs e)
    {
        if (_seedItem != null) await ShowAsync(_seedItem);
    }

    void OnPlayLocalClick(object sender, RoutedEventArgs e)
    {
        if (_localMatch != null) PlayFromLibraryRequested?.Invoke(_localMatch);
    }

    /// <summary>Invoked by the "show trailer" voice command when DiscoverDetailsView is open.</summary>
    public bool TriggerTrailerFromVoice()
    {
        if (_trailerLoading) return true;
        if (_detail?.TrailerKey is { Length: > 0 } key)
        {
            SetTrailerLoading(true);
            TrailerRequested?.Invoke(_detail.Item.Title, key);
            return true;
        }
        return false;
    }

    void OnTrailerClick(object sender, RoutedEventArgs e)
    {
        if (_trailerLoading)
        {
            SetTrailerLoading(false);
            TrailerCancelRequested?.Invoke();
            return;
        }
        if (_detail?.TrailerKey is { Length: > 0 } key)
        {
            SetTrailerLoading(true);
            TrailerRequested?.Invoke(_detail.Item.Title, key);
        }
    }

    // ================= torrent panel =================

    enum TorrentOp { None, Play, Download }

    void OnEpisodeCardClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject d) return;
        CatalogEpisode? ep = null;
        for (var p = d; p != null && p != EpisodesList; p = VisualTreeHelper.GetParent(p))
        {
            if (p is FrameworkElement { DataContext: CatalogEpisode found }) { ep = found; break; }
        }
        if (ep == null) return;
        e.Handled = true;
        OpenEpisodeTorrents(ep);
    }

    void OnEpisodeListKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && EpisodesList.SelectedItem is CatalogEpisode ep)
        {
            e.Handled = true;
            OpenEpisodeTorrents(ep);
        }
    }

    /// <summary>Closes the modal Torrent dialog if open. Returns true when handled so Escape never navigates away.</summary>
    public bool TryCloseTorrentDialog()
    {
        if (!_torrentOpen && TorrentModalOverlay.Visibility != Visibility.Visible) return false;
        SetTorrentOpen(false);
        return true;
    }

    void OpenEpisodeTorrents(CatalogEpisode ep)
    {
        _torrentReturnFocus = EpisodesList.ItemContainerGenerator.ContainerFromItem(ep) as UIElement ?? EpisodesList;
        TorrentFilterBox.Text = "";
        _torrentFilterText = "";
        _torrentResults = new();
        _torrentVisible = new();
        TorrentResultsList.ItemsSource = null;
        TorrentResultsHost.Visibility = Visibility.Collapsed;
        TorrentResultsHeader.Visibility = Visibility.Collapsed;
        TorrentSortMenuBtn.IsEnabled = false;
        TorrentNoMatch.Visibility = Visibility.Collapsed;
        int season = ep.Season > 0 ? ep.Season : _selectedSeason;
        SetEpisodeBoxes(season, ep.Episode);
        TorrentModalTitle.Text = $"Watch & Download  ·  S{season:00}E{ep.Episode:00}";
        SetTorrentOpen(true, autoSearch: true);
    }

    void OnTorrentBackdropClick(object sender, MouseButtonEventArgs e)
    {
        if (ReferenceEquals(e.OriginalSource, TorrentModalOverlay))
        {
            e.Handled = true;
            SetTorrentOpen(false);
        }
    }

    void OnTorrentClick(object sender, RoutedEventArgs e)
    {
        _torrentReturnFocus = TorrentBtn;
        TorrentModalTitle.Text = "Watch & Download";
        SetTorrentOpen(!_torrentOpen, autoSearch: !_torrentOpen);
    }

    void OnTorrentCloseClick(object sender, RoutedEventArgs e) => SetTorrentOpen(false);

    void OnTorrentOpenSettingsClick(object sender, RoutedEventArgs e) => OpenSettingsRequested?.Invoke();

    void OnTorrentTabChanged(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized) return;
        SelectTorrentTab(true);
    }

    void SelectTorrentTab(bool addon)
    {
        if (_torrentTabSync) return;
        _torrentTabSync = true;
        try
        {
            _torrentTabAddon = true;
            TorrentAddonPane.Visibility = Visibility.Visible;
            TorrentMagnetPane.Visibility = Visibility.Collapsed;
            UpdateTorrentActionButtons();
        }
        finally { _torrentTabSync = false; }
    }

    /// <summary>The addon link is set in Settings, Torrents. The Settings icon tooltip shows the active addon.</summary>
    void UpdateTorrentAddonCard()
    {
        var addon = AppSettings.Get("torrent.addonUrl").Trim();
        TorrentAddonSettingsBtn.ToolTip = addon.Length > 0
            ? $"Torrent settings  ·  Addon: {addon}"
            : "Torrent settings  ·  No addon configured";
    }

    string SearchTabHint() => _detail?.Item.IsShow == true
        ? "Pick an episode, press Search torrents, then choose a result."
        : "Press Search torrents, then choose a result.";

    void OnTorrentModalSizeChanged(object sender, SizeChangedEventArgs e) => UpdateTorrentModalHeight();

    void UpdateTorrentModalHeight()
    {
        double hostH = TorrentModalOverlay.ActualHeight > 0 ? TorrentModalOverlay.ActualHeight : ActualHeight;
        TorrentPanel.Height = hostH > 0 ? Math.Clamp(hostH - 56, 480, 740) : 740;
    }

    void SetTorrentOpen(bool open, bool autoSearch = false)
    {
        _torrentOpen = open;
        if (open) UpdateTorrentModalHeight();
        TorrentModalOverlay.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        if (!open)
        {
            UpdateEpisodeStatuses();
            var restore = _torrentReturnFocus;
            _torrentReturnFocus = null;
            if (restore != null) Dispatcher.BeginInvoke(() => { restore.Focus(); Keyboard.Focus(restore); }, DispatcherPriority.Input);
            return;
        }
        UpdateTorrentAddonCard();
        var isShow = _detail?.Item.IsShow == true;
        TorrentEpisodeRow.Visibility = isShow ? Visibility.Visible : Visibility.Collapsed;
        SelectTorrentTab(_torrentTabAddon);
        UpdateTorrentActionButtons();
        // Move keyboard focus immediately inside the dialog so keys and Escape stay scoped to it.
        Dispatcher.BeginInvoke(() =>
        {
            if (!_torrentOpen) return;
            TorrentSearchBtn.Focus();
            Keyboard.Focus(TorrentSearchBtn);
        }, DispatcherPriority.Input);
        if (_torrentResults.Count > 0) ApplySavedStatuses();
        if (TorrentService.Shared.IsRunning || _downloadId != null) TorrentDownloadManager.Shared.NotifySidecarActive();
        // Auto-search for movies or when opened directly from an episode card.
        if ((autoSearch || !isShow) && _torrentResults.Count == 0 && !_torrentSearchBusy)
            OnTorrentSearchAddonClick(this, new RoutedEventArgs());
    }

    void ResetTorrentPanel()
    {
        _torrentOpen = false;
        TorrentModalOverlay.Visibility = Visibility.Collapsed;
        // Keep real background downloads running when switching between titles.
        if (_torrentOp == TorrentOp.Play)
            CancelTorrentOperation(deleteFiles: false);
        if (_torrentOp == TorrentOp.None)
        {
            try { _torrentOpCts?.Dispose(); } catch { }
            _torrentOpCts = null;
        }
        TorrentResultsList.ItemsSource = null;
        TorrentResultsHost.Visibility = Visibility.Collapsed;
        TorrentResultsHeader.Visibility = Visibility.Collapsed;
        TorrentSortMenuBtn.IsEnabled = false;
        TorrentNoMatch.Visibility = Visibility.Collapsed;
        TorrentStatusBar.Visibility = Visibility.Collapsed;
        TorrentStatusText.Text = "";
        TorrentFilterBox.Text = "";
        _torrentFilterText = "";
        _torrentResults = new();
        _torrentVisible = new();
        _torrentQualities.Clear();
        TorrentMagnetBox.Text = "";
        if (_torrentOp == TorrentOp.Download && _downloadId != null)
        {
            _torrentOp = TorrentOp.None;
            try { _torrentOpCts?.Dispose(); } catch { }
            _torrentOpCts = null;
            _downloadId = null;
            _downloadInfoHash = null;
        }
        else if (_torrentOp != TorrentOp.Download)
        {
            _downloadId = null;
            _downloadInfoHash = null;
        }
        SetTorrentSearchBusy(false);
        try { _torrentCts?.Cancel(); } catch { }
        _torrentCts = null;
        SetEpisodeBoxes(1, 1);
        UpdateTorrentActionButtons();
    }

    void SetTorrentStatus(string text, bool busy = false, bool error = false)
    {
        TorrentStatusText.Text = text;
        TorrentStatusBar.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        TorrentBusyRing.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        TorrentStatusIcon.Visibility = busy ? Visibility.Collapsed : Visibility.Visible;
        TorrentStatusIcon.Symbol = error ? Wpf.Ui.Controls.SymbolRegular.Warning24 : Wpf.Ui.Controls.SymbolRegular.Info24;
        TorrentStatusIcon.Foreground = error
            ? (System.Windows.Media.Brush)FindResource("Lumina.Brush.Danger")
            : (System.Windows.Media.Brush)FindResource("Lumina.Brush.TextMuted");
        if (busy || error) TorrentProgress.Visibility = Visibility.Collapsed;
    }

    void SetTorrentSearchBusy(bool busy)
    {
        _torrentSearchBusy = busy;
        TorrentSearchIcon.Visibility = busy ? Visibility.Collapsed : Visibility.Visible;
        TorrentSearchRing.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        TorrentSearchLabel.Text = busy ? "Searching..." : "Search torrents";
        UpdateTorrentActionButtons();
    }

    // ---------- Play / Download buttons: Play and Download turn into Cancel while they run ----------

    void UpdateTorrentActionButtons()
    {
        if (!IsInitialized) return;
        bool playBusy = _torrentOp == TorrentOp.Play;
        var selRow = TorrentResultsList.SelectedItem as TorrentRowVm;
        bool hasSelection = selRow != null;
        bool selAdding = selRow != null && _addingHashes.Contains(selRow.InfoHash);

        SetTorrentOpButton(TorrentPlaySelectedIcon, TorrentPlaySelectedLabel, "Play Stream",
            Wpf.Ui.Controls.SymbolRegular.Play24, playBusy);
        SetTorrentOpButton(TorrentPlayMagnetIcon, TorrentPlayMagnetLabel, "Play",
            Wpf.Ui.Controls.SymbolRegular.Play24, playBusy);
        SetTorrentOpButton(TorrentDownloadMagnetIcon, TorrentDownloadMagnetLabel, "Download",
            Wpf.Ui.Controls.SymbolRegular.ArrowDownload24, false);

        if (selRow is { Status: "Downloading" or "Queued", ActiveId: not null })
        {
            TorrentDownloadSelectedIcon.Symbol = Wpf.Ui.Controls.SymbolRegular.Pause20;
            TorrentDownloadSelectedLabel.Text = "Pause";
            TorrentDownloadSelectedBtn.IsEnabled = true;
        }
        else if (selRow is { Status: "Paused" })
        {
            TorrentDownloadSelectedIcon.Symbol = Wpf.Ui.Controls.SymbolRegular.Play20;
            TorrentDownloadSelectedLabel.Text = "Resume";
            TorrentDownloadSelectedBtn.IsEnabled = true;
        }
        else if (selRow is { Status: "Completed" or "Seeding" })
        {
            TorrentDownloadSelectedIcon.Symbol = Wpf.Ui.Controls.SymbolRegular.Checkmark20;
            TorrentDownloadSelectedLabel.Text = "Downloaded";
            TorrentDownloadSelectedBtn.IsEnabled = false;
        }
        else if (selAdding)
        {
            TorrentDownloadSelectedIcon.Symbol = Wpf.Ui.Controls.SymbolRegular.ArrowDownload24;
            TorrentDownloadSelectedLabel.Text = "Adding...";
            TorrentDownloadSelectedBtn.IsEnabled = false;
        }
        else
        {
            TorrentDownloadSelectedIcon.Symbol = Wpf.Ui.Controls.SymbolRegular.ArrowDownload24;
            TorrentDownloadSelectedLabel.Text = "Download";
            TorrentDownloadSelectedBtn.IsEnabled = hasSelection;
        }

        TorrentPlaySelectedBtn.IsEnabled = playBusy || hasSelection;
        TorrentPlayMagnetBtn.IsEnabled = true;
        TorrentDownloadMagnetBtn.IsEnabled = true;
        TorrentChooseFileBtn.IsEnabled = !playBusy;
        TorrentSearchBtn.IsEnabled = !playBusy && !_torrentSearchBusy;
    }

    static void SetTorrentOpButton(Wpf.Ui.Controls.SymbolIcon icon, TextBlock label, string idleText,
        Wpf.Ui.Controls.SymbolRegular idleIcon, bool busy)
    {
        icon.Symbol = busy ? Wpf.Ui.Controls.SymbolRegular.Dismiss20 : idleIcon;
        label.Text = busy ? "Cancel" : idleText;
    }

    /// <summary>Stops the running Play or Download. The button flips to Cancel while the work runs.</summary>
    void CancelTorrentOperation(bool deleteFiles)
    {
        var op = _torrentOp;
        if (op == TorrentOp.None) return;
        if (op == TorrentOp.Play || _downloadId == null)
        {
            // Still finding peers: the request stops by its token, the await resets the buttons.
            ClearPlayingRows();
            SetTorrentStatus("Cancelling...", busy: true);
            try { _torrentOpCts?.Cancel(); } catch { }
            return;
        }
        // A download that already runs: stop it via the shared manager and clear its saved status immediately.
        var id = _downloadId;
        var hash = _downloadInfoHash;
        _downloadId = null;
        _downloadInfoHash = null;
        foreach (var row in _torrentResults.Where(r =>
            string.Equals(r.ActiveId, id, StringComparison.OrdinalIgnoreCase)
            || string.Equals(r.InfoHash, id, StringComparison.OrdinalIgnoreCase)
            || (hash != null && string.Equals(r.InfoHash, hash, StringComparison.OrdinalIgnoreCase))))
        {
            row.Status = "";
            row.ProgressPct = 0;
            row.ActiveId = null;
        }
        _torrentOp = TorrentOp.None;
        var cts = _torrentOpCts;
        _torrentOpCts = null;
        try { cts?.Cancel(); } catch { }
        try { cts?.Dispose(); } catch { }
        TorrentProgress.Visibility = Visibility.Collapsed;
        UpdateTorrentActionButtons();
        UpdateEpisodeStatuses();
        SetTorrentStatus("Download cancelled.");
        _ = TorrentDownloadManager.Shared.RemoveAsync(id, hash, deleteFiles);
    }

    // ---------- Episode field: fixed S and E, two digits each, moves to E after S is full ----------

    void SetEpisodeBoxes(int season, int episode)
    {
        _torrentEpisodeSync = true;
        try
        {
            TorrentSeasonBox.Text = Math.Clamp(season, 0, 99).ToString("00");
            TorrentEpisodeBox.Text = Math.Clamp(episode, 0, 99).ToString("00");
        }
        finally { _torrentEpisodeSync = false; }
    }

    (bool Ok, int Season, int Episode) ReadEpisodeBoxes()
    {
        var s = int.TryParse(TorrentSeasonBox.Text.Trim(), out var a) ? a : -1;
        var e = int.TryParse(TorrentEpisodeBox.Text.Trim(), out var b) ? b : -1;
        return (s >= 0 && e > 0, s, e);
    }

    void FocusEpisodeBox(TextBox box)
    {
        box.Focus();
        Keyboard.Focus(box);
        box.SelectAll();
    }

    void OnTorrentEpisodeBoxGotFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is TextBox tb) tb.SelectAll();
    }

    /// <summary>A click anywhere on the episode field selects the season digits first.</summary>
    void OnTorrentEpisodeFieldMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (ReferenceEquals(e.OriginalSource, TorrentSeasonBox) || ReferenceEquals(e.OriginalSource, TorrentEpisodeBox)) return;
        if (e.OriginalSource is DependencyObject d)
        {
            for (var p = d; p != null; p = System.Windows.Media.VisualTreeHelper.GetParent(p))
                if (ReferenceEquals(p, TorrentSeasonBox) || ReferenceEquals(p, TorrentEpisodeBox)) return;
        }
        FocusEpisodeBox(TorrentSeasonBox);
        e.Handled = true;
    }

    void OnTorrentEpisodeBoxPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not TextBox tb) return;
        if (!tb.IsKeyboardFocusWithin)
        {
            tb.Focus();
            Keyboard.Focus(tb);
            tb.SelectAll();
            e.Handled = true;
        }
    }

    void OnTorrentEpisodePreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        foreach (var ch in e.Text)
            if (!char.IsDigit(ch)) { e.Handled = true; return; }
    }

    static string EpisodeDigits(string text)
    {
        var d = new string(text.Where(char.IsDigit).ToArray());
        return d.Length > 2 ? d[..2] : d;
    }

    void OnTorrentEpisodeTextChanged(object sender, TextChangedEventArgs e)
    {
        if (!IsInitialized || _torrentEpisodeSync || sender is not TextBox tb) return;
        var digits = EpisodeDigits(tb.Text);
        if (digits != tb.Text)
        {
            var caret = tb.CaretIndex;
            _torrentEpisodeSync = true;
            try { tb.Text = digits; tb.CaretIndex = Math.Min(caret, digits.Length); }
            finally { _torrentEpisodeSync = false; }
        }
        // Season is full: jump to Episode and select its two digits so typing replaces them.
        if (tb == TorrentSeasonBox && tb.Text.Length == 2 && tb.IsKeyboardFocusWithin)
            Dispatcher.BeginInvoke(() => FocusEpisodeBox(TorrentEpisodeBox), DispatcherPriority.Input);
    }

    void OnTorrentEpisodeBoxLostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is TextBox tb) NormalizeEpisodeBox(tb);
    }

    static void NormalizeEpisodeBox(TextBox tb)
    {
        var d = EpisodeDigits(tb.Text);
        if (d.Length == 0) d = "01";
        if (d.Length == 1) d = "0" + d;
        if (tb.Text != d) tb.Text = d;
    }

    void OnTorrentEpisodePreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is TextBox tb && e.Key is Key.Up or Key.Down)
        {
            int min = ReferenceEquals(tb, TorrentSeasonBox) ? 0 : 1;
            int cur = int.TryParse(EpisodeDigits(tb.Text), out var n) ? n : min;
            int next = Math.Clamp(cur + (e.Key == Key.Up ? 1 : -1), min, 99);
            _torrentEpisodeSync = true;
            try { tb.Text = next.ToString("00"); tb.SelectAll(); }
            finally { _torrentEpisodeSync = false; }
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            OnTorrentSearchAddonClick(sender, new RoutedEventArgs());
        }
    }

    void OnTorrentEpisodePaste(object sender, DataObjectPastingEventArgs e)
    {
        string text = "";
        if (e.DataObject.GetDataPresent(DataFormats.UnicodeText)) text = e.DataObject.GetData(DataFormats.UnicodeText) as string ?? "";
        else if (e.DataObject.GetDataPresent(DataFormats.Text)) text = e.DataObject.GetData(DataFormats.Text) as string ?? "";
        text = text.Trim();
        if (TryParseEpisode(text, out var s, out var ep) || TrySplitEpisodeDigits(text, out s, out ep))
        {
            SetEpisodeBoxes(s, ep);
            FocusEpisodeBox(sender == TorrentEpisodeBox ? TorrentEpisodeBox : TorrentSeasonBox);
        }
        e.CancelCommand();
    }

    static bool TrySplitEpisodeDigits(string text, out int season, out int episode)
    {
        season = episode = 1;
        var digits = new string(text.Where(char.IsDigit).ToArray());
        if (digits.Length is < 2 or > 4) return false;
        var s = digits.Length <= 2 ? digits : digits[..2];
        var e = digits.Length <= 2 ? digits : digits[2..];
        return int.TryParse(s, out season) && int.TryParse(e, out episode);
    }

    // ---------- Search and filters ----------

    async void OnTorrentSearchAddonClick(object sender, RoutedEventArgs e)
    {
        UpdateTorrentAddonCard();
        var addon = AppSettings.Get("torrent.addonUrl").Trim();
        if (addon.Length == 0)
        {
            SetTorrentStatus("No torrent addon is set. Add its link in Settings, Torrents, or use Magnet or file.", error: true);
            return;
        }
        var item = _detail?.Item ?? _seedItem;
        if (item == null) return;
        if (string.IsNullOrWhiteSpace(item.ImdbId))
        {
            SetTorrentStatus("This title has no IMDb ID, so the addon cannot be searched. Use Magnet or file instead.", error: true);
            return;
        }
        int season = 1, episode = 1;
        if (item.IsShow)
        {
            var custom = TorrentFilterBox.Text.Trim();
            if (TryParseCustomEpisode(custom, out var cs, out var ce))
            {
                season = cs;
                episode = ce;
                SetEpisodeBoxes(season, episode);
            }
            else
            {
                NormalizeEpisodeBox(TorrentSeasonBox);
                NormalizeEpisodeBox(TorrentEpisodeBox);
                var ep = ReadEpisodeBoxes();
                if (!ep.Ok)
                {
                    SetTorrentStatus("Write the episode as S01E02 (season and episode), or type it in Custom search.", error: true);
                    FocusEpisodeBox(TorrentSeasonBox);
                    return;
                }
                season = ep.Season;
                episode = ep.Episode;
            }
        }

        try { _torrentCts?.Cancel(); } catch { }
        _torrentCts = new CancellationTokenSource();
        var ct = _torrentCts.Token;
        TorrentResultsList.ItemsSource = null;
        _torrentVisible = new();
        TorrentResultsHost.Visibility = Visibility.Collapsed;
        TorrentResultsHeader.Visibility = Visibility.Collapsed;
        TorrentSortMenuBtn.IsEnabled = false;
        TorrentNoMatch.Visibility = Visibility.Collapsed;
        TorrentProgress.Visibility = Visibility.Collapsed;
        SetTorrentSearchBusy(true);
        SetTorrentStatus(
            item.IsShow ? $"Searching for {item.Title} S{season:00}E{episode:00}..." : $"Searching for {item.Title}...",
            busy: true);
        try
        {
            var results = await TorrentAddonClient.FetchAsync(addon, item.IsShow, item.ImdbId!, season, episode, ct);
            if (ct.IsCancellationRequested) return;
            _torrentResults = results.Select(r => new TorrentRowVm(r)).ToList();
            _torrentVisible = new();
            _torrentSortKey = "seeders";
            _torrentSortDesc = true;
            _torrentHideDead = true;
            _torrentQualities.Clear();
            if (_torrentResults.Count == 0)
            {
                TorrentResultsHost.Visibility = Visibility.Collapsed;
                TorrentResultsHeader.Text = "Results: 0";
                TorrentResultsHeader.Visibility = Visibility.Collapsed;
                TorrentFilterSummary.Text = "";
                SetTorrentStatus("The addon returned no torrents for this title.", error: true);
                return;
            }
            TorrentResultsHost.Visibility = Visibility.Visible;
            TorrentResultsHeader.Visibility = Visibility.Visible;
            TorrentSortMenuBtn.IsEnabled = true;
            ApplySavedStatuses();
            ApplyTorrentFilters();
            if (TorrentService.Shared.IsRunning || _downloadId != null) TorrentDownloadManager.Shared.NotifySidecarActive();
            SetTorrentStatus("");
            if (_torrentOpen && _torrentVisible.Count > 0)
            {
                _ = Dispatcher.BeginInvoke(() =>
                {
                    if (!_torrentOpen || TorrentResultsList.Items.Count == 0) return;
                    TorrentResultsList.UpdateLayout();
                    if (TorrentResultsList.ItemContainerGenerator.ContainerFromIndex(0) is ListBoxItem first)
                    {
                        first.IsSelected = true;
                        first.Focus();
                        Keyboard.Focus(first);
                    }
                    else
                    {
                        TorrentResultsList.Focus();
                        Keyboard.Focus(TorrentResultsList);
                    }
                }, DispatcherPriority.Input);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!ct.IsCancellationRequested) SetTorrentStatus("Search failed: " + ex.Message, error: true);
        }
        finally
        {
            if (!ct.IsCancellationRequested) SetTorrentSearchBusy(false);
        }
    }

    void OnTorrentColSizeClick(object sender, RoutedEventArgs e)
    {
        if (_torrentSortKey == "size") _torrentSortDesc = !_torrentSortDesc;
        else { _torrentSortKey = "size"; _torrentSortDesc = true; }
        ApplyTorrentFilters();
    }

    void OnTorrentColSeedsClick(object sender, RoutedEventArgs e)
    {
        if (_torrentSortKey == "seeders") _torrentSortDesc = !_torrentSortDesc;
        else { _torrentSortKey = "seeders"; _torrentSortDesc = true; }
        ApplyTorrentFilters();
    }

    void OnTorrentFilterTextChanged(object sender, TextChangedEventArgs e)
    {
        if (!IsInitialized) return;
        _torrentFilterText = TorrentFilterBox.Text.Trim();
        if (_torrentResults.Count > 0) ApplyTorrentFilters();
    }

    void OnTorrentFilterBoxKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            OnTorrentSearchAddonClick(sender, new RoutedEventArgs());
        }
        else if (e.Key == Key.Escape && TorrentFilterBox.Text.Length > 0)
        {
            TorrentFilterBox.Text = "";
            e.Handled = true;
        }
    }

    static bool TryParseCustomEpisode(string? text, out int season, out int episode)
    {
        season = 1;
        episode = 1;
        if (string.IsNullOrWhiteSpace(text)) return false;
        if (TryParseEpisode(text, out season, out episode)) return true;
        // Look for SxxEyy or SxEx inside a longer query (e.g. "Dexter S02E05 1080p").
        var m = System.Text.RegularExpressions.Regex.Match(text, @"\b(?:[Ss](?<s>\d{1,2})[\s._-]*[Ee](?<e>\d{1,4})|(?<s2>\d{1,2})[xX](?<e2>\d{1,4}))\b");
        if (m.Success)
        {
            var s = m.Groups["s"].Success ? m.Groups["s"].Value : m.Groups["s2"].Value;
            var e = m.Groups["e"].Success ? m.Groups["e"].Value : m.Groups["e2"].Value;
            if (int.TryParse(s, out season) && int.TryParse(e, out episode) && season >= 0 && episode > 0) return true;
        }
        // Absolute / loose episode number (e.g. "1050", "ep 12", "episode 42").
        var abs = System.Text.RegularExpressions.Regex.Match(text.Trim(), @"^(?:ep(?:isode)?\.?\s*)?(\d{1,4})$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (abs.Success && int.TryParse(abs.Groups[1].Value, out episode) && episode > 0)
        {
            season = 1;
            return true;
        }
        return false;
    }

    void OnTorrentSortMenuClick(object sender, RoutedEventArgs e)
    {
        if (TorrentSortMenuBtn.ContextMenu is not { } menu) return;
        void RebuildMenu()
        {
            menu.Items.Clear();
            MenuItem MakeCheckRow(string label, bool isChecked, Action onToggle)
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                var box = new Border
                {
                    Width = 16,
                    Height = 16,
                    CornerRadius = new CornerRadius(4),
                    Margin = new Thickness(0, 0, 10, 0),
                    BorderThickness = new Thickness(1),
                    Background = isChecked ? (Brush)FindResource("Lumina.Brush.Accent") : Brushes.Transparent,
                    BorderBrush = isChecked ? (Brush)FindResource("Lumina.Brush.Accent") : (Brush)FindResource("Lumina.Brush.Border"),
                    Child = isChecked
                        ? new Wpf.Ui.Controls.SymbolIcon { Symbol = Wpf.Ui.Controls.SymbolRegular.Checkmark12, FontSize = 10, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
                        : null,
                };
                row.Children.Add(box);
                row.Children.Add(new TextBlock { Text = label, FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)FindResource("Lumina.Brush.Text") });
                var mi = new MenuItem { Header = row, StaysOpenOnClick = true };
                mi.Click += (_, _) => { onToggle(); RebuildMenu(); };
                return mi;
            }

            menu.Items.Add(MakeCheckRow("All qualities", _torrentQualities.Count == 0, () =>
            {
                _torrentQualities.Clear();
                ApplyTorrentFilters();
            }));

            var present = _torrentResults.Select(r => r.Stream.QualityBucket).Distinct()
                .OrderBy(b => Array.IndexOf(TorrentAddonStream.QualityOrder, b)).ThenBy(b => b).ToList();
            if (present.Count > 0)
            {
                menu.Items.Add(new Separator());
                foreach (var q in present)
                {
                    var qVal = q;
                    menu.Items.Add(MakeCheckRow(qVal, _torrentQualities.Contains(qVal), () =>
                    {
                        if (!_torrentQualities.Add(qVal)) _torrentQualities.Remove(qVal);
                        ApplyTorrentFilters();
                    }));
                }
            }
        }

        RebuildMenu();
        menu.PlacementTarget = TorrentSortMenuBtn;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    void OnTorrentRowPlayClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not TorrentRowVm row) return;
        e.Handled = true;
        TorrentResultsList.SelectedItem = row;
        if (row.IsPlaying)
        {
            CancelTorrentOperation(deleteFiles: true);
            row.IsPlaying = false;
            return;
        }
        if (_torrentOp != TorrentOp.None) return;
        ClearPlayingRows();
        row.PlayStatus = "Connecting...";
        row.IsPlaying = true;
        _ = PlayTorrentAsync(row.Stream.Magnet, null, row.Stream.FileIndex, row);
    }

    async Task PauseRowAsync(TorrentRowVm row, string id)
    {
        try
        {
            var st = await TorrentDownloadManager.Shared.PauseAsync(id, row.Release);
            if (st != null && TorrentDownloadManager.IsDownloadStatus(st))
            {
                row.Status = st.Done ? "Completed" : "Paused";
                row.ProgressPct = st.TotalBytes > 0 ? (int)Math.Clamp(100.0 * st.ProgressBytes / st.TotalBytes, 0, 100) : row.ProgressPct;
                if (string.Equals(_downloadId, id, StringComparison.OrdinalIgnoreCase) && _torrentOp == TorrentOp.Download)
                {
                    _torrentOp = TorrentOp.None;
                    var cts = _torrentOpCts;
                    _torrentOpCts = null;
                    try { cts?.Dispose(); } catch { }
                    UpdateTorrentActionButtons();
                }
                SetTorrentStatus(st.Done ? $"Download complete: {row.Release}" : $"Paused: {row.Release}");
                UpdateEpisodeStatuses();
            }
            else if (st == null)
            {
                row.Status = "Paused";
                SetTorrentStatus($"Paused: {row.Release}");
                UpdateEpisodeStatuses();
            }
        }
        catch (Exception ex) { SetTorrentStatus("Could not pause: " + ex.Message, error: true); }
    }

    async Task ResumeRowAsync(TorrentRowVm row)
    {
        TorrentDownloadManager.Shared.ClearCancelled(row.InfoHash);
        if (row.ActiveId is { } act) TorrentDownloadManager.Shared.ClearCancelled(act);
        if (row.ActiveId is { } id && TorrentService.Shared.IsRunning)
        {
            try
            {
                var st = await TorrentDownloadManager.Shared.ResumeAsync(id, row.Release);
                if (st != null && TorrentDownloadManager.IsDownloadStatus(st))
                {
                    row.ProgressPct = st.TotalBytes > 0 ? (int)Math.Clamp(100.0 * st.ProgressBytes / st.TotalBytes, 0, 100) : row.ProgressPct;
                    row.Status = st.Done ? "Completed" : "Downloading";
                    if (!st.Done)
                    {
                        _downloadId = st.Id;
                        _downloadInfoHash = row.InfoHash;
                        _downloadTitle = string.IsNullOrWhiteSpace(st.Name) ? row.Release : st.Name;
                        TorrentProgress.Value = row.ProgressPct;
                        TorrentProgress.Visibility = Visibility.Visible;
                    }
                    SetTorrentStatus(st.Done ? $"Download complete: {row.Release}" : $"Resumed: {row.Release}");
                    UpdateEpisodeStatuses();
                    return;
                }
            }
            catch (Exception ex) { SetTorrentStatus("Could not resume: " + ex.Message, error: true); return; }
        }
        // After an app restart (or if sidecar didn't have this download), re-add the magnet into the download folder.
        await DownloadTorrentRowAsync(row);
    }

    void ApplySavedStatuses()
    {
        TorrentDownloadManager.Shared.EnsureHydrated();
        foreach (var row in _torrentResults)
        {
            if (TorrentDownloadManager.Shared.IsCancelled(row.InfoHash)) continue;
            if (!TorrentDownloadManager.Shared.TryGetItem(row.InfoHash, out var item) || item == null) continue;
            row.ActiveId = item.Id;
            row.Status = NormalizeStateLabel(item.State, item.IsCompleted);
            row.ProgressPct = item.ProgressPct;
        }
    }

    static string NormalizeStateLabel(string? state, bool done) => state?.ToLowerInvariant() switch
    {
        "paused" => done ? "Completed" : "Paused",
        "seeding" => "Seeding",
        "completed" => "Completed",
        "downloading" or "initializing" or "live" => done ? "Completed" : "Downloading",
        "queued" => "Queued",
        "error" => "Error",
        _ => done ? "Completed" : "",
    };

    async void OnTorrentRowDownloadClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not TorrentRowVm row) return;
        e.Handled = true;
        TorrentResultsList.SelectedItem = row;
        if (row.Status is "Downloading" or "Queued" && row.ActiveId is { } pauseId)
        {
            await PauseRowAsync(row, pauseId);
            return;
        }
        if (row.Status == "Paused")
        {
            await ResumeRowAsync(row);
            return;
        }
        if (row.Status is "Completed" or "Seeding") return;
        if (_addingHashes.Contains(row.InfoHash)) return;
        _ = DownloadTorrentRowAsync(row);
    }

    void OnTorrentRowFolderClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        try
        {
            var dir = TorrentService.Shared.DownloadFolder;
            if ((sender as FrameworkElement)?.DataContext is TorrentRowVm row)
            {
                var saved = TorrentDownloadStore.Load().FirstOrDefault(r => string.Equals(r.Id, row.ActiveId ?? row.InfoHash, StringComparison.OrdinalIgnoreCase));
                if (saved != null && !string.IsNullOrWhiteSpace(saved.SaveFolder) && Directory.Exists(saved.SaveFolder))
                    dir = saved.SaveFolder;
                else if (BuildCurrentDownloadSubDir() is { } sub)
                {
                    var candidate = Path.Combine(dir, sub.Replace('/', Path.DirectorySeparatorChar));
                    if (Directory.Exists(candidate)) dir = candidate;
                }
            }
            Directory.CreateDirectory(dir);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
        }
        catch (Exception ex) { SetTorrentStatus("Could not open folder: " + ex.Message, error: true); }
    }

    string? BuildCurrentDownloadSubDir()
    {
        var item = _detail?.Item ?? _seedItem;
        if (item == null) return null;
        int? season = null;
        if (item.IsShow)
        {
            var ep = ReadEpisodeBoxes();
            season = ep.Ok ? ep.Season : _selectedSeason;
        }
        return TorrentDownloadFolders.BuildSubDir(item.Kind, item.Title, season);
    }

    void OnTorrentRowMoreClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.DataContext is not TorrentRowVm row) return;
        e.Handled = true;
        TorrentResultsList.SelectedItem = row;

        var menu = new ContextMenu { MinWidth = 190 };
        var play = new MenuItem { Header = row.IsPlaying ? "Cancel playback" : "Play stream" };
        play.Click += (_, _) =>
        {
            if (row.IsPlaying) { CancelTorrentOperation(deleteFiles: true); row.IsPlaying = false; }
            else if (_torrentOp == TorrentOp.None) { ClearPlayingRows(); row.PlayStatus = "Connecting..."; row.IsPlaying = true; _ = PlayTorrentAsync(row.Stream.Magnet, null, row.Stream.FileIndex, row); }
        };
        menu.Items.Add(play);

        if (row.Status == "Downloading" && row.ActiveId is { } pauseId)
        {
            var pause = new MenuItem { Header = "Pause" };
            pause.Click += (_, _) => _ = PauseRowAsync(row, pauseId);
            menu.Items.Add(pause);
        }
        else if (row.Status == "Paused")
        {
            var resume = new MenuItem { Header = "Resume" };
            resume.Click += (_, _) => _ = ResumeRowAsync(row);
            menu.Items.Add(resume);
        }
        else if (row.Status is not ("Completed" or "Seeding"))
        {
            var dl = new MenuItem { Header = "Download", IsEnabled = !_addingHashes.Contains(row.InfoHash) };
            dl.Click += (_, _) => _ = DownloadTorrentRowAsync(row);
            menu.Items.Add(dl);
        }

        var copy = new MenuItem { Header = "Copy magnet link" };
        copy.Click += (_, _) =>
        {
            try { Clipboard.SetText(row.Stream.Magnet); SetTorrentStatus("Magnet link copied."); }
            catch { SetTorrentStatus("Could not copy magnet link.", error: true); }
        };
        menu.Items.Add(copy);

        var openFolder = new MenuItem { Header = "Open downloads folder" };
        openFolder.Click += (_, _) => OnTorrentRowFolderClick(btn, new RoutedEventArgs());
        menu.Items.Add(openFolder);

        menu.Items.Add(new Separator());
        var remove = new MenuItem { Header = "Remove" };
        remove.Click += (_, _) => _ = RemoveTorrentRowAsync(row, deleteFiles: false);
        menu.Items.Add(remove);

        if (row.ActiveId != null || row.Status is "Completed" or "Seeding" or "Paused" or "Downloading")
        {
            var removeFiles = new MenuItem { Header = "Remove & delete files" };
            removeFiles.Click += (_, _) => _ = RemoveTorrentRowAsync(row, deleteFiles: true);
            menu.Items.Add(removeFiles);
        }

        menu.PlacementTarget = btn;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    async Task RemoveTorrentRowAsync(TorrentRowVm row, bool deleteFiles)
    {
        if (row.ActiveId is { } activeId)
        {
            if (_downloadId == activeId)
                CancelTorrentOperation(deleteFiles);
            else
                await TorrentDownloadManager.Shared.RemoveAsync(activeId, row.InfoHash, deleteFiles);
            row.ActiveId = null;
        }
        else
        {
            await TorrentDownloadManager.Shared.RemoveAsync(row.InfoHash, row.InfoHash, deleteFiles);
        }
        _torrentResults.Remove(row);
        ApplyTorrentFilters();
        UpdateEpisodeStatuses();
        SetTorrentStatus(deleteFiles ? "Removed torrent and deleted files." : "Removed from list.");
    }

    void OnTorrentResultsSelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateTorrentActionButtons();

    void ApplyTorrentFilters()
    {
        IEnumerable<TorrentRowVm> q = _torrentResults;
        if (_torrentHideDead) q = q.Where(r => !r.IsDead);
        if (_torrentQualities.Count > 0) q = q.Where(r => _torrentQualities.Contains(r.Stream.QualityBucket));
        if (_torrentFilterText.Length > 0 && !TryParseCustomEpisode(_torrentFilterText, out _, out _))
        {
            var term = _torrentFilterText;
            q = q.Where(r => r.Release.Contains(term, StringComparison.OrdinalIgnoreCase)
                || r.DetailLine.Contains(term, StringComparison.OrdinalIgnoreCase));
        }

        var prevHash = (TorrentResultsList.SelectedItem as TorrentRowVm)?.InfoHash;
        var list = SortTorrentList(q).ToList();
        _torrentVisible = list;
        TorrentResultsList.ItemsSource = list;
        int sel = list.Count == 0 ? -1 : prevHash != null ? Math.Max(0, list.FindIndex(r => r.InfoHash == prevHash)) : 0;
        TorrentResultsList.SelectedIndex = sel;
        TorrentNoMatch.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        TorrentResultsHeader.Text = $"Results: {_torrentResults.Count}";
        TorrentResultsHeader.Visibility = _torrentResults.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        TorrentFilterSummary.Text = list.Count == _torrentResults.Count ? "" : $"Showing {list.Count} of {_torrentResults.Count}";
        UpdateTorrentFilterUi();
        UpdateTorrentActionButtons();
    }

    IEnumerable<TorrentRowVm> SortTorrentList(IEnumerable<TorrentRowVm> src)
    {
        return _torrentSortKey switch
        {
            "size" => OrderByKnown(src, r => r.Stream.SizeBytes),
            _ => OrderByKnown(src, r => (long?)r.Stream.Seeders),
        };
    }

    /// <summary>Sorts the torrents that have the value; torrents without it stay after them in addon order.</summary>
    IEnumerable<TorrentRowVm> OrderByKnown(IEnumerable<TorrentRowVm> src, Func<TorrentRowVm, long?> key)
    {
        var items = src.ToList();
        var known = items.Where(r => key(r).HasValue).ToList();
        var unknown = items.Where(r => !key(r).HasValue).ToList();
        IEnumerable<TorrentRowVm> ordered = _torrentSortDesc
            ? known.OrderByDescending(r => key(r)!.Value).ThenByDescending(r => r.Stream.Seeders ?? -1).ThenByDescending(r => r.Stream.SizeBytes ?? -1)
            : known.OrderBy(r => key(r)!.Value).ThenByDescending(r => r.Stream.Seeders ?? -1).ThenByDescending(r => r.Stream.SizeBytes ?? -1);
        return ordered.Concat(unknown);
    }

    void UpdateTorrentFilterUi()
    {
        bool bySize = _torrentSortKey == "size";
        bool bySeeds = !bySize;
        var arrow = _torrentSortDesc ? " ↑" : " ↓";
        TorrentColSizeLabel.Text = bySize ? "Size" + arrow : "Size";
        TorrentColSeedsLabel.Text = bySeeds ? "Seeds" + arrow : "Seeds";
        TorrentColSizeLabel.SetResourceReference(TextBlock.ForegroundProperty, bySize ? "Lumina.Brush.Text" : "Lumina.Brush.TextMuted");
        TorrentColSeedsLabel.SetResourceReference(TextBlock.ForegroundProperty, bySeeds ? "Lumina.Brush.Text" : "Lumina.Brush.TextMuted");
        TorrentQualityBtnLabel.Text = _torrentQualities.Count switch
        {
            0 => "Quality",
            1 => _torrentQualities.First(),
            _ => $"Quality ({_torrentQualities.Count})",
        };
        TorrentFilterNote.Text = "";
        TorrentFilterNote.Visibility = Visibility.Collapsed;
    }

    // ---------- List: mouse wheel, keyboard row navigation, D-pad rows ----------

    void OnTorrentResultsKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        // Let row action buttons (Download / Pause / Resume / More) handle Enter normally.
        if (e.OriginalSource is ButtonBase || Keyboard.FocusedElement is ButtonBase) return;
        if (_torrentOp == TorrentOp.None && TorrentResultsList.SelectedItem is TorrentRowVm row)
        {
            e.Handled = true;
            ClearPlayingRows();
            row.PlayStatus = "Connecting...";
            row.IsPlaying = true;
            _ = PlayTorrentAsync(row.Stream.Magnet, null, row.Stream.FileIndex, row);
        }
    }

    /// <summary>Keeps the selected torrent row inside the fixed-height results list (the list scrolls itself, not the page).</summary>
    void ScrollResultIntoView(ListBoxItem lbi)
    {
        if (FindDescendant<ScrollViewer>(TorrentResultsList) is not { } sv || sv.ScrollableHeight <= 0) return;
        try
        {
            double cur = sv.VerticalOffset;
            double tgt = SmoothScroll.TargetOffset(sv);
            double rem = tgt - cur;
            double top = lbi.TranslatePoint(new Point(0, 0), sv).Y - 8 - rem;
            double bottom = top + lbi.ActualHeight + 16;
            if (bottom > sv.ViewportHeight) SmoothScroll.To(sv, tgt + (bottom - sv.ViewportHeight), horizontal: false, speed: 15.0);
            else if (top < 0) SmoothScroll.To(sv, tgt + top, horizontal: false, speed: 15.0);
        }
        catch { }
    }

    bool HandleTorrentPanelNav(Key key, UIElement focused)
    {
        // Text boxes keep Left and Right for the caret. Moving right at the end of Season jumps to Episode,
        // and moving left at the start of Episode goes back to Season.
        if (focused is TextBox tb)
        {
            if (key is Key.Left or Key.Right)
            {
                if (tb == TorrentSeasonBox)
                {
                    if (key == Key.Right && tb.CaretIndex >= tb.Text.Length) { FocusEpisodeBox(TorrentEpisodeBox); return true; }
                    return false;
                }
                if (tb == TorrentEpisodeBox)
                {
                    if (key == Key.Left && tb.CaretIndex <= 0) { FocusEpisodeBox(TorrentSeasonBox); return true; }
                    return false;
                }
                if (tb == TorrentMagnetBox) return false;
            }
        }

        var rows = new List<List<FrameworkElement>>();
        bool resultsOpen = TorrentResultsHost.Visibility == Visibility.Visible && _torrentVisible.Count > 0;
        int listAfterRow = -1;
        List<FrameworkElement>? actionsRow = null;
        if (_torrentTabAddon)
        {
            var headerRow = new List<FrameworkElement> { TorrentMagnetDialogBtn, TorrentAddonSettingsBtn, TorrentCloseBtn };
            rows.Add(headerRow);

            var searchRow = new List<FrameworkElement>();
            if (TorrentEpisodeRow.Visibility == Visibility.Visible) { searchRow.Add(TorrentSeasonBox); searchRow.Add(TorrentEpisodeBox); }
            searchRow.Add(TorrentSearchBtn);
            searchRow.Add(TorrentFilterBox);
            if (TorrentSortMenuBtn.Visibility == Visibility.Visible && TorrentSortMenuBtn.IsEnabled)
                searchRow.Add(TorrentSortMenuBtn);
            rows.Add(searchRow);

            if (resultsOpen)
            {
                rows.Add(new List<FrameworkElement> { TorrentColSizeBtn, TorrentColSeedsBtn });
                listAfterRow = rows.Count - 1;
                actionsRow = new List<FrameworkElement> { TorrentPlaySelectedBtn, TorrentDownloadSelectedBtn };
                rows.Add(actionsRow);
            }
        }
        else
        {
            rows.Add(new List<FrameworkElement> { TorrentMagnetBox });
            rows.Add(new List<FrameworkElement> { TorrentPlayMagnetBtn, TorrentDownloadMagnetBtn, TorrentChooseFileBtn });
        }

        bool InList = TorrentResultsList.IsKeyboardFocusWithin;
        int row = -1, col = -1;
        if (!InList)
        {
            for (int r = 0; r < rows.Count && row < 0; r++)
                for (int c = 0; c < rows[r].Count; c++)
                    if (rows[r][c].IsKeyboardFocusWithin || ReferenceEquals(rows[r][c], focused)) { row = r; col = c; break; }
            if (row < 0) return false;
        }

        bool MoveTo(FrameworkElement el)
        {
            el.Focus();
            Keyboard.Focus(el);
            if (!ReferenceEquals(el, TorrentBtn)) _torrentLastRowElement = el;
            ScrollTargetIntoView(el);
            return true;
        }

        bool FocusResult(int index)
        {
            if (!resultsOpen) return true;
            index = Math.Clamp(index, 0, TorrentResultsList.Items.Count - 1);
            TorrentResultsList.SelectedIndex = index;
            TorrentResultsList.UpdateLayout();
            if (TorrentResultsList.ItemContainerGenerator.ContainerFromIndex(index) is ListBoxItem lbi)
            {
                lbi.IsSelected = true;
                lbi.Focus();
                Keyboard.Focus(lbi);
                ScrollResultIntoView(lbi);
            }
            ScrollTargetIntoView(TorrentResultsList);
            return true;
        }

        if (InList)
        {
            int cur = Math.Max(0, TorrentResultsList.SelectedIndex);
            int last = TorrentResultsList.Items.Count - 1;
            switch (key)
            {
                case Key.Up:
                    if (cur <= 0) return MoveTo(TorrentColSeedsBtn);
                    return FocusResult(cur - 1);
                case Key.Down:
                    if (cur >= last) return MoveTo(actionsRow != null ? actionsRow[0] : TorrentPlaySelectedBtn);
                    return FocusResult(cur + 1);
                case Key.Left:
                    return true;
                case Key.Right:
                    return true;
            }
            return true;
        }

        switch (key)
        {
            case Key.Left:
                if (col > 0) return MoveTo(rows[row][col - 1]);
                return true;
            case Key.Right:
                if (col < rows[row].Count - 1) return MoveTo(rows[row][col + 1]);
                return true;
            case Key.Up:
                if (row <= 0) return true; // Keep focus trapped cleanly inside the modal dialog.
                if (listAfterRow >= 0 && row == listAfterRow + 1)
                    return FocusResult(TorrentResultsList.SelectedIndex >= 0 ? TorrentResultsList.SelectedIndex : 0);
                {
                    var prev = rows[row - 1];
                    return MoveTo(prev[Math.Min(col, prev.Count - 1)]);
                }
            case Key.Down:
                if (listAfterRow >= 0 && row == listAfterRow)
                    return FocusResult(TorrentResultsList.SelectedIndex >= 0 ? TorrentResultsList.SelectedIndex : 0);
                if (row >= rows.Count - 1) return true;
                {
                    var next = rows[row + 1];
                    return MoveTo(next[Math.Min(col, next.Count - 1)]);
                }
        }
        return true;
    }

    // ---------- Magnet and file actions ----------

    void OnTorrentMagnetDialogClick(object sender, RoutedEventArgs e)
    {
        var owner = Window.GetWindow(this);
        var dlg = new Window
        {
            Title = "Magnet or .torrent file",
            Owner = owner,
            Width = 540,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
        };

        var card = new Border
        {
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(24, 22, 24, 22),
            Background = (Brush)FindResource("Lumina.Brush.Surface"),
            BorderBrush = (Brush)FindResource("Lumina.Brush.Border"),
            BorderThickness = new Thickness(1),
        };
        var root = new StackPanel();
        card.Child = root;
        dlg.Content = card;

        // Header
        var header = new Grid { Margin = new Thickness(0, 0, 0, 14) };
        var titleStack = new StackPanel();
        titleStack.Children.Add(new TextBlock
        {
            Text = "Magnet or .torrent file",
            FontSize = 17,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("Lumina.Brush.Text"),
        });
        titleStack.Children.Add(new TextBlock
        {
            Text = "Paste a magnet link or choose a .torrent file to stream or download.",
            FontSize = 12.5,
            Margin = new Thickness(0, 3, 0, 0),
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)FindResource("Lumina.Brush.TextMuted"),
        });
        header.Children.Add(titleStack);
        var closeBtn = new Button
        {
            Style = (Style)FindResource("Lumina.Btn.Icon"),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Content = new Wpf.Ui.Controls.SymbolIcon { Symbol = Wpf.Ui.Controls.SymbolRegular.Dismiss20, FontSize = 15 },
        };
        closeBtn.Click += (_, _) => dlg.Close();
        header.Children.Add(closeBtn);
        root.Children.Add(header);

        // Input box
        var input = new TextBox
        {
            Style = (Style)FindResource("Lumina.Input"),
            Tag = "Paste a magnet link here (magnet:?xt=urn:btih:...)",
            Text = TorrentMagnetBox.Text,
        };
        root.Children.Add(input);

        var errText = new TextBlock
        {
            FontSize = 12,
            Margin = new Thickness(2, 8, 0, 0),
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)FindResource("Lumina.Brush.Danger"),
            Visibility = Visibility.Collapsed,
        };
        root.Children.Add(errText);

        // Actions
        var btnRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 16, 0, 0) };
        var playBtn = new Button { Height = 40, Padding = new Thickness(20, 0, 20, 0), Style = (Style)FindResource("Lumina.Btn.Primary"), Content = "Play" };
        var dlBtn = new Button { Height = 40, Padding = new Thickness(18, 0, 18, 0), Margin = new Thickness(8, 0, 0, 0), Style = (Style)FindResource("Lumina.Btn.Secondary"), Content = "Download" };
        var fileBtn = new Button { Height = 40, Padding = new Thickness(14, 0, 14, 0), Margin = new Thickness(6, 0, 0, 0), Style = (Style)FindResource("Lumina.Btn.Link"), Content = "Choose .torrent file" };

        fileBtn.Click += (_, _) =>
        {
            var fd = new Microsoft.Win32.OpenFileDialog { Filter = "Torrent files|*.torrent", Multiselect = false, Title = "Choose a .torrent file" };
            if (fd.ShowDialog(dlg) == true) { input.Text = fd.FileName; errText.Visibility = Visibility.Collapsed; }
        };

        playBtn.Click += (_, _) =>
        {
            if (!TryReadMagnetInput(input.Text.Trim(), out var magnet, out var bytes, out var error))
            {
                errText.Text = error ?? "Invalid input.";
                errText.Visibility = Visibility.Visible;
                return;
            }
            TorrentMagnetBox.Text = input.Text.Trim();
            dlg.Close();
            _ = PlayTorrentAsync(magnet, bytes, null);
        };

        dlBtn.Click += (_, _) =>
        {
            if (!TryReadMagnetInput(input.Text.Trim(), out var magnet, out var bytes, out var error))
            {
                errText.Text = error ?? "Invalid input.";
                errText.Visibility = Visibility.Visible;
                return;
            }
            TorrentMagnetBox.Text = input.Text.Trim();
            dlg.Close();
            _ = DownloadTorrentAsync(magnet, bytes);
        };

        btnRow.Children.Add(playBtn);
        btnRow.Children.Add(dlBtn);
        btnRow.Children.Add(fileBtn);
        root.Children.Add(btnRow);

        dlg.PreviewKeyDown += (_, ke) => { if (ke.Key == Key.Escape) { dlg.Close(); ke.Handled = true; } };
        dlg.Loaded += (_, _) => input.Focus();
        dlg.ShowDialog();
    }

    async void OnTorrentPlayMagnetClick(object sender, RoutedEventArgs e)
    {
        if (_torrentOp == TorrentOp.Play) { CancelTorrentOperation(true); return; }
        var source = TorrentMagnetBox.Text.Trim();
        if (!TryReadMagnetInput(source, out var magnet, out var bytes, out var error))
        {
            SetTorrentStatus(error!);
            return;
        }
        await PlayTorrentAsync(magnet, bytes, null);
    }

    async void OnTorrentDownloadMagnetClick(object sender, RoutedEventArgs e)
    {
        if (_torrentOp == TorrentOp.Download) { CancelTorrentOperation(true); return; }
        var source = TorrentMagnetBox.Text.Trim();
        if (!TryReadMagnetInput(source, out var magnet, out var bytes, out var error))
        {
            SetTorrentStatus(error!);
            return;
        }
        await DownloadTorrentAsync(magnet, bytes);
    }

    async void OnTorrentPlaySelectedClick(object sender, RoutedEventArgs e)
    {
        if (_torrentOp == TorrentOp.Play) { CancelTorrentOperation(true); return; }
        if (TorrentResultsList.SelectedItem is not TorrentRowVm row)
        {
            if (_torrentOp == TorrentOp.None) SetTorrentStatus("Pick a torrent from the list first.", error: true);
            return;
        }
        ClearPlayingRows();
        row.PlayStatus = "Connecting...";
        row.IsPlaying = true;
        await PlayTorrentAsync(row.Stream.Magnet, null, row.Stream.FileIndex, row);
    }

    async void OnTorrentDownloadSelectedClick(object sender, RoutedEventArgs e)
    {
        if (TorrentResultsList.SelectedItem is not TorrentRowVm row)
        {
            SetTorrentStatus("Pick a torrent from the list first.", error: true);
            return;
        }
        if (row.Status is "Downloading" or "Queued" && row.ActiveId is { } pauseId)
        {
            await PauseRowAsync(row, pauseId);
            return;
        }
        if (row.Status == "Paused")
        {
            await ResumeRowAsync(row);
            return;
        }
        if (row.Status is "Completed" or "Seeding") return;
        if (_addingHashes.Contains(row.InfoHash)) return;
        await DownloadTorrentRowAsync(row);
    }

    Task DownloadTorrentRowAsync(TorrentRowVm row)
    {
        _downloadInfoHash = row.InfoHash;
        row.Status = "Queued";
        row.ProgressPct = 0;
        return DownloadTorrentAsync(row.Stream.Magnet, null, row);
    }

    void OnTorrentPickFileClick(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "Torrent files|*.torrent", Multiselect = false, Title = "Choose a .torrent file" };
        if (dlg.ShowDialog() == true)
        {
            TorrentMagnetBox.Text = dlg.FileName;
            SetTorrentStatus("File ready. Press Play to stream the largest video, or Download to save everything.");
        }
    }

    static bool TryReadMagnetInput(string source, out string? magnet, out byte[]? bytes, out string? error)
    {
        magnet = null;
        bytes = null;
        error = null;
        if (source.Length == 0)
        {
            error = "Paste a magnet link or choose a .torrent file first.";
            return false;
        }
        if (source.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase))
        {
            magnet = source;
            return true;
        }
        if (source.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                if (!File.Exists(source)) { error = "That .torrent file does not exist."; return false; }
                bytes = File.ReadAllBytes(source);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                error = "Could not read that .torrent file: " + ex.Message;
                return false;
            }
        }
        error = "Enter a magnet link (it starts with magnet:) or choose a .torrent file.";
        return false;
    }

    string StreamTitle(string torrentName)
    {
        var item = _detail?.Item ?? _seedItem;
        var title = item == null ? torrentName : item.Title;
        if (item?.IsShow == true)
        {
            var ep = ReadEpisodeBoxes();
            if (ep.Ok) title += $"  S{ep.Season:00}E{ep.Episode:00}";
        }
        return title;
    }

    void ClearPlayingRows()
    {
        foreach (var r in _torrentResults)
            r.IsPlaying = false;
    }

    public void NotifyTorrentPlaybackStopped()
    {
        if (_torrentOp == TorrentOp.Play) return;
        ClearPlayingRows();
        if (TorrentStatusText.Text.StartsWith("Playing.", StringComparison.Ordinal))
            SetTorrentStatus("");
        UpdateTorrentActionButtons();
    }

    async Task PlayTorrentAsync(string? magnet, byte[]? torrentBytes, int? fileIndex, TorrentRowVm? row = null)
    {
        if (_torrentOp != TorrentOp.None) return;
        _torrentOp = TorrentOp.Play;
        var cts = new CancellationTokenSource();
        _torrentOpCts = cts;
        UpdateTorrentActionButtons();
        SetTorrentStatus("Finding peers and the video file. Press Cancel to stop. This can take up to 90 seconds...", busy: true);
        try
        {
            TorrentAddResult res;
            try { res = await TorrentService.Shared.AddAsync(magnet, torrentBytes, "stream", fileIndex, cts.Token); }
            catch (OperationCanceledException)
            {
                if (ReferenceEquals(_torrentOpCts, cts))
                {
                    _torrentOp = TorrentOp.None;
                    _torrentOpCts = null;
                    try { cts.Dispose(); } catch { }
                    ClearPlayingRows();
                    UpdateTorrentActionButtons();
                    SetTorrentStatus("Play cancelled.");
                }
                return;
            }
            if (cts.IsCancellationRequested || !ReferenceEquals(_torrentOpCts, cts))
            {
                try { await TorrentService.Shared.RemoveAsync(res.Id, deleteFiles: true, mode: "stream"); } catch { }
                if (ReferenceEquals(_torrentOpCts, cts))
                {
                    _torrentOp = TorrentOp.None;
                    _torrentOpCts = null;
                    try { cts.Dispose(); } catch { }
                    ClearPlayingRows();
                    UpdateTorrentActionButtons();
                    SetTorrentStatus("Play cancelled.");
                }
                return;
            }
            if (res.Selected == null)
            {
                _torrentOp = TorrentOp.None;
                _torrentOpCts = null;
                try { cts.Dispose(); } catch { }
                ClearPlayingRows();
                UpdateTorrentActionButtons();
                SetTorrentStatus("This torrent has no playable file.", error: true);
                return;
            }
            var url = TorrentService.Shared.StreamUrl(res.Id, res.Selected.Value);
            var item = _detail?.Item ?? _seedItem;
            int? epSeason = null, epNumber = null;
            if (item?.IsShow == true)
            {
                var ep = ReadEpisodeBoxes();
                if (ep.Ok) { epSeason = ep.Season; epNumber = ep.Episode; }
            }
            var req = TorrentSubtitleHints.Build(
                url,
                StreamTitle(res.Name),
                res,
                item?.Kind,
                item?.Title,
                item?.Year,
                epSeason,
                epNumber) with
            {
                TorrentRef = magnet,
                FileIndex = res.Selected.Value,
                PosterPath =
                    (!string.IsNullOrWhiteSpace(item?.BackdropUrl) ? DiscoverImageCache.Default.TryGetExisting(item.BackdropUrl) : null)
                    ?? (!string.IsNullOrWhiteSpace(item?.PosterUrl) ? DiscoverImageCache.Default.TryGetExisting(item.PosterUrl) : null)
                    ?? (!string.IsNullOrWhiteSpace(item?.LocalPosterPath) && File.Exists(item.LocalPosterPath) ? item.LocalPosterPath : null),
            };
            // Reset first: the window calls CancelAll() before it starts playback.
            _torrentOp = TorrentOp.None;
            _torrentOpCts = null;
            try { cts.Dispose(); } catch { }
            if (row != null)
            {
                row.PlayStatus = "Playing";
                row.IsPlaying = true;
            }
            UpdateTorrentActionButtons();
            SetTorrentStatus("Playing. The torrent keeps buffering while the player stays open.");
            PlayTorrentStreamRequested?.Invoke(req);
        }
        catch (Exception ex)
        {
            if (ReferenceEquals(_torrentOpCts, cts))
            {
                _torrentOp = TorrentOp.None;
                _torrentOpCts = null;
                try { cts.Dispose(); } catch { }
            }
            ClearPlayingRows();
            UpdateTorrentActionButtons();
            SetTorrentStatus("Torrent failed: " + ex.Message, error: true);
        }
    }

    bool EnsureTorrentDownloadFolder()
    {
        if (AppSettings.Bool("torrent.folderChosen") || !string.IsNullOrWhiteSpace(AppSettings.Get("torrent.downloadFolder")))
            return true;
        var dlg = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "Choose where to save downloaded movies and shows",
            InitialDirectory = TorrentService.Shared.DownloadFolder,
        };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true || string.IsNullOrWhiteSpace(dlg.FolderName))
            return false;
        AppSettings.Set("torrent.downloadFolder", dlg.FolderName);
        AppSettings.Set("torrent.folderChosen", "true");
        return true;
    }

    async Task DownloadTorrentAsync(string? magnet, byte[]? torrentBytes, TorrentRowVm? row = null)
    {
        if (!EnsureTorrentDownloadFolder())
        {
            if (row != null) { row.Status = ""; row.ProgressPct = 0; }
            return;
        }
        // Prevent double-clicking the exact same row twice, while allowing any number of different downloads to queue in parallel.
        var guardKey = row?.InfoHash ?? magnet ?? "";
        if (guardKey.Length > 0 && !_addingHashes.Add(guardKey)) return;
        if (row != null)
        {
            TorrentDownloadManager.Shared.ClearCancelled(row.InfoHash);
            if (row.ActiveId is { } act) TorrentDownloadManager.Shared.ClearCancelled(act);
        }

        var subDir = BuildCurrentDownloadSubDir();
        UpdateTorrentActionButtons();
        SetTorrentStatus(row != null ? $"Adding {row.Release} to download queue..." : "Finding peers and file details...", busy: true);
        try
        {
            TorrentAddResult res;
            try { res = await TorrentService.Shared.AddAsync(magnet, torrentBytes, "download", null, default, subDir); }
            catch (OperationCanceledException)
            {
                if (row != null) { row.Status = ""; row.ProgressPct = 0; row.ActiveId = null; }
                UpdateEpisodeStatuses();
                SetTorrentStatus("Download cancelled.");
                return;
            }
            _downloadId = res.Id;
            _downloadTitle = res.Name;
            if (row != null)
            {
                row.ActiveId = res.Id;
                row.Status = "Downloading";
                row.ProgressPct = 0;
            }
            var saveDir = !string.IsNullOrWhiteSpace(res.OutputFolder)
                ? res.OutputFolder!
                : subDir != null
                    ? Path.Combine(TorrentService.Shared.DownloadFolder, subDir.Replace('/', Path.DirectorySeparatorChar))
                    : TorrentService.Shared.DownloadFolder;
            TorrentDownloadManager.Shared.RegisterStarted(res, magnet, saveDir);
            TorrentProgress.Value = 0;
            TorrentProgress.Visibility = Visibility.Visible;
            SetTorrentStatus($"Downloading {res.Name}...", busy: true);
            UpdateEpisodeStatuses();
        }
        catch (Exception ex)
        {
            if (row != null) { row.Status = ""; row.ProgressPct = 0; row.ActiveId = null; }
            SetTorrentStatus("Download failed: " + ex.Message, error: true);
        }
        finally
        {
            if (guardKey.Length > 0) _addingHashes.Remove(guardKey);
            UpdateTorrentActionButtons();
        }
    }

    void OnManagerSnapshotChanged()
    {
        if (Visibility != Visibility.Visible && !_torrentOpen) return;

        foreach (var row in _torrentResults)
        {
            var key = row.ActiveId ?? row.InfoHash;
            if (TorrentDownloadManager.Shared.IsCancelled(key)) continue;
            if (!TorrentDownloadManager.Shared.TryGetItem(key, out var item) || item == null) continue;
            row.ActiveId = item.Id;
            row.ProgressPct = item.ProgressPct;
            row.Status = NormalizeStateLabel(item.State, item.IsCompleted);
        }

        // Update bottom status bar for the most recently started download (if any).
        var id = _downloadId;
        if (id != null && TorrentDownloadManager.Shared.TryGetItem(id, out var cur) && cur != null)
        {
            if (cur.IsCompleted)
            {
                _downloadId = null;
                _downloadInfoHash = null;
                _torrentOp = TorrentOp.None;
                var cts = _torrentOpCts;
                _torrentOpCts = null;
                try { cts?.Dispose(); } catch { }
                TorrentProgress.Value = 100;
                UpdateTorrentActionButtons();
                var savedTo = !string.IsNullOrWhiteSpace(cur.SaveFolder) ? cur.SaveFolder : TorrentService.Shared.DownloadFolder;
                SetTorrentStatus($"Download complete: {_downloadTitle}. Saved to {savedTo}");
            }
            else if (cur.IsPaused)
            {
                TorrentProgress.Value = cur.ProgressPct;
                TorrentProgress.Visibility = Visibility.Visible;
                SetTorrentStatus($"Paused: {_downloadTitle}  ·  {cur.BytesText}");
            }
            else if (cur.IsError)
            {
                TorrentProgress.Visibility = Visibility.Collapsed;
                SetTorrentStatus($"Download error: {cur.Error ?? "Unknown error"}", error: true);
            }
            else
            {
                TorrentProgress.Value = cur.ProgressPct;
                TorrentProgress.Visibility = Visibility.Visible;
                var peerInfo = cur.LivePeers > 0 ? $"  ·  {cur.LivePeers} peers" : "";
                SetTorrentStatus($"Downloading {_downloadTitle}: {cur.ProgressPct}%  ·  {cur.BytesText}  ·  {cur.DownloadSpeedText}{peerInfo}", busy: true);
            }
        }

        UpdateEpisodeStatuses();
    }

    /// <summary>Updates status badges on visible episode cards from Library and saved torrent downloads (lightweight, zero extra network calls).</summary>
    void UpdateEpisodeStatuses()
    {
        if (EpisodesList.ItemsSource is not IReadOnlyList<CatalogEpisode> eps || eps.Count == 0) return;
        var showTitle = (_detail?.Item ?? _seedItem)?.Title;
        var safeShowFolder = TorrentDownloadFolders.SanitizeFolderName(showTitle);

        // 1. Completed episodes already in Library.
        var inLib = new HashSet<(int Season, int Episode)>();
        if (_localMatch != null)
        {
            foreach (var m in _localMatch.Items)
            {
                if (m.Season is int s && m.Episode is int e && !TorrentDownloadStore.IsIncompleteFile(m.Path))
                    inLib.Add((s, e));
            }
        }

        // 2. Torrent download states matching this show.
        static int Rank(string state) => state switch
        {
            "downloading" => 4,
            "completed" => 3,
            "paused" => 2,
            "error" => 1,
            _ => 0,
        };
        var byEp = new Dictionary<(int Season, int Episode), (string State, int Pct)>();
        foreach (var rec in TorrentDownloadStore.Load())
        {
            bool belongsToShow = false;
            if (!string.IsNullOrEmpty(safeShowFolder) && !string.IsNullOrWhiteSpace(rec.SaveFolder))
            {
                if (rec.SaveFolder.Contains(safeShowFolder, StringComparison.OrdinalIgnoreCase))
                    belongsToShow = true;
            }
            if (!belongsToShow && !string.IsNullOrWhiteSpace(showTitle) && !string.IsNullOrWhiteSpace(rec.Name))
            {
                var normShow = System.Text.RegularExpressions.Regex.Replace(showTitle.ToLowerInvariant(), @"[^a-z0-9]+", "");
                var normName = System.Text.RegularExpressions.Regex.Replace(rec.Name.ToLowerInvariant(), @"[^a-z0-9]+", "");
                if (normShow.Length >= 3 && normName.StartsWith(normShow, StringComparison.Ordinal))
                    belongsToShow = true;
            }
            if (!belongsToShow) continue;

            if (!TryParseCustomEpisode(rec.Name, out var s, out var e)) continue;
            var normState = rec.State?.ToLowerInvariant() switch
            {
                "downloading" or "initializing" or "live" or "queued" => "downloading",
                "paused" => "paused",
                "completed" or "seeding" => "completed",
                "error" => "error",
                _ => "",
            };
            if (normState.Length == 0) continue;
            var pct = normState == "completed" ? 100
                : rec.TotalBytes > 0 ? (int)Math.Clamp(100.0 * rec.ProgressBytes / rec.TotalBytes, 0, 100) : 0;

            if (!byEp.TryGetValue((s, e), out var existing) || Rank(normState) > Rank(existing.State) || (normState == existing.State && pct > existing.Pct))
                byEp[(s, e)] = (normState, pct);
        }

        foreach (var ep in eps)
        {
            if (byEp.TryGetValue((ep.Season, ep.Episode), out var st))
            {
                // If already in Library, keep Downloaded unless an active download is replacing it.
                if (inLib.Contains((ep.Season, ep.Episode)) && st.State != "downloading")
                {
                    ep.DownloadState = "completed";
                    ep.DownloadProgress = 100;
                }
                else
                {
                    ep.DownloadState = st.State;
                    ep.DownloadProgress = st.Pct;
                }
            }
            else if (inLib.Contains((ep.Season, ep.Episode)))
            {
                ep.DownloadState = "completed";
                ep.DownloadProgress = 100;
            }
            else
            {
                ep.DownloadState = "";
                ep.DownloadProgress = 0;
            }
        }
    }

    static bool TryParseEpisode(string? text, out int season, out int episode)
    {
        season = 1;
        episode = 1;
        var m = System.Text.RegularExpressions.Regex.Match((text ?? "").Trim(), @"^(?:[Ss](?<s>\d{1,2})[\s._xX-]*[Ee](?<e>\d{1,3})|(?<s2>\d{1,2})[xX](?<e2>\d{1,3}))$");
        if (!m.Success) return false;
        var sGroup = m.Groups["s"].Success ? m.Groups["s"] : m.Groups["s2"];
        var eGroup = m.Groups["e"].Success ? m.Groups["e"] : m.Groups["e2"];
        if (!int.TryParse(sGroup.Value, out season) || !int.TryParse(eGroup.Value, out episode)) return false;
        return season >= 0 && episode > 0;
    }

}
