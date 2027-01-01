using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using Lumina.Library;
using Lumina.Metadata;
using Lumina.Player;
using Lumina.Settings;
using Lumina.Windows;
using Lumina.Snapshots;
using Lumina.Subtitles;
using Lumina.Sync;
using Lumina.Ui;
using Microsoft.Win32;

namespace Lumina;

/// <summary>One line on the Folders page.</summary>
/// <summary>One person on the details page: photo if there is one, otherwise initials.</summary>
public sealed class CastCard : System.ComponentModel.INotifyPropertyChanged
{
    public string Name { get; }
    public string Role { get; }
    public long PersonId { get; }
    System.Windows.Media.ImageSource? _photo;
    public System.Windows.Media.ImageSource? Photo
    {
        get => _photo;
        set
        {
            if (ReferenceEquals(_photo, value)) return;
            _photo = value;
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(Photo)));
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(InitialsShown)));
        }
    }

    public CastCard(string name, string role, System.Windows.Media.ImageSource? photo, long personId = 0)
    {
        Name = name;
        Role = role;
        _photo = photo;
        PersonId = personId;
    }

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    /// <summary>TMDB knew who this is (older stored details do not, until they are fetched again), so the card opens their page.</summary>
    public bool HasPerson => PersonId > 0;
    public string PageHint => HasPerson ? "Show their titles in your library" : "";
    public string Initials => Lumina.Library.DetailsText.Initials(Name);
    public System.Windows.Visibility InitialsShown => Photo == null ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
    public string Label => Role.Length > 0 ? $"{Name}, {Role}" : Name;
}

public record PlaylistRow(long Id, string Name, string Info, bool Smart = false)
{
    /// <summary>Smart playlists have no file list to find subtitles for; they have rules to edit instead.</summary>
    public System.Windows.Visibility PlainVisible => Smart ? System.Windows.Visibility.Collapsed : System.Windows.Visibility.Visible;
    public System.Windows.Visibility SmartVisible => Smart ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
    public string EditName => "Edit rules of " + Name;
    // Button names must differ per row for screen readers.
    public string PlayName => "Play " + Name;
    public string RenameName => "Rename " + Name;
    public string SubsName => "Find subtitles for " + Name;
    public string DeleteName => "Delete " + Name;
    public override string ToString() => Name; // what a screen reader says for the row
}

public record FolderRow(string Path, string Info, bool Locked = false)
{
    public string LockText => Locked ? "Unlock" : "Lock";
    public string LockName => Locked ? "Unlock folder" : "Lock folder";
}

public partial class MainWindow : Wpf.Ui.Controls.FluentWindow
{
    enum Page { Home, Discover, DiscoverDetails, Library, Details, Folders, Playlists, Snapshots, Tdm, Settings }

    Mpv? _mpv;
    readonly Fullscreen _fs;
    readonly Lumina.Windows.TaskbarReveal _taskbarReveal;
    readonly MouseForwarder _mouse; // kept alive for its event handlers and idle-cursor timer
    PlaybackSession? _session;

    List<LibraryEntry> _entries = new();
    LibraryEntry? _entry;
    string? _detailsKey;          // set while the details page is the screen playback returns to
    Page _page = Page.Home;
    Page _prevPage = Page.Home;   // where Back from details goes
    Page _pageBeforePlay = Page.Home;
    string _libMode = "movies";   // movies | shows | resume | unwatched | search
    string _query = "";
    string _navKey = "home";
    ScreenKeyboard? _keyboard;    // built on the first click in the search field
    bool _quietSearch;            // true while code (not the user) edits the search box
    bool _busy;
    // ---- taskbar progress and jump list ----

    readonly System.Windows.Threading.DispatcherTimer _taskbarTimer = new() { Interval = TimeSpan.FromSeconds(1) };

    void StartTaskbar()
    {
        TaskbarItemInfo = new System.Windows.Shell.TaskbarItemInfo();
        _taskbarTimer.Tick += (_, _) => UpdateTaskbar();
        _taskbarTimer.Start();
        RebuildJumpList();
    }

    static double D(string? s) => double.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : 0;

    void UpdateTaskbar()
    {
        TaskbarState st;
        try
        {
            st = _mpv is { } m && AppSettings.Bool("general.taskbar")
                ? TaskbarState.From(true, D(m.Get("time-pos")), D(m.Get("duration")), m.Get("pause") == "yes", m.Get("paused-for-cache") == "yes")
                : TaskbarState.From(false, 0, 0, false, false);
            // Test seam: lets the end-to-end tour read what we decided, since the real taskbar button cannot be read back.
            if (_mpv is { } m2) m2.Set("user-data/lumina/taskbar", st.ToString());
        }
        catch (Exception e) when (e is ObjectDisposedException or InvalidOperationException) { st = TaskbarState.From(false, 0, 0, false, false); }

        var info = TaskbarItemInfo;
        if (info == null) return;
        info.ProgressState = st.Kind switch
        {
            ProgressKind.Normal => System.Windows.Shell.TaskbarItemProgressState.Normal,
            ProgressKind.Paused => System.Windows.Shell.TaskbarItemProgressState.Paused,
            ProgressKind.Indeterminate => System.Windows.Shell.TaskbarItemProgressState.Indeterminate,
            _ => System.Windows.Shell.TaskbarItemProgressState.None,
        };
        info.ProgressValue = st.Value;
    }

    void RememberRecent(string path)
    {
        if (!AppSettings.Bool("general.jumpList")) return;
        try
        {
            var list = RecentFiles.Add(RecentFiles.Deserialize(Db.KvGet("recent_files")), path);
            Db.KvSet("recent_files", RecentFiles.Serialize(list));
            if (!path.Contains("://")) System.Windows.Shell.JumpList.AddToRecentCategory(path);
        }
        catch (Exception e) when (e is Microsoft.Data.Sqlite.SqliteException or IOException) { Lumina.Diagnostics.Log.Error("Could not remember a recent file", e); }
    }

    /// <summary>
    /// The taskbar jump list shows Windows' own "Recent" category for Lumina. Windows keeps the list; Lumina only reports each file it plays.
    /// (A custom category rebuilt on every play crashed inside the runtime's COM marshalling after a few plays, so none is built.)
    /// </summary>
    void RebuildJumpList()
    {
        try
        {
            var jl = System.Windows.Shell.JumpList.GetJumpList(Application.Current);
            if (jl == null) { jl = new System.Windows.Shell.JumpList(); System.Windows.Shell.JumpList.SetJumpList(Application.Current, jl); }
            jl.ShowRecentCategory = AppSettings.Bool("general.jumpList"); jl.ShowFrequentCategory = false;
            jl.Apply();
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or System.Runtime.InteropServices.COMException)
        { Lumina.Diagnostics.Log.Error("Could not update the jump list", e); }
    }

    // ================= top bar =================

    /// <summary>Every control the arrow keys walk along in the top bar, left to right.</summary>
    FrameworkElement[] HeaderItems => NavPills.Cast<FrameworkElement>().Concat(new FrameworkElement[] { SearchBox, MenuBtn })
        .Where(x => x.IsVisible && x.IsEnabled).ToArray();

    /// <summary>Moves the arrow keys along the top bar, one control at a time.</summary>
    void HeaderTraverse(FrameworkElement current, bool right)
    {
        var items = HeaderItems;
        var idx = Array.FindIndex(items, x => ReferenceEquals(x, current) || x.IsKeyboardFocusWithin);
        if (idx < 0) idx = 0;
        items[Math.Clamp(idx + (right ? 1 : -1), 0, items.Length - 1)].Focus();
    }

    bool _menuOpen;
    bool _menuButtonPressClosed;

    /// <summary>
    /// The menu closes on the press outside its popup, before the button under the press raises Click.
    /// When that press lands on the menu button, the press closes the menu and the Click must not open it again.
    /// </summary>
    void OnMenuButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!_menuOpen) { _menuButtonPressClosed = false; return; }
        _menuOpen = false;
        _menuButtonPressClosed = true;
        if (MenuBtn.ContextMenu is { IsOpen: true } menu) menu.IsOpen = false;
        e.Handled = true;
        // Clear after the current click cycle so a swallowed mouse click never eats a subsequent keyboard Enter.
        Dispatcher.BeginInvoke(() => _menuButtonPressClosed = false, System.Windows.Threading.DispatcherPriority.Background);
    }

    void PrepareMenuState()
    {
        // The menu has no tick boxes of its own, so the current section and the window state are said in words and the accent.
        var here = new[] { "folders", "settings" }.Contains(_navKey) ? _navKey : null;
        foreach (var mi in MenuItems)
        {
            bool current = here != null && (string?)mi.CommandParameter == here;
            mi.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty, current ? "Lumina.Brush.Accent" : "Lumina.Brush.Text");
            mi.FontWeight = current ? FontWeights.SemiBold : FontWeights.Normal;
        }
        bool full = _fs.On;
        var fsLabel = full ? "Leave full screen" : "Full screen";
        MenuFsIcon.Symbol = full ? Wpf.Ui.Controls.SymbolRegular.FullScreenMinimize24 : Wpf.Ui.Controls.SymbolRegular.FullScreenMaximize24;
        MenuFsBtn.ToolTip = null;
        System.Windows.Automation.AutomationProperties.SetName(MenuFsBtn, fsLabel);
        // Subtitles need a provider key; the row says so by going quiet rather than failing after the click.
        MenuSubtitles.IsEnabled = SubtitleSource.HasActiveKey;
    }

    /// <summary>Opens the app's hamburger menu from inside the player, anchored under the OSC menu button.</summary>
    void OpenPlayerMenu(int rightPx = 0, int bottomPx = 0)
    {
        if (MenuBtn.ContextMenu is not { } menu) return;
        if (menu.IsOpen) { menu.IsOpen = false; _menuOpen = false; return; }
        PrepareMenuState();
        // StaysOpen=false so clicking the libmpv child HWND outside the menu closes it cleanly.
        menu.StaysOpen = false;
        menu.PlacementTarget = Stage;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Custom;
        var dpi = VisualTreeHelper.GetDpi(this);
        double rightDip = rightPx > 0 ? rightPx / dpi.DpiScaleX : Stage.ActualWidth - 20;
        double topDip = bottomPx > 0 ? bottomPx / dpi.DpiScaleY + 8 : 56;
        menu.CustomPopupPlacementCallback = (popup, _, _) => new[]
        {
            new System.Windows.Controls.Primitives.CustomPopupPlacement(
                new Point(Math.Max(8, rightDip - popup.Width), topDip),
                System.Windows.Controls.Primitives.PopupPrimaryAxis.Horizontal)
        };
        _menuOpen = true;
        menu.IsOpen = true;
    }

    /// <summary>The overflow button opens the menu of the sections that do not have a pill of their own.</summary>
    void OnMenu(object sender, RoutedEventArgs e)
    {
        if (MenuBtn.ContextMenu is not { } menu) return;
        if (_menuButtonPressClosed) { _menuButtonPressClosed = false; return; }
        if (menu.IsOpen) { menu.IsOpen = false; _menuOpen = false; return; }
        PrepareMenuState();
        // It hangs below the bar and lines up with the button's right edge, clear of the window corner.
        menu.StaysOpen = true;
        menu.PlacementTarget = MenuBtn;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Custom;
        menu.CustomPopupPlacementCallback = (popup, target, _) => new[]
        {
            new System.Windows.Controls.Primitives.CustomPopupPlacement(
                new Point(target.Width - popup.Width, target.Height + 8),
                System.Windows.Controls.Primitives.PopupPrimaryAxis.Horizontal)
        };
        _menuOpen = true;
        menu.IsOpen = true;
    }

    int _menuCapIdx;

    void OnMenuOpened(object sender, RoutedEventArgs e)
    {
        _menuOpen = true;
        _menuCapIdx = 0;
        if (_availableUpdate != null) { _updateBubbleDismissed = true; UpdateMenuBubble(); }
        AddHandler(PreviewKeyDownEvent, new KeyEventHandler(OnMenuKeyClose), true);
        // The menu lives in its own popup and captures the mouse, so it receives keys the window never sees.
        if (MenuBtn.ContextMenu is { } menu)
        {
            menu.PreviewKeyDown -= OnMenuKeyClose;
            menu.PreviewKeyDown += OnMenuKeyClose;
            if (FocusMode.GetKeyboard(this))
            {
                Dispatcher.BeginInvoke(() =>
                {
                    if (!menu.IsOpen) return;
                    var first = MenuItems.FirstOrDefault(m => m.IsVisible && m.IsEnabled);
                    if (first != null) Keyboard.Focus(first);
                }, System.Windows.Threading.DispatcherPriority.Input);
            }
        }
    }

    void OnMenuClosed(object sender, RoutedEventArgs e)
    {
        RemoveHandler(PreviewKeyDownEvent, new KeyEventHandler(OnMenuKeyClose));
        if (MenuBtn.ContextMenu is { } menu) menu.PreviewKeyDown -= OnMenuKeyClose;
        _menuOpen = false;
    }

    void OnMenuKeyClose(object sender, KeyEventArgs e)
    {
        if (MenuBtn.ContextMenu is not { IsOpen: true } open) return;
        if (e.Key is Key.Escape or Key.BrowserBack)
        {
            open.IsOpen = false;
            if (FocusMode.GetKeyboard(this)) MenuBtn.Focus();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Tab) { e.Handled = true; return; }
        if (e.Key is not (Key.Up or Key.Down or Key.Left or Key.Right)) return;

        var capBtns = new[] { MenuMinBtn, MenuFsBtn, MenuCloseBtn };
        var capIdx = Array.FindIndex(capBtns, b => b.IsKeyboardFocusWithin || ReferenceEquals(b, Keyboard.FocusedElement));
        var items = MenuItems.Where(m => m.IsVisible && m.IsEnabled).ToList();

        if (capIdx >= 0)
        {
            if (e.Key == Key.Left) _menuCapIdx = Math.Max(0, capIdx - 1);
            else if (e.Key == Key.Right) _menuCapIdx = Math.Min(capBtns.Length - 1, capIdx + 1);
            else if (e.Key == Key.Down && items.Count > 0) { Keyboard.Focus(items[0]); e.Handled = true; return; }
            Keyboard.Focus(capBtns[_menuCapIdx]);
            e.Handled = true;
            return;
        }

        if (items.Count == 0) { e.Handled = true; return; }
        if (e.Key is Key.Left or Key.Right) { e.Handled = true; return; }

        var idx = items.FindIndex(m => m.IsKeyboardFocusWithin || ReferenceEquals(m, Keyboard.FocusedElement) || m.IsHighlighted);
        if (e.Key == Key.Down)
        {
            var next = idx < 0 ? 0 : Math.Min(items.Count - 1, idx + 1);
            Keyboard.Focus(items[next]);
        }
        else if (e.Key == Key.Up)
        {
            if (idx <= 0) Keyboard.Focus(capBtns[Math.Clamp(_menuCapIdx, 0, capBtns.Length - 1)]);
            else Keyboard.Focus(items[idx - 1]);
        }
        e.Handled = true;
    }

    void OnMenuCaptionClick(object sender, RoutedEventArgs e)
    {
        if (MenuBtn.ContextMenu is { IsOpen: true } menu) menu.IsOpen = false;
        if (sender is not Button { CommandParameter: string cmd }) return;
        switch (cmd)
        {
            case "min": OnMenuMinimize(sender, e); break;
            case "fs": OnMenuFullScreen(sender, e); break;
            case "close": OnMenuClose(sender, e); break;
        }
    }

    /// <summary>A menu entry behaves exactly like a pill: same page, same highlight.</summary>
    void OnMenuNav(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { CommandParameter: string key }) return;
        if (Stage.Visibility == Visibility.Visible) StopPlayback();
        Navigate(key);
    }

    // ================= window commands =================
    // The bar carries no caption buttons, so these are the window's own controls.

    void OnMenuFullScreen(object sender, RoutedEventArgs e)
    {
        if (_fs.On) _fs.Exit(); else _fs.Enter();
        if (_mpv != null) SendFullscreenState();
        UpdateTitleRow();
    }

    void OnMenuMinimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    void OnMenuRestartPc(object sender, RoutedEventArgs e) =>
        ConfirmPowerAction(MenuRestartPc, "Restart PC?", "This will restart Windows and close all open apps. Continue?", "Restart PC", "/r /t 0");

    void OnMenuShutdownPc(object sender, RoutedEventArgs e) =>
        ConfirmPowerAction(MenuShutdownPc, "Shut down PC?", "This will shut down Windows and close all open apps. Continue?", "Shut down PC", "/s /t 0");

    void ConfirmPowerAction(MenuItem item, string title, string body, string confirmLabel, string shutdownArgs)
    {
        if (!ConfirmDialog.ConfirmNo(this, title, body, confirmLabel, "Cancel"))
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (MenuBtn.ContextMenu is not { } menu) return;
                if (!menu.IsOpen) OnMenu(MenuBtn, new RoutedEventArgs());
                item.Focus();
            }, System.Windows.Threading.DispatcherPriority.Input);
            return;
        }
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("shutdown", shutdownArgs)
        {
            CreateNoWindow = true,
            UseShellExecute = false,
        });
    }

    void OnMenuClose(object sender, RoutedEventArgs e) => Close();

    /// <summary>The top bar sections, left to right, in the user's configured order (including hidden state).</summary>
    RadioButton[] AllNavPills => new[] { NavHome, NavDiscover, NavMovies, NavShows, NavResume, NavUnwatched, NavPlaylists, NavSnapshots, NavTdm };

    RadioButton[] NavPills
    {
        get
        {
            var (order, _) = HeaderLayout.Parse(Config.Raw("interface.headerTabs"));
            var map = NavRadioMap();
            return order.Select(id => map.GetValueOrDefault(id)).OfType<RadioButton>().ToArray();
        }
    }

    Dictionary<string, RadioButton> NavRadioMap() => new()
    {
        ["home"] = NavHome,
        ["discover"] = NavDiscover,
        ["movies"] = NavMovies,
        ["shows"] = NavShows,
        ["resume"] = NavResume,
        ["unwatched"] = NavUnwatched,
        ["playlists"] = NavPlaylists,
        ["snapshots"] = NavSnapshots,
        ["tdm"] = NavTdm,
    };

    Dictionary<string, FrameworkElement> NavWrapMap() => new()
    {
        ["home"] = NavHome,
        ["discover"] = NavDiscover,
        ["movies"] = NavMovies,
        ["shows"] = NavShows,
        ["resume"] = NavResume,
        ["unwatched"] = NavUnwatched,
        ["playlists"] = NavPlaylists,
        ["snapshots"] = NavSnapshots,
        ["tdm"] = NavTdmWrap,
    };

    void ArrangeNav() => ApplyHeaderLayout();

    void ApplyHeaderLayout()
    {
        var (order, hidden) = HeaderLayout.Parse(Config.Raw("interface.headerTabs"));
        var wraps = NavWrapMap();
        var pills = NavRadioMap();
        NavRow.Children.Clear();
        foreach (var id in order)
        {
            if (!wraps.TryGetValue(id, out var wrap) || !pills.TryGetValue(id, out var pill)) continue;
            bool visible = !hidden.Contains(id);
            wrap.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            pill.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            NavRow.Children.Add(wrap);
        }
        FitTopBar();
        UpdateNavPreview();
    }

    readonly Dictionary<RadioButton, string> _navLabels = new();

    /// <summary>
    /// Eight sections with names need a wide window. Below that the pills become icon only (the name stays
    /// as tooltip and for screen readers) instead of squeezing search and the menu off the bar.
    /// </summary>
    void FitTopBar()
    {
        bool room = ActualWidth >= 1340;
        Wordmark.Visibility = ActualWidth >= 1080 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var pill in NavPills)
        {
            if (!_navLabels.TryGetValue(pill, out var label))
                _navLabels[pill] = label = pill.Content as string ?? "";
            pill.Content = room ? label : "";
            if (!ReferenceEquals(pill, NavTdm))
                pill.ToolTip = room ? null : label;
            System.Windows.Automation.AutomationProperties.SetName(pill, label);
            if (pill.Tag is Wpf.Ui.Controls.SymbolIcon icon)
                icon.Margin = room ? new Thickness(0, 0, 8, 0) : new Thickness(0);
        }
        UpdateTdmBadge();
        if (_searchExpanded) SearchField.Width = ExpandedSearchWidth;
        FitBillboard();
    }

    string _lastTdmBadgeKey = "";
    static readonly System.Windows.Media.Brush TdmBadgeGreen = FreezeBrush(0xFF, 0x22, 0xC5, 0x5E);
    static readonly System.Windows.Media.Brush TdmBadgeAmber = FreezeBrush(0xFF, 0xF5, 0x9E, 0x0B);
    static readonly System.Windows.Media.Brush TdmBadgeRed = FreezeBrush(0xFF, 0xEF, 0x44, 0x44);

    static System.Windows.Media.Brush FreezeBrush(byte a, byte r, byte g, byte b)
    {
        var br = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(a, r, g, b));
        br.Freeze();
        return br;
    }

    /// <summary>Updates the compact badge attached to the TDM header tab only when queue state or text actually changes.</summary>
    void UpdateTdmBadge()
    {
        var s = Lumina.Torrent.TorrentDownloadManager.Shared.Summary;
        string text;
        string kind;
        string tip;
        if (s.HasActive)
        {
            text = s.ActiveCount > 99 ? "99+" : s.ActiveCount.ToString();
            kind = "active";
            tip = s.TotalDownloadMBps >= 0.01
                ? $"TDM · {s.ActiveCount} downloading ({s.TotalDownloadMBps:0.0} MB/s)"
                : $"TDM · {s.ActiveCount} downloading";
        }
        else if (s.HasErrors)
        {
            text = s.ErrorCount > 9 ? "!" : s.ErrorCount.ToString();
            kind = "error";
            tip = $"TDM · {s.ErrorCount} download error{(s.ErrorCount == 1 ? "" : "s")}";
        }
        else if (s.HasPaused)
        {
            text = s.PausedCount > 99 ? "99+" : s.PausedCount.ToString();
            kind = "paused";
            tip = $"TDM · {s.PausedCount} paused";
        }
        else
        {
            text = "";
            kind = "none";
            tip = "Torrent Download Manager";
        }

        var key = $"{kind}|{text}|{tip}";
        if (key == _lastTdmBadgeKey) return;
        _lastTdmBadgeKey = key;

        NavTdm.ToolTip = tip;
        if (kind == "none")
        {
            NavTdmBadge.Visibility = Visibility.Collapsed;
            return;
        }
        NavTdmBadge.Background = kind switch
        {
            "error" => TdmBadgeRed,
            "paused" => TdmBadgeAmber,
            _ => TdmBadgeGreen,
        };
        NavTdmBadgeText.Text = text;
        NavTdmBadge.Visibility = Visibility.Visible;
    }

    void FitBillboard()
    {
        if (Billboard.Visibility != Visibility.Visible || ActualHeight <= 0 || ActualWidth <= 0) return;
        var full = string.Equals(AppSettings.Get("interface.bannerHeight"), "full", StringComparison.OrdinalIgnoreCase);
        Billboard.Height = full
            ? Math.Max(420, ActualHeight)
            : Math.Clamp(Math.Min(ActualHeight * 0.75, ActualWidth * 0.48), 420, 700);
    }

    void UpdateBillboardPlayback() =>
        Billboard.SetActive(_page == Page.Home && IsActive && WindowState != WindowState.Minimized
                            && Stage.Visibility != Visibility.Visible && !_trailerFullscreen && !_introActive && Billboard.IsVisible);

    // ================= right-click menus =================

    /// <summary>The library item (entry or episode) a click or key landed on, or null.</summary>
    static object? ItemAt(DependencyObject? d)
    {
        for (; d != null; d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            if (d is FrameworkElement { DataContext: LibraryEntry or MediaItem or GenreTile { Kind: "collection" } } fe && fe is ListBoxItem or ContentPresenter or Border)
                return fe.DataContext;
        return null;
    }

    void OnContextRequest(object sender, MouseButtonEventArgs e)
    {
        if (_introActive || _introFading || Stage.Visibility == Visibility.Visible || _trailerFullscreen || e.OriginalSource is not DependencyObject src || ItemAt(src) is not { } item) return;
        ShowItemMenu(item, (FrameworkElement)src);
        e.Handled = true;
    }

    void OnContextKey(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;      // F10 arrives as a "system" key
        var menuKey = key == Key.Apps || (key == Key.F10 && Keyboard.Modifiers == ModifierKeys.Shift);
        if (!menuKey || _introActive || _introFading || Stage.Visibility == Visibility.Visible || _trailerFullscreen) return;
        if (Keyboard.FocusedElement is DependencyObject f && ItemAt(f) is { } item)
        {
            ShowItemMenu(item, (FrameworkElement)f, viaKeyboard: true);
            e.Handled = true;
        }
        else if (_page == Page.Details && _entry != null)
        {
            OnDetailsMore(DMore, new RoutedEventArgs());
            e.Handled = true;
        }
    }

    void ShowItemMenu(object item, FrameworkElement anchor, bool viaKeyboard = false)
    {
        var menu = new ContextMenu
        {
            PlacementTarget = anchor,
            Placement = viaKeyboard ? System.Windows.Controls.Primitives.PlacementMode.Bottom : System.Windows.Controls.Primitives.PlacementMode.MousePoint,
        };
        MenuItem Add(string header, Action act, bool enabled = true)
        {
            var mi = new MenuItem { Header = header, IsEnabled = enabled };
            System.Windows.Automation.AutomationProperties.SetName(mi, header);
            mi.Click += (_, _) => act();
            menu.Items.Add(mi);
            return mi;
        }
        static FrameworkElement? ItemContainer(DependencyObject? d)
        {
            for (; d != null; d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
                if (d is ListBoxItem lbi) return lbi;
            return null;
        }
        var itemTarget = ItemContainer(anchor) as IInputElement ?? (anchor == DMore ? (IInputElement)DMore : null) ?? Keyboard.FocusedElement ?? anchor as IInputElement;
        switch (item)
        {
            case LibraryEntry streamEn when streamEn.Key.StartsWith("stream:", StringComparison.Ordinal):
            {
                var cacheKey = streamEn.Key["stream:".Length..];
                if (Db.GetStreamResume(cacheKey) is { } sr)
                {
                    Add("Resume stream", () => _ = ResumeTorrentStreamAsync(sr));
                    Add("Mark as watched", () => { Db.SetStreamResumeWatched(cacheKey, true); RenderLibrary(); });
                    menu.Items.Add(new Separator());
                    Add("Remove from Resume", () => { Db.DeleteStreamResume(cacheKey); RenderLibrary(); });
                }
                break;
            }
            case LibraryEntry en:
                Add("Watch Trailer", () => _ = WatchTrailerAsync(en, itemTarget));
                Add(en.IsShow ? "Find subtitles for all episodes..." : "Find subtitles...", () => _ = FindSubtitlesFor(en.Items, en.Title), enabled: SubtitleSource.HasActiveKey);
                menu.Items.Add(PlayWithMenu(en.Next.Path, en.Next));
                Add("Refresh info", () => RematchEntry(en, askForTitle: false), enabled: !string.IsNullOrEmpty(Config.TmdbKey));
                Add("Show in Explorer", () => Reveal(en.Next.Path), Explorer.CanReveal(en.Next.Path));
                Add(en.PlayLabel, () => Play(en.Next.Path, en.Next));
                menu.Items.Add(new Separator());
                Add(en.AllWatched ? "Mark as unwatched" : "Mark as watched", () => SetWatched(en.Items, !en.AllWatched));
                Add("Edit details...", () => EditDetails(en));
                AddMoveItems(menu, en.Items, en);
                // a wrongly filed title: a show's files become films one by one; a film's whole folder becomes a show
                Add(en.IsShow ? "This is a movie, not a show" : "This is a TV show, not a movie", () => _ = SetKind(
                    en.IsShow ? en.Items.Select(i => i.Path) : en.Items.Select(i => Path.GetDirectoryName(i.Path) ?? i.Path).Distinct(StringComparer.OrdinalIgnoreCase),
                    en.IsShow ? "movie" : "show"));
                AddCollectionItems(menu, en);
                Add("Edit metadata...", () => EditMetadata(en), enabled: !string.IsNullOrEmpty(Config.TmdbKey));
                if (en.HasVersions)
                {
                    // the actions above apply to every version; these reach one file, so a wrong match or a spare copy can be dealt with alone
                    menu.Items.Add(new Separator());
                    foreach (var v in en.Items)
                    {
                        var sub = new MenuItem { Header = "Version: " + Versions.Label(v) };
                        System.Windows.Automation.AutomationProperties.SetName(sub, "Version " + Versions.Label(v));
                        void AddSub(string header, Action act, bool enabled = true)
                        {
                            var mi = new MenuItem { Header = header, IsEnabled = enabled };
                            System.Windows.Automation.AutomationProperties.SetName(mi, header);
                            mi.Click += (_, _) => act();
                            sub.Items.Add(mi);
                        }
                        AddSub("Play this version", () => Play(v.Path, v));
                        AddSub("Edit metadata for this file...", () => EditMetadata(en, new[] { v }), !string.IsNullOrEmpty(Config.TmdbKey));
                        AddSub("Show in Explorer", () => Reveal(v.Path), Explorer.CanReveal(v.Path));
                        AddSub("Hide this file...", () => HideItems(new[] { v }, Path.GetFileName(v.Path)));
                        menu.Items.Add(sub);
                    }
                    menu.Items.Add(new Separator());
                }
                Add("Delete from disk...", () => _ = DeleteEntryFromDisk(en), enabled: en.Items.Any(i => File.Exists(i.Path)));
                Add("Hide from library...", () => HideItems(en.Items, en.Title));
                break;
            case MediaItem ep:
                var owner = _entries.FirstOrDefault(x => x.Items.Any(i => i.Id == ep.Id));
                if (owner != null) Add("Watch Trailer", () => _ = WatchTrailerAsync(owner, itemTarget));
                Add("Find subtitles", () => _ = FindSubtitlesFor(new[] { ep }, ep.EpisodeTitle), enabled: SubtitleSource.HasActiveKey);
                menu.Items.Add(PlayWithMenu(ep.Path, ep));
                if (owner != null) Add("Refresh info", () => RematchEntry(owner, askForTitle: false), enabled: !string.IsNullOrEmpty(Config.TmdbKey));
                Add("Show in Explorer", () => Reveal(ep.Path), Explorer.CanReveal(ep.Path));
                Add(ep.PlayText, () => Play(ep.Path, ep));
                menu.Items.Add(new Separator());
                Add(ep.Watched ? "Mark as unwatched" : "Mark as watched", () => SetWatched(new[] { ep }, !ep.Watched));
                if (ep.Season is { } s && ep.Kind == "show")
                {
                    var season = Db.List().Where(i => i.Kind == "show" && i.TmdbId == ep.TmdbId && i.Title == ep.Title && i.Season == s).ToList();
                    Add(season.All(i => i.Watched) ? "Mark season as unwatched" : "Mark season as watched", () => SetWatched(season, !season.All(i => i.Watched)));
                }
                AddMoveItems(menu, new[] { ep }, owner);
                if (owner != null) Add("Edit details...", () => EditDetails(owner));
                if (ep.Season is not null && ep.Kind == "show")
                    Add("This file is a movie, not an episode", () => _ = SetKind(new[] { ep.Path }, "movie"));
                if (owner != null)
                    AddCollectionItems(menu, owner, $"Add {owner.Title} to a collection");   // the show page's ... button opens this menu (issue #43)
                if (owner != null)
                    Add("Delete from disk...", () => _ = DeleteEntryFromDisk(owner), enabled: owner.Items.Any(i => File.Exists(i.Path)));
                Add("Hide from library...", () => HideItems(new[] { ep }, ep.EpisodeTitle));
                break;
            case GenreTile { Kind: "collection", CollectionId: < 0 } box:
                Add("Hide this box set", () => { Db.HideBoxSet(box.CollectionId); RefreshHome(); });
                break;
            case GenreTile { Kind: "collection" } tile:
                Add("Rename collection...", () => RenameCollection(tile));
                Add("Delete collection...", () => DeleteCollection(tile));
                break;
        }
        menu.IsOpen = true;
    }

    /// <summary>Right-click a title: put it in one of your collections, a new one, or (on a collection's page) take it out (issue #16).</summary>
    void AddCollectionItems(ContextMenu menu, LibraryEntry en, string header = "Add to collection")
    {
        var all = Db.Collections();
        var add = new MenuItem { Header = header };
        System.Windows.Automation.AutomationProperties.SetName(add, header);
        foreach (var c in all.Where(c => !Collections.Contains(c, en)))
        {
            var mi = new MenuItem { Header = c.Name };
            System.Windows.Automation.AutomationProperties.SetName(mi, c.Name);
            mi.Click += (_, _) => { Db.AddToCollection(c.Id, Collections.Ref(en)); RefreshHome(); ShowGlobalToast($"Added {en.Title} to {c.Name}.", 3500); };
            add.Items.Add(mi);
        }
        if (add.Items.Count > 0) add.Items.Add(new Separator());
        var fresh = new MenuItem { Header = "New collection..." };
        System.Windows.Automation.AutomationProperties.SetName(fresh, "New collection");
        fresh.Click += (_, _) =>
        {
            var name = ConfirmDialog.Prompt(this, "New collection", $"A name for the collection {en.Title} goes into, such as Terminator or Studio Ghibli.", "Create", "Collection name");
            if (string.IsNullOrWhiteSpace(name)) return;
            var id = Db.CreateCollection(name);
            Db.AddToCollection(id, Collections.Ref(en));
            RefreshHome();
            ShowGlobalToast($"Added {en.Title} to {name.Trim()}.", 3500);
        };
        add.Items.Add(fresh);
        menu.Items.Add(add);

        if (CurrentCollection is { BoxSet: false } cur && Collections.Contains(cur, en))
        {
            var remove = new MenuItem { Header = $"Remove from {cur.Name}" };
            System.Windows.Automation.AutomationProperties.SetName(remove, $"Remove from {cur.Name}");
            remove.Click += (_, _) => { Db.RemoveFromCollection(cur.Id, Collections.Refs(en)); RefreshHome(); RenderLibrary(); };
            menu.Items.Add(remove);
        }
    }

    void RenameCollection(GenreTile tile)
    {
        var name = ConfirmDialog.Prompt(this, "Rename collection", "A new name for this collection.", "Rename", "Collection name", tile.Name);
        if (string.IsNullOrWhiteSpace(name)) return;
        try { Db.RenameCollection(tile.CollectionId, name); RefreshHome(); }
        catch (ArgumentException e) { ConfirmDialog.Tell(this, "Rename collection", e.Message); }
    }

    void DeleteCollection(GenreTile tile)
    {
        if (!ConfirmDialog.Ask(this, $"Delete {tile.Name}?", "The collection goes; the films and shows in it stay in your library.", "Delete")) return;
        Db.DeleteCollection(tile.CollectionId);
        RefreshHome();
    }

    /// <summary>
    /// Right-click, Move into show: specials (or any episodes) filed as a show of their own go into another show's season,
    /// remembered across rescans (issue #16). "Make this its own show again" undoes it.
    /// </summary>
    void AddMoveItems(ContextMenu menu, IReadOnlyList<MediaItem> items, LibraryEntry? self)
    {
        var paths = items.Select(i => i.Path).ToList();
        var targets = _entries.Where(x => x.IsShow && x != self).OrderBy(x => x.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
        if (targets.Count > 0)
        {
            var move = new MenuItem { Header = "Move into show" };
            System.Windows.Automation.AutomationProperties.SetName(move, "Move into show");
            foreach (var t in targets)
            {
                var show = new MenuItem { Header = t.Title };
                System.Windows.Automation.AutomationProperties.SetName(show, t.Title);
                var key = t.Items.GroupBy(i => (i.FileTitle, i.FileYear)).OrderByDescending(g => g.Count()).First().Key;   // the name its files share
                var seasons = t.Items.Select(i => i.Season ?? 1).Distinct().OrderBy(s => s).ToList();
                foreach (var s in seasons.Contains(0) ? seasons : seasons.Prepend(0))
                    show.Items.Add(SeasonItem(s == 0 ? "Specials" : $"Season {s}", s));
                show.Items.Add(SeasonItem($"New season {seasons.Max() + 1}", seasons.Max() + 1));
                move.Items.Add(show);

                MenuItem SeasonItem(string header, int season)
                {
                    var mi = new MenuItem { Header = header };
                    System.Windows.Automation.AutomationProperties.SetName(mi, $"{t.Title}, {header}");
                    mi.Click += (_, _) => _ = MoveInto(paths, key.FileTitle, key.FileYear, season, $"Moving into {t.Title}, {header}.");
                    return mi;
                }
            }
            menu.Items.Add(move);
        }
        if (Db.ShowOverrides() is var moved && paths.Any(moved.ContainsKey))
        {
            var undo = new MenuItem { Header = "Make this its own show again" };
            System.Windows.Automation.AutomationProperties.SetName(undo, "Make this its own show again");
            undo.Click += (_, _) => _ = MoveInto(paths.Where(moved.ContainsKey).ToList(), null, null, 0, "Filing these as they are named.");
            menu.Items.Add(undo);
        }
    }

    async Task MoveInto(IReadOnlyList<string> paths, string? title, int? year, int season, string status)
    {
        try
        {
            Db.SetShowOverride(paths, title, year, season);
            ShowGlobalToast(status, 3500);
            await Rescan();
        }
        catch (Microsoft.Data.Sqlite.SqliteException e)
        {
            Lumina.Diagnostics.Log.Error("Move into show failed", e);
            ShowGlobalToast("Could not move that: " + e.Message, 4500, FloatingToast.ToastKind.Error);
        }
    }

    void Reveal(string path)
    {
        if (!Explorer.CanReveal(path)) { ShowGlobalToast("That file is not there right now. Is its drive connected?", 4500, FloatingToast.ToastKind.Error); return; }
        Explorer.Reveal(path);
    }

    void SetWatched(IEnumerable<MediaItem> items, bool watched)
    {
        var list = items.ToList();
        Db.MarkWatched(list.Select(i => i.Id), watched);
        var rows = watched ? null : Db.LocalWatchRows().Where(r => list.Any(i => i.Id == r.Id)).ToList();
        Refresh();
        if (rows is { Count: > 0 } && Trakt.IsConnected)
            _ = Task.Run(() => Trakt.RemoveHistoryAsync(rows)).ContinueWith(t => { if (t.Result.Length > 0) Dispatcher.Invoke(() => ShowGlobalToast(t.Result, 4000)); }, TaskScheduler.Default);
    }

    /// <summary>Right-click, "This is a TV show / a movie": remembered for those files or folders and applied by a rescan.</summary>
    async Task SetKind(IEnumerable<string> paths, string kind)
    {
        try
        {
            Db.SetKind(paths.ToList(), kind);
            ShowGlobalToast(kind == "show" ? "Filing these as TV episodes." : "Filing this as a movie.", 3500);
            await Rescan();
        }
        catch (Microsoft.Data.Sqlite.SqliteException e)
        {
            Lumina.Diagnostics.Log.Error("Set kind failed", e);
            ShowGlobalToast("Could not change that: " + e.Message, 4500, FloatingToast.ToastKind.Error);
        }
    }

    /// <summary>Right-click, Edit metadata: search TMDB by hand and choose which title this movie or show is.</summary>
    async void EditMetadata(LibraryEntry en, IReadOnlyList<MediaItem>? only = null)
    {
        try
        {
            var files = only ?? en.Items;   // one version of a film can be pointed somewhere else on its own
            var first = files[0];
            var shown = en.IsShow ? en.Title : Path.GetFileName(first.Path);
            var query = first.FileYear is { } fy ? $"{first.FileTitle} {fy}" : first.FileTitle;
            var choice = MetadataPicker.Show(this, shown, en.IsShow ? "show" : "movie", query, en.TmdbId);
            if (choice == null) return;
            Db.AssignMatch(files.Select(i => i.Id), choice.Meta);
            Refresh();
            ShowGlobalToast(choice.Meta == null ? "Using the file's own information." : "Getting details for " + choice.Meta.Title, 3500);
            await Rescan();
        }
        catch (Exception e) when (e is InvalidOperationException or System.Windows.Markup.XamlParseException or IOException or Microsoft.Data.Sqlite.SqliteException)
        {
            Lumina.Diagnostics.Log.Error("Edit metadata failed", e);
            ShowGlobalToast("Could not open Edit metadata: " + e.Message, 4500, FloatingToast.ToastKind.Error);
        }
    }

    /// <summary>
    /// Right-click, Edit details: type your own title, year, summary, genres, poster and backdrop over TMDB's. They are kept when Lumina refreshes the
    /// title from TMDB, found again if the title is matched or rematched, and removed by Reset to TMDB.
    /// </summary>
    void EditDetails(LibraryEntry en)
    {
        try
        {
            var names = Collections.Refs(en);
            var r = EditDetailsForm.Show(this, en, Db.GetOverride(names));
            if (r == null) return;
            MetaOverride? saved = null;
            if (!r.Reset && r.Details is { } d)
                saved = d with
                {
                    Poster = r.PosterSource != null ? Db.SaveUserArt(r.PosterSource) : d.Poster,
                    Backdrop = r.BackdropSource != null ? Db.SaveUserArt(r.BackdropSource) : d.Backdrop,
                };
            Db.SetOverride(names, saved);
            Refresh();
            ShowGlobalToast(saved == null || saved.IsEmpty ? $"{en.Title} is back to what TMDB says." : "Saved your details for " + (saved.Title ?? en.Title) + ".", 3500);
        }
        catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            Lumina.Diagnostics.Log.Error("Edit details failed", e);
            ShowGlobalToast("Could not save your details: " + e.Message, 4500, FloatingToast.ToastKind.Error);
        }
    }

    async void RematchEntry(LibraryEntry en, bool askForTitle)
    {
        string? qt = null; int? qy = null;
        if (askForTitle)
        {
            var text = ConfirmDialog.Prompt(this, "Fix match", "Type the title as TMDB knows it, with the year if you know it, for example Dune 2021.", "Search", "Title and year", en.Items[0].FileYear is { } y ? $"{en.Items[0].FileTitle} {y}" : en.Items[0].FileTitle);   // the file's name, not a title typed in Edit details
            if (text == null) return;
            (qt, qy) = TitleQuery.Split(text);
        }
        foreach (var g in en.Items.GroupBy(i => (i.Kind, i.FileTitle, i.FileYear))) Db.Rematch(g.Key.Kind, g.Key.FileTitle, g.Key.FileYear, qt, qy);
        Refresh();
        await Rescan();
    }

    async Task DeleteEntryFromDisk(LibraryEntry en)
    {
        var allPaths = Db.List().Select(i => i.Path).ToList();
        var roots = Db.Roots();
        var plan = DiskDelete.Plan(en.Items.Select(i => i.Path).ToList(), allPaths, roots);
        if (plan.IsEmpty)
        {
            ShowGlobalToast($"No local files found for {en.Title}.", 3500, FloatingToast.ToastKind.Error);
            return;
        }

        var lines = new List<string>();
        if (plan.Folders.Count > 0)
            lines.Add((plan.Folders.Count == 1 ? "Folder:" : "Folders:") + Environment.NewLine + string.Join(Environment.NewLine, plan.Folders));
        if (plan.Files.Count > 0)
            lines.Add((plan.Files.Count == 1 ? "File:" : "Files:") + Environment.NewLine + string.Join(Environment.NewLine, plan.Files));

        var body = $"This will permanently delete \"{en.Title}\" from your disk. This cannot be undone." + Environment.NewLine + Environment.NewLine + string.Join(Environment.NewLine + Environment.NewLine, lines);
        if (!ConfirmDialog.ConfirmNo(this, $"Delete {en.Title}?", body, yesText: "Delete", noText: "No"))
            return;

        var errors = await Task.Run(() => DiskDelete.Execute(plan));
        if (errors.Count > 0)
        {
            Lumina.Diagnostics.Log.Error("Delete from disk failed: " + string.Join(" | ", errors));
            ShowGlobalToast("Could not delete: " + errors[0], 5000, FloatingToast.ToastKind.Error);
        }
        else
        {
            ShowGlobalToast($"Deleted {en.Title}.", 4000);
        }

        var wasViewingDeleted = _page == Page.Details && _detailsKey == en.Key;
        await Rescan(alwaysRefresh: true, quiet: true);
        if (wasViewingDeleted)
            OnDetailsBack(this, new RoutedEventArgs());
    }

    void HideItems(IEnumerable<MediaItem> items, string name)
    {
        var list = items.ToList();
        var body = $"{name} disappears from Nova Media. The file{(list.Count == 1 ? " is" : "s are")} not deleted or moved. You can bring {(list.Count == 1 ? "it" : "them")} back in Settings, Library.";
        if (!ConfirmDialog.Ask(this, "Hide from library?", body, "Hide")) return;
        Db.Hide(list.Select(i => i.Path));
        Refresh();
        if (_page == Page.Details) { _detailsKey = null; ShowPage(_prevPage); }
    }

    LaunchArgs? _launch;   // options from the command line, used by the next video that starts

    /// <summary>A launch (this process, or another one forwarding to us) asks to open something.</summary>
    public void OpenFromLaunch(LaunchArgs a)
    {
        if (a.Problems is { Count: > 0 }) ShowGlobalToast(a.Problems[0], 4500, FloatingToast.ToastKind.Error);
        BringToFront();
        if (!a.HasMedia) return;
        _launch = a;
        OpenPaths(a.Paths);
    }

    bool _backgroundInitDone;
    bool _pendingStartFullscreen;

    /// <summary>
    /// Starts quietly in the system tray without ever showing the main window at sign-in.
    /// Avoids calling Hide() inside Loaded, which in WPF lets ShowHelper() re-show an unpainted white HWND.
    /// </summary>
    public void StartInTray()
    {
        _backgroundInitDone = true;
        RefreshStartWithWindows();
        EnsureTray();
        ApplyVoiceSettings();
        MaybeCheckOnStart();
        if (AppSettings.Bool("general.scanOnStart")) _ = Rescan(quiet: true);
    }

    void RefreshStartWithWindows()
    {
        if (!AppSettings.Bool("general.startWithWindows")) return;
        try { StartWithWindows.Set(true); }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        { Lumina.Diagnostics.Log.Error("Could not refresh the start-with-Windows entry", e); }
    }

    void ApplyPendingStartFullscreen()
    {
        if (!_pendingStartFullscreen || !IsVisible || WindowState == WindowState.Minimized) return;
        _pendingStartFullscreen = false;
        _fs.Enter(keepChrome: true);
        _fs.RaiseOverTaskbar(onlyIfShellOrSelf: true);
        _fs.WatchTaskbarAfterStart();
    }

    void BringToFront()
    {
        if (!IsVisible) Show();                         // hidden in the tray
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        ApplyPendingStartFullscreen();
        Activate();
        if (!_fs.On)
        {
            Topmost = true;                                 // the usual way to win foreground rights from a background launch
            Topmost = AppSettings.Bool("interface.keepOnTop");
        }
        Focus();
    }

    FrameworkElement[] AllPages => new FrameworkElement[] { HomePage, DiscoverPage, DiscoverDetailsPage, LibraryPage, DetailsPage, FoldersPage, PlaylistsPage, SnapshotsPage, TdmPage, SettingsPage };
    readonly System.Collections.ObjectModel.ObservableCollection<PlaylistRow> _playlistRows = new();
    readonly PlaybackQueue _queue = new();
    string _playingPath = "";
    string? _playingSubsName;       // real file/release name of a stream (torrent), so subtitle search knows what is playing
    Parsed? _playingSubsMeta;       // exact title/year/season/episode from Discover for a torrent stream
    string? _playingSubsCacheKey;   // stable key (e.g. torrent:<hash>:<idx>) so chosen subs reload across restarts

    public MainWindow()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            ApplyKindVisibility(); StartTaskbar();
            if (!_backgroundInitDone) RefreshStartWithWindows();
        };
        Loaded += (_, _) => { if (!_backgroundInitDone) MaybeCheckOnStart(); };
        if (AppSettings.Bool("general.tour") && !App.Launch.HasMedia)
            Loaded += (_, _) => Dispatcher.BeginInvoke(() => RunAfterIntro(() =>
            {
                var tmdbBefore = Config.Raw("tmdbKey");
                Onboarding.Show(this, PickAndAddFolder, () =>
                {
                    Refresh();                                                         // the missing-key banner may need to go
                    if (Config.Raw("tmdbKey") != tmdbBefore && Db.Roots().Count > 0) _ = Rescan();   // a key added after a folder: dress the library now
                });
            }), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        Topmost = AppSettings.Bool("interface.keepOnTop");
        RestoreWindow();
        SourceInitialized += (_, _) => FitToScreen();
        _fs = new Fullscreen(this);   // exit restores the exact previous bounds, never recentres
        _fs.Changed += UpdateTitleRow;   // every enter/exit, from menu, player button, Esc, miniplayer or trailer
        _taskbarReveal = new Lumina.Windows.TaskbarReveal(this);
        SmoothScroll.Attach(this);
        // A maximized window with its own title bar hides an auto-hiding taskbar; let hovering the screen edge bring it up anyway.
        void UpdateReveal() { if (WindowState == WindowState.Maximized && !_fs.On) _taskbarReveal.Start(); else if (!_fs.On) _taskbarReveal.Stop(); }
        StateChanged += (_, _) => { ApplyPendingStartFullscreen(); if (WindowState == WindowState.Minimized) FloatingToast.HideAppOnly(); UpdateReveal(); UpdateBillboardPlayback(); };
        Loaded += (_, _) => UpdateReveal();
        Activated += (_, _) => UpdateBillboardPlayback();
        Deactivated += (_, _) => { UpdateBillboardPlayback(); Dispatcher.BeginInvoke(FloatingToast.HideAppOnly); };
        IsVisibleChanged += (_, _) => { if (!IsVisible) FloatingToast.HideAppOnly(); };
        SourceInitialized += (_, _) => System.Windows.Interop.HwndSource.FromHwnd(new System.Windows.Interop.WindowInteropHelper(this).Handle)?.AddHook(TouchHook);
        Stage.IsVisibleChanged += (_, _) => { UpdateTitleRow(); Lumina.Windows.PlaybackPriority.Set(Stage.IsVisible); ApplyTranslucency(); UpdateBillboardPlayback(); };
        Billboard.PlayRequested += en => { var next = en.Next; Play(next.Path, next); };
        Billboard.InfoRequested += en => { SaveHomePosition(); _homeReturnControl = Billboard.SecondaryButton; ShowDetails(en.Key); };
        SizeChanged += (_, _) => FitTopBar();
        Loaded += (_, _) => ApplyTranslucency();
        Loaded += (_, _) => { ArrangeNav(); FitTopBar(); };
        _mouse = new MouseForwarder(Stage, () => _mpv, () => _fs.On);
        Db.Init();
        // Test seam: lets the end-to-end tour start with a library folder without driving the folder picker.
        if (Environment.GetEnvironmentVariable("LUMINA_SEED_ROOT") is { Length: > 0 } seed) Db.AddRoot(seed);
        Closing += OnWindowClosing;
        Application.Current.SessionEnding += (_, _) => _quitting = true;       // Windows is signing out or shutting down: never hold that up
        DiscoverPage.ItemInvoked += async item =>
        {
            ShowPage(Page.DiscoverDetails);
            await DiscoverDetailsPage.ShowAsync(item);
        };
        DiscoverPage.OpenSettingsRequested += () => Navigate("settings");
        DiscoverPage.HeaderFocusRequested += () => FocusHeader();
        DiscoverPage.ClearHeaderSearchRequested += ClearSearchQuietly;
        DiscoverDetailsPage.BackRequested += () =>
        {
            DiscoverDetailsPage.CancelAll();
            SetNav("discover");
            ShowPage(Page.Discover, focusFirst: false);
            _ = DiscoverPage.ActivateAsync(focusFirst: false);
            Dispatcher.BeginInvoke(() => DiscoverPage.RestoreLastOpenedFocus(), System.Windows.Threading.DispatcherPriority.Loaded);
        };
        DiscoverDetailsPage.PlayFromLibraryRequested += entry =>
        {
            DiscoverDetailsPage.CancelAll();
            OpenEntry(entry);
        };
        DiscoverDetailsPage.TrailerRequested += (title, key) => PlayDiscoverTrailer(title, key);
        DiscoverDetailsPage.TrailerCancelRequested += CloseTrailer;
        DiscoverDetailsPage.PlayTorrentStreamRequested += req => PlayTorrentStream(req);
        Lumina.Torrent.TorrentDownloadManager.Shared.EnsureHydrated();
        Lumina.Torrent.TorrentDownloadManager.Shared.SnapshotChanged += UpdateTdmBadge;
        Lumina.Torrent.TorrentDownloadManager.Shared.StatusNotice += msg => ShowGlobalToast(msg, 5000);
        ApplyHeaderLayout();
        UpdateTdmBadge();
        Lumina.Torrent.TorrentDownloadManager.Shared.DownloadCompleted += item =>
        {
            _ = Dispatcher.BeginInvoke(async () =>
            {
                if (AppSettings.Bool("torrent.notifyToast"))
                {
                    var label = string.IsNullOrWhiteSpace(item.Name) ? "Torrent download" : item.Name;
                    ShowGlobalToast($"Download complete: {label}", 5000);
                }
                if (AppSettings.Bool("torrent.notifySound"))
                    Lumina.Torrent.TorrentNotifySound.Play(AppSettings.Get("torrent.notifySoundPreset"));

                await Task.Delay(500);
                if (_busy) await Task.Delay(2500);
                await Rescan(alwaysRefresh: false, quiet: true);
                await MaybeRunAllDonePowerActionAsync();
            });
        };
        DiscoverDetailsPage.OpenSettingsRequested += () =>
        {
            Navigate("settings");
            _settings?.OpenCategory("torrents");
        };
        DiscoverDetailsPage.HeaderFocusRequested += () => FocusHeader();
        TdmPage.OpenDiscoverRequested += () => Navigate("discover");
        TdmPage.OpenSettingsRequested += () =>
        {
            Navigate("settings");
            _settings?.OpenCategory("torrents");
        };
        TdmPage.PlayLocalFileRequested += path =>
        {
            _pageBeforePlay = Page.Tdm;
            Play(path, null, with: "lumina");
        };
        TdmPage.Notify += text => ShowGlobalToast(text, 3500);
        SnapshotsPage.IsHidden = m => m.SourcePath is { } sp && IsLockedPath(sp);
        SnapshotsPage.IsLockedPath = IsLockedPath;
        SnapshotsPage.PlayRequested += PlayFromSnapshot;
        SnapshotsPage.Notify += text => ShowGlobalToast(text, 3500);
        SnapshotsPage.Changed += FillHomeSnapshots;   // gallery delete/favorite reaches the Home row
        SnapshotsPage.HeaderFocusRequested += () => FocusHeader();
        Closed += (_, _) => { FlushAndStopStreamResume(_mpv); HideStreamSpinner(); DisposeIntro(); CancelDiscoverWarmUp(); FloatingToast.CloseCurrent(); DiscoverPage.Deactivate(); DiscoverDetailsPage.CancelAll(); Lumina.Torrent.TorrentDownloadManager.Shared.Dispose(); Lumina.Torrent.TorrentService.Shared.Dispose(); Lumina.Themes.ThemeManager.ThemeChanged -= UpdateAurora; _auroraStory?.Stop(); _micMonitor.Dispose(); _voice?.Dispose(); _trailerOverlay?.Dispose(); LeaveMiniplayer(); RemoveTray(); SaveWindow(); _session?.Stop(); SaveVolume(); _mpv?.Dispose(); };
        // Swallow intro-skip clicks/keys (including release & auto-repeat) before any player/browse/shelf handler sees them.
        AddHandler(PreviewMouseDownEvent, new MouseButtonEventHandler(OnIntroPreviewMouseDown), handledEventsToo: true);
        AddHandler(PreviewMouseUpEvent, new MouseButtonEventHandler(OnIntroPreviewMouseUp), handledEventsToo: true);
        AddHandler(PreviewMouseLeftButtonUpEvent, new MouseButtonEventHandler(OnIntroPreviewMouseButtonUp), handledEventsToo: true);
        AddHandler(PreviewMouseRightButtonUpEvent, new MouseButtonEventHandler(OnIntroPreviewMouseButtonUp), handledEventsToo: true);
        AddHandler(PreviewKeyDownEvent, new KeyEventHandler(OnIntroPreviewKeyDown), handledEventsToo: true);
        AddHandler(PreviewKeyUpEvent, new KeyEventHandler(OnIntroPreviewKeyUp), handledEventsToo: true);
        AddHandler(PreviewTextInputEvent, new TextCompositionEventHandler(OnIntroPreviewTextInput), handledEventsToo: true);
        Deactivated += (_, _) => { if (!_introActive && !_introFading) { _introSwallowButtons.Clear(); _introSwallowKeys.Clear(); } };
        // mpv's window lives on its own thread and never gets keyboard focus from us, so forward keys to it.
        PreviewKeyDown += OnPlayerKey;
        PreviewKeyDown += OnBrowseKey;
        PreviewMouseRightButtonUp += OnContextRequest;
        PreviewKeyDown += OnContextKey;
        PreviewKeyDown += (_, e) => { if (e.Key == Key.U && Keyboard.Modifiers == ModifierKeys.Control && Stage.Visibility != Visibility.Visible) { OpenStream(); e.Handled = true; } };
        PreviewTextInput += OnPlayerText;

        var poster = (DataTemplate)FindResource("Lumina.PosterCard");
        foreach (var s in new[] { ShelfFavourites, ShelfRecent, ShelfUnwatched, ShelfTopRated, ShelfMovies, ShelfShows })
        {
            s.CardTemplate = poster;
            s.ItemInvoked += item => { SaveHomePosition(s); OpenEntry(item); };
        }
        ShelfFavourites.SeeAllClicked += () => Navigate("favourites");
        ShelfTopRated.SeeAllClicked += () => Navigate("toprated");
        ShelfFilmGenres.ItemInvoked += t => { if (t is GenreTile g) { SaveHomePosition(ShelfFilmGenres); OpenGenre(g); } };
        ShelfShowGenres.ItemInvoked += t => { if (t is GenreTile g) { SaveHomePosition(ShelfShowGenres); OpenGenre(g); } };
        ShelfCollections.ItemInvoked += t => { if (t is GenreTile g) { SaveHomePosition(ShelfCollections); OpenCollection(g.CollectionId); } };
        ShelfRecent.SeeAllClicked += () => Navigate("movies");
        ShelfUnwatched.SeeAllClicked += () => Navigate("unwatched");
        ShelfMovies.SeeAllClicked += () => Navigate("movies");
        ShelfShows.SeeAllClicked += () => Navigate("shows");

        // Focus rings and cursor hiding are for keyboard/D-Pad users: hide cursor on key nav, restore on real mouse movement or click.
        Point lastMousePos = new(-1, -1);
        bool mouseMoved = false;
        AddHandler(PreviewKeyDownEvent, new KeyEventHandler((_, e) =>
        {
            if (_introActive || _introFading) return;
            // The back key of the air mouse and Escape close the keyboard first, before they move a page.
            if (KeyPadHost.Visibility == Visibility.Visible && e.Key is Key.Escape or Key.BrowserBack)
            {
                HideKeyboard();
                e.Handled = true;
            }
            if (Stage.Visibility == Visibility.Visible) return;
            if (e.Key is Key.Tab or Key.Left or Key.Right or Key.Up or Key.Down or Key.Enter or Key.Space or Key.BrowserBack or Key.BrowserHome or Key.Apps)
            {
                FocusMode.SetKeyboard(this, true);
                lastMousePos = Mouse.GetPosition(this);
                mouseMoved = false;
                Mouse.OverrideCursor = Cursors.None;
            }
        }), handledEventsToo: true);
        PreviewMouseDown += (_, e) =>
        {
            lastMousePos = e.GetPosition(this);
            mouseMoved = true;
            Mouse.OverrideCursor = null;
            FocusMode.SetKeyboard(this, false);
            // A real click outside the field and the keyboard closes the keyboard; a hover does not.
            if (KeyPadHost.Visibility == Visibility.Visible && !InSearchArea(e.OriginalSource)) HideKeyboard();
        };
        PreviewMouseMove += OnPendingWindowDragMove;
        PreviewMouseLeftButtonUp += (_, _) => CancelPendingWindowDrag();
        PreviewMouseMove += (_, e) =>
        {
            var pos = e.GetPosition(this);
            if (lastMousePos.X < 0) { lastMousePos = pos; return; }
            if ((pos - lastMousePos).Length < 3.0) return;
            lastMousePos = pos;
            mouseMoved = true;
            if (Mouse.OverrideCursor != null) Mouse.OverrideCursor = null;
        };
        EnsureBringIntoViewHook();
        Pages.AddHandler(Keyboard.GotKeyboardFocusEvent, new KeyboardFocusChangedEventHandler((_, ev) =>
        {
            if (!FocusMode.GetKeyboard(this) || ev.NewFocus is not FrameworkElement fe) return;
            EnsureKeyboardTargetInView(fe);
        }));
        Pages.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, ev) =>
        {
            if (ev.VerticalChange == 0) return;
            if (ev.OriginalSource is ScrollViewer sv && sv.ScrollableHeight > 0)
                SetTopBarSolid(sv.VerticalOffset > 4);
        }), true);
        Pages.PreviewMouseMove += (_, e) =>
        {
            if (!IsActive || Stage.Visibility == Visibility.Visible || Mouse.OverrideCursor == Cursors.None || (FocusMode.GetKeyboard(this) && !mouseMoved)) return;
            // With the keyboard open the pointer travels from the field to the keys, so a hover must not take the focus away.
            if (KeyPadHost.Visibility == Visibility.Visible) return;
            if (e.OriginalSource is DependencyObject d && FindAncestor<ListBoxItem>(d) is { } lbi && !lbi.IsKeyboardFocused
                && FindAncestor<ListBox>(lbi) is { } lb && (lb == LibGrid || lb == LibList || lb == DEpisodes || lb == DCast || FindAncestor<Shelf>(lb) != null))
            {
                FocusMode.SetKeyboard(this, false);
                static void SuppressBringIntoView(object? _, RequestBringIntoViewEventArgs ev) => ev.Handled = true;
                lbi.RequestBringIntoView += SuppressBringIntoView;
                try
                {
                    lbi.IsSelected = true;
                    lbi.Focus();
                }
                finally
                {
                    lbi.RequestBringIntoView -= SuppressBringIntoView;
                }
            }
        };
        Loaded += (_, _) =>
        {
            if (AppSettings.Bool("interface.startFullscreen"))
            {
                if (WindowState == WindowState.Minimized) _pendingStartFullscreen = true;
                else
                {
                    _fs.Enter(keepChrome: true);
                    _fs.RaiseOverTaskbar();
                    _fs.WatchTaskbarAfterStart();
                    Dispatcher.BeginInvoke(() => _fs.RaiseOverTaskbar(onlyIfShellOrSelf: true), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                }
            }
            if (Stage.Visibility == Visibility.Visible) return;
            FocusMode.SetKeyboard(this, true);
            if (_introActive) IntroHost.Focus();
            else NavHome.Focus();
            if (!_backgroundInitDone) RunAfterIntro(ApplyVoiceSettings);
            Lumina.Themes.ThemeManager.ThemeChanged += UpdateAurora;
            UpdateAurora();
            WireNavPreview();
            if (_introActive)
            {
                StartIntro();
                StartDiscoverWarmUp();
            }
            else
            {
                StartDiscoverWarmUp(delayMs: 1800);
            }
        };
        Loaded += (_, _) => Dispatcher.BeginInvoke(NameTitleBarButtons, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        PrepareIntro();
        Refresh();
        UpdateTraktButton();
        if (App.Launch.HasMedia || App.Launch.Problems is { Count: > 0 }) Loaded += (_, _) => OpenFromLaunch(App.Launch);
        else if (AppSettings.Bool("general.scanOnStart")) Loaded += (_, _) => RunAfterIntro(() => { if (!_backgroundInitDone) _ = Rescan(quiet: true); });
        // Lets screenshots and UI tests open a page without clicking, e.g. LUMINA_PAGE=settings.
        if (Environment.GetEnvironmentVariable("LUMINA_PAGE") is { Length: > 0 } startPage) Loaded += (_, _) => Navigate(startPage);
        DetailsPage.SizeChanged += (_, _) => { if (_page == Page.Details) FitHero(); };
        // LUMINA_EDIT=<title> opens that title's Edit metadata window (screenshots and tests)
        if (Environment.GetEnvironmentVariable("LUMINA_EDIT") is { Length: > 0 } editTitle)
            Loaded += async (_, _) => { await Task.Delay(1800); if (_entries.FirstOrDefault(x => x.Title.Contains(editTitle, StringComparison.OrdinalIgnoreCase)) is { } hit) EditMetadata(hit); };
        // and LUMINA_DETAILS=<title> opens that title's page after the library has loaded
        if (Environment.GetEnvironmentVariable("LUMINA_DETAILS") is { Length: > 0 } startTitle)
            Loaded += async (_, _) => { await Task.Delay(1500); if (_entries.FirstOrDefault(x => x.Title.Contains(startTitle, StringComparison.OrdinalIgnoreCase)) is { } hit) ShowDetails(hit.Key); };
    }

    static bool _bringIntoViewHooked;

    internal bool ShouldSuppressKeyBringIntoView(ListBoxItem lbi) =>
        FocusMode.GetKeyboard(this)
        && FindAncestor<ListBox>(lbi) is { } lb
        && (lb == LibGrid || lb == LibList || lb == DEpisodes || lb == DCast || FindAncestor<Shelf>(lb) != null);

    void EnsureBringIntoViewHook()
    {
        if (_bringIntoViewHooked) return;
        _bringIntoViewHooked = true;
        // Registered on ListBoxItem itself so WPF's built-in arrow-key BringIntoView is intercepted BEFORE
        // bubbling into the inner horizontal ScrollViewer or the outer vertical page ScrollViewer.
        EventManager.RegisterClassHandler(typeof(ListBoxItem), FrameworkElement.RequestBringIntoViewEvent,
            new RequestBringIntoViewEventHandler((s, ev) =>
            {
                if (s is ListBoxItem lbi && Window.GetWindow(lbi) is MainWindow mw && mw.ShouldSuppressKeyBringIntoView(lbi))
                    ev.Handled = true;
            }));
    }

    // ================= startup intro =================

    bool _introActive;
    bool _introFading;
    bool _introStarted;
    bool _introFileLoaded;
    bool _introIsPreview;
    IInputElement? _introReturnFocus;
    readonly HashSet<MouseButton> _introSwallowButtons = new();
    readonly HashSet<Key> _introSwallowKeys = new();
    string? _introPath;
    Mpv? _introMpv;
    MpvHost? _introMpvHost;
    readonly List<Action> _afterIntro = new();
    (string Message, int Ms, FloatingToast.ToastKind? Kind, bool AppOnly)? _pendingIntroToast;
    System.Windows.Threading.DispatcherTimer? _introPollTimer;
    System.Windows.Threading.DispatcherTimer? _introGuardTimer;

    static string? ResolveIntroPath() =>
        IntroLibrary.ResolvePath(AppSettings.Get("interface.introVideo"));

    static bool ShouldSkipIntroByEnvironment() =>
        Environment.GetEnvironmentVariable("LUMINA_NO_INTRO") == "1"
        || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("LUMINA_PAGE"))
        || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("LUMINA_DETAILS"))
        || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("LUMINA_EDIT"));

    void PrepareIntro()
    {
        if (App.Launch.HasMedia || App.Launch.Background || ShouldSkipIntroByEnvironment()) return;
        if (!AppSettings.Bool("interface.playIntro")) return;
        var path = ResolveIntroPath();
        if (path == null) return;

        _introPath = path;
        _introActive = true;
        _introFading = false;
        _introStarted = false;
        _introFileLoaded = false;
        _introIsPreview = false;
        _fs.HoldForeground = true;
        _introReturnFocus = null;
        _introSwallowButtons.Clear();
        _introSwallowKeys.Clear();
        IntroHost.BeginAnimation(OpacityProperty, null);
        IntroHost.Opacity = 1;
        IntroHost.IsHitTestVisible = true;
        IntroVideoHost.Visibility = Visibility.Visible;
        IntroHost.Visibility = Visibility.Visible;
    }

    void PreviewIntro(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path) || Stage.Visibility == Visibility.Visible) return;
        if (_introActive || _introFading) return;

        _introPath = path;
        _introActive = true;
        _introFading = false;
        _introStarted = false;
        _introFileLoaded = false;
        _introIsPreview = true;
        _introReturnFocus = Keyboard.FocusedElement;
        _introSwallowButtons.Clear();
        _introSwallowKeys.Clear();
        IntroHost.BeginAnimation(OpacityProperty, null);
        IntroHost.Opacity = 1;
        IntroHost.IsHitTestVisible = true;
        IntroVideoHost.Visibility = Visibility.Visible;
        IntroHost.Visibility = Visibility.Visible;
        IntroHost.Focus();
        UpdateBillboardPlayback();
        UpdateAurora();
        StartIntro();
    }

    CancellationTokenSource? _discoverWarmUpCts;

    void StartDiscoverWarmUp(int delayMs = 0)
    {
        // Skip during automated test harnesses or direct file playback launches.
        if (App.Launch.HasMedia || Environment.GetEnvironmentVariable("LUMINA_DB") != null) return;
        if (_discoverWarmUpCts != null) return;
        var cts = new CancellationTokenSource();
        _discoverWarmUpCts = cts;
        _ = Task.Run(async () =>
        {
            try
            {
                if (delayMs > 0) await Task.Delay(delayMs, cts.Token).ConfigureAwait(false);
                // Pre-warm catalog JSON + first 8 posters of first 3 rows, and pre-decode frozen bitmaps off-thread
                // so the very first frame of Discover shows posters immediately with no blank flash.
                await Lumina.Discover.CatalogService.WarmUpHomeAsync(
                    rows: 3,
                    perRow: 8,
                    onPosterCached: path =>
                    {
                        try { _ = Conv.SharedImage.Convert(path, typeof(System.Windows.Media.ImageSource), "440", System.Globalization.CultureInfo.InvariantCulture); }
                        catch { }
                    },
                    ct: cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
        }, cts.Token);
    }

    void CancelDiscoverWarmUp()
    {
        try { _discoverWarmUpCts?.Cancel(); } catch { }
        _discoverWarmUpCts?.Dispose();
        _discoverWarmUpCts = null;
    }

    void StartIntro()
    {
        if (!_introActive || _introStarted || _introPath == null) return;
        _introStarted = true;
        try
        {
            var host = new MpvHost();
            _introMpvHost = host;
            IntroVideoHost.Child = host;
            IntroVideoHost.UpdateLayout();

            if (host.Hwnd == IntPtr.Zero)
            {
                FinishIntro(fadeMs: 180);
                return;
            }

            var opts = new Dictionary<string, string>
            {
                ["load-scripts"] = "no",
                ["osc"] = "no",
                ["osd-bar"] = "no",
                ["osd-level"] = "0",
                ["input-default-bindings"] = "no",
                ["input-vo-keyboard"] = "no",
                ["cursor-autohide"] = "always",
                ["keep-open"] = "yes",
                ["vo"] = "gpu-next",
                ["gpu-api"] = "d3d11",
                ["hwdec"] = "d3d11va,d3d11va-copy",
                ["video-sync"] = "audio",
                ["interpolation"] = "no",
                ["scale"] = "bilinear",
                ["cscale"] = "bilinear",
                ["dscale"] = "bilinear",
                ["dither"] = "no",
                ["correct-downscaling"] = "no",
                ["sigmoid-upscaling"] = "no",
                ["cache"] = "yes",
                ["background-color"] = Lumina.Themes.ThemeManager.CurrentBackgroundHex,
                ["volume"] = "100",
                ["ytdl"] = "no",
            };
            var mpv = new Mpv(host.Hwnd, opts);
            if (mpv.BadOptions.Count > 0)
                Lumina.Diagnostics.Log.Info("Startup intro ignored options: " + string.Join(", ", mpv.BadOptions));
            _introMpv = mpv;
            host.PassInputThrough();

            mpv.FileLoaded += () => Dispatcher.BeginInvoke(OnIntroOpened);
            mpv.EndFile += (reason, error) => Dispatcher.BeginInvoke(() =>
            {
                if (reason == 4) Lumina.Diagnostics.Log.Info("Startup intro playback error: " + Mpv.FailureText(error));
                FinishIntro(fadeMs: reason == 0 ? 500 : 220);
            });
            mpv.Command("loadfile", _introPath);

            // Safety timeout if libmpv stalls opening the file so startup never hangs on black.
            _introGuardTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2500) };
            _introGuardTimer.Tick += (_, _) =>
            {
                _introGuardTimer?.Stop();
                if (_introActive && !_introFading && !_introFileLoaded) FinishIntro(fadeMs: 220);
            };
            _introGuardTimer.Start();
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or IOException or InvalidOperationException or NotSupportedException)
        {
            Lumina.Diagnostics.Log.Info("Startup intro skipped: " + e.Message);
            FinishIntro(fadeMs: 180);
        }
    }

    void OnIntroOpened()
    {
        if (!_introActive || _introFading) return;
        _introFileLoaded = true;
        _introGuardTimer?.Stop();

        var maxWait = TimeSpan.FromSeconds(12);
        try
        {
            if (double.TryParse(_introMpv?.Get("duration"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var durSec) && durSec > 0)
                maxWait = TimeSpan.FromSeconds(Math.Clamp(durSec + 1.5, 2.0, 12.0));
        }
        catch (Exception e) when (e is ObjectDisposedException or InvalidOperationException) { }

        _introPollTimer?.Stop();
        _introPollTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
        _introPollTimer.Tick += (_, _) =>
        {
            if (!_introActive || _introFading || _introMpv is not { } m) { _introPollTimer?.Stop(); return; }
            try
            {
                if (m.Get("eof-reached") == "yes")
                {
                    _introPollTimer?.Stop();
                    FinishIntro(fadeMs: 550);
                    return;
                }
                var inv = System.Globalization.CultureInfo.InvariantCulture;
                if (double.TryParse(m.Get("duration"), System.Globalization.NumberStyles.Float, inv, out var dur)
                    && double.TryParse(m.Get("time-pos"), System.Globalization.NumberStyles.Float, inv, out var pos)
                    && dur > 0 && dur - pos <= 0.12)
                {
                    _introPollTimer?.Stop();
                    FinishIntro(fadeMs: 550);
                }
            }
            catch (Exception e) when (e is ObjectDisposedException or InvalidOperationException)
            {
                _introPollTimer?.Stop();
                FinishIntro(fadeMs: 280);
            }
        };
        _introPollTimer.Start();

        _introGuardTimer = new System.Windows.Threading.DispatcherTimer { Interval = maxWait };
        _introGuardTimer.Tick += (_, _) =>
        {
            _introGuardTimer?.Stop();
            if (_introActive && !_introFading) FinishIntro(fadeMs: 450);
        };
        _introGuardTimer.Start();
    }

    void OnIntroPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!_introActive && !_introFading) return;
        _introSwallowButtons.Add(e.ChangedButton);
        if (_introActive) FinishIntro(fadeMs: 320);
        e.Handled = true;
    }

    void OnIntroPreviewMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton is MouseButton.Left or MouseButton.Right)
        {
            if (_introActive || _introFading || _introSwallowButtons.Contains(e.ChangedButton))
                e.Handled = true;
            return;
        }
        if (_introActive || _introFading)
        {
            _introSwallowButtons.Remove(e.ChangedButton);
            e.Handled = true;
            return;
        }
        if (_introSwallowButtons.Remove(e.ChangedButton))
            e.Handled = true;
    }

    void OnIntroPreviewMouseButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_introActive || _introFading)
        {
            _introSwallowButtons.Remove(e.ChangedButton);
            e.Handled = true;
            return;
        }
        if (_introSwallowButtons.Remove(e.ChangedButton))
            e.Handled = true;
    }

    void OnIntroPreviewKeyDown(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.F4 && Keyboard.Modifiers.HasFlag(ModifierKeys.Alt)) return;
        if (_introActive || _introFading)
        {
            _introSwallowKeys.Add(key);
            if (_introActive && !e.IsRepeat) FinishIntro(fadeMs: 280);
            e.Handled = true;
            return;
        }
        if (_introSwallowKeys.Contains(key))
        {
            if (e.IsRepeat) { e.Handled = true; return; }
            _introSwallowKeys.Remove(key);
        }
    }

    void OnIntroPreviewKeyUp(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (_introActive || _introFading)
        {
            _introSwallowKeys.Remove(key);
            e.Handled = true;
            return;
        }
        if (_introSwallowKeys.Remove(key))
            e.Handled = true;
    }

    void OnIntroPreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        if (_introActive || _introFading || _introSwallowKeys.Count > 0)
            e.Handled = true;
    }

    void OnIntroSkipClick(object sender, MouseButtonEventArgs e)
    {
        if (!_introActive && !_introFading) return;
        _introSwallowButtons.Add(e.ChangedButton);
        if (_introActive) FinishIntro(fadeMs: 320);
        e.Handled = true;
    }

    void RunAfterIntro(Action action)
    {
        if (!_introActive && !_introFading) { action(); return; }
        _afterIntro.Add(action);
    }

    void StopIntroTimers()
    {
        _introPollTimer?.Stop();
        _introPollTimer = null;
        _introGuardTimer?.Stop();
        _introGuardTimer = null;
    }

    void ReleaseIntroMedia(bool asyncDispose)
    {
        var mpv = _introMpv;
        _introMpv = null;
        IntroVideoHost.Child = null;
        _introMpvHost = null;
        if (mpv == null) return;
        if (asyncDispose)
            _ = Task.Run(() => { try { mpv.Dispose(); } catch { } });
        else
            try { mpv.Dispose(); } catch { }
    }

    void FinishIntro(int fadeMs)
    {
        if (!_introActive || _introFading) return;
        _introFading = true;
        _introActive = false;
        _fs.HoldForeground = false;
        StopIntroTimers();
        // Keep IntroHost hit-testable through the fade so the skipping click's release (or extra clicks) never reach controls behind it.
        IntroHost.IsHitTestVisible = true;
        // Hide the child HWND immediately onto pure-black IntroHost so there is zero white/garbage frame before fading out into Home.
        IntroVideoHost.Visibility = Visibility.Collapsed;
        ReleaseIntroMedia(asyncDispose: true);
        if (!_introIsPreview && _fs.On) _fs.ClaimForegroundAfterIntro();
        UpdateBillboardPlayback();
        UpdateAurora();

        void Complete()
        {
            IntroHost.IsHitTestVisible = false;
            IntroHost.Visibility = Visibility.Collapsed;
            IntroHost.BeginAnimation(OpacityProperty, null);
            IntroHost.Opacity = 1;
            _introFading = false;

            var wasPreview = _introIsPreview;
            var returnFocus = _introReturnFocus;
            _introIsPreview = false;
            _introReturnFocus = null;

            if (wasPreview)
            {
                if (returnFocus != null) Keyboard.Focus(returnFocus);
            }
            else if (Stage.Visibility != Visibility.Visible && WindowState != WindowState.Minimized)
            {
                // Re-assert fullscreen, front position and keyboard focus right after the intro HWND is destroyed,
                // because at Windows sign-in Explorer or another logon app can hold the foreground and put the taskbar over Nova Media.
                if (_fs.On)
                {
                    _fs.ClaimForegroundAfterIntro();
                    _fs.WatchTaskbarAfterStart();
                }
                if (FocusMode.GetKeyboard(this) && _page == Page.Home)
                {
                    Focus();
                    NavHome.Focus();
                }
            }

            var pending = _afterIntro.ToList();
            _afterIntro.Clear();
            foreach (var act in pending) act();

            if (_pendingIntroToast is { } pt)
            {
                _pendingIntroToast = null;
                ShowToast(pt.Message, pt.Ms, pt.Kind, pt.AppOnly);
            }
        }

        if (fadeMs <= 0 || !SystemParameters.ClientAreaAnimation)
        {
            Complete();
            return;
        }

        var fade = new DoubleAnimation(IntroHost.Opacity, 0, TimeSpan.FromMilliseconds(fadeMs))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        fade.Completed += (_, _) => Complete();
        IntroHost.BeginAnimation(OpacityProperty, fade);
    }

    void DisposeIntro()
    {
        StopIntroTimers();
        _introActive = false;
        _introFading = false;
        _fs.HoldForeground = false;
        _introSwallowButtons.Clear();
        _introSwallowKeys.Clear();
        _afterIntro.Clear();
        _pendingIntroToast = null;
        ReleaseIntroMedia(asyncDispose: false);
    }

    // ================= navigation =================

    bool _topBarSolid;

    void SetTopBarSolid(bool solid)
    {
        if (solid == _topBarSolid) return;
        _topBarSolid = solid;
        var anim = new System.Windows.Media.Animation.DoubleAnimation(solid ? 0.96 : 0.0, TimeSpan.FromMilliseconds(200))
        {
            EasingFunction = new System.Windows.Media.Animation.QuadraticEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut },
        };
        TopBarBg.BeginAnimation(OpacityProperty, anim);
    }

    double? _homeReturnScroll;
    ListBox? _homeReturnList;
    int _homeReturnIndex = -1;
    FrameworkElement? _homeReturnControl;
    bool _restoreHome;

    void SaveHomePosition(Shelf? sourceShelf = null)
    {
        if (_page != Page.Home) return;
        _homeReturnScroll = HomePage.VerticalOffset;
        _homeReturnControl = null;
        if (sourceShelf != null)
        {
            _homeReturnList = sourceShelf.List;
            _homeReturnIndex = sourceShelf.List.SelectedIndex;
            if (_homeReturnIndex < 0 && Keyboard.FocusedElement is DependencyObject d && FindAncestor<ListBoxItem>(d) is { } lbi && sourceShelf.List.IsAncestorOf(lbi))
                _homeReturnIndex = sourceShelf.List.ItemContainerGenerator.IndexFromContainer(lbi);
            return;
        }
        if (Keyboard.FocusedElement is DependencyObject focused && HomePage.IsAncestorOf(focused))
        {
            if (FindAncestor<ListBox>(focused) is { } lb && FindAncestor<ListBoxItem>(focused) is { } lbi)
            {
                _homeReturnList = lb;
                _homeReturnIndex = lb.ItemContainerGenerator.IndexFromContainer(lbi);
                return;
            }
            if (focused is FrameworkElement fe)
            {
                _homeReturnList = null;
                _homeReturnIndex = -1;
                _homeReturnControl = fe;
                return;
            }
        }
        _homeReturnList = null;
        _homeReturnIndex = -1;
    }

    void ClearHomePosition()
    {
        _homeReturnScroll = null;
        _homeReturnList = null;
        _homeReturnIndex = -1;
        _homeReturnControl = null;
        _restoreHome = false;
    }

    void ReturnToHome()
    {
        SetNav("home");
        _restoreHome = _homeReturnScroll.HasValue;
        FillHomeSnapshots();
        ShowPage(Page.Home);
    }

    string? _personReturnDetailsKey;
    Page _personReturnPrevPage = Page.Home;
    string? _personReturnLibMode;
    double? _personReturnScroll;
    int _personReturnCastIndex = -1;
    bool _detailsReplacedSincePerson;
    bool _restoreDetails;
    double? _restoreDetailsScroll;
    int _restoreDetailsCastIndex = -1;
    string? _detailsBackLibMode;

    void ClearPersonReturn()
    {
        _personReturnDetailsKey = null;
        _personReturnLibMode = null;
        _personReturnScroll = null;
        _personReturnCastIndex = -1;
        _detailsReplacedSincePerson = false;
        _restoreDetails = false;
        _restoreDetailsScroll = null;
        _restoreDetailsCastIndex = -1;
        _detailsBackLibMode = null;
    }

    void ReturnFromPerson()
    {
        if (_personReturnDetailsKey is not { } key) { ReturnToHome(); return; }
        var dy = _personReturnScroll;
        var castIdx = _personReturnCastIndex;
        var prev = _personReturnPrevPage;
        var prevLibMode = _personReturnLibMode;
        var canReuseDetails = !_detailsReplacedSincePerson && _entry?.Key == key;
        ClearPersonReturn();

        _restoreDetails = true;
        _restoreDetailsScroll = dy;
        _restoreDetailsCastIndex = castIdx;
        if (prev == Page.Library && prevLibMode is { Length: > 0 } && prevLibMode != "person")
            _detailsBackLibMode = prevLibMode;

        if (canReuseDetails)
        {
            _detailsKey = key;
            _prevPage = prev;
            ShowPage(Page.Details);
        }
        else
        {
            ShowDetails(key);
            _prevPage = prev;
        }
    }

    void ShowPage(Page p, bool animate = true, bool focusFirst = true)
    {
        _page = p;
        SetTopBarSolid(false);
        var target = p switch
        {
            Page.Home => (FrameworkElement)HomePage,
            Page.Discover => DiscoverPage,
            Page.DiscoverDetails => DiscoverDetailsPage,
            Page.Library => LibraryPage,
            Page.Details => DetailsPage,
            Page.Folders => FoldersPage,
            Page.Playlists => PlaylistsPage,
            Page.Snapshots => SnapshotsPage,
            Page.Tdm => TdmPage,
            _ => SettingsPage,
        };
        foreach (var el in AllPages)
            el.Visibility = el == target ? Visibility.Visible : Visibility.Collapsed;
        if (p == Page.Home && _restoreHome && _homeReturnScroll is { } y)
        {
            HomePage.UpdateLayout();
            SmoothScroll.SnapTo(HomePage, y);
            SetTopBarSolid(HomePage.VerticalOffset > 4);
        }
        else if (p == Page.Details && _restoreDetails && _restoreDetailsScroll is { } dy)
        {
            DetailsPage.UpdateLayout();
            SmoothScroll.SnapTo(DetailsPage, dy);
            SetTopBarSolid(DetailsPage.VerticalOffset > 4);
        }
        else
        {
            SmoothScroll.CancelAll(HomePage);
            SmoothScroll.CancelAll(LibraryPage);
            SmoothScroll.CancelAll(DetailsPage);
        }
        if (animate) Fade(target);
        UpdateBillboardPlayback();
        if (focusFirst && Stage.Visibility != Visibility.Visible) FocusFirstInPage();
    }

    void EnsureKeyboardTargetInView(FrameworkElement fe)
    {
        if (fe.ActualHeight <= 0) fe.UpdateLayout();

        // Keep horizontal lists (shelves, cast, episodes) framed with room for the 1.035x zoom + focus ring + peeking neighbor.
        const double hPad = 24;
        const double hSpeed = 14.0;
        const double vSpeed = 13.0;
        var innerSv = FindAncestor<ScrollViewer>(fe);
        var pageSv = FindPageScroller(fe);
        if (innerSv != null && innerSv != pageSv && innerSv.HorizontalScrollBarVisibility != ScrollBarVisibility.Disabled)
        {
            if (innerSv.CanContentScroll)
            {
                innerSv.CanContentScroll = false;
                innerSv.UpdateLayout();
            }
            if (innerSv.ScrollableWidth > 0)
            {
                // Project the card's coordinates to the in-flight animation target so rapid Left/Right inputs
                // compound smoothly without jitter or fighting the active transition.
                double curX = innerSv.HorizontalOffset;
                double tgtX = SmoothScroll.TargetOffset(innerSv, horizontal: true);
                double remX = tgtX - curX;
                var visualLeft = fe.TranslatePoint(new Point(0, 0), innerSv).X - hPad;
                var visualRight = fe.TranslatePoint(new Point(fe.ActualWidth, 0), innerSv).X + hPad;
                var projLeft = visualLeft - remX;
                var projRight = visualRight - remX;
                if (projRight > innerSv.ViewportWidth)
                    SmoothScroll.To(innerSv, tgtX + (projRight - innerSv.ViewportWidth), horizontal: true, speed: hSpeed);
                else if (projLeft < 0)
                    SmoothScroll.To(innerSv, tgtX + projLeft, horizontal: true, speed: hSpeed);
            }
        }

        if (pageSv == null)
        {
            fe.BringIntoView();
            return;
        }

        if (pageSv == LibraryPage)
        {
            if (ReferenceEquals(fe, FilterAll) || ReferenceEquals(fe, FilterUnwatched) || ReferenceEquals(fe, FilterProgress)
                || ReferenceEquals(fe, SortBox) || ReferenceEquals(fe, ViewGrid) || ReferenceEquals(fe, ViewList) || ReferenceEquals(fe, SizeBox)
                || (LibGrid.IsVisible && fe is ListBoxItem topLbi && topLbi.IsDescendantOf(LibGrid) && topLbi.TranslatePoint(new Point(0, 0), LibGrid).Y < 40)
                || (LibList.IsVisible && fe is ListBoxItem topRow && topRow.IsDescendantOf(LibList) && LibList.ItemContainerGenerator.IndexFromContainer(topRow) == 0))
            {
                SmoothScroll.To(LibraryPage, 0, horizontal: false, speed: vSpeed);
                return;
            }
            if ((LibGrid.IsVisible && fe is ListBoxItem botLbi && botLbi.IsDescendantOf(LibGrid) && IsLastGridRow(botLbi))
                || (LibList.IsVisible && fe is ListBoxItem botRow && botRow.IsDescendantOf(LibList) && LibList.ItemContainerGenerator.IndexFromContainer(botRow) >= LibList.Items.Count - 1))
            {
                SmoothScroll.To(LibraryPage, LibraryPage.ScrollableHeight, horizontal: false, speed: vSpeed);
                return;
            }
        }

        if (pageSv == HomePage && (fe.IsDescendantOf(Billboard) ||
            (FindAncestor<Shelf>(fe) is { } firstShelf
             && Billboard.Visibility != Visibility.Visible && KeyBanner.Visibility != Visibility.Visible && Tiles.Visibility != Visibility.Visible
             && ReferenceEquals(firstShelf, HomeRows.Children.OfType<Shelf>().FirstOrDefault(s => s.IsVisible)))))
        {
            SmoothScroll.To(HomePage, 0, horizontal: false, speed: vSpeed);
            return;
        }

        if (pageSv.ScrollableHeight <= 0) return;

        // Reserve ~22px above and ~24px below the card's layout box so the 1.035x zoom (~7px), focus ring,
        // and comfortable breathing margin never clip at either viewport edge. When Home sits full-bleed
        // behind TopBar (billboard active), keep scrolled-to shelves clear of the 64px top bar.
        const double padTop = 22;
        const double padBottom = 24;
        double curY = pageSv.VerticalOffset;
        double tgtY = SmoothScroll.TargetOffset(pageSv, horizontal: false);
        double remY = tgtY - curY;
        var topSafe = pageSv == HomePage && HomePage.Margin.Top < 1 && tgtY > 0 ? 72.0 : 0.0;
        var cardTop = fe.TranslatePoint(new Point(0, 0), pageSv).Y - padTop - remY;
        var cardBottom = fe.TranslatePoint(new Point(0, fe.ActualHeight), pageSv).Y + padBottom - remY;

        if (pageSv == HomePage && FindAncestor<Shelf>(fe) is { } shelf)
        {
            var shelfTop = shelf.TranslatePoint(new Point(0, 0), pageSv).Y - 12 - remY;
            if (cardBottom - shelfTop <= pageSv.ViewportHeight - topSafe)
                cardTop = Math.Min(cardTop, shelfTop);
        }

        if (cardBottom > pageSv.ViewportHeight)
            SmoothScroll.To(pageSv, tgtY + (cardBottom - pageSv.ViewportHeight), horizontal: false, speed: vSpeed);
        else if (cardTop < topSafe)
            SmoothScroll.To(pageSv, tgtY + (cardTop - topSafe), horizontal: false, speed: vSpeed);

        SetTopBarSolid(Math.Max(pageSv.VerticalOffset, tgtY) > 4);
    }

    ScrollViewer? FindPageScroller(DependencyObject d)
    {
        for (var cur = d; cur != null && cur != Pages; cur = VisualTreeHelper.GetParent(cur))
        {
            if (cur is ScrollViewer sv && (sv == HomePage || sv == LibraryPage || sv == DetailsPage || sv == FoldersPage || sv == PlaylistsPage || sv == DiscoverPage.ScrollHost || sv.IsDescendantOf(SettingsPage)))
                return sv;
        }
        return null;
    }

    static bool FocusListItem(ListBox list, int index = -1)
    {
        if (list.Items.Count == 0) return false;
        var idx = index >= 0 && index < list.Items.Count ? index : Math.Max(0, list.SelectedIndex);
        list.SelectedIndex = idx;
        ListBoxItem? lbi = list.ItemContainerGenerator.ContainerFromIndex(idx) as ListBoxItem;
        if (lbi == null)
        {
            list.ApplyTemplate();
            list.UpdateLayout();
            lbi = list.ItemContainerGenerator.ContainerFromIndex(idx) as ListBoxItem;
            if (lbi == null)
            {
                list.ScrollIntoView(list.Items[idx]);
                lbi = list.ItemContainerGenerator.ContainerFromIndex(idx) as ListBoxItem;
            }
        }
        if (lbi == null) return list.Focus();
        // Suppress WPF's instant BringIntoView so GotKeyboardFocus -> EnsureKeyboardTargetInView eases both axes smoothly.
        static void SuppressBring(object? _, RequestBringIntoViewEventArgs ev) => ev.Handled = true;
        lbi.RequestBringIntoView += SuppressBring;
        try { return lbi.Focus() || Keyboard.Focus(lbi) == lbi; }
        finally { lbi.RequestBringIntoView -= SuppressBring; }
    }

    static FrameworkElement? FirstFocusable(DependencyObject root)
    {
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (child is FrameworkElement fe && fe.IsVisible && fe.IsEnabled && fe.Focusable && child is not ScrollViewer)
                return fe;
            if (child is UIElement { IsVisible: true } && FirstFocusable(child) is { } hit)
                return hit;
        }
        return null;
    }

    bool RestoreListFocusNoVerticalJump(ListBox? list, int idx, ScrollViewer scroller, double? scrollY)
    {
        if (scrollY is { } offset)
        {
            scroller.UpdateLayout();
            SmoothScroll.SnapTo(scroller, offset);
            SetTopBarSolid(scroller.VerticalOffset > 4);
        }
        if (list is not { IsVisible: true } || idx < 0 || idx >= list.Items.Count) return false;
        list.SelectedIndex = idx;
        if (list.ItemContainerGenerator.ContainerFromIndex(idx) is not ListBoxItem lbi)
        {
            list.ApplyTemplate();
            list.UpdateLayout();
            if (list.ItemContainerGenerator.ContainerFromIndex(idx) is ListBoxItem built) lbi = built;
            else return false;
        }
        static void SuppressBring(object? _, RequestBringIntoViewEventArgs ev) => ev.Handled = true;
        lbi.RequestBringIntoView += SuppressBring;
        bool ok;
        try { ok = lbi.Focus() || Keyboard.Focus(lbi) == lbi; }
        finally { lbi.RequestBringIntoView -= SuppressBring; }
        if (scrollY is { } offset2)
        {
            SmoothScroll.SnapTo(scroller, offset2);
            SetTopBarSolid(scroller.VerticalOffset > 4);
        }
        return ok;
    }

    bool FocusFirstSync()
    {
        if (Stage.Visibility == Visibility.Visible) return false;
        switch (_page)
        {
            case Page.Home:
                if (_restoreHome)
                {
                    var y = _homeReturnScroll;
                    var retList = _homeReturnList;
                    var retIdx = _homeReturnIndex;
                    var retCtrl = _homeReturnControl;
                    ClearHomePosition();
                    if (RestoreListFocusNoVerticalJump(retList, retIdx, HomePage, y)) return true;
                    if (retCtrl is { IsVisible: true, IsEnabled: true } && retCtrl.Focus())
                    {
                        if (y is { } offset2)
                        {
                            SmoothScroll.SnapTo(HomePage, offset2);
                            SetTopBarSolid(HomePage.VerticalOffset > 4);
                        }
                        return true;
                    }
                }
                if (Billboard.Visibility == Visibility.Visible && Billboard.PrimaryButton.Focus()) return true;
                if (HomeRows.Visibility == Visibility.Visible)
                {
                    foreach (var c in HomeRows.Children.OfType<Shelf>().Where(s => s.Visibility == Visibility.Visible))
                        if (FocusListItem(c.List)) return true;
                }
                return FirstFocusable(HomePage)?.Focus() == true;
            case Page.Library:
                if (_resetLibraryScroll)
                {
                    _resetLibraryScroll = false;
                    if (LibGrid.Visibility == Visibility.Visible && RestoreListFocusNoVerticalJump(LibGrid, 0, LibraryPage, 0)) return true;
                    if (LibList.Visibility == Visibility.Visible && RestoreListFocusNoVerticalJump(LibList, 0, LibraryPage, 0)) return true;
                    LibraryPage.ScrollToTop();
                    return FirstFocusable(LibraryPage)?.Focus() == true;
                }
                if (LibGrid.Visibility == Visibility.Visible && FocusListItem(LibGrid)) return true;
                if (LibList.Visibility == Visibility.Visible && FocusListItem(LibList)) return true;
                return FirstFocusable(LibraryPage)?.Focus() == true;
            case Page.Details:
                if (_restoreDetails)
                {
                    var dy = _restoreDetailsScroll;
                    var castIdx = _restoreDetailsCastIndex;
                    _restoreDetails = false;
                    _restoreDetailsScroll = null;
                    _restoreDetailsCastIndex = -1;
                    if (RestoreListFocusNoVerticalJump(DCast, castIdx, DetailsPage, dy)) return true;
                }
                return DPlay.Focus();
            case Page.Discover:
                DiscoverPage.FocusInitial();
                return true;
            case Page.DiscoverDetails:
                return DiscoverDetailsPage.FocusPrimaryAction();
            case Page.Folders:
                return FirstFocusable(FoldersPage)?.Focus() == true;
            case Page.Playlists:
                return FirstFocusable(PlaylistsPage)?.Focus() == true;
            case Page.Snapshots:
                return SnapshotsPage.FocusFirstTile() || FirstFocusable(SnapshotsPage)?.Focus() == true;
            case Page.Tdm:
                return TdmPage.FocusFirst() || FirstFocusable(TdmPage)?.Focus() == true;
            case Page.Settings:
                return FirstFocusable(SettingsPage)?.Focus() == true;
        }
        return false;
    }

    void FocusFirstInPage()
    {
        Dispatcher.BeginInvoke(() =>
        {
            // Typing in the field must not hand the focus to the page the search just rendered, and the keys of the
            // in-app keyboard keep the focus while a page change renders behind them.
            if (Keyboard.FocusedElement is DependencyObject d && (KeyPadHost.IsAncestorOf(d) || (d == SearchBox && SearchBox.Text.Length > 0))) return;
            FocusFirstSync();
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    bool FocusHeader()
    {
        var active = NavPills
            .FirstOrDefault(r => r.IsChecked == true && r.IsVisible)
            ?? NavHome;
        return active.Focus();
    }

    void OnBrowseKey(object sender, KeyEventArgs e)
    {
        if (Stage.Visibility == Visibility.Visible) return;
        if (_introActive || _introFading)
        {
            if (_introActive && !e.IsRepeat) FinishIntro(fadeMs: 280);
            e.Handled = true;
            return;
        }
        if (_trailerFullscreen)
        {
            if (e.Key is Key.Escape or Key.Back or Key.BrowserBack)
            {
                CloseTrailer();
                e.Handled = true;
            }
            return;
        }
        if (_resumeTorrentCts != null && e.Key is Key.Escape or Key.Back or Key.BrowserBack)
        {
            CancelResumeTorrent();
            e.Handled = true;
            return;
        }
        if (_trailerLoadingActive && e.Key is Key.Escape or Key.Back or Key.BrowserBack)
        {
            CloseTrailer();
            e.Handled = true;
            return;
        }
        if (KeyPadHost.Visibility == Visibility.Visible && e.Key is Key.Escape or Key.BrowserBack)
        {
            HideKeyboard();
            e.Handled = true;
            return;
        }
        if (_page == Page.Snapshots && SnapshotsPage.IsLightboxOpen)
        {
            // The large view owns these keys: Esc resets zoom before closing, arrows step,
            // Delete deletes, Tab stays trapped inside. The page handles them; the browse
            // traversal must not steal them first (it used to send Esc to the header).
            if (e.Key is Key.Escape or Key.Left or Key.Right or Key.Delete or Key.Tab) return;
        }
        if (Keyboard.FocusedElement is System.Windows.Controls.MenuItem or System.Windows.Controls.ContextMenu) return;
        if (Keyboard.FocusedElement is ComboBox { IsDropDownOpen: true }) return;

        var focused = Keyboard.FocusedElement as DependencyObject;
        if (focused is TextBox or PasswordBox)
        {
            if (e.Key == Key.Escape)
            {
                if (focused == SearchBox && SearchBox.Text.Length > 0) SearchBox.Text = "";
                else FocusFirstInPage();
                e.Handled = true;
            }
            else if (e.Key == Key.Up && focused == SearchBox && TopBar.IsKeyboardFocusWithin)
            {
                e.Handled = true;
            }
            else if (e.Key == Key.Up && focused == SizeBox)
            {
                FocusHeader();
                e.Handled = true;
            }
            else if (e.Key == Key.Down && focused == SearchBox)
            {
                FocusFirstInPage();
                e.Handled = true;
            }
            else if (e.Key is Key.Left or Key.Right && focused == SearchBox && TopBar.IsKeyboardFocusWithin)
            {
                // When collapsed to the magnifying-glass icon, Left/Right always move across the top bar instead of an invisible caret.
                if (_searchExpanded)
                {
                    if (e.Key == Key.Left && (SearchBox.CaretIndex > 0 || SearchBox.SelectionLength > 0)) return;
                    if (e.Key == Key.Right && (SearchBox.CaretIndex < SearchBox.Text.Length || SearchBox.SelectionLength > 0)) return;
                }
                HeaderTraverse(SearchBox, e.Key == Key.Right);
                e.Handled = true;
            }
            return;
        }

        if (e.Key == Key.BrowserHome)
        {
            Navigate("home");
            FocusFirstInPage();
            e.Handled = true;
            return;
        }

        if (e.Key is Key.Escape or Key.BrowserBack)
        {
            if (_page == Page.DiscoverDetails && DiscoverDetailsPage.TryCloseTorrentDialog())
            {
                e.Handled = true;
            }
            else if (_page == Page.DiscoverDetails)
            {
                DiscoverDetailsPage.CancelAll();
                SetNav("discover");
                ShowPage(Page.Discover, focusFirst: false);
                _ = DiscoverPage.ActivateAsync(focusFirst: false);
                Dispatcher.BeginInvoke(() => DiscoverPage.RestoreLastOpenedFocus(), System.Windows.Threading.DispatcherPriority.Loaded);
                e.Handled = true;
            }
            else if (_page == Page.Discover && !DiscoverPage.IsGenreDropDownOpen && DiscoverPage.IsInRowView)
            {
                _ = DiscoverPage.ReturnFromRowViewAsync(focusBack: FocusMode.GetKeyboard(this));
                e.Handled = true;
            }
            else if (_page == Page.Details)
            {
                OnDetailsBack(this, new RoutedEventArgs());
                e.Handled = true;
            }
            else if (_page == Page.Library && _libMode == "person")
            {
                FocusMode.SetKeyboard(this, true);
                ClearSearchQuietly();
                ReturnFromPerson();
                e.Handled = true;
            }
            else if (_page == Page.Library && _libMode is "genre" or "collection" or "search")
            {
                FocusMode.SetKeyboard(this, true);
                ClearSearchQuietly();
                ReturnToHome();
                e.Handled = true;
            }
            else if (Pages.IsKeyboardFocusWithin)
            {
                FocusHeader();
                e.Handled = true;
            }
            return;
        }

        if (e.Key == Key.Enter && focused is RadioButton rb && rb.IsEnabled)
        {
            rb.IsChecked = true;
            rb.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Enter && focused is CheckBox cb && cb.IsEnabled)
        {
            cb.IsChecked = !(cb.IsChecked == true);
            cb.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Enter && _page == Page.Library && SortBox.IsKeyboardFocusWithin && !SortBox.IsDropDownOpen)
        {
            SortBox.IsDropDownOpen = true;
            e.Handled = true;
            return;
        }

        if (e.Key is not (Key.Up or Key.Down or Key.Left or Key.Right)) return;

        // If focus is sitting on the window or a ScrollViewer instead of a card/button, grab the first item so arrow keys don't just scroll.
        if (focused == null || ReferenceEquals(focused, this) || ReferenceEquals(focused, Pages) || focused is ScrollViewer)
        {
            if (FocusFirstSync()) { e.Handled = true; return; }
        }

        // Top bar: Left/Right walk the pills and the fields, Down drops into the active page, Up stays put.
        if (TopBar.IsKeyboardFocusWithin)
        {
            if (e.Key == Key.Up)
            {
                e.Handled = true;
            }
            else if (e.Key == Key.Down)
            {
                FocusFirstInPage();
                e.Handled = true;
            }
            else if (focused is FrameworkElement fe && e.Key is Key.Left or Key.Right)
            {
                HeaderTraverse(fe, e.Key == Key.Right);
                e.Handled = true;
            }
            return;
        }

        // If GenreBox dropdown is open in Discover, let it process Up/Down/Enter/Escape natively.
        if (_page == Page.Discover && DiscoverPage.IsGenreDropDownOpen)
            return;

        // Discover details page: deterministic D-Pad / arrow navigation with bottom clamping.
        if (_page == Page.DiscoverDetails && focused is UIElement discDetFocused && DiscoverDetailsPage.HandleArrowNavigation(e.Key, discDetFocused))
        {
            e.Handled = true;
            return;
        }

        // Snapshots page: deterministic D-Pad / arrow navigation across toolbar and tile grid.
        if (_page == Page.Snapshots && focused is UIElement snapFocused && SnapshotsPage.HandleArrowNavigation(e.Key, snapFocused))
        {
            e.Handled = true;
            return;
        }

        // Discover page: Up/Down between poster rows and FilterBar; Left/Right across FilterBar & Clear filters.
        if (_page == Page.Discover && focused is UIElement discFocused && DiscoverPage.HandleArrowNavigation(e.Key, discFocused))
        {
            e.Handled = true;
            return;
        }

        // Home page: Up/Down between header, visible shelves, and Customise Home button; Left from first card jumps to the top bar.
        if (_page == Page.Home && focused != null)
        {
            if (FindAncestor<Shelf>(focused) is { } shelf)
            {
                var visible = HomeRows.Children.OfType<FrameworkElement>().Where(c => c.IsVisible && (c is Shelf or Button)).ToList();
                var idx = visible.IndexOf(shelf);
                if (e.Key is Key.Up or Key.Down && idx >= 0)
                {
                    var nextIdx = idx + (e.Key == Key.Down ? 1 : -1);
                    if (nextIdx >= 0 && nextIdx < visible.Count)
                    {
                        if (visible[nextIdx] is Shelf targetShelf) FocusListItem(targetShelf.List);
                        else visible[nextIdx].Focus();
                    }
                    else if (e.Key == Key.Up)
                    {
                        if (Billboard.Visibility == Visibility.Visible) Billboard.PrimaryButton.Focus();
                        else FocusHeader();                        // the top bar sits above the first shelf
                        SmoothScroll.To(HomePage, 0, horizontal: false, speed: 13.0);
                    }
                    e.Handled = true;
                    return;
                }
                if (e.Key == Key.Left && shelf.List.SelectedIndex <= 0)
                {
                    e.Handled = true;
                    return;
                }
            }
            else if (Billboard.Visibility == Visibility.Visible && Billboard.IsKeyboardFocusWithin)
            {
                if (e.Key == Key.Up)
                {
                    FocusHeader();
                    SmoothScroll.To(HomePage, 0, horizontal: false, speed: 13.0);
                }
                else if (e.Key == Key.Down)
                {
                    var visible = HomeRows.Children.OfType<FrameworkElement>().Where(c => c.IsVisible && (c is Shelf or Button)).ToList();
                    if (visible.FirstOrDefault() is Shelf firstShelf) FocusListItem(firstShelf.List);
                    else visible.FirstOrDefault()?.Focus();
                }
                else if (e.Key == Key.Right && ReferenceEquals(focused, Billboard.PrimaryButton))
                {
                    Billboard.SecondaryButton.Focus();
                }
                else if (e.Key == Key.Left && ReferenceEquals(focused, Billboard.SecondaryButton))
                {
                    Billboard.PrimaryButton.Focus();
                }
                e.Handled = true;
                return;
            }
            else if (focused is Button btn && HomeRows.Children.Contains(btn))
            {
                if (e.Key == Key.Up)
                {
                    var lastShelf = HomeRows.Children.OfType<Shelf>().LastOrDefault(s => s.IsVisible);
                    if (lastShelf != null) FocusListItem(lastShelf.List);
                    e.Handled = true;
                    return;
                }
                if (e.Key == Key.Down) { e.Handled = true; return; } // already at the very bottom of Home
                if (e.Key == Key.Left) { e.Handled = true; return; }
            }
        }

        // Details page: D-Pad traversal across action buttons, seasons, episodes, cast, extras, and version.
        if (_page == Page.Details && focused != null)
        {
            if (FindAncestor<ListBox>(focused) == DEpisodes)
            {
                if (e.Key == Key.Up)
                {
                    var smallBtns = new FrameworkElement[] { DWatched, DFavourite, DPlaylist, DMore }.Where(x => x.IsVisible && x.IsEnabled).ToList();
                    if (DSeasons.IsVisible && DSeasons.Children.Count > 0) (DSeasons.Children.OfType<RadioButton>().FirstOrDefault(r => r.IsChecked == true) ?? DSeasons.Children[0]).Focus();
                    else (smallBtns.FirstOrDefault() ?? DPlay).Focus();
                    e.Handled = true;
                    return;
                }
                if (e.Key == Key.Down)
                {
                    if (DCastBlock.IsVisible) FocusListItem(DCast);
                    else if (DExtrasBlock.IsVisible) FirstFocusable(DExtrasBlock)?.Focus();
                    else if (DVersion.IsVisible) DVersion.Focus();
                    e.Handled = true;
                    return;
                }
                if (e.Key == Key.Left && DEpisodes.SelectedIndex <= 0)
                {
                    e.Handled = true;
                    return;
                }
            }
            else if (FindAncestor<ListBox>(focused) == DCast)
            {
                if (e.Key == Key.Up)
                {
                    var smallBtns = new FrameworkElement[] { DWatched, DFavourite, DPlaylist, DMore }.Where(x => x.IsVisible && x.IsEnabled).ToList();
                    if (DShowBlock.IsVisible && FocusListItem(DEpisodes)) { }
                    else (smallBtns.FirstOrDefault() ?? DPlay).Focus();
                    e.Handled = true;
                    return;
                }
                if (e.Key == Key.Down)
                {
                    if (DExtrasBlock.IsVisible) FirstFocusable(DExtrasBlock)?.Focus();
                    else if (DVersion.IsVisible) DVersion.Focus();
                    e.Handled = true;
                    return;
                }
                if (e.Key == Key.Left && DCast.SelectedIndex <= 0)
                {
                    e.Handled = true;
                    return;
                }
            }
            else
            {
                var smallBtns = new FrameworkElement[] { DWatched, DFavourite, DPlaylist, DMore }.Where(x => x.IsVisible && x.IsEnabled).ToList();
                void FocusBelowActions()
                {
                    if (DSeasons.IsVisible && DSeasons.Children.Count > 0)
                        (DSeasons.Children.OfType<RadioButton>().FirstOrDefault(r => r.IsChecked == true) ?? DSeasons.Children[0]).Focus();
                    else if (DShowBlock.IsVisible && FocusListItem(DEpisodes)) { }
                    else if (DCastBlock.IsVisible) FocusListItem(DCast);
                    else if (DExtrasBlock.IsVisible) FirstFocusable(DExtrasBlock)?.Focus();
                    else if (DVersion.IsVisible) DVersion.Focus();
                }

                if (ReferenceEquals(focused, DPlay))
                {
                    if (e.Key == Key.Down)
                    {
                        if (smallBtns.Count > 0) smallBtns[0].Focus();
                        else FocusBelowActions();
                        e.Handled = true;
                        return;
                    }
                    if (e.Key == Key.Up) { FirstFocusable(DHero)?.Focus(); e.Handled = true; return; }
                    if (e.Key == Key.Left) { e.Handled = true; return; }
                    if (e.Key == Key.Right) { e.Handled = true; return; }
                }

                var smallIdx = smallBtns.FindIndex(x => ReferenceEquals(x, focused));
                if (smallIdx >= 0)
                {
                    if (e.Key == Key.Right && smallIdx < smallBtns.Count - 1) { smallBtns[smallIdx + 1].Focus(); e.Handled = true; return; }
                    if (e.Key == Key.Left)
                    {
                        if (smallIdx > 0) smallBtns[smallIdx - 1].Focus();
                        e.Handled = true;
                        return;
                    }
                    if (e.Key == Key.Down) { FocusBelowActions(); e.Handled = true; return; }
                    if (e.Key == Key.Up) { DPlay.Focus(); e.Handled = true; return; }
                }
                else if (FindAncestor<WrapPanel>(focused) == DSeasons)
                {
                    var seasons = DSeasons.Children.OfType<RadioButton>().Where(r => r.IsVisible && r.IsEnabled).ToList();
                    var sIdx = focused is RadioButton srb ? seasons.IndexOf(srb) : -1;
                    if (e.Key == Key.Right && sIdx >= 0 && sIdx < seasons.Count - 1) { seasons[sIdx + 1].Focus(); e.Handled = true; return; }
                    if (e.Key == Key.Left)
                    {
                        if (sIdx > 0) seasons[sIdx - 1].Focus();
                        e.Handled = true;
                        return;
                    }
                    if (e.Key == Key.Up) { (smallBtns.FirstOrDefault() ?? DPlay).Focus(); e.Handled = true; return; }
                    if (e.Key == Key.Down && FocusListItem(DEpisodes)) { e.Handled = true; return; }
                }
                else if (e.Key == Key.Up && (DVersion.IsKeyboardFocusWithin || DExtrasBlock.IsKeyboardFocusWithin))
                {
                    if (DCastBlock.IsVisible) FocusListItem(DCast);
                    else if (DShowBlock.IsVisible && FocusListItem(DEpisodes)) { }
                    else (smallBtns.FirstOrDefault() ?? DPlay).Focus();
                    e.Handled = true;
                    return;
                }
                else if (e.Key == Key.Down && DExtrasBlock.IsKeyboardFocusWithin)
                {
                    if (DVersion.IsVisible) DVersion.Focus();
                    e.Handled = true;
                    return;
                }
                else if (e.Key == Key.Down && DVersion.IsKeyboardFocusWithin && !DVersion.IsDropDownOpen)
                {
                    e.Handled = true;
                    return;
                }
            }
        }

        // Library header + grid/list: full D-Pad traversal across header controls and items; Up from library header returns to top bar.
        if (_page == Page.Library && focused != null)
        {
            var libHdr = new FrameworkElement[] { FilterAll, FilterUnwatched, FilterProgress, SortBox, ViewGrid, ViewList, SizeBox }
                .Where(x => x.IsVisible && x.IsEnabled).ToList();
            var hdrIdx = libHdr.FindIndex(x => ReferenceEquals(x, focused) || x.IsKeyboardFocusWithin);
            if (hdrIdx >= 0)
            {
                var cur = libHdr[hdrIdx];
                if (ReferenceEquals(cur, SortBox) && SortBox.IsDropDownOpen) return;
                if (ReferenceEquals(cur, SizeBox))
                {
                    if (e.Key == Key.Left && (SizeBox.CaretIndex > 0 || SizeBox.SelectionLength > 0)) return;
                    if (e.Key == Key.Right && (SizeBox.CaretIndex < SizeBox.Text.Length || SizeBox.SelectionLength > 0)) return;
                }
                if (e.Key == Key.Up) { SmoothScroll.To(LibraryPage, 0, horizontal: false, speed: 13.0); FocusHeader(); e.Handled = true; return; }
                if (e.Key == Key.Down)
                {
                    if (LibGrid.IsVisible) FocusListItem(LibGrid);
                    else if (LibList.IsVisible) FocusListItem(LibList);
                    e.Handled = true;
                    return;
                }
                if (e.Key == Key.Right)
                {
                    if (hdrIdx < libHdr.Count - 1) libHdr[hdrIdx + 1].Focus();
                    e.Handled = true;
                    return;
                }
                if (e.Key == Key.Left)
                {
                    if (hdrIdx > 0) libHdr[hdrIdx - 1].Focus();
                    e.Handled = true;
                    return;
                }
            }
            if (e.Key == Key.Up && LibList.IsVisible && LibList.IsKeyboardFocusWithin && LibList.SelectedIndex <= 0)
            {
                SmoothScroll.To(LibraryPage, 0, horizontal: false, speed: 13.0);
                libHdr.FirstOrDefault()?.Focus();
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Up && LibGrid.IsVisible && LibGrid.IsKeyboardFocusWithin && focused is ListBoxItem upLbi
                && (ScrollForward.FindScroller(LibGrid)?.VerticalOffset ?? 0) < 2 && upLbi.TranslatePoint(new Point(0, 0), LibGrid).Y < 40)
            {
                SmoothScroll.To(LibraryPage, 0, horizontal: false, speed: 13.0);
                libHdr.FirstOrDefault()?.Focus();
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Left && focused is ListBoxItem lbi)
            {
                if (LibList.IsVisible && LibList.IsKeyboardFocusWithin)
                {
                    e.Handled = true;
                    return;
                }
                if (LibGrid.IsVisible && LibGrid.IsKeyboardFocusWithin && lbi.TranslatePoint(new Point(0, 0), LibGrid).X < 40)
                {
                    e.Handled = true;
                    return;
                }
            }
            if (e.Key == Key.Down && focused is ListBoxItem downLbi)
            {
                if (LibList.IsVisible && LibList.IsKeyboardFocusWithin && LibList.SelectedIndex >= LibList.Items.Count - 1)
                {
                    e.Handled = true;
                    return;
                }
                if (LibGrid.IsVisible && LibGrid.IsKeyboardFocusWithin && IsLastGridRow(downLbi))
                {
                    e.Handled = true;
                    return;
                }
            }
        }

        // Folders page: row-by-row D-Pad traversal across kind toggles, action buttons, and folder rows.
        if (_page == Page.Folders && focused != null)
        {
            var rows = new List<List<FrameworkElement>>();
            void AddRow(IEnumerable<FrameworkElement> items)
            {
                var r = items.Where(x => x.IsVisible && x.IsEnabled && x.Focusable).ToList();
                if (r.Count > 0) rows.Add(r);
            }
            AddRow(FolderKindRow.Children.OfType<FrameworkElement>());
            AddRow(FolderActionRow.Children.OfType<FrameworkElement>());
            for (int i = 0; i < FolderList.Items.Count; i++)
                if (FolderList.ItemContainerGenerator.ContainerFromIndex(i) is DependencyObject rowHost)
                    AddRow(CollectFocusables(rowHost));

            int rIdx = -1, cIdx = -1;
            for (int r = 0; r < rows.Count && rIdx < 0; r++)
            {
                var c = rows[r].FindIndex(x => ReferenceEquals(x, focused) || x.IsKeyboardFocusWithin);
                if (c >= 0) { rIdx = r; cIdx = c; }
            }
            if (rIdx >= 0)
            {
                if (e.Key == Key.Right)
                {
                    if (cIdx < rows[rIdx].Count - 1) rows[rIdx][cIdx + 1].Focus();
                    e.Handled = true;
                    return;
                }
                if (e.Key == Key.Left)
                {
                    if (cIdx > 0) rows[rIdx][cIdx - 1].Focus();
                    e.Handled = true;
                    return;
                }
                if (e.Key == Key.Up)
                {
                    if (rIdx > 0)
                    {
                        var target = rows[rIdx - 1][Math.Min(cIdx, rows[rIdx - 1].Count - 1)];
                        target.Focus();
                        target.BringIntoView();
                    }
                    else
                    {
                        FocusHeader();
                    }
                    e.Handled = true;
                    return;
                }
                if (e.Key == Key.Down)
                {
                    if (rIdx < rows.Count - 1)
                    {
                        var target = rows[rIdx + 1][Math.Min(cIdx, rows[rIdx + 1].Count - 1)];
                        target.Focus();
                        target.BringIntoView();
                    }
                    e.Handled = true;
                    return;
                }
            }
        }

        // Prevent ScrollViewer from hijacking Up/Down when focus is on a Button/RadioButton/CheckBox inside Pages.
        if (e.Key is Key.Up or Key.Down && focused is UIElement ue && Pages.IsKeyboardFocusWithin && FindAncestor<ListBox>(focused) == null)
        {
            ue.MoveFocus(new TraversalRequest(e.Key == Key.Down ? FocusNavigationDirection.Down : FocusNavigationDirection.Up));
            e.Handled = true;
        }
    }

    static T? FindAncestor<T>(DependencyObject d) where T : DependencyObject
    {
        while (d != null)
        {
            if (d is T t) return t;
            d = d is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D
                ? System.Windows.Media.VisualTreeHelper.GetParent(d)
                : LogicalTreeHelper.GetParent(d);
        }
        return null;
    }

    static IEnumerable<FrameworkElement> CollectFocusables(DependencyObject root)
    {
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (child is FrameworkElement fe && fe.IsVisible && fe.IsEnabled && fe.Focusable)
                yield return fe;
            else if (child is UIElement { IsVisible: true })
                foreach (var sub in CollectFocusables(child))
                    yield return sub;
        }
    }

    Storyboard? _auroraStory;
    bool _updateBubbleShown;
    bool _updateBubbleDismissed;
    Lumina.Updates.UpdateInfo? _availableUpdate;

    void UpdateAurora()
    {
        bool show = Lumina.Themes.ThemeManager.IsAurora && Stage.Visibility != Visibility.Visible;
        AuroraBg.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        UpdateMenuBubble();
        if (!show || _introActive || !SystemParameters.ClientAreaAnimation)
        {
            _auroraStory?.Stop();
            return;
        }
        if (_auroraStory == null)
        {
            var sb = new Storyboard();
            Timeline.SetDesiredFrameRate(sb, 24);
            void Drift(DependencyObject target, DependencyProperty prop, double from, double to, double sec)
            {
                var a = new DoubleAnimation(from, to, TimeSpan.FromSeconds(sec))
                {
                    AutoReverse = true,
                    RepeatBehavior = RepeatBehavior.Forever,
                    EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
                };
                Storyboard.SetTarget(a, target);
                Storyboard.SetTargetProperty(a, new PropertyPath(prop));
                sb.Children.Add(a);
            }
            Drift(AuroraOrb1, TranslateTransform.XProperty, 0, 140, 18);
            Drift(AuroraOrb1, TranslateTransform.YProperty, 0, 70, 22);
            Drift(AuroraOrb2, TranslateTransform.XProperty, 0, -150, 24);
            Drift(AuroraOrb2, TranslateTransform.YProperty, 0, 90, 20);
            Drift(AuroraOrb3, TranslateTransform.XProperty, 0, -120, 26);
            Drift(AuroraOrb3, TranslateTransform.YProperty, 0, -80, 19);
            _auroraStory = sb;
        }
        _auroraStory.Begin();
    }

    // Short fade and rise so a page change reads as a change. Skipped when Windows animations are off.
    static void Fade(FrameworkElement e)
    {
        if (!SystemParameters.ClientAreaAnimation) { e.Opacity = 1; return; }
        var t = new TranslateTransform(0, 10);
        e.RenderTransform = t;
        e.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)));
        t.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(10, 0, TimeSpan.FromMilliseconds(260)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
    }

    bool _navPreviewWired;
    RadioButton? _navHovered;

    void WireNavPreview()
    {
        if (_navPreviewWired) return;
        _navPreviewWired = true;
        // Keep the preview pinned while the pointer crosses the margin gap inside NavRow so the checked tab never flashes back on.
        NavRow.MouseLeave += (_, _) =>
        {
            _navHovered = null;
            UpdateNavPreview();
        };
        foreach (var r in NavPills)
        {
            r.MouseEnter += (_, _) =>
            {
                _navHovered = r;
                UpdateNavPreview();
            };
            r.MouseLeave += (_, _) =>
            {
                if (!NavRow.IsMouseOver)
                {
                    _navHovered = null;
                    UpdateNavPreview();
                }
            };
            r.GotKeyboardFocus += (_, _) => UpdateNavPreview();
            r.LostKeyboardFocus += (_, _) => Dispatcher.BeginInvoke(() => UpdateNavPreview(), System.Windows.Threading.DispatcherPriority.Input);
        }
    }

    void UpdateNavPreview()
    {
        var pills = NavPills;
        RadioButton? target = null;
        if (FocusMode.GetKeyboard(this))
        {
            target = pills.FirstOrDefault(r => r.IsKeyboardFocused);
        }
        else
        {
            if (_navHovered != null && !NavRow.IsMouseOver) _navHovered = null;
            target = _navHovered ?? pills.FirstOrDefault(r => r.IsMouseOver);
        }

        foreach (var r in pills)
        {
            NavPreview.SetHighlighted(r, target != null && ReferenceEquals(r, target));
            NavPreview.SetDimChecked(r, target != null && !ReferenceEquals(r, target));
        }
    }

    void SetNav(string key)
    {
        _navKey = key;
        if (!NavRow.IsMouseOver) _navHovered = null;
        UpdateNavPreview();
        var radio = key switch
        {
            "home" => NavHome, "discover" => NavDiscover, "movies" => NavMovies, "shows" => NavShows, "resume" => NavResume, "unwatched" => NavUnwatched, "playlists" => NavPlaylists, "snapshots" => NavSnapshots, "tdm" => NavTdm, _ => null,
        };
        if (radio != null) radio.IsChecked = true;
        else foreach (var r in NavPills) r.IsChecked = false;

        // The sections that live behind the menu wear the accent on the menu button, so the current place is never a mystery.
        var inMenu = key is "folders" or "settings";
        MenuBtn.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty, inMenu ? "Lumina.Brush.Accent" : "Lumina.Brush.Text");
    }

    /// <summary>The section entries inside the overflow menu.</summary>
    IEnumerable<MenuItem> MenuItems => MenuBtn.ContextMenu?.Items.OfType<MenuItem>().Where(m => m.Focusable) ?? Enumerable.Empty<MenuItem>();

    void ClearSearchQuietly()
    {
        DiscoverPage.ClearSearchStateQuietly();
        if (SearchBox.Text.Length == 0) return;
        _quietSearch = true;
        SearchBox.Clear();
        _quietSearch = false;
        _query = "";
    }

    void Navigate(string key)
    {
        if (key != "settings") _micMonitor.Stop();
        if (key != "discover") { DiscoverPage.Deactivate(); DiscoverDetailsPage.CancelAll(); }
        if (key != "tdm") TdmPage.Deactivate();
        _detailsKey = null;
        ClearSearchQuietly();
        ClearPersonReturn();
        SetNav(key);
        switch (key)
        {
            case "home": ClearHomePosition(); FillHomeSnapshots(); ShowPage(Page.Home); SmoothScroll.SnapTo(HomePage, 0); break;
            case "discover": ClearHomePosition(); ShowPage(Page.Discover); _ = DiscoverPage.OpenHomeAsync(focusFirst: FocusMode.GetKeyboard(this)); break;
            case "movies": case "shows": case "resume": case "unwatched": case "favourites": case "toprated":
                ClearHomePosition();
                _libMode = key;
                _resetLibraryScroll = true;
                ResetLibraryFilters();
                LibGrid.SelectedIndex = 0;
                LibList.SelectedIndex = 0;
                RenderLibrary();
                SmoothScroll.SnapTo(LibraryPage, 0);
                ShowPage(Page.Library);
                break;
            case "folders": ClearHomePosition(); RenderFolders(); ShowPage(Page.Folders); break;
            case "playlists": ClearHomePosition(); ShowPage(Page.Playlists); RenderPlaylists(); break;
            case "snapshots": ClearHomePosition(); ShowPage(Page.Snapshots); SnapshotsPage.Open(); break;
            case "tdm": ClearHomePosition(); ShowPage(Page.Tdm); TdmPage.Open(); break;
            case "settings": ClearHomePosition(); LoadSettings(); ShowPage(Page.Settings); break;
        }
    }

    void OnNav(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { CommandParameter: string key }) Navigate(key);
    }

    bool _resetLibraryScroll;
    GenreTile? _genre;

    /// <summary>The Library page showing one genre of films or shows.</summary>
    void OpenGenre(GenreTile g)
    {
        _detailsKey = null;
        ClearSearchQuietly();
        SetNav(g.Kind == "show" ? "shows" : "movies");
        _genre = g;
        _libMode = "genre";
        _resetLibraryScroll = true;
        ResetLibraryFilters();
        LibGrid.SelectedIndex = 0;
        LibList.SelectedIndex = 0;
        RenderLibrary();
        SmoothScroll.SnapTo(LibraryPage, 0);
        ShowPage(Page.Library);
    }

    long _collectionId;

    /// <summary>The Library page showing one of the user's collections, in release order (issue #16).</summary>
    void OpenCollection(long id)
    {
        _detailsKey = null;
        ClearSearchQuietly();
        _collectionId = id;
        _libMode = "collection";
        _resetLibraryScroll = true;
        ResetLibraryFilters();
        LibGrid.SelectedIndex = 0;
        LibList.SelectedIndex = 0;
        RenderLibrary();
        SmoothScroll.SnapTo(LibraryPage, 0);
        ShowPage(Page.Library);
    }

    long _personId;
    string _personName = "";

    /// <summary>A cast card was pressed: open the person's page.</summary>
    void OnCastClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject d && ItemsControl.ContainerFromElement(DCast, d) is ListBoxItem { DataContext: CastCard { HasPerson: true } card } lbi)
        {
            lbi.IsSelected = true;
            OpenPerson(card.PersonId, card.Name);
        }
    }

    void OnCastKey(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Enter or Key.Space && DCast.SelectedItem is CastCard { HasPerson: true } card)
        {
            OpenPerson(card.PersonId, card.Name);
            e.Handled = true;
        }
    }

    /// <summary>The Library page showing the titles in your library a person is in, above what TMDB says about them (fetched once, then kept).</summary>
    void OpenPerson(long id, string name)
    {
        if (_page == Page.Details)
        {
            _personReturnDetailsKey = _detailsKey ?? _entry?.Key;
            _personReturnPrevPage = _prevPage;
            _personReturnLibMode = _libMode;
            _personReturnScroll = DetailsPage.VerticalOffset;
            _personReturnCastIndex = DCast.SelectedIndex;
            if (_personReturnCastIndex < 0 && Keyboard.FocusedElement is DependencyObject d && FindAncestor<ListBoxItem>(d) is { } lbi && DCast.IsAncestorOf(lbi))
                _personReturnCastIndex = DCast.ItemContainerGenerator.IndexFromContainer(lbi);
            _detailsReplacedSincePerson = false;
        }
        _detailsKey = null;
        ClearSearchQuietly();
        _personId = id;
        _personName = name;
        _libMode = "person";
        _resetLibraryScroll = true;
        ResetLibraryFilters();
        LibGrid.SelectedIndex = 0;
        LibList.SelectedIndex = 0;
        RenderLibrary();
        SmoothScroll.SnapTo(LibraryPage, 0);
        ShowPage(Page.Library);
        if (Db.GetPerson(id) == null && !string.IsNullOrEmpty(Config.TmdbKey)) _ = LoadPerson(id);
    }

    async Task LoadPerson(long id)
    {
        try
        {
            if (await Tmdb.PersonAsync(id) is { } p) Db.SetPerson(p);
        }
        catch (Exception e) when (e is System.Net.Http.HttpRequestException or TaskCanceledException or System.Text.Json.JsonException) { return; }   // the page works without it
        if (_libMode == "person" && _personId == id) RenderLibrary();
    }

    Collection? CurrentCollection => _libMode == "collection" ? Db.Collections().Concat(Db.BoxSets()).FirstOrDefault(c => c.Id == _collectionId) : null;

    void OnTile(object sender, RoutedEventArgs e)
    {
        if (sender is Button { CommandParameter: string key }) Navigate(key);
    }

    void OnBannerSettings(object sender, RoutedEventArgs e) => Navigate("settings");

    bool _suppressSearchKeyboard;

    bool _searchExpanded;
    const double CollapsedSearchWidth = 38;
    double ExpandedSearchWidth => ActualWidth >= 1260 ? 260 : 210;

    void SetSearchExpanded(bool expanded)
    {
        if (_searchExpanded == expanded) return;
        _searchExpanded = expanded;
        double targetW = expanded ? ExpandedSearchWidth : CollapsedSearchWidth;
        double targetOpacity = expanded ? 1.0 : 0.0;
        if (!SystemParameters.ClientAreaAnimation)
        {
            SearchField.BeginAnimation(WidthProperty, null);
            SearchInputWrap.BeginAnimation(OpacityProperty, null);
            SearchField.Width = targetW;
            SearchInputWrap.Opacity = targetOpacity;
            return;
        }
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        SearchField.BeginAnimation(WidthProperty,
            new DoubleAnimation(double.IsNaN(SearchField.Width) ? CollapsedSearchWidth : SearchField.Width, targetW, TimeSpan.FromMilliseconds(expanded ? 220 : 180)) { EasingFunction = ease });
        SearchInputWrap.BeginAnimation(OpacityProperty,
            new DoubleAnimation(SearchInputWrap.Opacity, targetOpacity, TimeSpan.FromMilliseconds(expanded ? 180 : 130)) { EasingFunction = ease });
    }

    // An air mouse has no keyboard, so a click or tap in the search field opens the keyboard inside the window.
    // Arriving with the arrow keys does not open it by itself: Enter (the OK button of the air mouse) opens it.
    void OnSearchFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (_suppressSearchKeyboard) return;
        if (!FocusMode.GetKeyboard(this) && InputManager.Current.MostRecentInputDevice is MouseDevice or StylusDevice or TouchDevice) ShowKeyboard(SearchBox);
    }

    // A click in the field opens it again even when the field already has the focus, e.g. after Escape or the close key.
    void OnSearchClick(object sender, MouseButtonEventArgs e)
    {
        if (!SearchBox.IsKeyboardFocusWithin) SearchBox.Focus();
        ShowKeyboard(SearchBox);
    }

    // Enter opens it with the focus in the keys, so the arrow keys pick a key and Enter types it.
    void OnSearchEnter(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        ShowKeyboard(SearchBox, keys: true);
        e.Handled = true;
    }

    /// <summary>True when the click landed inside the search field or the keyboard, so the keyboard stays.</summary>
    bool InSearchArea(object source) =>
        source is DependencyObject d
        && (d == SearchField || SearchField.IsAncestorOf(d) || d == SearchBox || SearchBox.IsAncestorOf(d) || d == KeyPadHost || (KeyPadHost.Child != null && KeyPadHost.IsAncestorOf(d)));

    // The keyboard is drawn with the app's own theme and writes into the field, so it needs no extra process.
    void ShowKeyboard(TextBox target, bool keys = false)
    {
        SetSearchExpanded(true);
        if (_keyboard == null)
        {
            _keyboard = new ScreenKeyboard(target);
            _keyboard.CloseRequested += HideKeyboard;
        }
        KeyPadHost.Child = _keyboard;
        KeyPadHost.Visibility = Visibility.Visible;
        _keyboard.FocusKeys(keys);
    }

    void HideKeyboard()
    {
        // The field takes the focus back when the keys had it, so the arrow keys carry on from the search field.
        // If search results are showing, jump straight to the first result poster.
        var inKeys = Keyboard.FocusedElement is DependencyObject d && KeyPadHost.IsAncestorOf(d);
        var toResults = (_page == Page.Library && _libMode == "search" && (LibGrid.Items.Count > 0 || LibList.Items.Count > 0))
            || (_page == Page.Discover && DiscoverPage.HasResults);
        KeyPadHost.Child = null;
        KeyPadHost.Visibility = Visibility.Collapsed;
        SetSearchExpanded(false);
        if (toResults)
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (_page == Page.Discover) { DiscoverPage.FocusFirstPoster(); return; }
                if (LibGrid.Visibility == Visibility.Visible && FocusListItem(LibGrid, 0)) return;
                if (LibList.Visibility == Visibility.Visible && FocusListItem(LibList, 0)) return;
            }, System.Windows.Threading.DispatcherPriority.Input);
            return;
        }
        // After the keys are gone the page may grab the focus; the field takes it back last without reopening the keyboard.
        if (inKeys) Dispatcher.BeginInvoke(() =>
        {
            _suppressSearchKeyboard = true;
            try { SearchBox.Focus(); }
            finally { _suppressSearchKeyboard = false; }
        }, System.Windows.Threading.DispatcherPriority.Input);
    }

    void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        if (_quietSearch) return;
        if (!_searchExpanded && SearchBox.Text.Length > 0 && SearchBox.IsKeyboardFocused) SetSearchExpanded(true);
        _query = SearchBox.Text.Trim();
        if (_page is Page.Discover or Page.DiscoverDetails)
        {
            if (_page == Page.DiscoverDetails)
            {
                DiscoverDetailsPage.CancelAll();
                SetNav("discover");
                ShowPage(Page.Discover);
            }
            DiscoverPage.SetSearchQuery(_query, immediate: false, focusFirstOnComplete: false);
            return;
        }
        if (_query.Length == 0)
        {
            if (_libMode == "search" || _page == Page.Library && _navKey == "") Navigate("home");
            return;
        }
        _detailsKey = null;
        _libMode = "search";
        SetNav("");
        ResetLibraryFilters();
        RenderLibrary();
        ShowPage(Page.Library, animate: _page != Page.Library);
    }

    // ================= data =================

    List<LibraryEntry> _allEntries = new();     // everything scanned; _entries is what the user chose to show

    void Refresh()
    {
        var items = VisibleItems();
        _allEntries = LibraryEntry.Build(items);
        var movies = AppSettings.Bool("library.showMovies"); var shows = AppSettings.Bool("library.showShows");
        _entries = _allEntries.Where(e => e.IsShow ? shows : movies).ToList();
        RefreshHome();
        if (_page == Page.Library) RenderLibrary();
        if (_page == Page.Folders) RenderFolders();
        if (_page == Page.Playlists) RenderPlaylists();   // a smart playlist's count follows scans and watching
        if (_page == Page.Snapshots) SnapshotsPage.Refresh();   // locked folders hide or reveal their moments
        if (_page == Page.Details && _detailsKey != null) ShowDetails(_detailsKey, inPlace: true);   // episode pictures, cast and scores appear as they are fetched
    }

    void RefreshHome()
    {
        var empty = _entries.Count == 0;
        KeyBanner.Visibility = !empty && string.IsNullOrEmpty(Config.TmdbKey) ? Visibility.Visible : Visibility.Collapsed;
        RefreshBillboard();

        var movies = _entries.Where(e => !e.IsShow).ToList();
        var shows = _entries.Where(e => e.IsShow).ToList();
        var unwatched = LibraryEntry.Unwatched(_entries);
        TileMoviesCount.Text = Count(movies.Count, "title");
        TileShowsCount.Text = Count(shows.Count, "show");
        TileUnwatchedCount.Text = Count(unwatched.Count, "title");
        TileFoldersCount.Text = Count(Db.Roots().Count, "folder");

        ShelfFavourites.SetItems(HomeShelves.Favourites(_entries, Db.Favourites()).Take(20));
        ShelfCollections.SetItems(Collections.Tiles(_entries, Db.Collections().Concat(Db.BoxSets())));
        ShelfFilmGenres.SetItems(HomeShelves.Genres(_entries, "movie"));
        ShelfShowGenres.SetItems(HomeShelves.Genres(_entries, "show"));
        ShelfTopRated.SetItems(HomeShelves.TopRated(_entries, "movie"));
        ShelfRecent.SetItems(LibraryEntry.RecentlyAdded(_entries));
        FillHomeSnapshots();
        // Shelves that would only repeat the one above are left out; the tiles still lead to the full lists.
        ShelfUnwatched.SetItems(unwatched.Count < _entries.Count ? unwatched.Take(20) : Array.Empty<LibraryEntry>());
        var big = _entries.Count > 8;
        ShelfMovies.SetItems(big ? movies.Take(20) : Array.Empty<LibraryEntry>());
        ShelfShows.SetItems(big ? shows.Take(20) : Array.Empty<LibraryEntry>());
        ApplyHomeSize();
        ArrangeHome();
        // An empty library still shows its snapshots row when there are moments to show;
        // the empty-state invitation sits under it instead of replacing it.
        EmptyState.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        HomeRows.Visibility = !empty || HomeSnapshots.Visibility == Visibility.Visible
            ? Visibility.Visible : Visibility.Collapsed;
        FitBillboard();
        UpdateBillboardPlayback();
    }

    /// <summary>Recent snapshots on Home, newest first; the row hides itself when there are none.</summary>
    void FillHomeSnapshots()
    {
        HomeSnapshotTiles.Children.Clear();
        List<Db.Snapshot> moments;
        try
        {
            // Same library matching as the gallery, so a moment read back from its name
            // gets Play from here on Home too, without opening the gallery first.
            foreach (var (id, source) in SnapshotGalleryLogic.LibraryAttachments(
                         Db.Snapshots(), Db.List(), m => IsLockedPath(m.Path)))
                Db.AttachSnapshotSource(id, source);
            moments = Db.Snapshots()
                .Where(m => File.Exists(m.ImagePath) && !IsLockedPath(m.SourcePath ?? ""))
                .Take(12).ToList();
        }
        catch (Microsoft.Data.Sqlite.SqliteException) { moments = new List<Db.Snapshot>(); }
        HomeSnapshots.Visibility = moments.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var moment in moments)
        {
            var current = moment;
            Border? tile = null;
            tile = SnapshotsPage.CreateTile(current,
                onOpen: () => { SnapshotsPage.ResetHover(tile); SetNav("snapshots"); ShowPage(Page.Snapshots); SnapshotsPage.OpenMoment(current.Id); },
                onPlay: () => PlayFromSnapshot(current),
                onFavorite: () => { Db.SetSnapshotFavorite(current.Id, !current.Favorite); current = current with { Favorite = !current.Favorite }; SnapshotsPage.Refresh(); });
            tile.Margin = new Thickness(4, 20, 10, 20);
            HomeSnapshotTiles.Children.Add(tile);
        }
    }

    void OnHomeSnapshotsSeeAll(object sender, RoutedEventArgs e)
    {
        SetNav("snapshots");
        ShowPage(Page.Snapshots);
        SnapshotsPage.Open();
    }

    void RefreshBillboard()
    {
        if (_entries.Count == 0)
        {
            Billboard.SetSlides(Array.Empty<BillboardSlide>());
        }
        else
        {
            const int maxSlides = 6;
            var chosen = _entries
                .Where(e => e.Backdrop is { } bp && File.Exists(bp))
                .OrderByDescending(e => e.AddedAt)
                .Take(maxSlides)
                .ToList();

            // Query DB detail/ratings and logo file existence ONLY for the <=6 winning slides.
            var slides = new List<BillboardSlide>(chosen.Count);
            foreach (var e in chosen)
            {
                var detail = e.TmdbId > 0 ? Db.GetDetail(e.Kind, e.TmdbId) : null;
                var logo = !e.TitleEdited && detail?.Logo is { } lp && File.Exists(Db.ArtPath(lp)) ? Db.ArtPath(lp) : null;
                var ratings = e.TmdbId > 0 ? Db.GetRatings(e.Kind, e.TmdbId) : new Ratings(null, null);
                var genres = e.Genres.Count > 0 ? e.Genres : detail?.Genres ?? Array.Empty<string>();
                var next = e.Next;
                var playText = e.IsShow && next.Episode is > 0
                    ? (next.CanResume ? $"Resume Episode {next.Episode}" : $"Play Episode {next.Episode}")
                    : (next.CanResume ? "Resume" : "Play");
                slides.Add(new BillboardSlide(e, e.Backdrop!, logo, ratings.Imdb, e.IsShow ? next.EpRuntime ?? detail?.Runtime : detail?.Runtime, genres, e.Overview, playText));
            }
            Billboard.SetSlides(slides);
            if (AppSettings.Bool("privacy.fetchArtwork") && !string.IsNullOrEmpty(Config.TmdbKey))
                _ = UpgradeBillboardBackdropsAsync(chosen);
        }

        bool hasHero = Billboard.Visibility == Visibility.Visible;
        HomePage.Margin = hasHero ? new Thickness(0) : new Thickness(0, 64, 0, 0);
        HomeBody.Margin = hasHero ? new Thickness(36, 14, 36, 48) : new Thickness(36, 18, 36, 48);
    }

    readonly HashSet<string> _upgradedBackdrops = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Silently upgrades any old low-res (w780) billboard backdrop to full original HD in the background.</summary>
    async Task UpgradeBillboardBackdropsAsync(List<LibraryEntry> chosen)
    {
        try
        {
            var tmdbDir = Path.GetFullPath(Db.ArtDir);
            foreach (var e in chosen)
            {
                if (e.Backdrop is not { } fp || !File.Exists(fp) || !_upgradedBackdrops.Add(fp)) continue;
                var full = Path.GetFullPath(fp);
                // Skip user-provided custom backdrops outside TMDB cache.
                if (!full.StartsWith(tmdbDir, StringComparison.OrdinalIgnoreCase)) continue;
                if (!Tmdb.IsLowResBackdrop(full)) continue;
                var rel = "/" + Path.GetRelativePath(tmdbDir, full).Replace('\\', '/');
                if (await Tmdb.UpgradeBackdropAsync(rel))
                    _ = Dispatcher.BeginInvoke(() => Billboard.ReloadBackdropIfCurrent(fp));
            }
        }
        catch (Exception ex)
        {
            Lumina.Diagnostics.Log.Error("Billboard backdrop upgrade failed", ex);
        }
    }

    internal static double ParseScale(string? raw)
    {
        var s = (raw ?? "").Trim().ToLowerInvariant();
        if (s == "small") return 0.82;
        if (s == "large") return 1.2;
        if (s == "medium" || s.Length == 0) return 1.0;
        if (double.TryParse(s.TrimEnd('%'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var n))
            return n <= 2.0 ? Math.Clamp(n, 0.5, 2.0) : Math.Clamp(n, 50.0, 200.0) / 100.0;
        return 1.0;
    }

    static string FormatPercent(string? raw) => Math.Round(ParseScale(raw) * 100).ToString("0", System.Globalization.CultureInfo.InvariantCulture);

    void ApplyHomeSize()
    {
        static System.Windows.Media.Transform ScaleOf(string key)
        {
            var s = ParseScale(AppSettings.Get(key));
            return Math.Abs(s - 1.0) < 0.001 ? System.Windows.Media.Transform.Identity : new System.Windows.Media.ScaleTransform(s, s);
        }
        var posterScale = ScaleOf("interface.homeSize");
        foreach (var s in new[] { ShelfFavourites, ShelfRecent, ShelfUnwatched, ShelfTopRated, ShelfMovies, ShelfShows })
            s.List.LayoutTransform = posterScale;
        var tileScale = ScaleOf("interface.homeGenreSize");
        foreach (var s in new[] { ShelfCollections, ShelfFilmGenres, ShelfShowGenres })
            s.List.LayoutTransform = tileScale;
    }

    /// <summary>Puts Home's rows in the order the user chose and leaves out the hidden ones (Customise Home, issue #15).</summary>
    void ArrangeHome()
    {
        ArrangeNav();   // the header sections follow the same order, live
        var shelves = new Dictionary<string, FrameworkElement>
        {
            ["favourites"] = ShelfFavourites, ["collections"] = ShelfCollections, ["recent"] = ShelfRecent, ["filmgenres"] = ShelfFilmGenres,
            ["showgenres"] = ShelfShowGenres, ["unwatched"] = ShelfUnwatched, ["toprated"] = ShelfTopRated, ["movies"] = ShelfMovies, ["shows"] = ShelfShows, ["snapshots"] = HomeSnapshots,
        };
        var (order, hidden) = HomeLayout.Parse(AppSettings.Get("interface.homeRows"));
        var desired = order.Where(id => !hidden.Contains(id)).Select(id => shelves[id]).ToList();
        var current = HomeRows.Children.OfType<FrameworkElement>().Where(c => shelves.ContainsValue(c)).ToList();
        if (current.SequenceEqual(desired)) return;

        var hadFocus = HomeRows.IsKeyboardFocusWithin;
        foreach (var s in shelves.Values) HomeRows.Children.Remove(s);
        var at = 0;
        foreach (var s in desired) HomeRows.Children.Insert(at++, s);
        if (hadFocus && Stage.Visibility != Visibility.Visible) FocusFirstInPage();
    }

    static string Count(int n, string noun) => $"{n} {noun}{(n == 1 ? "" : "s")}";

    void OpenEntry(object item)
    {
        if (item is LibraryEntry e)
        {
            if (e.Key.StartsWith("stream:", StringComparison.Ordinal))
            {
                var cacheKey = e.Key["stream:".Length..];
                if (Db.GetStreamResume(cacheKey) is { } sr) _ = ResumeTorrentStreamAsync(sr, e);
                return;
            }
            ShowDetails(e.Key);
        }
    }

    // ================= library page =================

    void ResetLibraryFilters() => FilterAll.IsChecked = true;   // sort and view are the user's standing choices, so they are not reset

    bool _syncingView;

    /// <summary>Make the header controls and the list show what the settings say.</summary>
    void ApplyLibraryView()
    {
        _syncingView = true;
        SortBox.ItemsSource ??= LibrarySort.Choices;
        SortBox.SelectedValue = LibrarySort.Name(LibrarySort.Parse(AppSettings.Get("interface.librarySort")));
        var list = AppSettings.Get("interface.libraryView") == "list";
        ViewGrid.IsChecked = !list; ViewList.IsChecked = list;
        var size = AppSettings.Get("interface.gridSize");
        SizeBox.Text = FormatPercent(size);
        SizeBox.Visibility = list ? Visibility.Collapsed : Visibility.Visible;
        SizeUnit.Visibility = list ? Visibility.Collapsed : Visibility.Visible;
        LibGrid.Visibility = list ? Visibility.Collapsed : Visibility.Visible;
        LibList.Visibility = list ? Visibility.Visible : Visibility.Collapsed;
        var tmpl = (DataTemplate)FindResource(_libMode == "resume" ? "Lumina.HeroCard" : "Lumina.PosterCard");
        if (!ReferenceEquals(LibGrid.ItemTemplate, tmpl)) LibGrid.ItemTemplate = tmpl;
        var scale = ParseScale(size);
        LibGrid.LayoutTransform = Math.Abs(scale - 1.0) < 0.001 ? System.Windows.Media.Transform.Identity : new System.Windows.Media.ScaleTransform(scale, scale);
        _syncingView = false;
    }

    void OnSortChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingView || SortBox.SelectedValue is not string v) return;
        AppSettings.Set("interface.librarySort", v);
        RenderLibrary();
    }

    void OnViewChanged(object sender, RoutedEventArgs e)
    {
        AppSettings.Set("interface.libraryView", ViewList.IsChecked == true ? "list" : "grid");
        ApplyLibraryView();
    }

    void CommitSizeBox()
    {
        if (_syncingView) return;
        var pct = FormatPercent(SizeBox.Text);
        SizeBox.Text = pct;
        AppSettings.Set("interface.gridSize", pct);
        _settings?.Refresh("interface.gridSize");
        ApplyLibraryView();
    }

    void OnSizeBoxCommit(object sender, RoutedEventArgs e) => CommitSizeBox();

    void OnSizeBoxKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        CommitSizeBox();
        LibGrid.Focus();
        e.Handled = true;
    }

    void OnListClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject d && ItemsControl.ContainerFromElement(LibList, d) is ListBoxItem { DataContext: { } item })
            OpenEntry(item);
    }

    void OnListKey(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Enter or Key.Space && LibList.SelectedItem is { } item) { OpenEntry(item); e.Handled = true; }
    }

    void OnLibraryFilter(object sender, RoutedEventArgs e) => RenderLibrary();

    void RenderLibrary()
    {
        IEnumerable<LibraryEntry> src = _libMode switch
        {
            "movies" => _entries.Where(x => !x.IsShow),
            "shows" => _entries.Where(x => x.IsShow),
            "resume" => MergeResumeEntries(LibraryEntry.ContinueWatching(_entries, int.MaxValue), StreamResumeEntries()),
            "unwatched" => LibraryEntry.Unwatched(_entries),
            "favourites" => HomeShelves.Favourites(_entries, Db.Favourites()),
            "toprated" => HomeShelves.TopRated(_entries, "movie", int.MaxValue),
            "genre" when _genre != null => HomeShelves.InGenre(_entries, _genre.Kind, _genre.Name),
            "collection" => CurrentCollection is { } col ? Collections.Members(_entries, col) : Array.Empty<LibraryEntry>(),
            "person" => People.Titles(_entries, Db.PersonTitles(_personId)),
            "search" => _entries.Where(x => Matches(x, _query)),
            _ => _entries,
        };
        if (FilterUnwatched.IsChecked == true) src = src.Where(x => x.AnyUnwatched);
        else if (FilterProgress.IsChecked == true) src = src.Where(x => x.InProgress);

        var list = LibrarySort.Apply(src, LibrarySort.Parse(AppSettings.Get("interface.librarySort")));
        ApplyLibraryView();
        LibGrid.ItemsSource = list;
        LibList.ItemsSource = list;
        LibTitle.Text = _libMode switch
        {
            "movies" => "Movies", "shows" => "TV shows", "resume" => "Resume", "unwatched" => "Unwatched",
            "favourites" => "Favourites", "toprated" => "Top rated films",
            "genre" when _genre != null => _genre.Name,
            "collection" => CurrentCollection?.Name ?? "Collection",
            "person" => Db.GetPerson(_personId)?.Name ?? (_personName.Length > 0 ? _personName : Db.PersonName(_personId) ?? "Person"),
            _ => $"Results for “{_query}”",
        };
        // The top bar already names the current tab, so the four everyday sections do not repeat it on the page.
        var tabbed = _libMode is "movies" or "shows" or "resume" or "unwatched";
        LibTitle.Visibility = tabbed ? Visibility.Collapsed : Visibility.Visible;
        LibCount.Margin = tabbed ? new Thickness(0, 0, 0, 5) : new Thickness(14, 0, 0, 5);
        LibCount.Text = Count(list.Count, "title");
        var about = _libMode == "person" ? People.About(Db.GetPerson(_personId)) : "";
        LibAbout.Text = about;
        LibAbout.Visibility = about.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        LibEmpty.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        LibEmptyText.Text = _libMode == "search" ? "Nothing matches that search."
            : _libMode == "person" ? "None of their titles are in your library."
            : _libMode == "resume" ? "Nothing to resume yet."
            : FilterAll.IsChecked == true ? "No titles here yet." : "Nothing matches this filter.";
    }

    static bool Matches(LibraryEntry e, string q) =>
        e.Title.Contains(q, StringComparison.CurrentCultureIgnoreCase)
        || e.Items.Any(i => i.EpisodeName?.Contains(q, StringComparison.CurrentCultureIgnoreCase) == true);

    void OnGridClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject d && ItemsControl.ContainerFromElement(LibGrid, d) is ListBoxItem { DataContext: { } item })
            OpenEntry(item);
    }

    bool IsLastGridRow(ListBoxItem item)
    {
        var curY = item.TranslatePoint(new Point(0, 0), LibGrid).Y;
        var start = Math.Max(0, LibGrid.ItemContainerGenerator.IndexFromContainer(item) + 1);
        for (var i = start; i < LibGrid.Items.Count; i++)
        {
            if (LibGrid.ItemContainerGenerator.ContainerFromIndex(i) is ListBoxItem other
                && other.TranslatePoint(new Point(0, 0), LibGrid).Y > curY + 10)
                return false;
        }
        return true;
    }

    void OnGridKey(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Enter or Key.Space && LibGrid.SelectedItem is { } item) { OpenEntry(item); e.Handled = true; }
    }

    // ================= details page =================

    MediaItem? _selEp;            // the episode the details page is showing (a movie's only file otherwise)
    bool _filling;

    /// <summary>The picture at the top takes what is left after the season tabs and the episode row (or the cast row), so the row is on screen when the page opens.</summary>
    void FitHero()
    {
        var room = DetailsPage.ActualHeight;
        if (room <= 0) return;
        var below = _entry?.IsShow == true ? 300 : 150;
        DHero.Height = Math.Clamp(room - below, 400, 580);
    }

    int _detailsLoadSeq;

    void ShowDetails(string key, bool inPlace = false)
    {
        var sameTitle = _detailsKey == key;   // before the key may change below
        var en = _entries.FirstOrDefault(x => x.Key == key)
            ?? (_selEp is { } open && _detailsKey == key ? _entries.FirstOrDefault(x => x.Items.Any(i => i.Id == open.Id)) : null);   // a film's key changes when its first file goes
        if (en != null) key = en.Key;
        if (en == null) { _detailsKey = null; if (_page == Page.Details && _prevPage == Page.Home) ReturnToHome(); else ShowPage(_page == Page.Details ? _prevPage : _page); return; } // removed or rescanned away
        if (_page != Page.Details) _prevPage = _page;
        if (!inPlace && _personReturnDetailsKey != null) _detailsReplacedSincePerson = true;
        _detailsKey = key;
        _entry = en;

        var detail = en.TmdbId > 0 ? Db.GetDetail(en.Kind, en.TmdbId) : null;
        List<CastCard>? castCards = null;
        List<(CastCard Card, string Path)>? castLoads = null;
        string? heroPath = null;
        string? logoPath = null;
        var needArtLoad = !sameTitle || DBackdrop.Source == null;

        if (!sameTitle)
        {
            DBackdrop.Source = null;
            DLogo.Source = null;
            DLogo.Visibility = Visibility.Collapsed;
            heroPath = en.HeroImage;
            logoPath = !en.TitleEdited && detail?.Logo is { } lp ? Db.ArtPath(lp) : null;
            DTitle.Text = en.Title;
            // Avoid flashing plain text before the cached logo finishes decoding.
            DTitle.Visibility = logoPath != null && File.Exists(logoPath) ? Visibility.Hidden : Visibility.Visible;

            if (detail is { Cast.Count: > 0 })
            {
                castCards = new List<CastCard>(detail.Cast.Count);
                castLoads = new List<(CastCard, string)>();
                foreach (var c in detail.Cast)
                {
                    var card = new CastCard(c.Person, c.Role, null, c.PersonId ?? 0);
                    castCards.Add(card);
                    if (c.Photo is { } cp) castLoads.Add((card, Db.ArtPath(cp)));
                }
            }
            DCast.ItemsSource = castCards;
            DCastBlock.Visibility = castCards is { Count: > 0 } ? Visibility.Visible : Visibility.Collapsed;
            _ = FillExtras(en);
        }
        else if (needArtLoad)
        {
            heroPath = en.HeroImage;
            logoPath = !en.TitleEdited && detail?.Logo is { } lp ? Db.ArtPath(lp) : null;
            DTitle.Text = en.Title;
        }

        FillVersions(en, sameTitle && _selEp != null ? en.Items.FirstOrDefault(i => i.Id == _selEp.Id) : null);   // also hides the picker for a show
        FillDetailsSnapshots(en);
        DShowBlock.Visibility = en.IsShow ? Visibility.Visible : Visibility.Collapsed;
        DEpisodeTitle.Visibility = en.IsShow ? Visibility.Visible : Visibility.Collapsed;
        if (en.IsShow)
        {
            // keep the episode the user picked when the page refreshes (marking watched rebuilds it), otherwise start at what is next
            var keep = sameTitle && _selEp != null ? en.Items.FirstOrDefault(i => i.Id == _selEp.Id) : null;
            var start = keep ?? en.Next;
            BuildSeasons(en, start.Season, start, detail);
        }
        else
        {
            Select(en, DVersion.SelectedItem is ComboBoxItem { Tag: MediaItem v } ? v : en.Items[0], detail);
        }

        ShowPage(Page.Details, animate: _page != Page.Details);
        FitHero();
        if (!inPlace && !_restoreDetails) SmoothScroll.SnapTo(DetailsPage, 0);       // a refresh while pictures arrive must not move what the user is reading

        if (needArtLoad)
        {
            var seq = ++_detailsLoadSeq;
            _ = LoadDetailsArtworkAsync(seq, heroPath, logoPath, castLoads);
        }
    }

    async Task LoadDetailsArtworkAsync(int seq, string? heroPath, string? logoPath, List<(CastCard Card, string Path)>? castLoads)
    {
        var heroTask = !string.IsNullOrWhiteSpace(heroPath)
            ? Task.Run(() => File.Exists(heroPath) ? TryLoadImage(heroPath, maxDecodeWidth: 1920) : null)
            : Task.FromResult<BitmapSource?>(null);

        var logoTask = !string.IsNullOrWhiteSpace(logoPath)
            ? Task.Run(() => File.Exists(logoPath) ? TryLoadImage(logoPath, maxDecodeWidth: 520, normalizeDpi: true) : null)
            : Task.FromResult<BitmapSource?>(null);

        var heroImg = await heroTask;
        if (_detailsLoadSeq != seq) return;
        if (heroImg != null) DBackdrop.Source = heroImg;

        var logoImg = await logoTask;
        if (_detailsLoadSeq != seq) return;
        if (logoImg != null)
        {
            DLogo.Source = logoImg;
            DLogo.Visibility = Visibility.Visible;
            DTitle.Visibility = Visibility.Collapsed;
        }
        else
        {
            DLogo.Visibility = Visibility.Collapsed;
            DTitle.Visibility = Visibility.Visible;
        }

        if (castLoads is { Count: > 0 })
        {
            var decoded = await Task.Run(() => castLoads
                .Select(x => (x.Card, Img: File.Exists(x.Path) ? TryLoadImage(x.Path, maxDecodeWidth: 180) : null))
                .ToList());
            if (_detailsLoadSeq != seq) return;
            foreach (var (card, img) in decoded)
            {
                if (img != null) card.Photo = img;
            }
        }
    }

    /// <summary>Everything on the page that depends on which file is chosen: its heading, facts, summary, scores, Play, progress, actions and footer.</summary>
    void Select(LibraryEntry en, MediaItem sel, Detail? prefetchedDetail = null)
    {
        _selEp = sel;
        var detail = prefetchedDetail ?? (en.TmdbId > 0 ? Db.GetDetail(en.Kind, en.TmdbId) : null);
        var ratings = en.TmdbId > 0 ? Db.GetRatings(en.Kind, en.TmdbId) : new Ratings(null, null);
        var multiSeason = en.Seasons > 1;

        DEpisodeTitle.Text = en.IsShow ? DetailsText.EpisodeHeading(sel.Season, sel.Episode, sel.EpisodeName, multiSeason) : "";
        var overview = en.IsShow ? sel.EpisodeOverview ?? en.Overview : en.Overview;
        DOverview.Text = overview ?? "";
        DOverview.FlowDirection = TextDirection.For(overview);
        DOverview.Visibility = string.IsNullOrWhiteSpace(overview) ? Visibility.Collapsed : Visibility.Visible;

        var playLabel = en.IsShow && sel.Episode is > 0
            ? (sel.CanResume ? $"Resume Episode {sel.Episode} · {MediaItem.Clock(sel.Position)}" : $"Play Episode {sel.Episode}")
            : sel.PlayText;
        DPlayText.Text = playLabel;
        System.Windows.Automation.AutomationProperties.SetName(DPlay, playLabel);
        DProgressBlock.Visibility = sel.CanResume ? Visibility.Visible : Visibility.Collapsed;
        if (sel.CanResume) DProgress.Value = sel.Percent;

        FillMeta(en, detail, sel, null);
        DScores.Children.Clear();
        foreach (var (source, value) in DetailsText.Scores(en.IsShow ? sel.EpRating ?? en.Rating : en.Rating, ratings.Imdb, ratings.RottenTomatoes))
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 24, 4) };
            sp.Children.Add(ScoreLogo(source, value));
            sp.Children.Add(new TextBlock { Text = value, Style = (Style)FindResource("Lumina.Text.Label"), VerticalAlignment = VerticalAlignment.Center });
            System.Windows.Automation.AutomationProperties.SetName(sp, $"{source} {value}");
            DScores.Children.Add(sp);
        }

        UpdateDetailActions(en, sel);

        var knownSpec = FileProbe.Cached(sel.Path);
        FillSpecs(knownSpec);
        if (knownSpec == null) _ = ProbeForDetails(sel, en, detail);
    }

    /// <summary>
    /// The source's own mark, left of its score. Rotten Tomatoes' rules: the Fresh tomato only with 60% or more, the Rotten splat only with 59% or less.
    /// </summary>
    UIElement ScoreLogo(string source, string value)
    {
        System.Windows.Media.ImageSource? img = source switch
        {
            "IMDb" => (System.Windows.Media.ImageSource)FindResource("Lumina.Logo.Imdb"),
            "TMDB" => (System.Windows.Media.ImageSource)FindResource("Lumina.Logo.Tmdb"),
            _ => RottenLogo(value),
        };
        var image = new Image { Source = img, Height = 20, Stretch = System.Windows.Media.Stretch.Uniform, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        System.Windows.Media.RenderOptions.SetBitmapScalingMode(image, System.Windows.Media.BitmapScalingMode.HighQuality);
        return image;
    }

    static System.Windows.Media.ImageSource RottenLogo(string value)
    {
        bool fresh = DetailsText.IsFresh(value);
        return new System.Windows.Media.Imaging.BitmapImage(new Uri($"pack://application:,,,/Assets/Ratings/rt-{(fresh ? "fresh" : "rotten")}.png"));
    }

    /// <summary>The line above the synopsis: runtime, year, quality and genres, with the certificate as a small badge.</summary>
    void FillMeta(LibraryEntry en, Detail? detail, MediaItem sel, FileSpec? spec)
    {
        DMeta.Children.Clear();
        var when = en.IsShow ? DetailsText.AirDate(sel.AirDate) is { Length: > 0 } ad ? ad : en.Year?.ToString() : en.Year?.ToString();
        var parts = DetailsText.MetaParts(en.IsShow ? sel.EpRuntime ?? detail?.Runtime : detail?.Runtime, when, spec != null ? DetailsText.Quality(spec.Width, spec.Height) : null, en.Genres.Count > 0 ? en.Genres : detail?.Genres ?? Array.Empty<string>());   // the genres the user typed win
        if (parts.Count == 0 && detail?.Certification == null) parts.Add(en.IsShow ? "TV show" : "Movie");
        TextBlock T(string text) => new() { Text = text, Style = (Style)FindResource("Lumina.Text.Muted"), Foreground = (System.Windows.Media.Brush)FindResource("Lumina.Brush.Text"), Opacity = 0.82, FontSize = 14, Margin = new Thickness(0, 0, 18, 0), VerticalAlignment = VerticalAlignment.Center };   // over artwork: 4.5:1 at worst in the muted grey, comfortably more in this
        for (int i = 0; i < parts.Count; i++)
        {
            DMeta.Children.Add(T(parts[i]));
            if (i == 1 && detail?.Certification is { } cert) DMeta.Children.Add(Badge(cert));
        }
        if (parts.Count < 2 && detail?.Certification is { } c2) DMeta.Children.Add(Badge(c2));
    }

    Border Badge(string text)
    {
        var b = new Border
        {
            BorderThickness = new Thickness(1.5), CornerRadius = new CornerRadius(4), Padding = new Thickness(5, 0, 5, 0), Margin = new Thickness(0, 0, 18, 0), VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = text, Style = (Style)FindResource("Lumina.Text.Muted"), FontSize = 12, FontWeight = FontWeights.SemiBold },
        };
        b.SetResourceReference(Border.BorderBrushProperty, "Lumina.Brush.TextMuted");
        System.Windows.Automation.AutomationProperties.SetName(b, "Rated " + text);
        return b;
    }

    /// <summary>Trailers and bonus videos found beside the title's files, read in the background (the folder may be on a NAS).</summary>
    async Task FillExtras(LibraryEntry en)
    {
        DExtras.Children.Clear();
        DExtrasBlock.Visibility = Visibility.Collapsed;
        var files = en.Items.Select(i => i.Path).ToList();
        var extras = await Task.Run(() => Extras.For(files, Db.Roots()));
        if (_entry != en || extras.Count == 0) return;
        foreach (var x in extras)
        {
            var label = x.Name == x.Kind ? x.Kind : $"{x.Kind}  ·  {x.Name}";
            var b = new Button { Content = label, Style = (Style)FindResource("Lumina.Btn.Secondary"), Margin = new Thickness(0, 0, 10, 10), ToolTip = Path.GetFileName(x.Path) };
            System.Windows.Automation.AutomationProperties.SetName(b, "Play " + label);
            b.Click += (_, _) => Play(x.Path, null);
            DExtras.Children.Add(b);
        }
        DExtrasBlock.Visibility = Visibility.Visible;
    }

    void FillSpecs(FileSpec? spec)
    {
        DSpecsRow.Children.Clear();
        IReadOnlyList<string> parts = spec != null ? DetailsText.SpecParts(spec) : Array.Empty<string>();
        DSpecsDivider.Visibility = parts.Count > 0 && DScores.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var part in parts)
        {
            var chip = new Border
            {
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(9, 3, 9, 3),
                Margin = new Thickness(0, 0, 8, 4),
                BorderThickness = new Thickness(1),
                VerticalAlignment = VerticalAlignment.Center,
                Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(0x99, 0x00, 0x00, 0x00)),
                BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF)),
                Child = new TextBlock
                {
                    Text = part,
                    FontFamily = (System.Windows.Media.FontFamily)FindResource("Lumina.Font.Text"),
                    FontSize = 11.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(0xEC, 0xF4, 0xF6, 0xFA)),
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };
            DSpecsRow.Children.Add(chip);
        }
    }

    CancellationTokenSource? _probeCts;

    /// <summary>Reads the file's codec and size in the background and fills the footer, unless the user has moved on.</summary>
    async Task ProbeForDetails(MediaItem sel, LibraryEntry en, Detail? detail)
    {
        _probeCts?.Cancel();
        var cts = _probeCts = new CancellationTokenSource();
        var spec = await FileProbe.GetAsync(sel.Path, cts.Token);
        if (spec == null || cts.IsCancellationRequested || _selEp?.Id != sel.Id || _entry != en) return;
        FillSpecs(spec);
        FillMeta(en, detail, sel, spec);
    }

    void UpdateDetailActions(LibraryEntry en, MediaItem sel)
    {
        var all = en.IsShow ? sel.Watched : en.AllWatched;
        DWatchedIcon.Symbol = all ? Wpf.Ui.Controls.SymbolRegular.EyeOff24 : Wpf.Ui.Controls.SymbolRegular.Eye24;
        var wName = all ? "Mark as unwatched" : "Mark as watched";
        DWatched.ToolTip = wName; System.Windows.Automation.AutomationProperties.SetName(DWatched, wName);

        var canFav = en.TmdbId > 0;
        var fav = canFav && Db.IsFavourite(en.Kind, en.TmdbId);
        DFavouriteIcon.Symbol = Wpf.Ui.Controls.SymbolRegular.Star24;
        DFavouriteIcon.Filled = fav;
        DFavourite.IsEnabled = canFav;
        var fName = !canFav ? "Add to favourites (needs a TMDB match)" : fav ? "Remove from favourites" : "Add to favourites";
        DFavourite.ToolTip = fName; System.Windows.Automation.AutomationProperties.SetName(DFavourite, fName);
    }

    void OnDetailsWatched(object sender, RoutedEventArgs e)
    {
        if (_entry is not { } en || _selEp is not { } sel) return;
        if (en.IsShow) SetWatched(new[] { sel }, !sel.Watched);
        else SetWatched(en.Items, !en.AllWatched);   // every version of a film is watched or not together
    }

    void OnDetailsFavourite(object sender, RoutedEventArgs e)
    {
        if (_entry is not { TmdbId: > 0 } en) return;
        Db.SetFavourite(en.Kind, en.TmdbId, !Db.IsFavourite(en.Kind, en.TmdbId));
        RefreshHome();
        if (_selEp is { } cur) UpdateDetailActions(en, cur);
    }

    void OnDetailsMore(object sender, RoutedEventArgs e)
    {
        if (_entry is { } en) ShowItemMenu(en.IsShow && _selEp != null ? _selEp : en, DMore);
    }

    void OnDetailsPlaylist(object sender, RoutedEventArgs e)
    {
        if (_entry is not { } en) return;
        var menu = new ContextMenu { PlacementTarget = DPlaylist, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        void Add(string header, Action act)
        {
            var mi = new MenuItem { Header = header };
            System.Windows.Automation.AutomationProperties.SetName(mi, header);
            mi.Click += (_, _) => act();
            menu.Items.Add(mi);
        }
        var items = (en.IsShow ? en.Items : en.Items.Take(1)).Select(i => new QueueItem(i.Path, en.IsShow ? $"{en.Title} {i.Sub}" : en.Title, i.Id)).ToList();
        foreach (var p in Db.Playlists())
        {
            var id = p.Id; var name = p.Name;
            Add("Add to " + name, () => { var n = Db.AppendToPlaylist(id, items); ShowGlobalToast($"{Count(n, "item")} added to {name}", 3500); });
        }
        Add("New playlist...", () =>
        {
            var name = ConfirmDialog.Prompt(this, "New playlist", en.IsShow ? $"All {Count(items.Count, "episode")} of {en.Title} will be added." : $"{en.Title} will be added.", "Create", "Playlist name");
            if (name == null) return;
            Db.SavePlaylist(name, items);
            ShowGlobalToast($"Created {name.Trim()}", 3500);
        });
        menu.IsOpen = true;
    }

    void BuildSeasons(LibraryEntry en, int? selected, MediaItem? start, Detail? prefetchedDetail = null)
    {
        DSeasons.Children.Clear();
        var seasons = en.Items.Select(i => i.Season).Distinct().OrderBy(s => s ?? 0).ToList();
        var chosen = seasons.Contains(selected) ? selected : seasons.FirstOrDefault();
        foreach (var s in seasons)
        {
            var label = en.Items.First(i => i.Season == s).SeasonLabel;
            var rb = new RadioButton
            {
                Content = label, GroupName = "seasons", Tag = s, Margin = new Thickness(0, 0, 6, 6),
                Style = (Style)FindResource("Lumina.Seg.Item"), IsChecked = s == chosen,
            };
            // picking another season shows its first episode, the way you would start it
            rb.Checked += (_, _) => FillEpisodes(en, (int?)rb.Tag, null);
            DSeasons.Children.Add(rb);
        }
        // A lone season needs no selector: a plain heading stands in for it.
        DSeasons.Visibility = seasons.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        DEpisodesHeading.Visibility = seasons.Count > 1 ? Visibility.Collapsed : Visibility.Visible;
        FillEpisodes(en, chosen, start, prefetchedDetail);
    }

    void FillEpisodes(LibraryEntry en, int? season, MediaItem? start, Detail? prefetchedDetail = null)
    {
        var list = en.Items.Where(i => i.Season == season).ToList();
        _filling = true;
        DEpisodes.ItemsSource = list;
        var pick = start != null && list.Any(i => i.Id == start.Id) ? list.First(i => i.Id == start.Id) : list.FirstOrDefault();
        DEpisodes.SelectedItem = pick;
        _filling = false;
        if (pick != null)
        {
            Select(en, pick, prefetchedDetail);
            DEpisodes.ScrollIntoView(pick);
        }
    }

    static BitmapSource? TryLoadImage(string path, int maxDecodeWidth = 0, bool normalizeDpi = false)
    {
        try
        {
            var img = LoadImage(path, maxDecodeWidth);
            return normalizeDpi ? DiscoverDetailsView.NormalizeDpiIfNeeded(img) : img;
        }
        catch (Exception e) when (e is IOException or NotSupportedException or UnauthorizedAccessException) { return null; }
    }

    // Load fully into memory without locking the cached file, optionally downscaling large images, and freeze for cross-thread use.
    static BitmapImage LoadImage(string path, int maxDecodeWidth = 0)
    {
        byte[] bytes;
        using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        using (var copy = new MemoryStream((int)Math.Min(fs.Length, int.MaxValue)))
        {
            fs.CopyTo(copy);
            bytes = copy.ToArray();
        }

        int srcWidth = 0;
        if (maxDecodeWidth > 0)
        {
            try
            {
                using var headerMs = new MemoryStream(bytes, writable: false);
                var decoder = System.Windows.Media.Imaging.BitmapDecoder.Create(
                    headerMs,
                    System.Windows.Media.Imaging.BitmapCreateOptions.DelayCreation,
                    System.Windows.Media.Imaging.BitmapCacheOption.None);
                if (decoder.Frames.Count > 0) srcWidth = decoder.Frames[0].PixelWidth;
            }
            catch (Exception e) when (e is IOException or NotSupportedException) { }
        }

        var img = new BitmapImage();
        img.BeginInit();
        img.CacheOption = BitmapCacheOption.OnLoad;
        if (maxDecodeWidth > 0 && srcWidth > maxDecodeWidth) img.DecodePixelWidth = maxDecodeWidth;
        using var ms = new MemoryStream(bytes, writable: false);
        img.StreamSource = ms;
        img.EndInit();
        img.Freeze();
        return img;
    }

    void OnDetailsBack(object sender, RoutedEventArgs e)
    {
        _detailsKey = null;
        if (_prevPage == Page.Home) ReturnToHome();
        else if (_prevPage == Page.Library && _detailsBackLibMode is { Length: > 0 } backMode)
        {
            _detailsBackLibMode = null;
            _libMode = backMode;
            RenderLibrary();
            ShowPage(Page.Library);
        }
        else ShowPage(_prevPage);
    }

    void OnDetailsPlay(object sender, RoutedEventArgs e)
    {
        if (_selEp is { } sel) Play(sel.Path, sel);
        else if (_entry != null) Play(_entry.Next.Path, _entry.Next);
    }

    /// <summary>The Version picker of a film that is in the library more than once; hidden for one file. Starts on <paramref name="keep"/> or the version Play opens.</summary>
    void FillVersions(LibraryEntry en, MediaItem? keep)
    {
        _filling = true;
        try
        {
            DVersion.Items.Clear();
            DVersion.Visibility = en.HasVersions ? Visibility.Visible : Visibility.Collapsed;
            if (!en.HasVersions) return;
            var pick = keep ?? en.Items[0];
            foreach (var v in en.Items)
            {
                var row = new ComboBoxItem { Content = Versions.Label(v), Tag = v };
                DVersion.Items.Add(row);
                if (v.Id == pick.Id) DVersion.SelectedItem = row;
            }
        }
        finally { _filling = false; }
    }

    void OnVersionSelected(object sender, SelectionChangedEventArgs e)
    {
        if (_filling || _entry is not { } en || DVersion.SelectedItem is not ComboBoxItem { Tag: MediaItem v }) return;
        Select(en, v);
    }

    void OnEpisodeSelected(object sender, SelectionChangedEventArgs e)
    {
        if (_filling || _entry is not { } en || DEpisodes.SelectedItem is not MediaItem ep) return;
        Select(en, ep);
    }

    void OnEpisodeDouble(object sender, MouseButtonEventArgs e)
    {
        if (ItemAt(e.OriginalSource as DependencyObject) is MediaItem ep) Play(ep.Path, ep);
    }

    void OnEpisodeKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && DEpisodes.SelectedItem is MediaItem ep) { Play(ep.Path, ep); e.Handled = true; }
    }

    /// <summary>Over a sideways row (episodes, cast) the wheel moves the row; at either end, or when everything fits, it goes on to scroll the page.</summary>
    void OnRowWheel(object sender, MouseWheelEventArgs e)
    {
        var row = sender as ScrollViewer ?? (sender as DependencyObject is { } d ? ScrollForward.FindScroller(d) : null);
        bool more = row is { ScrollableWidth: > 0 } && (e.Delta < 0 ? row.HorizontalOffset < row.ScrollableWidth - 1 : row.HorizontalOffset > 1);
        if (more) SmoothScroll.By(row!, -e.Delta, true);
        else
        {
            // The row cannot move sideways: the wheel belongs to the page around it, which is
            // Home for the snapshots row and Details for the shelves there.
            ScrollViewer page = DetailsPage;
            for (var ancestor = row as DependencyObject; ancestor != null; ancestor = VisualTreeHelper.GetParent(ancestor))
            {
                if (ReferenceEquals(ancestor, HomePage)) { page = HomePage; break; }
                if (ReferenceEquals(ancestor, DetailsPage)) break;
            }
            SmoothScroll.By(page, -e.Delta);
        }
        e.Handled = true;
    }

    // ================= scanning and Trakt =================

    void ShowStatusBriefly(string msg, int ms = 4000) => ShowAppToast(msg, ms);

    void SetBusy(bool on)
    {
        _busy = on;
        ScanBar.Visibility = Visibility.Collapsed;
    }

    async Task Rescan(bool alwaysRefresh = false, bool quiet = false)
    {
        if (_busy) return;
        SetBusy(true);
        try
        {
            if (!quiet) ShowAppToast("Scanning folders", 15000);
            var scan = await Task.Run(Scanner.ScanAllDetailed);
            try { Db.KvSet("last_scan", DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString()); } catch (Microsoft.Data.Sqlite.SqliteException) { }
            // Rebuilding the rows costs a few hundred milliseconds, so only do it when the scan changed something.
            var dirty = scan.Total > 0 || alwaysRefresh;
            if (dirty)
            {
                if (scan.Total > 0) ShowAppToast(scan.Summary, 4500);
                Refresh();
                dirty = false;
            }

            var err = "";
            if (AppSettings.Bool("privacy.fetchArtwork"))
            {
                // Run the TMDB pass on the thread pool so waiting for the network and the file checks never hold the window.
                // Progress comes back to the UI thread; the rows are rebuilt at most once every couple of seconds while art arrives.
                var lastRefresh = Environment.TickCount64;
                err = await Task.Run(() => Tmdb.FillAsync(msg => Dispatcher.BeginInvoke(() =>
                {
                    ShowAppToast(msg, 15000);
                    dirty = true;
                    if (Environment.TickCount64 - lastRefresh >= 2000)
                    {
                        Refresh();
                        dirty = false;
                        lastRefresh = Environment.TickCount64;
                    }
                })));
            }
            if (dirty) Refresh();
            if (err != "") ShowAppToast(err, 5000, FloatingToast.ToastKind.Error);
            else if (scan.Total > 0) ShowAppToast(scan.Summary, 4500);
            else if (!quiet) ShowAppToast("No changes found", 3500);
            if (Trakt.IsConnected)
            {
                if (!quiet) ShowGlobalToast("Syncing Trakt", 15000);
                var traktMsg = await Trakt.SyncAsync();
                if (!quiet) ShowGlobalToast(traktMsg, 4000);
                Refresh();
            }
        }
        finally { SetBusy(false); }
    }

    void OnQuickSetup(object sender, RoutedEventArgs e) => Onboarding.Show(this, PickAndAddFolder);

    void UpdateTraktButton() { }

    async void OnTrakt(object sender, RoutedEventArgs e)
    {
        if (Trakt.IsConnected) { await SyncTrakt(); return; }
        if (!Trakt.HasCredentials)
        {
            ShowGlobalToast("Add your Trakt client id and secret in Settings first.", 4500, FloatingToast.ToastKind.Error);
            Navigate("settings");
            return;
        }
        if (new TraktConnectWindow { Owner = this }.ShowDialog() == true)
        {
            UpdateTraktButton();
            await SyncTrakt();
        }
    }

    void OnTraktSync(object sender, RoutedEventArgs e) => _ = SyncTrakt();

    void OnTraktDisconnect(object sender, RoutedEventArgs e)
    {
        Trakt.Disconnect();
        UpdateTraktButton();
        ShowGlobalToast("Trakt disconnected", 3500);
    }

    async Task SyncTrakt()
    {
        if (_busy) return;
        SetBusy(true);
        try
        {
            ShowGlobalToast("Syncing Trakt", 15000);
            var msg = await Trakt.SyncAsync();
            ShowGlobalToast(msg, 4000);
            UpdateTraktButton(); // a failed refresh disconnects
            Refresh();
        }
        finally { SetBusy(false); }
    }

    // ================= settings =================

    SettingsView? _settings;

    void LoadSettings()
    {
        if (_settings is null)
        {
            _settings = new SettingsView { IsMicMonitoring = () => _micMonitor.IsRunning };
            _settings.Changed += OnSettingChanged;
            _settings.ActionRequested += OnSettingAction;
            _settings.PreviewIntroRequested += PreviewIntro;
            _settings.CategoryChanged += cat => { if (cat != "voice") _micMonitor.Stop(); };
            _settings.Unloaded += (_, _) => _micMonitor.Stop();
            _micMonitor.StateChanged += _ => Dispatcher.BeginInvoke(() => _settings?.Refresh("voice.micListen"));
            SettingsPage.Child = _settings;
        }
        _settings.Reload();
    }

    /// <summary>A new metadata language: fetch the library's details in it now, or at the next scan when that cannot start yet.</summary>
    void ApplyMetadataLanguage()
    {
        if (string.IsNullOrEmpty(Config.TmdbKey)) { _settings?.Say("Saved. It is used once you add a TMDB key and Nova Media scans."); return; }
        if (!AppSettings.Bool("privacy.fetchArtwork")) { _settings?.Say("Saved. Fetching artwork and details is off, so it is used when you turn that on."); return; }
        if (_busy) { _settings?.Say("Saved. A scan is running, so the new language is fetched at the next scan."); return; }
        _settings?.Say("Fetching your library's details in the new language.");
        _ = Rescan();
    }

    void OnSettingChanged(string key)
    {
        switch (key)
        {
            case "general.accent":
                Accent.Apply(AppSettings.Get(key));
                try { _mpv?.Command("script-message", "lumina-accent", AppSettings.Get(key)); } catch (Exception e) when (e is ObjectDisposedException or InvalidOperationException) { }
                break;
            case "general.theme":
                if (string.Equals(AppSettings.Get(key), "aurora", StringComparison.OrdinalIgnoreCase))
                {
                    AppSettings.Set("general.accent", Accent.NeonHex);
                    _settings?.Refresh("general.accent");
                }
                Lumina.Themes.ThemeManager.Apply();
                break;
            case "interface.keepOnTop": Topmost = AppSettings.Bool(key); break;
            case "interface.translucency": Lumina.Themes.ThemeManager.Apply(); ApplyTranslucency(); break;
            case "interface.controls": PushControls(); break;
            case "interface.homeRows": ArrangeHome(); break;
            case "interface.headerTabs": ApplyHeaderLayout(); break;
            case "general.tray": if (!AppSettings.Bool(key)) RemoveTray(); break;
            case "torrent.maxDownloadKbps":
            case "torrent.maxUploadKbps":
            case "torrent.allowSeeding":
            case "torrent.seedOnlyWhileDownloading":
                _ = Lumina.Torrent.TorrentService.Shared.ApplyLimitsAsync();
                _ = Lumina.Torrent.TorrentDownloadManager.Shared.EnforceQueueAsync();
                break;
            case "torrent.maxActiveDownloads":
            case "torrent.maxActiveUploads":
            case "torrent.maxActiveTorrents":
                _ = Lumina.Torrent.TorrentDownloadManager.Shared.EnforceQueueAsync();
                break;
            case "general.startWithWindows":
                try { StartWithWindows.Set(AppSettings.Bool(key)); }
                catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or IOException)
                { Lumina.Diagnostics.Log.Error("Could not change the start-with-Windows entry", e); _settings?.Say("Windows did not allow that: " + e.Message); }
                break;
            case "interface.seekThumbs": if (!AppSettings.Bool(key)) StopThumbnails(); break;
            case "interface.controllerStyle":
                try { _mpv?.Command("script-message", "lumina-do", "style", AppSettings.Get(key)); } catch (Exception e) when (e is ObjectDisposedException or InvalidOperationException) { }
                break;
            case "library.showMovies": case "library.showShows": ApplyKindVisibility(); Refresh(); break;
            case Lumina.Metadata.MetadataLanguage.SettingKey: ApplyMetadataLanguage(); break;
            case "shortcuts": ApplyKeysLive(new Dictionary<string, string>(), KeyOverrides()); break;
            case "audio.eqPreset": ApplyEqPreset(); ApplyAudioFx(); break;
            case var k when System.Text.RegularExpressions.Regex.IsMatch(k, @"^audio\.eq\d+$"):
                if (AppSettings.Get("audio.eqPreset") != "custom") { AppSettings.Set("audio.eqPreset", "custom"); _settings?.Refresh("audio.eqPreset"); }
                ApplyAudioFx();
                break;
            case "audio.compressor": case "audio.spatial": case "audio.stereoWidth": case "audio.normalize": case "audio.night": ApplyAudioFx(); break;
            case "interface.startFullscreen":
                if (Stage.Visibility != Visibility.Visible)
                {
                    if (AppSettings.Bool(key)) _fs.Enter(keepChrome: true);
                    else _fs.Exit();
                }
                break;
            case "interface.homeSize": case "interface.homeGenreSize": ApplyHomeSize(); break;
            case "interface.bannerHeight": FitBillboard(); break;
            case "voice.enabled": case "voice.mode": case "voice.pttKey": case "voice.sensitivity": case "voice.commands": case "voice.appCommands": ApplyVoiceSettings(); break;
            case "voice.micIndex": ApplyVoiceSettings(); _micMonitor.SwitchDeviceIfRunning(SelectedMicIndex()); break;
            case "interface.librarySort": case "interface.libraryView": case "interface.gridSize": ApplyLibraryView(); if (_page == Page.Library) RenderLibrary(); break;
            case "general.jumpList": if (!AppSettings.Bool(key)) Db.KvDelete("recent_files"); RebuildJumpList(); break;
            case "general.taskbar": UpdateTaskbar(); break;
            case "playback.shuffle": case "playback.queueRepeat": ApplyQueueSettings(); if (_mpv is { } pm) PushQueue(pm); break;
            case "tmdbKey": case "openSubtitlesKey": case "subsourceKey": case "subtitles.source": Refresh(); break; // the missing-key banner may need to go
            case var k when Lumina.Subtitles.SubtitleAppearance.IsAppearanceKey(k): ApplySubtitleAppearanceLive(k); break;
            case "subtitles.dual": case "subtitles.dualPosition": case "subtitles.dualSize": ApplyDualSettingsLive(key); break;
            case "traktClientId": case "traktClientSecret":
                // Tokens belong to the Trakt app that issued them, so a different app means signing in again.
                if (Trakt.IsConnected) { Trakt.Disconnect(); _settings?.Say("Trakt credentials changed. Connect again from the More menu."); }
                UpdateTraktButton();
                break;
        }
    }

    /// <summary>
    /// An Appearance change reaches a running player at once, no restart or replay. Only the changed
    /// setting's own property is pushed, so per-file delay, scale and position stay untouched.
    /// </summary>
    void ApplySubtitleAppearanceLive(string key)
    {
        if (_mpv is not { } m) return;
        try
        {
            // A font added a moment ago sits in this folder; re-setting the directory makes the
            // running player rescan it before the new family name is asked for.
            if (key == "subtitles.font") m.Set("sub-fonts-dir", Lumina.Ui.AppFonts.Folder);
            foreach (var (name, value) in Lumina.Subtitles.SubtitleAppearance.FromSettings().LiveProperties(key))
                m.Set(name, value);
        }
        catch (Exception e) when (e is ObjectDisposedException or InvalidOperationException) { }
    }

    async void OnSettingAction(string action)
    {
        switch (action)
        {
            case "rescan": await Rescan(); _settings?.Say("Scan finished"); break;
            case "open-folders": Navigate("folders"); break;
            case "clear-history":
                if (!ConfirmDialog.Ask(this, "Clear watch history?", "Every title goes back to unwatched and resume positions are forgotten. Your files stay.", "Clear")) break;
                Db.ClearWatch();
                Db.KvDelete(Lumina.Subtitles.DialogueSearchHistory.KvKey);
                Refresh();
                _settings?.Say("Watch history cleared");
                break;
            case "show-shortcuts": ShowShortcuts(); break;
            case "edit-keys": EditKeys(); break;
            case "show-about": ShowAbout(); break;
            case "check-updates": await CheckForUpdatesAsync(userAsked: true); break;
            case "test-torrent-sound":
                Lumina.Torrent.TorrentNotifySound.Play(AppSettings.Get("torrent.notifySoundPreset"));
                break;
            case "show-logins": ShowLogins(); break;
            case "show-profiles": ShowProfiles(); break;
            case "set-pin": if (SetNewPin()) { _settings?.Say("PIN saved. Lock folders from the Folders page."); RenderFolders(); } break;
            case "remove-pin":
                if (!LockStore.HasPin) { _settings?.Say("There is no PIN."); break; }
                if (!AskForPin("Enter your PIN to remove it. Every folder will be unlocked.")) break;
                LockStore.ClearPin(); _unlocked = false; Refresh(); RenderFolders();
                _settings?.Say("PIN removed. No folder is locked.");
                break;
            case "lock-now":
                if (!LockStore.HasPin || LockStore.Folders.Count == 0) { _settings?.Say("No folder is locked yet. Lock one from the Folders page."); break; }
                LockNow(); _settings?.Say("Locked.");
                break;
            case "edit-controller": EditController(); break;
            case "edit-home": EditHome(); break;
            case "voice-ptt-key": PickVoicePttKey(); break;
            case "voice-mic": PickVoiceMic(); break;
            case "voice-mic-listen": ToggleMicMonitor(); break;
            case "voice-commands": EditVoiceCommands(initialTab: 0); break;
            case "voice-app-commands": EditVoiceCommands(initialTab: 1); break;
            case "unhide":
            {
                var n = Db.HiddenCount();
                Db.UnhideAll();
                if (n > 0) await Rescan();
                _settings?.Say(n == 0 ? "Nothing was hidden." : $"{Count(n, "file")} brought back.");
                break;
            }
            case "unhide-boxsets":
            {
                var n = Db.UnhideBoxSets();
                RefreshHome();
                _settings?.Say(n == 0 ? "No box set was hidden." : $"{Count(n, "box set")} brought back.");
                break;
            }
            case "assoc-add":
                try { FileAssociations.ForThisApp().Register(notifyShell: true); _settings?.Say("Nova Media now appears in Open with for video files. Use the next row to make it the default."); }
                catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or IOException) { Lumina.Diagnostics.Log.Error("Could not register file types", e); _settings?.Say("Windows did not allow that: " + e.Message); }
                break;
            case "assoc-remove":
                try { FileAssociations.ForThisApp().Unregister(notifyShell: true); _settings?.Say("Nova Media was removed from Open with."); }
                catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or IOException) { Lumina.Diagnostics.Log.Error("Could not unregister file types", e); _settings?.Say("Windows did not allow that: " + e.Message); }
                break;
            case "assoc-default":
                if (!FileAssociations.ForThisApp().IsRegistered()) { FileAssociations.ForThisApp().Register(notifyShell: true); }
                FileAssociations.OpenDefaultAppsSettings();
                break;
            case "open-logs":
                System.IO.Directory.CreateDirectory(Lumina.Diagnostics.Log.Dir);
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", "\"" + Lumina.Diagnostics.Log.Dir + "\"") { UseShellExecute = true });
                break;
            case "report-problem":
            {
                var tail = Lumina.Diagnostics.Report.LogTail();
                try { if (tail.Length > 0) Clipboard.SetText(tail); }
                catch (System.Runtime.InteropServices.COMException) { tail = ""; }   // another app holds the clipboard
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                    Lumina.Diagnostics.Report.IssueUrl(AppInfo.VersionText, Environment.OSVersion.Version.ToString())) { UseShellExecute = true });
                _settings?.Say(tail.Length > 0
                    ? "A new issue opened in your browser. The end of today's log is on your clipboard: paste it into the issue."
                    : "A new issue opened in your browser.");
                break;
            }
            case "reset-picture":
                AppSettings.Set(new Dictionary<string, string> { ["video.brightness"] = "0", ["video.contrast"] = "0", ["video.saturation"] = "0", ["video.gamma"] = "0", ["video.hue"] = "0" });
                _settings?.Reload();
                break;
        }
    }

    // ================= folders =================

    /// <summary>Top bar entries and Home tiles for a kind the user turned off go away with it.</summary>
    void ApplyKindVisibility()
    {
        var movies = AppSettings.Bool("library.showMovies"); var shows = AppSettings.Bool("library.showShows");
        NavMovies.Visibility = movies ? Visibility.Visible : Visibility.Collapsed;
        NavShows.Visibility = shows ? Visibility.Visible : Visibility.Collapsed;
        TileMovies.Visibility = movies ? Visibility.Visible : Visibility.Collapsed;
        TileShows.Visibility = shows ? Visibility.Visible : Visibility.Collapsed;
        Tiles.Columns = 2 + (movies ? 1 : 0) + (shows ? 1 : 0);
        FolderShowMovies.IsChecked = movies; FolderShowShows.IsChecked = shows;
        if ((_libMode == "movies" && !movies || _libMode == "shows" && !shows) && _page == Page.Library) Navigate("home");
    }

    void OnKindToggle(object sender, RoutedEventArgs e)
    {
        AppSettings.Set(new Dictionary<string, string>
        {
            ["library.showMovies"] = FolderShowMovies.IsChecked == true ? "true" : "false",
            ["library.showShows"] = FolderShowShows.IsChecked == true ? "true" : "false",
        });
        _settings?.Refresh("library.showMovies"); _settings?.Refresh("library.showShows");
        ApplyKindVisibility();
        Refresh();
    }

    async void OnRefreshMetadata(object sender, RoutedEventArgs e)
    {
        if (_busy) { FolderStatus.Text = "A scan is running, try again in a moment."; return; }
        if (string.IsNullOrEmpty(Config.TmdbKey)) { FolderStatus.Text = "Add a TMDB key in Settings first."; return; }
        Db.RequeueMetadata();
        FolderStatus.Text = "Fetching details, scores and pictures again";
        await Rescan();
        FolderStatus.Text = "Metadata refreshed.";
    }

    void RenderFolders()
    {
        var stats = LibraryStats.From(VisibleItems());
        StatFilms.Text = stats.Films.ToString(); StatEpisodes.Text = stats.Episodes.ToString(); StatSize.Text = stats.SizeText;
        FolderUpdated.Text = "Last update: " + LibraryStats.LastUpdate(long.TryParse(Db.KvGet("last_scan"), out var ls) ? ls : null, DateTime.Now);
        FolderShowMovies.IsChecked = AppSettings.Bool("library.showMovies"); FolderShowShows.IsChecked = AppSettings.Bool("library.showShows");
        var roots = Db.Roots();
        var files = _entries.SelectMany(e => e.Items).Select(i => i.Path).ToList();
        var rows = roots.Select(r =>
        {
            var prefix = Db.Prefix(r);
            var n = files.Count(f => f.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
            var info = Directory.Exists(r) ? Count(n, "item") : $"Offline. {Count(n, "item")} kept in your library.";
            var lockedHere = LockStore.HasPin && LockStore.IsFolderLocked(r);
            if (lockedHere && !_unlocked) info = "Locked. Unlock to see its videos.";
            else if (lockedHere) info += ". Locked.";
            return new FolderRow(r, info, lockedHere);
        }).ToList();
        FolderUnlockBtn.Visibility = LockStore.HasPin && LockStore.Folders.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        FolderUnlockBtn.Content = _unlocked ? "Lock now" : "Unlock";
        System.Windows.Automation.AutomationProperties.SetName(FolderUnlockBtn, _unlocked ? "Lock the locked folders now" : "Unlock the locked folders");
        FolderList.ItemsSource = rows;
        FolderEmpty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        TileFoldersCount.Text = Count(rows.Count, "folder");
    }

    void OnRemoveFolder(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not FolderRow row) return;
        if (_busy) { FolderStatus.Text = "A scan is running, try again in a moment."; return; }
        var nl = Environment.NewLine;
        var ok = ConfirmDialog.Ask(this, "Remove this folder?",
            $"{row.Path}{nl}{nl}Your files are not touched. Watch progress for items found only in this folder is cleared here. Trakt keeps its own copy.");
        if (!ok) return;
        var n = Db.RemoveRoot(row.Path);
        Refresh();
        RenderFolders();
        FolderStatus.Text = $"Removed {row.Path} ({Count(n, "item")}).";
    }

    void OnAddFolder(object sender, RoutedEventArgs e) => PickAndAddFolder();

    /// <summary>Asks for a folder, adds it to the library and starts reading it. Returns the folder, or null if the dialog was cancelled.</summary>
    string? PickAndAddFolder()
    {
        var dlg = new OpenFolderDialog();
        if (dlg.ShowDialog() != true) return null;
        Db.AddRoot(dlg.FolderName);
        if (_page == Page.Folders) RenderFolders();
        _ = Rescan(alwaysRefresh: true);   // the folder count changes even when the folder holds no videos yet
        return dlg.FolderName;
    }

    void OnRescan(object sender, RoutedEventArgs e) => _ = Rescan();

    /// <summary>Scan the library again from the menu, then announce what changed in the unified toast.</summary>
    async void OnMenuRescan(object sender, RoutedEventArgs e)
    {
        await Rescan();
    }

    /// <summary>Look for subtitles for everything in the library, from the menu.</summary>
    void OnMenuSubtitles(object sender, RoutedEventArgs e)
    {
        var all = Db.List()
            .Where(i => File.Exists(i.Path) && (!LockStore.HasPin || _unlocked || !LockStore.IsFolderLocked(i.Path)))
            .Select(ToBulk)
            .ToList();
        _ = FindSubtitlesFor(all, "Everything in your library");
    }

    void OnOpen(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Multiselect = true, Filter = "Video|*.mkv;*.mp4;*.m4v;*.mov;*.avi;*.ts;*.m2ts;*.mts;*.webm;*.wmv;*.iso;*.flv|All files|*.*" };
        if (dlg.ShowDialog() == true) OpenPaths(dlg.FileNames);
    }

    void OnDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } f) OpenPaths(f);
    }

    // ================= playback =================

    /// <param name="with">"Play with" from the right-click menu: a player id for this one time ("lumina" for the built-in player).</param>
    void Play(string path, MediaItem? item, bool keepQueue = false, string? with = null, string? displayTitle = null, string? subtitleName = null, Parsed? subtitleMeta = null, string? subtitleCacheKey = null, double? startSeconds = null)
    {
        Mouse.OverrideCursor = null;
        if (IsLockedPath(path))
        {
            if (!AskForPin("This video is in a folder you locked.")) return;
            _unlocked = true;
            Refresh();
        }
        // another player: only for files (streams need Lumina's headers), and never from inside Lumina's own player (next episode, queue)
        var player = with ?? (Stage.Visibility == Visibility.Visible ? "lumina" : AppSettings.Get("player.external"));
        if (string.IsNullOrWhiteSpace(player) || string.Equals(player, "Nova Media", StringComparison.OrdinalIgnoreCase)) player = "lumina";
        if (player != "lumina" && _streamAuth == null && _streamLoadUrl == null && File.Exists(path)) { PlayExternal(player, path, item); return; }
        if (!keepQueue) _queue.Clear();
        _upNextCancelled = null;
        _playingPath = path;
        _playingSubsName = subtitleName;
        _playingSubsMeta = subtitleMeta;
        _playingSubsCacheKey = subtitleCacheKey;
        _playingItem = item;
        RememberRecent(path);
        var opts = _launch; _launch = null;
        var streamAuth = _streamAuth; _streamAuth = null;
        var loadUrl = _streamLoadUrl; _streamLoadUrl = null;
        bool wasPlaying = Stage.Visibility == Visibility.Visible;
        if (!wasPlaying) _pageBeforePlay = _page;
        _transitionSeq++;   // a deferred Back teardown must not touch this playback
        StopPlayback();
        var host = new MpvHost();
        Stage.Child = host;
        foreach (var el in AllPages) el.Visibility = Visibility.Collapsed;
        Stage.Visibility = Visibility.Visible;
        UpdateAurora();
        BarTitle.Text = displayTitle ?? (AppSettings.Bool("interface.showFileName") ? Path.GetFileName(path) : "");
        // Hwnd exists only once the host is in the visual tree.
        host.Loaded += (_, _) =>
        {
            try
            {
                var m = _mpv = new Mpv(host.Hwnd, AppContext.BaseDirectory, AppSettings.MpvExtra());
                BindSnapshotKeys(m);
                _dualSatisfied = false;
                host.PassInputThrough();
                // mpv quit (q / window gone) -> back to where we were. Ignore a stale instance's late shutdown.
                m.Ended += why => { if (why == "shutdown") Dispatcher.BeginInvoke(() => { if (_mpv == m) Stop(); }); };
                // B key (input.conf) -> script-message; file-loaded -> attach a cached subtitle or hint.
                m.ClientMessage += a => Dispatcher.BeginInvoke(() =>
                {
                    if (_mpv != m || a.Length == 0) return;
                    switch (a[0])
                    {
                        case "lumina-subs-pick": _ = PickSubs(m, path, item); break;
                        case "lumina-substyle": if (a.Length > 3) SaveSubStyle(path, a[1], a[2], a[3]); break;
                        case "lumina-sub-track": ApplySubBidiAsync(m); break;
                        case "lumina-dual": SaveDualChoice(m, path, a); break;
                        case "lumina-dual-swap": SaveDualPairFromActual(m, path); ApplySubBidiAsync(m); break;
                        case "lumina-dual-state": OnDualState(m, path); break;
                        case "lumina-sub-add-second": AddExternalSecondSubtitle(m, path); break;
                        case "lumina-subs-second": _ = PickSubs(m, path, item, asSecond: true); break;
                        case "lumina-tracks-changed": if (!_dualSatisfied) ApplyDualSubtitles(m, path); break;
                        case "lumina-sub-text": if (a.Length > 1) SampleSubBidiAsync(m, a[1]); break;
                        case "lumina-miniplayer": ToggleMiniplayer(); break;
                        case "lumina-record": ToggleRecording(m, path, item); break;
                        case "lumina-sleep": SleepCommand(m, a.Length > 1 ? a[1] : "cycle"); break;
                        case "lumina-bookmark": ToggleBookmark(m, path); break;
                        case "lumina-snapshot": TakeSnapshot(m, path, item); break;
                        case "lumina-snapshot-gallery": OpenSnapshotGallery(item?.Title); break;
                        case "lumina-bookmark-clear": Db.ClearBookmarks(path); PushBookmarks(m, path); m.ShowText("Bookmarks removed", 1800); break;
                        case "lumina-mark": if (a.Length > 3) MarkSkip(m, path, item, a[1], a[2], a[3]); break;
                        case "lumina-upnext-cancel": _upNextCancelled = path; break;
                        case "lumina-mark-clear": Db.ClearMarks(MarkScopes(path, item)); PushSegments(m, path, item); m.ShowText("Skip marks removed", 1800); break;
                        case "lumina-thumb": if (a.Length > 3) ShowSeekPreview(a[1], a[2], a[3]); break;
                        case "lumina-thumb-hide": _seekPreview?.HidePreview(); break;
                        case "lumina-thumbs-toggle":
                        {
                            var on = !AppSettings.Bool("interface.seekThumbs");
                            AppSettings.Set("interface.seekThumbs", on ? "true" : "false");
                            if (on) StartThumbnails(m, path); else { StopThumbnails(); _seekPreview?.HidePreview(); }
                            m.Command("script-message", "lumina-thumbs-state", on ? "yes" : "no");
                            m.ShowText(on ? "Seek-bar preview on" : "Seek-bar preview off", 1500);
                            break;
                        }
                        case "lumina-subs": _ = PickSubs(m, path, item); break;   // always a list to choose from: the best guess is not always the right release
                        case "lumina-next": GoNeighbour(+1, item); break;
                        case "lumina-prev": GoNeighbour(-1, item); break;
                        case "lumina-eof": AfterEnd(item); break;
                        case "lumina-jump": JumpToTime(m); break;
                        case "lumina-dialogue-search": _ = SearchDialogue(m); break;
                        case "lumina-info": ShowMediaInfo(m); break;
                        case "lumina-fx": if (a.Length > 1) FxCommand(a[1], a.Length > 2 ? a[2] : null); break;
                        case "lumina-audio-device": if (a.Length > 1) AppSettings.Set("audio.device", a[1]); break;
                        case "lumina-queue-jump": if (a.Length > 1 && int.TryParse(a[1], out var qi)) { if (_queue.JumpTo(qi) is { } qj) PlayQueueItem(qj); } break;
                        case "lumina-queue-remove": if (a.Length > 1 && int.TryParse(a[1], out var rm)) QueueRemove(rm); break;
                        case "lumina-queue-move": if (a.Length > 2 && int.TryParse(a[1], out var mf) && int.TryParse(a[2], out var md)) { _queue.Move(mf, mf + md); PushQueue(m); } break;
                        case "lumina-queue-shuffle": AppSettings.Set("playback.shuffle", AppSettings.Bool("playback.shuffle") ? "false" : "true"); ApplyQueueSettings(); PushQueue(m); break;
                        case "lumina-queue-repeat": AppSettings.Set("playback.queueRepeat", AppSettings.Get("playback.queueRepeat") switch { "off" => "all", "all" => "one", _ => "off" }); ApplyQueueSettings(); PushQueue(m); break;
                        case "lumina-queue-clear": _queue.Clear(); PushQueue(m); SendNeighbors(m, item); break;
                        case "lumina-queue-save": SaveQueueAsPlaylist(); break;
                        case "lumina-fullscreen": _fs.Toggle(); SendFullscreenState(); break;
                        case "lumina-menu": OpenPlayerMenu(a.Length > 1 && int.TryParse(a[1], out var mx) ? mx : 0, a.Length > 2 && int.TryParse(a[2], out var my) ? my : 0); break;
                        case "lumina-exit-fullscreen": Stop(); break;   // Esc: return directly to the previous page without leaving fullscreen
                    }
                });
                m.FileLoaded += () => Dispatcher.BeginInvoke(() => { SendTitle(m, path, item, displayTitle); _ = OnFileLoaded(m, path, subtitleCacheKey); if (_mpv == m) { StartThumbnails(m, path); PushBookmarks(m, path); PushSegments(m, path, item); PushSleepState(m); StartMirror(); _recordingPath = null; PushMiniState(m); ApplySubStyle(m, path); ApplyDualSubtitles(m, path); } });
                m.EndFile += (reason, error) => { Dispatcher.BeginInvoke(() => { FlushAndStopStreamResume(m); HideStreamSpinner(); if (ReferenceEquals(_mpv, m) && !_startingTorrentStream) DiscoverDetailsPage.NotifyTorrentPlaybackStopped(); }); if (reason == 4) Dispatcher.BeginInvoke(() => PlaybackFailed(m, path, error)); };
                // Resume unless it was watched through or barely started.
                var start = startSeconds ?? opts?.StartSeconds ?? (item is { Watched: false, Position: > 5 } && AppSettings.Get("playback.resume") == "always" ? item.Position : 0);
                if (opts?.Paused == true) m.Set("pause", "yes");
                if (opts?.SubFiles is { Count: > 0 } subs) m.FileLoaded += () => Dispatcher.BeginInvoke(() =>
                {
                    foreach (var f in subs)
                    {
                        // A remembered second track must not hijack the main slot on its way in.
                        try { if (IsRememberedSecondaryFile(path, f)) m.SubAddAuto(f); else m.SubAdd(f); }
                        catch (Exception e) when (e is ObjectDisposedException or InvalidOperationException) { }
                    }
                    if (_mpv == m) ApplyDualSubtitles(m, path);
                });
                if (streamAuth != null) m.Set("http-header-fields", "Authorization: " + streamAuth);
                SendTitle(m, path, item, displayTitle);   // clean title first, so the controller never has to guess from the file name
                // Size the window before the first frame loads, so mpv never paints windowed
                // and then jumps fullscreen. With the setting off, nothing resizes at all.
                if (Fullscreen.ShouldEnterForPlayback(opts?.Fullscreen == true,
                        AppSettings.Bool("video.fullscreenStart"), _fs.On, wasPlaying)) _fs.Enter();
                try { m.Set("background-color", Lumina.Themes.ThemeManager.CurrentBackgroundHex); } catch { }
                _mpv.Load(loadUrl ?? path, start);
                if (path.Contains("://") || loadUrl != null) ShowStreamSpinner(m);
                if (_pendingStreamResumeReq is { } srReq)
                {
                    _pendingStreamResumeReq = null;
                    StartStreamResumeTracker(m, srReq);
                }
                if (m.BadOptions.Count > 0) m.ShowText("Ignored bad mpv option: " + string.Join(", ", m.BadOptions), 5000);
                if (item != null)
                {
                    _session = new PlaybackSession(_mpv, item);
                }
                SendFullscreenState();
                SendNeighbors(m, item);
                PushQueue(m);
                PushFx(m);
            }
            catch (Exception ex)
            {
                Stop();
                ConfirmDialog.Tell(this, "Could not start playback", ex.Message);
            }
        };
    }

    Lumina.Torrent.TorrentPlayRequest? _pendingStreamResumeReq;
    Lumina.Torrent.TorrentPlayRequest? _activeStreamResumeReq;
    Mpv? _activeStreamResumeMpv;
    System.Windows.Threading.DispatcherTimer? _streamResumeTimer;
    double _streamLastPos, _streamLastDur;
    bool _resumingTorrent;
    CancellationTokenSource? _resumeTorrentCts;
    DependencyObject? _resumeLoadingCard;

    void ClearResumeLoadingCard()
    {
        if (_resumeLoadingCard != null)
        {
            TrailerLoading.SetIsActive(_resumeLoadingCard, false);
            _resumeLoadingCard = null;
        }
    }

    void CancelResumeTorrent()
    {
        var cts = _resumeTorrentCts;
        _resumeTorrentCts = null;
        if (cts != null)
        {
            try { cts.Cancel(); } catch { }
        }
        ClearResumeLoadingCard();
        _resumingTorrent = false;
    }

    DependencyObject? FindResumeCardContainer(object? entry)
    {
        if (entry == null) return null;
        if (LibGrid.Visibility == Visibility.Visible && LibGrid.ItemContainerGenerator.ContainerFromItem(entry) is DependencyObject gc)
            return gc;
        if (LibList.Visibility == Visibility.Visible && LibList.ItemContainerGenerator.ContainerFromItem(entry) is DependencyObject lc)
            return lc;
        return null;
    }

    bool _startingTorrentStream;

    /// <summary>Plays a torrent stream URL from the local sidecar in the built-in player.</summary>
    void PlayTorrentStream(Lumina.Torrent.TorrentPlayRequest req)
    {
        DiscoverDetailsPage.CancelAll();
        Parsed? meta = !string.IsNullOrWhiteSpace(req.Title)
            ? new Parsed(req.Kind ?? (req.Season != null ? "show" : "movie"), req.Title, req.Year, req.Season, req.Episode)
            : null;
        double? startAt = req.StartSeconds;
        if (startAt == null && AppSettings.Get("playback.resume") == "always")
        {
            try
            {
                if (Db.GetStreamResume(req.CacheKey) is { Watched: false, PositionSec: > 5 } saved)
                    startAt = saved.PositionSec;
            }
            catch { }
        }
        _pendingStreamResumeReq = !string.IsNullOrWhiteSpace(req.TorrentRef) ? req : null;
        _startingTorrentStream = true;
        try { Play(req.Url, null, displayTitle: req.DisplayTitle, subtitleName: req.ReleaseName, subtitleMeta: meta, subtitleCacheKey: req.CacheKey, startSeconds: startAt); }
        finally { _startingTorrentStream = false; }
    }

    void StartStreamResumeTracker(Mpv m, Lumina.Torrent.TorrentPlayRequest req)
    {
        FlushAndStopStreamResume(null);
        _activeStreamResumeMpv = m;
        _activeStreamResumeReq = req;
        _streamLastPos = req.StartSeconds ?? 0;
        _streamLastDur = 0;

        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        timer.Tick += (_, _) =>
        {
            if (_mpv != m || _activeStreamResumeMpv != m) { FlushAndStopStreamResume(m); return; }
            SampleStreamProgress(m);
            PersistStreamProgress(req);
        };
        _streamResumeTimer = timer;
        timer.Start();
    }

    void SampleStreamProgress(Mpv m)
    {
        try
        {
            if (double.TryParse(m.Get("time-pos"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var p) && p > 0)
                _streamLastPos = p;
            if (double.TryParse(m.Get("duration"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) && d > 0)
                _streamLastDur = d;
        }
        catch { }
    }

    void PersistStreamProgress(Lumina.Torrent.TorrentPlayRequest req)
    {
        if (!AppSettings.Bool("privacy.rememberPosition")) return;
        if (string.IsNullOrWhiteSpace(req.TorrentRef)) return;
        if (_streamLastPos < 5) return;
        bool watched = _streamLastDur > 0 && _streamLastPos / _streamLastDur >= PlaybackSession.WatchedFraction;
        try
        {
            Db.SaveStreamResume(new Db.StreamResume(
                req.CacheKey,
                req.TorrentRef!,
                req.FileIndex,
                req.Title ?? req.DisplayTitle,
                req.Kind ?? (req.Season != null ? "show" : "movie"),
                req.Year,
                req.Season,
                req.Episode,
                req.ReleaseName,
                req.PosterPath,
                watched ? 0 : _streamLastPos,
                _streamLastDur,
                watched,
                DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
        }
        catch (Microsoft.Data.Sqlite.SqliteException) { }
    }

    void FlushAndStopStreamResume(Mpv? expectedMpv)
    {
        if (expectedMpv != null && _activeStreamResumeMpv != expectedMpv) return;
        if (_streamResumeTimer != null)
        {
            _streamResumeTimer.Stop();
            _streamResumeTimer = null;
        }
        if (_activeStreamResumeMpv is { } m && _activeStreamResumeReq is { } req)
        {
            SampleStreamProgress(m);
            PersistStreamProgress(req);
        }
        _activeStreamResumeMpv = null;
        _activeStreamResumeReq = null;
    }

    List<LibraryEntry> StreamResumeEntries()
    {
        List<Db.StreamResume> rows;
        try { rows = Db.ListStreamResumes(); }
        catch (Microsoft.Data.Sqlite.SqliteException) { return new List<LibraryEntry>(); }

        var list = new List<LibraryEntry>();
        foreach (var r in rows)
        {
            if (r.Watched || r.PositionSec <= 5) continue;
            // Skip if the user already has this title locally in their library.
            var normKind = r.Kind == "show" ? "show" : "movie";
            bool existsLocal = _entries.Any(e =>
                e.Kind == normKind &&
                string.Equals(e.Title, r.Title, StringComparison.OrdinalIgnoreCase) &&
                (r.Year == null || e.Year == null || e.Year == r.Year) &&
                e.ContinueItem != null);
            if (existsLocal) continue;

            var poster = !string.IsNullOrWhiteSpace(r.PosterPath) && File.Exists(r.PosterPath) ? r.PosterPath : null;
            var item = new MediaItem
            {
                Path = "stream://" + r.CacheKey,
                Kind = normKind,
                Title = r.Title,
                Year = r.Year,
                Season = r.Season,
                Episode = r.Episode,
                Position = r.PositionSec,
                Duration = r.DurationSec,
                PlayedAt = r.PlayedAt,
                Watched = false,
            };
            list.Add(new LibraryEntry
            {
                Key = "stream:" + r.CacheKey,
                Kind = normKind,
                Title = r.Title,
                Year = r.Year,
                Poster = poster,
                Backdrop = poster,
                Items = new List<MediaItem> { item },
            });
        }
        return list;
    }

    static IEnumerable<LibraryEntry> MergeResumeEntries(IEnumerable<LibraryEntry> local, IEnumerable<LibraryEntry> streams) =>
        local.Concat(streams).OrderByDescending(e => e.PlayedAt);

    async Task ResumeTorrentStreamAsync(Db.StreamResume row, LibraryEntry? cardEntry = null)
    {
        if (_resumingTorrent) return;
        _resumingTorrent = true;
        var cts = new CancellationTokenSource();
        _resumeTorrentCts = cts;
        var card = FindResumeCardContainer(cardEntry);
        if (card != null)
        {
            _resumeLoadingCard = card;
            TrailerLoading.SetIsActive(card, true);
        }
        try
        {
            var res = await Lumina.Torrent.TorrentService.Shared.AddAsync(row.TorrentRef, null, "stream", row.FileIndex, cts.Token);
            if (cts.IsCancellationRequested || !ReferenceEquals(_resumeTorrentCts, cts))
            {
                try { await Lumina.Torrent.TorrentService.Shared.RemoveAsync(res.Id, deleteFiles: true, mode: "stream"); } catch { }
                return;
            }
            int fileIdx = res.Selected ?? row.FileIndex;
            var url = Lumina.Torrent.TorrentService.Shared.StreamUrl(res.Id, fileIdx);
            var display = row.Kind == "show" && row.Season != null && row.Episode != null
                ? $"{row.Title}  S{row.Season:00}E{row.Episode:00}"
                : row.Title;
            var req = new Lumina.Torrent.TorrentPlayRequest(
                url,
                display,
                row.ReleaseName ?? res.Name,
                row.CacheKey,
                row.Kind,
                row.Title,
                row.Year,
                row.Season,
                row.Episode,
                row.TorrentRef,
                fileIdx,
                row.PosterPath,
                row.PositionSec);
            ClearResumeLoadingCard();
            _resumeTorrentCts = null;
            _resumingTorrent = false;
            PlayTorrentStream(req);
        }
        catch (OperationCanceledException)
        {
            ShowGlobalToast("Resume cancelled", 2200);
        }
        catch (Exception ex)
        {
            ShowGlobalToast("Could not resume stream: " + ex.Message, 4500, FloatingToast.ToastKind.Error);
        }
        finally
        {
            if (ReferenceEquals(_resumeTorrentCts, cts))
            {
                _resumeTorrentCts = null;
                ClearResumeLoadingCard();
                _resumingTorrent = false;
            }
            try { cts.Dispose(); } catch { }
        }
    }

    Window? _streamSpinnerWin;
    System.Windows.Threading.DispatcherTimer? _streamSpinnerTimer;

    /// <summary>
    /// Shows a larger DHeroTrailerSpin-style loading ring in a transparent click-through owned Window
    /// over the black mpv HwndHost (bypasses WPF airspace) until the stream paints its first frame.
    /// </summary>
    void ShowStreamSpinner(Mpv m)
    {
        HideStreamSpinner();
        var rot = new System.Windows.Media.RotateTransform(0);
        var ring = new System.Windows.Shapes.Ellipse
        {
            Stroke = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF)),
            StrokeThickness = 5,
        };
        var arc = new System.Windows.Shapes.Path
        {
            Data = System.Windows.Media.Geometry.Parse("M 44,2.5 A 41.5,41.5 0 0 1 85.5,44"),
            StrokeThickness = 5,
            StrokeStartLineCap = System.Windows.Media.PenLineCap.Round,
            StrokeEndLineCap = System.Windows.Media.PenLineCap.Round,
        };
        arc.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "Lumina.Brush.Accent");

        var spinGrid = new Grid
        {
            Width = 88,
            Height = 88,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = rot,
            Children = { ring, arc },
        };
        var win = new Window
        {
            Width = 112,
            Height = 112,
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = System.Windows.Media.Brushes.Transparent,
            ShowInTaskbar = false,
            ShowActivated = false,
            ResizeMode = ResizeMode.NoResize,
            IsHitTestVisible = false,
            Owner = this,
            Content = new Grid { IsHitTestVisible = false, Children = { spinGrid } },
        };
        win.Resources.MergedDictionaries.Add(Resources);
        _streamSpinnerWin = win;
        win.Show();
        PositionStreamSpinner();
        _ = Dispatcher.BeginInvoke(PositionStreamSpinner, System.Windows.Threading.DispatcherPriority.Loaded);
        rot.BeginAnimation(System.Windows.Media.RotateTransform.AngleProperty,
            new System.Windows.Media.Animation.DoubleAnimation(0, 360, TimeSpan.FromSeconds(0.85))
            {
                RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever,
            });

        SizeChanged += OnSpinnerHostMoved;
        LocationChanged += OnSpinnerHostMoved;

        int ticks = 0;
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        timer.Tick += (_, _) =>
        {
            ticks++;
            if (_mpv != m || Stage.Visibility != Visibility.Visible || ticks > 200)
            {
                HideStreamSpinner();
                return;
            }
            PositionStreamSpinner();
            try
            {
                var tpos = m.Get("time-pos");
                var pausedCache = m.Get("paused-for-cache");
                if (!string.IsNullOrEmpty(tpos) && pausedCache != "yes")
                    HideStreamSpinner();
            }
            catch { HideStreamSpinner(); }
        };
        _streamSpinnerTimer = timer;
        timer.Start();
    }

    void OnSpinnerHostMoved(object? sender, EventArgs e) => PositionStreamSpinner();

    void PositionStreamSpinner()
    {
        if (_streamSpinnerWin is not { } win) return;
        try
        {
            var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(this);
            Point centerScreen;
            if (Stage.IsVisible && Stage.ActualWidth > 0 && Stage.ActualHeight > 0)
                centerScreen = Stage.PointToScreen(new Point(Stage.ActualWidth / 2, Stage.ActualHeight / 2));
            else
                centerScreen = PointToScreen(new Point(ActualWidth / 2, ActualHeight / 2));
            win.Left = centerScreen.X / dpi.DpiScaleX - win.Width / 2;
            win.Top = centerScreen.Y / dpi.DpiScaleY - win.Height / 2;
        }
        catch { }
    }

    void HideStreamSpinner()
    {
        SizeChanged -= OnSpinnerHostMoved;
        LocationChanged -= OnSpinnerHostMoved;
        if (_streamSpinnerTimer != null)
        {
            _streamSpinnerTimer.Stop();
            _streamSpinnerTimer = null;
        }
        if (_streamSpinnerWin != null)
        {
            try { _streamSpinnerWin.Close(); } catch { }
            _streamSpinnerWin = null;
        }
    }

    /// <summary>Title, year, season and episode to search subtitles for the playing video. A stream uses Discover metadata or its real file name.</summary>
    Parsed SubtitleParse(string path, MediaItem? item)
    {
        if (item != null) return new Parsed(item.Kind, item.Title, item.Year, item.Season, item.Episode);
        if (_playingSubsMeta != null) return _playingSubsMeta;
        if (!string.IsNullOrEmpty(_playingSubsName)) return NameParser.Parse(OpenSubtitles.StripVideoExtension(_playingSubsName));
        if (path.Contains("://"))
        {
            var name = Uri.TryCreate(path, UriKind.Absolute, out var u) ? u.AbsolutePath : path;
            return NameParser.Parse(OpenSubtitles.StripVideoExtension(name));
        }
        return NameParser.Parse(OpenSubtitles.StripVideoExtension(path));
    }

    /// <summary>Name used to pick a subtitle release that fits: the torrent file/release name for a stream, the file path for a local video.</summary>
    string SubtitleReleaseName(string path)
    {
        if (!string.IsNullOrEmpty(_playingSubsName)) return _playingSubsName;
        if (!path.Contains("://")) return path;
        return Uri.TryCreate(path, UriKind.Absolute, out var u) ? OpenSubtitles.StripVideoExtension(u.AbsolutePath) : path;
    }

    // The on-screen controller shows a heading and a line under it; tell it what we know beyond the file name.
    void SendTitle(Mpv m, string path, MediaItem? item, string? displayTitle = null)
    {
        var title = displayTitle ?? item?.Title ?? Path.GetFileNameWithoutExtension(path);
        var sub = displayTitle != null ? "" : item == null ? "" : item.Kind == "show" ? item.Sub : item.Year?.ToString() ?? "";
        // The Windows Now playing overlay and media keys read the title from mpv.
        try { m.Set("force-media-title", sub.Length > 0 ? $"{title}  {sub}" : title); } catch (Exception e) when (e is ObjectDisposedException or InvalidOperationException) { }
        try { m.Command("script-message", "lumina-title", title, sub); }
        catch (Exception e) when (e is ObjectDisposedException or InvalidOperationException) { }
    }

    // ---- subtitles for many videos, a chosen match, and each video's own look ----

    bool _bulkSubsBusy;

    // searches with the name in the file: a translated title (metadata language) finds fewer subtitles
    static BulkItem ToBulk(MediaItem i) => new(i.Path, i.FileTitle, i.Kind == "movie" ? i.Year ?? i.MetaYear : null, i.Season, i.Episode);

    static BulkItem ToBulk(string path)
    {
        var p = NameParser.Parse(Path.GetFileNameWithoutExtension(path));
        return new BulkItem(path, p.Title, p.Year, p.Season, p.Episode);
    }

    /// <summary>Finds subtitles for every video in the list, one after another in the background. Videos that already have some are left alone.</summary>
    async Task FindSubtitlesFor(IEnumerable<MediaItem> items, string label) =>
        await FindSubtitlesFor(items.Where(i => File.Exists(i.Path)).Select(ToBulk).ToList(), label);

    async Task FindSubtitlesFor(IReadOnlyList<BulkItem> list, string label, bool confirm = true)
    {
        if (_bulkSubsBusy) { ShowGlobalToast("Already searching for subtitles.", 3500); return; }
        if (list.Count == 0) { ShowGlobalToast("No videos to find subtitles for.", 3500); return; }
        if (!SubtitleSource.HasActiveKey)
        {
            if (confirm) ConfirmDialog.Tell(this, $"No {SubtitleSource.ActiveName} key", SubtitleSource.MissingKeyMessage);
            else ShowGlobalToast($"No {SubtitleSource.ActiveName} key configured.", 4500, FloatingToast.ToastKind.Error);
            return;
        }
        if (confirm && list.Count > 3 && !ConfirmDialog.Ask(this, $"Find subtitles for {list.Count} videos?", $"{label}. Nova Media asks {SubtitleSource.ActiveName} one video at a time, skips any that already have subtitles, and stops if the limit is reached.", "Search"))
            return;
        _bulkSubsBusy = true;
        try
        {
            var result = await Task.Run(() => BulkSubtitles.RunAsync(list,
                i => SubtitleSource.FetchAsync(i.Path, i.Title, i.Year, i.Season, i.Episode),
                p =>
                {
                    if (list.Count == 1) return false;
                    if (OpenSubtitles.HasSidecarFor(p, Config.SubtitleLanguages)) return true;
                    if (SubtitleSource.Cached(p, SubtitleSource.IsSubsource ? null : OpenSubtitles.Hash(p)) is not { } cached) return false;
                    if (AppSettings.Bool("subtitles.saveBesideVideo"))
                        SubtitleSource.SaveBesideVideo(p, cached, Config.SubtitleLanguages.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault());
                    return true;
                },
                (n, total, title) => Dispatcher.Invoke(() => ShowGlobalToast($"Subtitles {n}/{total}: {title}", 15000)),
                pause: TimeSpan.FromMilliseconds(300)));
            ShowGlobalToast("Subtitles: " + result.Summary, 4500);
            if (result.Stopped != null || list.Count == 1) ConfirmDialog.Tell(this, "Subtitles", result.Summary);
        }
        finally { _bulkSubsBusy = false; }
    }

    void OnPlaylistSubs(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not PlaylistRow row) return;
        var paths = Db.PlaylistItems(row.Id).Select(i => i.Path).Where(p => !p.Contains("://") && File.Exists(p)).Distinct().ToList();
        _ = FindSubtitlesFor(paths.Select(ToBulk).ToList(), $"The playlist {row.Name}");
    }

    void OnFolderSubs(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not FolderRow row) return;
        if (LockStore.HasPin && !_unlocked && LockStore.IsFolderLocked(row.Path)) { ShowGlobalToast("Unlock this folder first.", 3500, FloatingToast.ToastKind.Error); return; }
        var prefix = Db.Prefix(row.Path);
        var items = Db.List().Where(i => i.Path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList();
        _ = FindSubtitlesFor(items, $"Everything in {row.Path}");
    }

    /// <summary>
    /// Lists every match for the playing video and uses the one the user picks. As the main
    /// subtitle it is remembered for this video; as the second track the downloaded file goes
    /// into the secondary slot only, the primary is untouched, and the dual pair memory is
    /// what brings it back next time.
    /// </summary>
    async Task PickSubs(Mpv m, string path, MediaItem? item, bool asSecond = false)
    {
        if (_subsBusy) return;
        _subsBusy = true;
        var sourceName = SubtitleSource.ActiveName;
        var cacheKey = _playingSubsCacheKey ?? path;
        try
        {
            if (!SubtitleSource.HasActiveKey) { m.ShowText(SubtitleSource.MissingKeyMessage, 4500); return; }
            m.ShowText($"Searching {sourceName}", 15000);
            var p = SubtitleParse(path, item);
            var rel = SubtitleReleaseName(path);
            var hits = await SubtitleSource.SearchCandidatesAsync(cacheKey, p.Title, p.Year, p.Season, p.Episode, rel);
            if (_mpv != m) return;
            m.ShowText("", 1);
            if (hits.Count == 0) { m.ShowText($"No subtitles found on {sourceName}", 3500); return; }
            var labels = hits.Take(40).Select(h => h.Label).ToList();
            var pick = ConfirmDialog.Choose(this,
                asSecond ? "Choose second subtitle" : "Choose subtitles",
                asSecond
                    ? "Best matches first. The pick becomes the second track above your main subtitle, which stays as it is. It is remembered for this video."
                    : "Best matches first. If one is out of sync or for another release, search again and pick a different one. Your pick is remembered for this video.",
                labels, asSecond ? "Use as second" : "Use these");
            if (pick < 0 || _mpv != m) return;
            var file = await SubtitleSource.ChooseCandidateAsync(cacheKey, hits[pick], p.Episode, asSecond);
            if (_mpv != m) return;
            if (asSecond)
            {
                if (AddFileAsSecond(m, path, file))
                    m.ShowText("Second subtitle: " + labels[pick], 4500);
            }
            else
            {
                m.SubAdd(file);
                m.ShowText("Subtitles: " + labels[pick], 4500);
            }
        }
        catch (OpenSubtitles.SubsException e) { if (_mpv == m) m.ShowText(e.Message, 4500); }
        catch (System.Net.Http.HttpRequestException) { if (_mpv == m) m.ShowText($"{sourceName} unreachable", 4000); }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException or TaskCanceledException) { }
        finally { _subsBusy = false; }
    }

    void SaveSubStyle(string path, string delay, string scale, string pos)
    {
        if (SubStyle.Parse(delay, scale, pos) is not { } style) return;
        try { SubStyleStore.Save(path, style, AppSettings.Num("subtitles.position")); }
        catch (Exception e) when (e is Microsoft.Data.Sqlite.SqliteException or IOException) { Lumina.Diagnostics.Log.Error("Could not remember the subtitle look", e); }
    }

    readonly object _subBidiLock = new();
    SubtitleBidi.Mode? _lastSubBidi;
    Mpv? _lastSubBidiMpv;
    string? _subBidiSid;
    bool _subBidiIsEmbedded;
    int _subBidiRtlLines, _subBidiLegacy, _subBidiLogical;

    void ApplySubBidiAsync(Mpv m)
    {
        if (_mpv != m) return;
        _ = Task.Run(() =>
        {
            lock (_subBidiLock)
            {
                try
                {
                    if (_mpv != m) return;
                    var prev = _lastSubBidiMpv == m ? _lastSubBidi : null;
                    var applied = SubtitleBidi.Apply(m, prev, out var isEmbeddedText, out var sid);
                    if (_lastSubBidiMpv != m || _subBidiSid != sid)
                    {
                        _subBidiRtlLines = 0;
                        _subBidiLegacy = 0;
                        _subBidiLogical = 0;
                        _subBidiSid = sid;
                    }
                    _subBidiIsEmbedded = isEmbeddedText;
                    _lastSubBidiMpv = m;
                    _lastSubBidi = applied;
                }
                catch (Exception e) when (e is ObjectDisposedException or InvalidOperationException or IOException) { }
            }
        });
    }

    void SampleSubBidiAsync(Mpv m, string text)
    {
        if (_mpv != m) return;
        _ = Task.Run(() =>
        {
            lock (_subBidiLock)
            {
                try
                {
                    if (_mpv != m || _lastSubBidiMpv != m || !_subBidiIsEmbedded) return;
                    var (rtl, leg, log) = SubtitleBidi.ScoreText(text);
                    if (rtl == 0) return;
                    _subBidiRtlLines += rtl;
                    _subBidiLegacy += leg;
                    _subBidiLogical += log;
                    var next = SubtitleBidi.Decide(_subBidiRtlLines, _subBidiLegacy, _subBidiLogical);
                    if (next == _lastSubBidi) return;
                    SubtitleBidi.SetMode(m, next);
                    _lastSubBidi = next;
                }
                catch (Exception e) when (e is ObjectDisposedException or InvalidOperationException) { }
            }
        });
    }

    // Dual subtitles state: whether the remembered pair is fully in place for the running player
    // (until it is, a track arriving re-applies it), and a short window in which the host's own
    // property changes must not be read back as the user clearing the second track.
    bool _dualSatisfied;
    DateTime _dualSuppressSaveUntil = DateTime.MinValue;

    static List<SubTrackChoice> ReadSubTracks(Mpv m)
    {
        var tracks = new List<SubTrackChoice>();
        if (int.TryParse(m.Get("track-list/count"), out var n))
            for (int i = 0; i < n; i++)
            {
                if (m.Get($"track-list/{i}/type") != "sub") continue;
                if (!int.TryParse(m.Get($"track-list/{i}/id"), out var id)) continue;
                tracks.Add(new SubTrackChoice(id, m.Get($"track-list/{i}/lang"),
                    m.Get($"track-list/{i}/title"), m.Get($"track-list/{i}/external-filename"),
                    m.Get($"track-list/{i}/codec")));
            }
        return tracks;
    }

    static int? TrackId(Mpv m, string property) =>
        int.TryParse(m.Get(property), out var id) ? id : null;

    /// <summary>The pair as mpv actually has it right now, read back rather than trusted from a message.</summary>
    static DualPair CurrentDualPair(Mpv m)
    {
        var tracks = ReadSubTracks(m);
        SubTrackChoice? Of(int? id) => id is { } i ? tracks.FirstOrDefault(t => t.Id == i) : null;
        return new DualPair(Of(TrackId(m, "sid")), Of(TrackId(m, "secondary-sid")));
    }

    bool IsRememberedSecondaryFile(string path, string file)
    {
        try
        {
            return AppSettings.Bool("subtitles.dual")
                && DualSubtitleStore.LoadPair(path)?.Secondary?.ExternalFile is { Length: > 0 } remembered
                && string.Equals(remembered, file, StringComparison.OrdinalIgnoreCase);
        }
        catch (Microsoft.Data.Sqlite.SqliteException) { return false; }
    }

    /// <summary>
    /// The player menu picked (or cleared) the second subtitle track: remember the pair for this
    /// video. The message is only a hint; what is saved is validated against mpv's actual
    /// secondary-sid, so a rejected pick never becomes the remembered one.
    /// </summary>
    void SaveDualChoice(Mpv m, string path, string[] a)
    {
        try
        {
            var actual = TrackId(m, "secondary-sid");
            if (a.Length > 1 && int.TryParse(a[1], out var id))
            {
                if (actual != id)
                {
                    Lumina.Diagnostics.Log.Info($"Second subtitle pick {id} was not accepted by mpv (secondary-sid is {actual?.ToString() ?? "no"}); not remembered.");
                    if (actual == null) { ApplySubBidiAsync(m); return; }
                }
                AppSettings.Set("subtitles.dual", "true");
                DualSubtitleStore.SavePair(path, CurrentDualPair(m));
                _dualSatisfied = true;
            }
            else
            {
                if (actual != null) DualSubtitleStore.SavePair(path, CurrentDualPair(m));
                else DualSubtitleStore.SavePair(path, null);
                _dualSatisfied = true;
            }
            ApplySubBidiAsync(m);
        }
        catch (Exception e) when (e is Microsoft.Data.Sqlite.SqliteException or IOException) { Lumina.Diagnostics.Log.Error("Could not remember the second subtitle", e); }
    }

    /// <summary>
    /// Add external file as second: file picker, then the file joins as the secondary track only.
    /// sub-add with auto never replaces a selected primary; the new track is found by its file
    /// name and put in the secondary slot, and the pair is remembered for this video.
    /// </summary>
    void AddExternalSecondSubtitle(Mpv m, string path)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Add external subtitle as second track",
            Filter = "Subtitles|*.srt;*.ass;*.ssa;*.vtt;*.sub;*.smi;*.ttml;*.dfxp;*.sbv|All files|*.*",
            CheckFileExists = true,
        };
        if (dlg.ShowDialog(this) != true || !File.Exists(dlg.FileName)) return;
        if (AddFileAsSecond(m, path, dlg.FileName))
            ShowGlobalToast("Second subtitle added: " + Path.GetFileName(dlg.FileName), 3000);
    }

    /// <summary>
    /// Puts one subtitle file (picked from disk or downloaded online) into the secondary slot:
    /// sub-add with auto never replaces a selected primary, the track carrying the file is
    /// routed by <see cref="DualSubtitles.RouteFileToSecond"/>, and the pair is remembered.
    /// </summary>
    bool AddFileAsSecond(Mpv m, string path, string file)
    {
        try
        {
            int? primary = TrackId(m, "sid");
            var (route, trackId) = DualSubtitles.RouteFileToSecond(ReadSubTracks(m), primary, file);
            if (route == DualSubtitles.SecondRoute.NotLoaded)
            {
                m.SubAddAuto(file);
                for (int i = 0; i < 20 && route == DualSubtitles.SecondRoute.NotLoaded; i++)
                {
                    System.Threading.Thread.Sleep(50);
                    (route, trackId) = DualSubtitles.RouteFileToSecond(ReadSubTracks(m), primary, file);
                }
            }
            if (route == DualSubtitles.SecondRoute.NotLoaded || trackId is null)
            {
                ShowGlobalToast("That subtitle file could not be added.", 3500);
                return false;
            }
            if (route == DualSubtitles.SecondRoute.AlreadyPrimary)
            {
                ShowGlobalToast("That file is already the main subtitle.", 3500);
                return false;
            }
            _dualSuppressSaveUntil = DateTime.UtcNow.AddMilliseconds(600);
            m.Set("secondary-sid", trackId.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
            m.Set("secondary-sub-visibility", "yes");
            if (TrackId(m, "sid") != primary && primary is { } p)
                m.Set("sid", p.ToString(System.Globalization.CultureInfo.InvariantCulture));
            AppSettings.Set("subtitles.dual", "true");
            DualSubtitleStore.SavePair(path, CurrentDualPair(m));
            _dualSatisfied = TrackId(m, "secondary-sid") == trackId;
            ApplySubBidiAsync(m);
            return true;
        }
        catch (Exception e) when (e is ObjectDisposedException or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException or IOException)
        {
            Lumina.Diagnostics.Log.Error("Could not add the second subtitle file", e);
            ShowGlobalToast("That subtitle file could not be added.", 3500);
            return false;
        }
    }

    void SaveDualPairFromActual(Mpv m, string path)
    {
        try
        {
            var pair = CurrentDualPair(m);
            if (pair.Secondary != null)
            {
                AppSettings.Set("subtitles.dual", "true");
                DualSubtitleStore.SavePair(path, pair);
                _dualSatisfied = true;
            }
        }
        catch (Exception e) when (e is Microsoft.Data.Sqlite.SqliteException or IOException) { Lumina.Diagnostics.Log.Error("Could not remember the subtitle pair", e); }
    }

    /// <summary>
    /// The controller observed sid, secondary-sid or secondary visibility change. Save the actual
    /// pair and re-check bidi, without setting any property back (so it cannot loop). The host's
    /// own restore is suppressed briefly, and with dual off a cleared slot must not erase the
    /// per-video memory.
    /// </summary>
    void OnDualState(Mpv m, string path)
    {
        ApplySubBidiAsync(m);
        if (DateTime.UtcNow < _dualSuppressSaveUntil) return;
        try
        {
            var pair = CurrentDualPair(m);
            if (pair.Secondary != null)
            {
                AppSettings.Set("subtitles.dual", "true");
                DualSubtitleStore.SavePair(path, pair);
                _dualSatisfied = true;
            }
            else if (AppSettings.Bool("subtitles.dual") && pair.Primary != null && _dualSatisfied)
            {
                // The user cleared the second track outside the menu (a key, say). Only once the
                // pair had been in place: before that, an empty slot is the restore still pending.
                DualSubtitleStore.SavePair(path, null);
            }
        }
        catch (Exception e) when (e is ObjectDisposedException or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException or IOException) { }
    }

    /// <summary>
    /// Dual subtitles on file load and whenever a track arrives before the pair is in place: off
    /// means no secondary track at all; on restores this video's remembered pair (clearing the
    /// secondary slot first, because mpv rejects sid set to the current secondary), and clears a
    /// stale secondary when there is no remembered choice for this video.
    /// </summary>
    void ApplyDualSubtitles(Mpv m, string path)
    {
        try
        {
            _dualSuppressSaveUntil = DateTime.UtcNow.AddMilliseconds(600);
            if (!AppSettings.Bool("subtitles.dual")) { m.Set("secondary-sid", "no"); _dualSatisfied = true; return; }
            var pair = DualSubtitleStore.LoadPair(path);
            if (pair?.Secondary == null)
            {
                m.Set("secondary-sid", "no");
                _dualSatisfied = true;
                ApplySubBidiAsync(m);
                return;
            }
            var tracks = ReadSubTracks(m);
            int? currentPrimary = TrackId(m, "sid");
            int? primary = pair.Primary != null
                ? DualSubtitles.ChoosePrimary(tracks, null, pair.Primary) ?? currentPrimary
                : currentPrimary;
            int? secondary = DualSubtitles.ChooseSecondary(tracks, primary, pair.Secondary);
            // Only move the main track when a primary was remembered; otherwise leave mpv's choice.
            var steps = DualSubtitles.ApplySequence(pair.Primary != null ? primary : null, secondary);
            foreach (var (property, value) in steps) m.Set(property, value);
            if (secondary != null && TrackId(m, "secondary-sid") != secondary)
            {
                // mpv refused once (a slot race); the clear-first sequence again settles it.
                foreach (var (property, value) in steps) m.Set(property, value);
            }
            _dualSatisfied = secondary != null && TrackId(m, "secondary-sid") == secondary;
            ApplySubBidiAsync(m);
        }
        catch (Exception e) when (e is ObjectDisposedException or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException) { }
    }

    /// <summary>A dual-subtitle setting changed while a video plays: push it to the running player.</summary>
    void ApplyDualSettingsLive(string key)
    {
        if (_mpv is not { } m || _playingPath.Length == 0) return;
        var path = _playingPath;
        try
        {
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            switch (key)
            {
                case "subtitles.dualPosition":
                    m.Set("secondary-sub-pos", AppSettings.Num(key).ToString("0", inv));
                    break;
                case "subtitles.dualSize":
                    m.Set("secondary-sub-scale", (AppSettings.Num(key) / 100).ToString("0.00", inv));
                    break;
                case "subtitles.dual":
                    _dualSatisfied = false;
                    ApplyDualSubtitles(m, path);
                    break;
            }
        }
        catch (Exception e) when (e is ObjectDisposedException or InvalidOperationException) { }
    }

    void ApplySubStyle(Mpv m, string path)
    {
        try
        {
            if (SubStyleStore.Load(path) is not { } s) return;
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            m.Command("script-message", "lumina-substyle-apply", s.Delay.ToString("0.###", inv), s.Scale.ToString("0.###", inv), s.Position.ToString("0", inv));
        }
        catch (Exception e) when (e is ObjectDisposedException or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException) { }
    }

    // ---- miniplayer ----

    (Rect Bounds, WindowState State, bool Topmost, double MinW, double MinH)? _beforeMini;

    bool InMiniplayer => _beforeMini != null;

    void PushMiniState(Mpv? m)
    {
        try { m?.Command("script-message", "lumina-mini-state", InMiniplayer ? "yes" : "no"); }
        catch (Exception e) when (e is ObjectDisposedException or InvalidOperationException) { }
    }

    /// <summary>Shrinks to a small window in the bottom-right corner that stays on top of everything, or goes back to how it was.</summary>
    void ToggleMiniplayer()
    {
        if (InMiniplayer) { LeaveMiniplayer(); PushMiniState(_mpv); return; }
        if (_mpv == null || Stage.Visibility != Visibility.Visible) return;
        if (_fs.On) { _fs.Exit(); SendFullscreenState(); }
        _beforeMini = (new Rect(Left, Top, Width, Height), WindowState, Topmost, MinWidth, MinHeight);
        WindowState = WindowState.Normal;
        double.TryParse(_mpv.Get("video-params/aspect"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var aspect);
        var chrome = Math.Max(0, ActualHeight - Stage.ActualHeight);
        var wa = SystemParameters.WorkArea;
        var box = MiniGeometry.For(new MiniGeometry.Box(wa.Left, wa.Top, wa.Width, wa.Height), aspect, chrome);
        MinWidth = 280; MinHeight = 160;                // the normal minimum is far bigger than a miniplayer
        Topmost = true;
        Left = box.Left; Top = box.Top; Width = box.Width; Height = box.Height;
        PushMiniState(_mpv);
    }

    void LeaveMiniplayer()
    {
        if (_beforeMini is not { } b) return;
        _beforeMini = null;
        MinWidth = b.MinW; MinHeight = b.MinH;
        Topmost = b.Topmost;
        WindowState = WindowState.Normal;
        Left = b.Bounds.Left; Top = b.Bounds.Top; Width = b.Bounds.Width; Height = b.Bounds.Height;
        WindowState = b.State;
    }

    // ---- recording a stream ----

    string? _recordingPath;

    void PushRecordState(Mpv? m, bool on)
    {
        try { m?.Command("script-message", "lumina-record-state", on ? "yes" : "no"); }
        catch (Exception e) when (e is ObjectDisposedException or InvalidOperationException) { }
    }

    void ToggleRecording(Mpv m, string source, MediaItem? item)
    {
        if (_recordingPath is { } running)
        {
            var size = Recorder.Stop(m, running);
            _recordingPath = null;
            PushRecordState(m, false);
            m.ShowText($"Recording saved: {Path.GetFileName(running)} ({MediaInfo.Size(size)})", 4500);
            ShowGlobalToast("Recording saved to " + running, 4500);
            return;
        }
        var title = item?.Title ?? m.Get("media-title") ?? "Recording";
        var (path, error) = Recorder.Start(m, source, Recorder.FolderFor(AppSettings.Get("recording.folder")), title, DateTime.Now);
        if (path == null) { PushRecordState(m, false); m.ShowText(error ?? "Could not start recording.", 6000); return; }
        _recordingPath = path;
        PushRecordState(m, true);
        m.ShowText("Recording started", 2500);
    }

    /// <summary>Leaving the video while recording keeps what was saved. Runs on the captured player, so it is
    /// safe on a background thread while a new video already plays; only the toast comes back to the UI.</summary>
    void FinishRecording(Mpv? mpv, string? running)
    {
        if (running == null || mpv == null) return;
        try
        {
            var size = Recorder.Stop(mpv, running);
            Dispatcher.BeginInvoke(() => ShowGlobalToast($"Recording saved to {running} ({MediaInfo.Size(size)})", 4500));
        }
        catch (Exception e) when (e is ObjectDisposedException or InvalidOperationException) { }
    }

    // ---- screen reader controls ----

    PlayerMirror? _mirror;
    MediaItem? _playingItem;

    void StartMirror()
    {
        _mirror ??= new PlayerMirror(
            name => { try { return _mpv?.Get(name); } catch (Exception e) when (e is ObjectDisposedException or InvalidOperationException) { return null; } },
            args => { try { _mpv?.Command(args); } catch (Exception e) when (e is ObjectDisposedException or InvalidOperationException) { } },
            () => _fs.On,
            () => Math.Max(1, AppSettings.Num("controls.skip")),
            () => GoNeighbour(-1, _playingItem), () => GoNeighbour(+1, _playingItem),
            () => { _fs.Toggle(); SendFullscreenState(); }, Stop);
        MirrorHost.Child ??= _mirror;
        MirrorHost.Visibility = Visibility.Visible;
        _mirror.Start();
    }

    void StopMirror()
    {
        _mirror?.Stop();
        MirrorHost.Visibility = Visibility.Collapsed;
    }

    // ---- parental lock ----

    bool _unlocked;                                   // the PIN was entered during this run of the app
    readonly AttemptLimiter _pinLimiter = new();

    /// <summary>Library items minus anything inside a locked folder while the app is locked.</summary>
    List<MediaItem> VisibleItems()
    {
        var items = Db.List();
        if (_unlocked || !LockStore.HasPin || LockStore.Folders.Count == 0) return items;
        var locked = LockedPaths.Matcher(LockStore.Folders);
        return items.Where(i => !locked(i.Path)).ToList();
    }

    bool IsLockedPath(string path) => !_unlocked && LockStore.HasPin && LockedPaths.IsLocked(path, LockStore.Folders);

    /// <summary>Asks for the PIN until it is right or the user gives up. Five wrong tries in a row pause the question for half a minute.</summary>
    bool AskForPin(string why)
    {
        if (!LockStore.HasPin) return true;
        while (true)
        {
            var now = DateTime.Now;
            if (!_pinLimiter.Allowed(now)) { ConfirmDialog.Tell(this, "Too many tries", $"Wait {Math.Ceiling(_pinLimiter.Wait(now).TotalSeconds)} seconds and try again."); return false; }
            var pin = ConfirmDialog.AskPin(this, "Enter your PIN", why, "Unlock");
            if (pin == null) return false;
            if (LockStore.CheckPin(pin)) { _pinLimiter.Succeeded(); return true; }
            _pinLimiter.Failed(DateTime.Now);
            ConfirmDialog.Tell(this, "That PIN is not right", "Try again.");
        }
    }

    bool SetNewPin()
    {
        if (LockStore.HasPin && !AskForPin("Enter your current PIN to change it.")) return false;
        var a = ConfirmDialog.AskPin(this, "Choose a PIN", "Four to eight digits.", "Next");
        if (a == null) return false;
        if (!Pin.IsValid(a)) { ConfirmDialog.Tell(this, "That is not a PIN", "A PIN is four to eight digits, numbers only."); return false; }
        var b = ConfirmDialog.AskPin(this, "Type it again", "To make sure it is what you meant.", "Save");
        if (b == null) return false;
        if (a != b) { ConfirmDialog.Tell(this, "The two did not match", "Nothing was changed."); return false; }
        LockStore.SetPin(a);
        return true;
    }

    void LockNow()
    {
        _unlocked = false;
        Refresh();
        if (_page == Page.Details && _detailsKey != null && !_entries.Any(e => e.Key == _detailsKey)) { _detailsKey = null; Navigate("home"); }
        if (_page == Page.Library) RenderLibrary();
    }

    void OnFolderUnlock(object sender, RoutedEventArgs e)
    {
        if (_unlocked) { LockNow(); RenderFolders(); return; }
        if (!AskForPin("Unlock the folders you locked, until you close Nova Media or lock them again.")) return;
        _unlocked = true;
        Refresh();
        RenderFolders();
    }

    void OnLockFolder(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not FolderRow row) return;
        if (row.Locked)
        {
            if (!_unlocked && !AskForPin("Take the lock off this folder.")) return;
            LockStore.SetFolderLocked(row.Path, false);
            FolderStatus.Text = $"{row.Path} is no longer locked.";
        }
        else
        {
            if (!LockStore.HasPin && !SetNewPin()) return;
            LockStore.SetFolderLocked(row.Path, true);
            _unlocked = false;                          // locking takes effect at once
            FolderStatus.Text = $"{row.Path} is locked. Its videos are hidden until you enter the PIN.";
        }
        Refresh();
        RenderFolders();
    }

    // ---- sleep timer, tray ----

    readonly SleepTimer _sleep = new();
    System.Windows.Threading.DispatcherTimer? _sleepTick;
    string _sleepShown = "";
    TrayIcon? _tray;
    bool _quitting, _trayHinted;

    void PushSleepState(Mpv? m)
    {
        var label = _sleep.Label(DateTime.Now);
        _sleepShown = label;
        try { m?.Command("script-message", "lumina-sleep-state", label); }
        catch (Exception e) when (e is ObjectDisposedException or InvalidOperationException) { }
    }

    void SleepCommand(Mpv m, string arg)
    {
        var now = DateTime.Now;
        if (arg == "cycle") _sleep.Cycle(now);
        else if (arg == "off") _sleep.Off();
        else if (arg == "eof") _sleep.StartAtEnd();
        else if (double.TryParse(arg, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var minutes)) _sleep.StartMinutes(minutes, now);
        else return;
        PushSleepState(m);
        m.ShowText("Sleep timer: " + _sleep.Label(now), 1800);
        EnsureSleepTick();
    }

    void EnsureSleepTick()
    {
        _sleepTick ??= new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _sleepTick.Tick -= OnSleepTick;
        _sleepTick.Tick += OnSleepTick;
        _sleepTick.Start();
    }

    void OnSleepTick(object? sender, EventArgs e)
    {
        var now = DateTime.Now;
        if (_sleep.TimeIsUp(now)) { FireSleep(); return; }
        if (_sleep.Current == SleepTimer.Mode.Off) { _sleepTick?.Stop(); return; }
        var label = _sleep.Label(now);
        if (label != _sleepShown) PushSleepState(_mpv);       // the minutes counting down
    }

    /// <summary>The time is up (or the file ended): stop watching, then do what the user chose for this moment.</summary>
    void FireSleep()
    {
        _sleep.Off();
        _sleepTick?.Stop();
        var action = AppSettings.Get("playback.afterSleep");
        try { _mpv?.Set("pause", "yes"); } catch (Exception e) when (e is ObjectDisposedException or InvalidOperationException) { }
        PushSleepState(_mpv);
        switch (action)
        {
            case "stop": Stop(); ShowGlobalToast("Sleep timer: stopped.", 3500); break;
            case "sleep": case "shutdown":
                try
                {
                    PowerAction.Run(action);
                    var text = action == "sleep" ? "Sleep timer: putting the PC to sleep." : "Sleep timer: shutting down in one minute. Run shutdown /a to cancel.";
                    _mpv?.ShowText(text, 6000); ShowGlobalToast(text, 6000);
                }
                catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { Lumina.Diagnostics.Log.Error("Sleep timer could not " + action, e); ShowGlobalToast("Sleep timer: Windows would not let Nova Media " + action + ".", 5000, FloatingToast.ToastKind.Error); }
                break;
            default: _mpv?.ShowText("Sleep timer: paused", 4000); ShowGlobalToast("Sleep timer: paused.", 4000); break;
        }
        _tray?.Balloon("Nova Media", "The sleep timer ended.");
    }

    // ---- tray ----

    void EnsureTray()
    {
        if (_tray != null) return;
        _tray = new TrayIcon("Nova Media");
        _tray.OpenRequested += () => Dispatcher.BeginInvoke(RestoreFromTray);
        _tray.QuitRequested += () => Dispatcher.BeginInvoke(() => { _quitting = true; Close(); });
        _tray.Show();
    }

    void RemoveTray() { _tray?.Dispose(); _tray = null; }

    void RestoreFromTray()
    {
        if (!IsVisible) Show();
        BringToFront();
    }

    bool _powerActionShown;

    async Task MaybeRunAllDonePowerActionAsync()
    {
        if (_powerActionShown) return;
        var mode = AppSettings.Get("torrent.whenAllDone").Trim().ToLowerInvariant();
        if (mode is not ("close" or "shutdown")) return;
        await Task.Delay(1200);
        if (Lumina.Torrent.TorrentDownloadManager.Shared.Items.Any(i => i.IsDownloading)) return;

        // Always reset to "none" immediately so the action never triggers unexpectedly next time.
        AppSettings.Set("torrent.whenAllDone", "none");
        _settings?.Refresh("torrent.whenAllDone");

        _powerActionShown = true;
        try
        {
            bool shutdown = mode == "shutdown";
            int totalSecs = shutdown ? 60 : 10;
            bool proceed = ShowCountdownDialog(
                shutdown ? "All downloads finished" : "Closing Nova Media",
                shutdown ? "All torrent downloads are complete. Your PC will shut down in {0} seconds."
                         : "All torrent downloads are complete. Nova Media will close in {0} seconds.",
                shutdown ? "Shut down now" : "Close now",
                totalSecs);
            if (!proceed) return;
            if (shutdown)
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("shutdown", "/s /t 0")
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                });
            }
            else
            {
                _quitting = true;
                Close();
            }
        }
        finally { _powerActionShown = false; }
    }

    bool ShowCountdownDialog(string title, string bodyFormat, string confirmText, int seconds)
    {
        int remaining = seconds;
        bool accepted = false;
        var dlg = new Window
        {
            Title = title,
            Owner = this,
            Width = 440,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = System.Windows.Media.Brushes.Transparent,
        };
        var card = new Border
        {
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(26, 22, 26, 20),
            Background = (System.Windows.Media.Brush)FindResource("Lumina.Brush.SurfaceRaised"),
            BorderBrush = (System.Windows.Media.Brush)FindResource("Lumina.Brush.Border"),
            BorderThickness = new Thickness(1),
        };
        var stack = new StackPanel();
        card.Child = stack;
        dlg.Content = card;

        stack.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 18,
            FontWeight = FontWeights.SemiBold,
            Foreground = (System.Windows.Media.Brush)FindResource("Lumina.Brush.Text"),
        });
        var body = new TextBlock
        {
            Text = string.Format(bodyFormat, remaining),
            FontSize = 13,
            Margin = new Thickness(0, 10, 0, 0),
            TextWrapping = TextWrapping.Wrap,
            Foreground = (System.Windows.Media.Brush)FindResource("Lumina.Brush.TextMuted"),
        };
        stack.Children.Add(body);

        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 22, 0, 0) };
        var cancelBtn = new Button { Height = 38, Padding = new Thickness(18, 0, 18, 0), Style = (Style)FindResource("Lumina.Btn.Primary"), Content = "Cancel", IsCancel = true, IsDefault = true };
        var okBtn = new Button { Height = 38, Padding = new Thickness(18, 0, 18, 0), Margin = new Thickness(10, 0, 0, 0), Style = (Style)FindResource("Lumina.Btn.Secondary"), Content = confirmText };
        cancelBtn.Click += (_, _) => { accepted = false; dlg.Close(); };
        okBtn.Click += (_, _) => { accepted = true; dlg.Close(); };
        row.Children.Add(cancelBtn);
        row.Children.Add(okBtn);
        stack.Children.Add(row);

        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) =>
        {
            remaining--;
            if (remaining <= 0)
            {
                timer.Stop();
                accepted = true;
                dlg.Close();
            }
            else
            {
                body.Text = string.Format(bodyFormat, remaining);
            }
        };
        dlg.Closed += (_, _) => timer.Stop();
        dlg.Loaded += (_, _) => { cancelBtn.Focus(); timer.Start(); };
        dlg.ShowDialog();
        return accepted;
    }

    void OnWindowClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (!_quitting && !AppSettings.Bool("general.tray"))
        {
            var activeCount = Lumina.Torrent.TorrentDownloadManager.Shared.CountActiveDownloads();
            if (activeCount > 0)
            {
                var label = activeCount == 1 ? "1 file" : $"{activeCount} files";
                var stopAndExit = ConfirmDialog.ConfirmNo(
                    this,
                    activeCount == 1 ? "Download in progress" : "Downloads in progress",
                    $"You are currently downloading {label}. Exiting Nova Media will stop the download until you open it again.",
                    "Stop & exit",
                    "Continue downloading");
                if (!stopAndExit)
                {
                    e.Cancel = true;
                    return;
                }
                Lumina.Torrent.TorrentDownloadManager.Shared.MarkActivePaused();
            }
        }
        if (_quitting || !AppSettings.Bool("general.tray")) { RemoveTray(); return; }
        // close button with the tray option on: tuck the window away and keep the app (and its tray icon) running
        e.Cancel = true;
        try { _mpv?.Set("pause", "yes"); } catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException) { }
        EnsureTray();
        Hide();
        if (!_trayHinted) { _trayHinted = true; _tray?.Balloon("Nova Media is still running", "Click the tray icon to open it again."); }
    }

    // ---- bookmarks ----

    static IEnumerable<string> MarkScopes(string path, MediaItem? item) =>
        new[] { SkipMarks.FileScope(path), item != null ? SkipMarks.SeasonScope(item) : null }.OfType<string>();

    /// <summary>Tells the controller where the intro, recap and credits are in the playing file, so it can offer Skip.</summary>
    void PushSegments(Mpv m, string path, MediaItem? item)
    {
        try
        {
            static double Num(string? s) => double.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : 0;
            var duration = Num(m.Get("duration"));
            var chapters = new List<(string, double)>();
            for (int i = 0, n = (int)Num(m.Get("chapter-list/count")); i < n; i++)
                chapters.Add((m.Get($"chapter-list/{i}/title") ?? "", Num(m.Get($"chapter-list/{i}/time"))));
            var own = Db.Marks(SkipMarks.FileScope(path));
            var season = item != null && SkipMarks.SeasonScope(item) is { } sc ? Db.Marks(sc) : new List<SkipMark>();
            var segments = SkipMarks.Combine(own, season, SkipMarks.FromChapters(chapters, duration), duration);
            // Up Next: an episode with a next one, nothing queued, and "After an episode: play the next one"
            var next = item != null && _queue.Count == 0 && AppSettings.Get("playback.afterEpisode") == "next" ? MediaItem.NextEpisode(Db.List(), item) : null;
            var at = next != null ? SkipMarks.UpNextAt(segments, duration) : null;
            var json = System.Text.Json.JsonSerializer.Serialize(new
            {
                auto = AppSettings.Bool("playback.autoSkip"),
                marks = own.Count + season.Count > 0,
                segments = segments.Select(g => new { kind = g.Kind, s = g.Start, e = g.End }),
                upnext = at is double a ? new { title = next!.Sub, at = a } : null,
            });
            m.Command("script-message", "lumina-segments", json);
        }
        catch (Exception e) when (e is ObjectDisposedException or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException) { }
    }

    /// <summary>"Intro starts here" and the like, from the player's Bookmarks menu: kept for this file and for its season.</summary>
    void MarkSkip(Mpv m, string path, MediaItem? item, string kind, string edge, string at)
    {
        if (!double.TryParse(at, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var t)) return;
        try
        {
            foreach (var scope in MarkScopes(path, item)) Db.SetMark(scope, kind, edge, t);
            PushSegments(m, path, item);
            var what = char.ToUpperInvariant(kind[0]) + kind[1..];
            m.ShowText(edge == "start" ? $"{what} starts at {MediaItem.Clock(t)}" : $"{what} ends at {MediaItem.Clock(t)}", 1800);
        }
        catch (Exception e) when (e is ArgumentException or Microsoft.Data.Sqlite.SqliteException) { Lumina.Diagnostics.Log.Error("Skip mark failed", e); }
    }

    void PushBookmarks(Mpv m, string path)
    {
        try
        {
            var list = Db.Bookmarks(path).Select(b => new { t = b.Position, label = b.Label });
            m.Command("script-message", "lumina-bookmarks", System.Text.Json.JsonSerializer.Serialize(list));
        }
        catch (Exception e) when (e is ObjectDisposedException or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException) { }
    }

    void ToggleBookmark(Mpv m, string path)
    {
        if (!double.TryParse(m.Get("time-pos"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var t)) return;
        var (added, all) = Db.ToggleBookmark(path, t);
        PushBookmarks(m, path);
        m.ShowText(added ? $"Bookmark added at {MediaItem.Clock(t)}" : "Bookmark removed", 1800);
    }

    // ---- snapshots ----

    /// <summary>
    /// The camera button and the snapshot key land here. The host names the file, applies the format and
    /// quality settings, and records the moment only once a real file exists. Capture itself is layered
    /// (see SnapshotCapture) so a snapshot is never silently lost.
    /// </summary>
    void TakeSnapshot(Mpv m, string path, MediaItem? item)
    {
        Lumina.Diagnostics.Log.Info("Snapshot requested through the host capture.");
        double Num(string prop) => double.TryParse(m.Get(prop), System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : 0;
        bool isStream = path.Contains("://");
        var parsed = item == null && !isStream ? NameParser.Parse(Path.GetFileNameWithoutExtension(path)) : null;
        var source = new SnapshotSource(
            SourcePath: isStream ? null : path,   // a stream address can carry credentials; never stored
            Title: item?.Title ?? parsed?.Title ?? (isStream ? m.Get("media-title") : Path.GetFileNameWithoutExtension(path)),
            Kind: item?.Kind ?? parsed?.Kind,
            Year: item?.Year ?? parsed?.Year,
            Season: item?.Season ?? parsed?.Season,
            Episode: item?.Episode ?? parsed?.Episode,
            PositionSec: Num("time-pos"),
            DurationSec: Num("duration") is > 0 and var d ? d : null,
            Dialogue: m.Get("sub-text")?.Trim() is { Length: > 0 } line ? line : null);
        var settings = SnapshotCaptureSettings.FromSettings();
        var takenAt = DateTime.Now;
        // Writing a several-megabyte PNG can take a moment; keep it off the window thread, toast from there.
        _ = Task.Run(() =>
        {
            bool ok = false;
            string message;
            try
            {
                var result = SnapshotCapture.Capture(
                    args => m.Command(args), (name, value) => m.Set(name, value), settings, source, takenAt);
                ok = result.Ok;
                message = result.Message;
                if (result.Ok && result.ImagePath is { } image)
                {
                    var size = SnapshotImageInfo.SizeOf(image);
                    bool recorded = false;
                    for (int attempt = 0; attempt < 2 && !recorded; attempt++)
                    {
                        try
                        {
                            Db.AddSnapshot(image, source.SourcePath, source.Title, source.Kind, source.Year,
                                source.Season, source.Episode, source.PositionSec, source.DurationSec, source.Dialogue,
                                new DateTimeOffset(takenAt).ToUnixTimeSeconds(), size?.Width, size?.Height);
                            recorded = true;
                        }
                        catch (Microsoft.Data.Sqlite.SqliteException ex)
                        {
                            Lumina.Diagnostics.Log.Error("Snapshot moment could not be recorded", ex);
                            Thread.Sleep(150);
                        }
                    }
                    // Never silent: a picture without its moment has no Play from here, and the user should know.
                    if (!recorded) message += " The scene could not be recorded, so Play from here will not work for this one.";
                }
            }
            catch (Exception ex)
            {
                Lumina.Diagnostics.Log.Error("Snapshot capture failed", ex);
                message = "Snapshot could not be saved. Check the snapshot folder in Settings.";
            }
            Dispatcher.BeginInvoke(() =>
            {
                // The new moment belongs on Home and in the gallery at once, not at next navigation.
                FillHomeSnapshots();
                if (_page == Page.Snapshots) SnapshotsPage.Refresh();
                int ms = ok ? 2600 : 6000;
                try
                {
                    if (_mpv == m && Stage.Visibility == Visibility.Visible) m.ShowText(message, ms);
                    else ShowGlobalToast(message, ms, ok ? null : FloatingToast.ToastKind.Error);
                }
                catch (Exception e) when (e is ObjectDisposedException or InvalidOperationException)
                {
                    // The player went away mid-capture: the result still reaches the user.
                    try { ShowGlobalToast(message, ms, ok ? null : FloatingToast.ToastKind.Error); }
                    catch (Exception) { /* nowhere left to say it; the log has it */ }
                }
            });
        });
    }

    /// <summary>From the player's snapshot menu: leave playback and land in the gallery, filtered to this title.</summary>
    void OpenSnapshotGallery(string? title)
    {
        _detailsKey = null;
        Stop();
        SetNav("snapshots");
        ShowPage(Page.Snapshots);
        SnapshotsPage.Open(title);
    }

    /// <summary>Play from here: the exact saved second, in the built-in player (an external one cannot take a start time).</summary>
    void PlayFromSnapshot(Db.Snapshot moment)
    {
        if (moment.SourcePath is not { Length: > 0 } source || SnapshotGalleryLogic.ReturnStart(moment) is not { } at) return;
        if (!File.Exists(source))
        {
            ShowGlobalToast("That video has moved or been deleted. Locate it from the snapshot first.", 4200, FloatingToast.ToastKind.Error);
            return;
        }
        if (_mpv is { } m && Stage.Visibility == Visibility.Visible &&
            string.Equals(_playingPath, source, StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                m.Command("seek", at.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture), "absolute+exact");
                m.Set("pause", "no");
                return;
            }
            catch (Exception e) when (e is ObjectDisposedException or InvalidOperationException) { /* reload below */ }
        }
        var item = _entries.SelectMany(en => en.Items)
            .FirstOrDefault(i => string.Equals(i.Path, source, StringComparison.OrdinalIgnoreCase));
        _launch = new LaunchArgs(new[] { source }, StartSeconds: at);
        // Back returns to where Play was pressed: Home stays Home, the gallery stays the
        // gallery, a details shelf stays on its title. Play records the current page itself.
        if (_page != Page.Details) _detailsKey = null;
        Play(source, item, with: "lumina");
    }

    /// <summary>The details page shelf: this title's moments, newest first, each one a way back to its scene.</summary>
    void FillDetailsSnapshots(LibraryEntry en)
    {
        DSnapshots.Children.Clear();
        List<Db.Snapshot> moments;
        try
        {
            moments = Db.SnapshotsForSources(en.Items.Select(i => i.Path).ToList())
                .Where(m => File.Exists(m.ImagePath) && !IsLockedPath(m.SourcePath ?? ""))
                .Take(12).ToList();
        }
        catch (Microsoft.Data.Sqlite.SqliteException) { moments = new List<Db.Snapshot>(); }
        DSnapshotsBlock.Visibility = moments.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var moment in moments)
        {
            var current = moment;
            Border? tile = null;
            tile = SnapshotsPage.CreateTile(current,
                onOpen: () => { SnapshotsPage.ResetHover(tile); _detailsKey = null; SetNav("snapshots"); ShowPage(Page.Snapshots); SnapshotsPage.Open(en.Title); },
                onPlay: () => PlayFromSnapshot(current),
                onFavorite: () => { Db.SetSnapshotFavorite(current.Id, !current.Favorite); current = current with { Favorite = !current.Favorite }; SnapshotsPage.Refresh(); FillHomeSnapshots(); });
            tile.Margin = new Thickness(4, 20, 10, 20);
            DSnapshots.Children.Add(tile);
        }
    }

    void OnDetailsSnapshotsSeeAll(object sender, RoutedEventArgs e)
    {
        if (_entry == null) return;
        _detailsKey = null;
        SetNav("snapshots");
        ShowPage(Page.Snapshots);
        SnapshotsPage.Open(_entry.Title);
    }

    // ---- seek bar previews ----

    SeekPreview? _seekPreview;
    CancellationTokenSource? _thumbCts;
    string? _thumbDir;
    int _thumbCount;
    double _thumbStep;
    readonly Dictionary<string, BitmapImage> _thumbPictures = new();

    /// <summary>Makes the preview pictures for the playing file in the background, at low priority, unless they already exist or it is a stream.</summary>
    void StartThumbnails(Mpv m, string path)
    {
        StopThumbnails();
        if (!AppSettings.Bool("interface.seekThumbs") || path.Contains("://") || !File.Exists(path)) return;
        if (!double.TryParse(m.Get("duration"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var dur) || dur <= 1) return;
        (_thumbCount, _thumbStep) = Thumbnails.Plan(dur);
        _thumbDir = Thumbnails.FolderFor(path);
        var cts = _thumbCts = new CancellationTokenSource();
        _ = Task.Run(() =>
        {
            try { Thread.CurrentThread.Priority = ThreadPriority.BelowNormal; Thumbnails.Generate(path, dur, cts.Token); }
            catch (Exception e) when (e is IOException or InvalidOperationException) { Lumina.Diagnostics.Log.Error("Seek previews could not be made", e); }
        }, cts.Token);
    }

    void StopThumbnails()
    {
        _thumbCts?.Cancel();
        _thumbCts = null;
        _thumbDir = null;
        _thumbPictures.Clear();
        _seekPreview?.HidePreview();
    }

    /// <summary>The controller reports a time and a spot on the seek bar (window pixels); show the nearest picture just above it.</summary>
    void ShowSeekPreview(string timeText, string xText, string yText)
    {
        if (!AppSettings.Bool("interface.seekThumbs") || Stage.Visibility != Visibility.Visible) return;
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        if (!double.TryParse(timeText, System.Globalization.NumberStyles.Float, inv, out var t) || !double.TryParse(xText, System.Globalization.NumberStyles.Float, inv, out var x)
            || !double.TryParse(yText, System.Globalization.NumberStyles.Float, inv, out var y)) return;
        _seekPreview ??= new SeekPreview(this);
        ImageSource? picture = null;
        if (_thumbDir != null && Thumbnails.Nearest(_thumbDir, _thumbCount, _thumbStep, t) is { } p)
        {
            if (_thumbPictures.Count > 40) _thumbPictures.Clear();
            if (!_thumbPictures.TryGetValue(p, out var img)) { try { img = _thumbPictures[p] = LoadImage(p); } catch (Exception e) when (e is IOException or NotSupportedException) { img = null; } }
            picture = img;
        }
        var origin = Stage.PointToScreen(new Point(0, 0));
        var width = Stage.ActualWidth * VisualTreeHelper.GetDpi(this).DpiScaleX;
        _seekPreview.ShowAt(picture, MediaItem.Clock(t), origin.X + x, origin.Y + y - 10, origin.X + 8, origin.X + width - 8);
    }

    async Task OnFileLoaded(Mpv m, string path, string? cacheKey = null)
    {
        try
        {
            ApplySubBidiAsync(m);
            var isStream = path.Contains("://");
            if (isStream && string.IsNullOrEmpty(cacheKey)) return; // no file to hash and no stable cache key for an arbitrary stream
            var hash = isStream || SubtitleSource.IsSubsource ? null : await Task.Run(() => OpenSubtitles.Hash(path));
            if (_mpv != m) return;
            if (SubtitleSource.Cached(cacheKey ?? path, hash) is { } cached)
            {
                if (IsRememberedSecondaryFile(path, cached)) m.SubAddAuto(cached);
                else m.SubAdd(cached);
                m.ShowText("Subtitles loaded from cache", 2500);
                ApplyDualSubtitles(m, path);
            }
            else if (!m.HasSubtitleTrack()) m.ShowText($"No subtitles in this file. Press Ctrl+B to search {SubtitleSource.ActiveName}", 4000);
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { } // file gone or player closed
    }

    bool _subsBusy;

    async Task FindSubs(Mpv m, string path, MediaItem? item)
    {
        if (_subsBusy) return;
        _subsBusy = true;
        var cacheKey = _playingSubsCacheKey ?? path;
        try
        {
            m.ShowText($"Searching {SubtitleSource.ActiveName}", 15000);
            var p = SubtitleParse(path, item);
            var r = await SubtitleSource.FetchAsync(cacheKey, p.Title, p.Year, p.Season, p.Episode, SubtitleReleaseName(path));
            if (_mpv != m) return;
            if (r.Path != null) m.SubAdd(r.Path);
            m.ShowText(r.Message, 4000);
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { }
        finally { _subsBusy = false; }
    }

    void OnPlayerKey(object sender, KeyEventArgs e)
    {
        if (_mpv == null || Stage.Visibility != Visibility.Visible) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.Space or Key.Enter && Keyboard.FocusedElement is DependencyObject focused && _mirror != null && _mirror.IsAncestorOf(focused)) return;
        if (MpvKeys.Name(key, Keyboard.Modifiers) is { } name) { SendKey(name); e.Handled = true; }
    }

    void OnPlayerText(object sender, TextCompositionEventArgs e)
    {
        if (_mpv == null || Stage.Visibility != Visibility.Visible) return;
        if (MpvKeys.Char(e.Text) is { } name) { SendKey(name); e.Handled = true; }
    }

    // WPF-UI's caption buttons carry no accessible name; give them one so a screen reader can say what they do.
    void NameTitleBarButtons()
    {
        var names = new Dictionary<string, string> { ["TitleBarMinimizeButton"] = "Minimize", ["TitleBarMaximizeButton"] = "Maximize", ["TitleBarCloseButton"] = "Close" };
        void Walk(DependencyObject d)
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
            {
                var c = VisualTreeHelper.GetChild(d, i);
                if (c is FrameworkElement fe)
                {
                    var key = System.Windows.Automation.AutomationProperties.GetAutomationId(fe) is { Length: > 0 } id ? id : fe.Name;
                    if (names.TryGetValue(key, out var label)) System.Windows.Automation.AutomationProperties.SetName(fe, label);
                }
                Walk(c);
            }
        }
        Walk(this);
    }

    // ================= queue and playlists =================

    void ApplyQueueSettings()
    {
        _queue.Repeat = AppSettings.Get("playback.queueRepeat") switch { "all" => RepeatMode.All, "one" => RepeatMode.One, _ => RepeatMode.Off };
        _queue.SetShuffle(AppSettings.Bool("playback.shuffle"));
    }

    /// <summary>Start playing several things one after another.</summary>
    void PlayExternal(string player, string path, MediaItem? item)
    {
        var opts = _launch; _launch = null;
        var start = opts?.StartSeconds ?? (item is { Watched: false, Position: > 5 } && AppSettings.Get("playback.resume") == "always" ? item.Position : 0);
        var sub = opts?.SubFiles?.FirstOrDefault() ?? SubtitleSource.Cached(path, null);
        ExternalPlayer.Session s;
        try
        {
            s = ExternalPlayer.Session.Start(player, path, start, sub,
                AppSettings.Get("player.external") == player || player == "custom" ? AppSettings.Get("player.externalPath") : null, AppSettings.Get("player.externalArgs"));
        }
        catch (Exception e) when (e is ExternalPlayer.NotFoundException or System.ComponentModel.Win32Exception)
        {
            ShowGlobalToast(e.Message, 4500, FloatingToast.ToastKind.Error);
            Lumina.Diagnostics.Log.Info("Play with " + player + " failed: " + e.Message);

            var playerName = ExternalPlayer.Get(player)?.Name ?? (player == "custom" ? "External player" : player);
            var body = new TextBlock
            {
                Text = $"{e.Message}\n\nChoose how you want to proceed:",
                Style = (Style)FindResource("Lumina.Text.Muted"),
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 20,
                Margin = new Thickness(0, 0, 0, 14),
            };
            var pickExe = new RadioButton { Content = $"Locate {playerName} (.exe)...", IsChecked = true, GroupName = "MissingPlayer", Margin = new Thickness(0, 0, 0, 8) };
            var useBuiltin = new RadioButton { Content = "Play with Nova Media's built-in player", GroupName = "MissingPlayer" };
            var form = new StackPanel { Children = { body, pickExe, useBuiltin } };
            var dlg = ConfirmDialog.Form(this, $"{playerName} was not found", "Continue", form, 480);
            if (dlg.ShowDialog() != true) return;

            if (useBuiltin.IsChecked == true)
            {
                Play(path, item, with: "lumina");
                return;
            }
            var ofd = new Microsoft.Win32.OpenFileDialog
            {
                Title = $"Locate {playerName}",
                Filter = "Programs (*.exe)|*.exe|All files (*.*)|*.*",
            };
            if (ofd.ShowDialog(this) == true && File.Exists(ofd.FileName))
            {
                AppSettings.Set("player.external", player);
                AppSettings.Set("player.externalPath", ofd.FileName);
                PlayExternal(player, path, item);
            }
            return;
        }
        RememberRecent(path);
        ShowGlobalToast($"Playing in {s.Name}", 3500);
        s.Exited += (pos, dur) => Dispatcher.BeginInvoke(() => AfterExternal(item, s.Name, pos, dur));
    }

    /// <summary>The other player closed: keep the resume point it reported, or ask, since it could not say.</summary>
    void AfterExternal(MediaItem? item, string name, double? pos, double? dur)
    {
        FloatingToast.DismissMatching($"Playing in {name}");
        if (item == null) return;
        if (pos is { } p && dur is { } d && d > 0)
        {
            if (AppSettings.Bool("privacy.rememberPosition")) Db.SaveWatch(item.Id, p, d, p / d >= PlaybackSession.WatchedFraction);
        }
        else if (!item.Watched && ConfirmDialog.Question(this, "Did you finish it?", $"{name} cannot tell Nova Media where you stopped. Mark {(item.Kind == "show" ? item.EpisodeTitle : item.Title)} as watched?", "Mark as watched"))
            Db.MarkWatched(new[] { item.Id }, true);
        Refresh();
    }

    /// <summary>The right-click "Play with" submenu: Lumina, then each player found on this PC.</summary>
    MenuItem PlayWithMenu(string path, MediaItem item)
    {
        var sub = new MenuItem { Header = "Play with" };
        System.Windows.Automation.AutomationProperties.SetName(sub, "Play with");
        void Add(string header, string id)
        {
            var mi = new MenuItem { Header = header };
            System.Windows.Automation.AutomationProperties.SetName(mi, "Play with " + header);
            mi.Click += (_, _) => Play(path, item, with: id);
            sub.Items.Add(mi);
        }
        Add("Nova Media", "lumina");
        foreach (var (kind, _) in ExternalPlayer.Installed()) Add(kind.Name, kind.Id);
        if (AppSettings.Get("player.externalPath") is { Length: > 0 } custom && AppSettings.Get("player.external") == "custom") Add(Path.GetFileNameWithoutExtension(custom), "custom");
        return sub;
    }

    void PlayQueue(IReadOnlyList<QueueItem> items, int start = 0)
    {
        if (items.Count == 0) return;
        ApplyQueueSettings();
        _queue.Load(items, start);
        PlayQueueItem(_queue.CurrentItem!);
    }

    void PlayQueueItem(QueueItem it)
    {
        var library = Db.List().FirstOrDefault(x => string.Equals(x.Path, it.Path, StringComparison.OrdinalIgnoreCase));
        Play(it.Path, library, keepQueue: true);
    }

    /// <summary>Open whatever the user gave us: one file plays alone, several files or a folder become a queue.</summary>
    void OpenPaths(IEnumerable<string> paths)
    {
        var list = paths.ToList();
        // a web address on the command line (or sent by a second launch) plays as a stream
        if (list.Count == 1 && Uri.TryCreate(list[0], UriKind.Absolute, out var web) && web.Scheme is "http" or "https" or "rtsp" or "rtmp" or "ftp") { Play(list[0], null); return; }
        var items = PlaybackQueue.FromPaths(list);
        if (items.Count == 0)
        {
            // Not a video we know: let mpv try a single file anyway (odd extensions), otherwise say so.
            if (list.Count == 1 && File.Exists(list[0])) Play(list[0], null);
            else ShowGlobalToast("No videos found in what you opened", 4000, FloatingToast.ToastKind.Error);
            return;
        }
        if (items.Count == 1) Play(items[0].Path, Db.List().FirstOrDefault(x => string.Equals(x.Path, items[0].Path, StringComparison.OrdinalIgnoreCase)));
        else PlayQueue(items);
    }

    void GoNeighbour(int dir, MediaItem? item)
    {
        if (_queue.Count > 0)
        {
            if ((dir > 0 ? _queue.Next() : _queue.Previous()) is { } q) PlayQueueItem(q);
            return;
        }
        if (item == null) return;
        var all = Db.List();
        if ((dir > 0 ? MediaItem.NextEpisode(all, item) : MediaItem.PreviousEpisode(all, item)) is { } ep) Play(ep.Path, ep);
    }

    /// <summary>The file whose Up Next card the user cancelled: it stays on its last frame instead of going on.</summary>
    string? _upNextCancelled;

    /// <summary>What happens when a video plays to its last frame.</summary>
    void AfterEnd(MediaItem? item)
    {
        if (_sleep.StopsAtEnd) { FireSleep(); return; }      // "stop when this ends" wins over the queue and the next episode
        if (item != null && _upNextCancelled == item.Path) return;
        if (_queue.Count > 0)
        {
            if (_queue.Advance() is { } q) PlayQueueItem(q);
            return;
        }
        if (item != null && AppSettings.Get("playback.afterEpisode") == "next" && MediaItem.NextEpisode(Db.List(), item) is { } next) Play(next.Path, next);
    }

    void SendNeighbors(Mpv m, MediaItem? item)
    {
        bool prev, next;
        if (_queue.Count > 0) { prev = _queue.HasPrevious; next = _queue.HasNext; }
        else
        {
            var all = item == null ? null : Db.List();
            prev = item != null && MediaItem.PreviousEpisode(all!, item) != null;
            next = item != null && MediaItem.NextEpisode(all!, item) != null;
        }
        try { m.Command("script-message", "lumina-neighbors", prev ? "yes" : "no", next ? "yes" : "no"); }
        catch (Exception e) when (e is ObjectDisposedException or InvalidOperationException) { }
    }

    /// <summary>Send the queue to the controller's panel.</summary>
    void PushQueue(Mpv m)
    {
        var json = System.Text.Json.JsonSerializer.Serialize(new
        {
            cur = _queue.Current,
            shuffle = _queue.Shuffle,
            repeat = _queue.Repeat.ToString().ToLowerInvariant(),
            items = _queue.Items.Select(i => i.Title).ToArray(),
        });
        try { m.Command("script-message", "lumina-queue", json); }
        catch (Exception e) when (e is ObjectDisposedException or InvalidOperationException) { }
    }

    void QueueRemove(int index)
    {
        var wasCurrent = index == _queue.Current;
        _queue.Remove(index);
        if (_mpv is { } m) { if (wasCurrent && _queue.CurrentItem is { } now) PlayQueueItem(now); else { PushQueue(m); SendNeighbors(m, null); } }
    }

    void SaveQueueAsPlaylist()
    {
        if (_queue.Count == 0) return;
        var name = ConfirmDialog.Prompt(this, "Save this queue as a playlist", "", "Save", "Playlist name");
        if (name == null) return;
        Db.SavePlaylist(name, _queue.Items);
        _mpv?.ShowText($"Saved playlist {name}", 2500);
    }

    void ShowMediaInfo(Mpv m)
    {
        var rows = MediaInfo.Build(m.Get);
        var panel = new StackPanel();
        foreach (var section in rows.GroupBy(r => r.Section))
        {
            panel.Children.Add(new TextBlock { Text = section.Key, Style = (Style)FindResource("Lumina.Text.Caption"), Margin = new Thickness(2, panel.Children.Count == 0 ? 0 : 16, 0, 6) });
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(180) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var i = 0;
            foreach (var r in section)
            {
                g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var l = new TextBlock { Text = r.Label, Style = (Style)FindResource("Lumina.Text.Muted"), Margin = new Thickness(0, 3, 12, 3), TextTrimming = TextTrimming.CharacterEllipsis };
                var v = new TextBlock { Text = r.Value, Style = (Style)FindResource("Lumina.Text"), Margin = new Thickness(0, 3, 0, 3), TextWrapping = TextWrapping.Wrap };
                Grid.SetRow(l, i); Grid.SetRow(v, i); Grid.SetColumn(v, 1);
                g.Children.Add(l); g.Children.Add(v);
                i++;
            }
            panel.Children.Add(g);
        }
        if (rows.Count == 0) panel.Children.Add(new TextBlock { Text = "Nothing is playing.", Style = (Style)FindResource("Lumina.Text.Muted") });
        ConfirmDialog.ShowContent(this, "Media info", new ScrollViewer { Content = panel, MaxHeight = 560, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, 700);
    }

    void JumpToTime(Mpv m)
    {
        var dur = double.TryParse(m.Get("duration"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : 0;
        var text = ConfirmDialog.Prompt(this, "Jump to time", dur > 0 ? $"This video is {Timecode.Format(dur)} long. Try 1:30, 1:02:03 or 90." : "Try 1:30, 1:02:03 or 90.", "Go", "Time, like 1:30");
        if (text == null) return;
        if (Timecode.Parse(text) is not { } t || (dur > 0 && t > dur)) { m.ShowText("That time is not in this video", 2500); return; }
        try { m.Command("seek", t.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture), "absolute+exact"); }
        catch (Exception e) when (e is ObjectDisposedException or InvalidOperationException) { }
    }

    /// <summary>
    /// Ctrl+F for dialogue: search the selected subtitle's lines and jump to the one picked.
    /// Playback pauses while searching, so cancelling does not lose the place; afterwards it
    /// resumes only if it was playing before.
    /// </summary>
    async Task SearchDialogue(Mpv m)
    {
        bool wasPlaying;
        try
        {
            wasPlaying = m.Get("pause") == "no";
            if (wasPlaying) m.Set("pause", "yes");
        }
        catch (Exception e) when (e is ObjectDisposedException or InvalidOperationException) { return; }
        try { await SearchDialoguePaused(m); }
        finally
        {
            if (wasPlaying && _mpv == m)
            {
                try { m.Set("pause", "no"); }
                catch (Exception e) when (e is ObjectDisposedException or InvalidOperationException) { }
            }
        }
    }

    async Task SearchDialoguePaused(Mpv m)
    {
        DialogueSearch.SelectedSubtitle? selected;
        try { selected = DialogueSearch.SelectedTrack(m); }
        catch (Exception e) when (e is ObjectDisposedException or InvalidOperationException) { return; }
        if (selected == null)
        {
            m.ShowText("This video has no subtitles to search", 4000);
            return;
        }
        if (selected.ExternalFile == null && EmbeddedSubtitles.IsImageCodec(selected.Hints.Codec))
        {
            m.ShowText("That subtitle is image-based, so there is no text to search", 4000);
            return;
        }
        if (selected.ExternalFile == null && selected.MediaPath == null)
        {
            m.ShowText("Dialogue search needs a local video file for embedded subtitles", 4000);
            return;
        }
        var externalFile = selected.ExternalFile;
        var mediaPath = selected.MediaPath;
        var hints = selected.Hints;
        // Frame-based MicroDVD .sub files time their cues in frames; the video knows the rate.
        double? fps = double.TryParse(m.Get("container-fps"), System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var rate) && rate > 0 ? rate : null;
        List<DialogueSearch.Cue>? cues;
        try
        {
            cues = await Task.Run(() => externalFile is { } file
                ? DialogueSearch.ParseFile(file, fps)
                : DialogueSearch.LoadEmbedded(mediaPath!, hints));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            if (_mpv == m) m.ShowText("That subtitle could not be read", 3500);
            return;
        }
        if (_mpv != m) return;
        if (cues == null)
        {
            m.ShowText("Dialogue search cannot read this embedded subtitle yet", 4000);
            return;
        }
        if (cues.Count == 0) { m.ShowText("No dialogue lines found in that subtitle", 3500); return; }
        var subtitleName = selected.ExternalFile is { } external
            ? Path.GetFileName(external)
            : selected.Hints.Title ?? selected.Hints.Lang ?? "Embedded subtitle";
        // Nothing was selected, so say which track was searched instead of pretending otherwise.
        if (selected.AutoPicked) subtitleName += " (auto-picked)";
        if (DialogueSearchDialog.Show(this, cues, subtitleName) is not { } cue || _mpv != m) return;
        try
        {
            // Land a second before the line so its first word is not clipped. A positive
            // sub-delay shows subtitles later, so the line is spoken at cue.Start + sub-delay
            // in video time; honour the delay the user dialled in.
            var subDelay = double.TryParse(m.Get("sub-delay"), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var delay) ? delay : 0;
            var target = Math.Max(0, cue.Start + subDelay - 1.0);
            m.Command("seek", target.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture), "absolute+exact");
            m.ShowText(Timecode.Format(cue.Start) + "  " + cue.Text, 3000);
        }
        catch (Exception e) when (e is ObjectDisposedException or InvalidOperationException) { }
    }

    void RenderPlaylists()
    {
        // Edit one collection in place: swapping ItemsSource leaves WPF's automation tree without the rows' buttons.
        if (PlaylistList.ItemsSource != _playlistRows) PlaylistList.ItemsSource = _playlistRows;
        var fresh = Db.Playlists().Select(p => new PlaylistRow(p.Id, p.Name, Count(p.Count, "item"))).ToList();
        var shelves = SmartCollections();
        var now = DateTimeOffset.UtcNow;
        foreach (var s in Db.SmartPlaylistRows())
        {
            var n = SmartPlaylists.Match(_entries, s.Rules, shelves, now).Count;
            fresh.Add(new PlaylistRow(s.Id, s.Name, $"Smart · {Count(n, "title")} now · " + SmartPlaylists.Describe(s.Rules, shelves.FirstOrDefault(c => c.Id == s.Rules.CollectionId)?.Name), Smart: true));
        }
        if (!fresh.SequenceEqual(_playlistRows)) // records compare by value; leaving unchanged rows alone keeps their automation peers alive
        {
            _playlistRows.Clear();
            foreach (var r in fresh) _playlistRows.Add(r);
        }
        PlaylistEmpty.Visibility = _playlistRows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>The user's collections and the TMDB box sets, for a smart playlist's collection rule (hidden box sets too: hiding one only tidies Home).</summary>
    List<Collection> SmartCollections() => Db.Collections().Concat(Db.BoxSets(includeHidden: true)).ToList();

    void OnPlaylistPlay(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not PlaylistRow row) return;
        if (row.Smart)
        {
            var rules = Db.SmartPlaylistRows().FirstOrDefault(s => s.Id == row.Id)?.Rules;
            if (rules == null) { RenderPlaylists(); return; }
            var hits = SmartPlaylists.Match(_entries, rules, SmartCollections(), DateTimeOffset.UtcNow).Select(SmartPlaylists.ToQueueItem).ToList();
            var playable = hits.Where(i => i.Path.Contains("://") || File.Exists(i.Path)).ToList();
            if (playable.Count == 0) { ConfirmDialog.Tell(this, "Nothing to play", hits.Count == 0 ? "No title matches this playlist right now." : "None of the matching files can be found. Are the drives connected?"); return; }
            PlayQueue(playable);
            if (playable.Count < hits.Count) _mpv?.ShowText($"{hits.Count - playable.Count} missing file(s) skipped", 4000);
            return;
        }
        var all = Db.PlaylistItems(row.Id);
        var items = all.Where(i => i.Path.Contains("://") || File.Exists(i.Path)).ToList();
        if (items.Count == 0) { ConfirmDialog.Tell(this, "Nothing to play", "None of the files in this playlist can be found. Are the drives connected?"); return; }
        PlayQueue(items);
        if (items.Count < all.Count) _mpv?.ShowText($"{all.Count - items.Count} missing file(s) skipped", 4000);
    }

    /// <summary>Playlists and smart playlists share one list of names, so a button's accessible name ("Play Weekend") is never ambiguous.</summary>
    static bool NameTaken(string name, PlaylistRow self) =>
        Db.Playlists().Any(p => !(p.Id == self.Id && !self.Smart) && string.Equals(p.Name, name.Trim(), StringComparison.CurrentCultureIgnoreCase))
        || Db.SmartPlaylistRows().Any(s => !(s.Id == self.Id && self.Smart) && string.Equals(s.Name, name.Trim(), StringComparison.CurrentCultureIgnoreCase));

    void OnPlaylistRename(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not PlaylistRow row) return;
        var name = ConfirmDialog.Prompt(this, "Rename playlist", "", "Rename", "Playlist name", row.Name);
        if (name == null || name == row.Name) return;
        if (NameTaken(name, row)) { ConfirmDialog.Tell(this, "That name is taken", "Another playlist already uses it. Pick a different name."); return; }
        if (row.Smart)
        {
            try { var s = Db.SmartPlaylistRows().First(x => x.Id == row.Id); Db.SaveSmartPlaylist(s.Id, name, s.Rules); }
            catch (ArgumentException ex) { ConfirmDialog.Tell(this, "That name is taken", ex.Message); }
            RenderPlaylists();
            return;
        }
        if (!Db.RenamePlaylist(row.Id, name)) ConfirmDialog.Tell(this, "That name is taken", "Another playlist already uses it. Pick a different name.");
        RenderPlaylists();
    }

    void OnPlaylistDelete(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not PlaylistRow row) return;
        if (!ConfirmDialog.Ask(this, "Delete this playlist?", $"{row.Name} is removed. The video files are not touched.", "Delete")) return;
        if (row.Smart) Db.DeleteSmartPlaylist(row.Id); else Db.DeletePlaylist(row.Id);
        RenderPlaylists();
    }

    /// <summary>Playlists, New smart playlist: a playlist that fills itself from rules such as "unwatched films rated 7 or more".</summary>
    void OnNewSmartPlaylist(object sender, RoutedEventArgs e) => EditSmartPlaylist(null);

    void OnPlaylistEdit(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not PlaylistRow { Smart: true } row) return;
        EditSmartPlaylist(Db.SmartPlaylistRows().FirstOrDefault(s => s.Id == row.Id));
    }

    void EditSmartPlaylist(Db.SmartPlaylistInfo? existing)
    {
        try
        {
            var r = SmartPlaylistForm.Show(this, existing?.Name, existing?.Rules, SmartCollections(), Db.Playlists().Select(p => p.Name).Concat(Db.SmartPlaylistRows().Where(s => s.Id != existing?.Id).Select(s => s.Name)));
            if (r == null) return;
            Db.SaveSmartPlaylist(existing?.Id ?? 0, r.Value.Name, r.Value.Rules);
            RenderPlaylists();
            ShowGlobalToast(existing == null ? $"Created {r.Value.Name}." : $"Saved {r.Value.Name}.", 3500);
        }
        catch (Exception e) when (e is ArgumentException or Microsoft.Data.Sqlite.SqliteException)
        {
            ConfirmDialog.Tell(this, "Smart playlist", e.Message);
        }
    }

    // ================= audio effects =================

    static string LabelOf(Lumina.Settings.Choice[] choices, string value) => choices.FirstOrDefault(c => c.Value == value)?.Label ?? value;

    /// <summary>Rebuild the filter chain from settings and hand it to the player. Safe to call whenever nothing is playing.</summary>
    void ApplyAudioFx()
    {
        if (_mpv is not { } m) return;
        try { m.Set("af", AudioFx.Compose(AudioFxSettings.FromSettings())); PushFx(m); }
        catch (Exception e) when (e is ObjectDisposedException or InvalidOperationException) { }
    }

    void PushFx(Mpv m)
    {
        var json = System.Text.Json.JsonSerializer.Serialize(new
        {
            eq = LabelOf(AudioFx.PresetChoices, AppSettings.Get("audio.eqPreset")),
            comp = LabelOf(AudioFx.CompressorChoices, AppSettings.Get("audio.compressor")),
            space = LabelOf(AudioFx.SpatialChoices, AppSettings.Get("audio.spatial")),
            width = (int)AppSettings.Num("audio.stereoWidth"),
            norm = AppSettings.Bool("audio.normalize"),
            night = AppSettings.Bool("audio.night"),
        });
        try { m.Command("script-message", "lumina-fx-state", json); }
        catch (Exception e) when (e is ObjectDisposedException or InvalidOperationException) { }
    }

    /// <summary>Choosing a preset fills the ten band sliders; moving a band afterwards makes it Custom.</summary>
    void ApplyEqPreset()
    {
        if (!AudioFx.Presets.TryGetValue(AppSettings.Get("audio.eqPreset"), out var gains)) return;
        AppSettings.Set(gains.Select((g, i) => ("audio.eq" + (i + 1), Lumina.Settings.Catalog.Num(g))).ToDictionary(x => x.Item1, x => x.Item2));
        for (var i = 1; i <= gains.Length; i++) _settings?.Refresh("audio.eq" + i);
    }

    void FxCommand(string name, string? arg)
    {
        switch (name)
        {
            case "eq": AppSettings.Set("audio.eqPreset", AudioFx.Next(AudioFx.PresetChoices, AppSettings.Get("audio.eqPreset"))); ApplyEqPreset(); break;
            case "comp": AppSettings.Set("audio.compressor", AudioFx.Next(AudioFx.CompressorChoices, AppSettings.Get("audio.compressor"))); break;
            case "space": AppSettings.Set("audio.spatial", AudioFx.Next(AudioFx.SpatialChoices, AppSettings.Get("audio.spatial"))); break;
            case "width":
                var step = double.TryParse(arg, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : 10;
                AppSettings.Set("audio.stereoWidth", Lumina.Settings.Catalog.Num(Math.Clamp(AppSettings.Num("audio.stereoWidth") + step, 0, 100)));
                break;
            case "norm": AppSettings.Set("audio.normalize", AppSettings.Bool("audio.normalize") ? "false" : "true"); break;
            case "night": AppSettings.Set("audio.night", AppSettings.Bool("audio.night") ? "false" : "true"); break;
            case "refresh": break;
            default: return;
        }
        _settings?.Reload();      // the Settings page may be open behind the player
        ApplyAudioFx();
    }

    void OnOpenStream(object sender, RoutedEventArgs e) => OpenStream();

    static readonly string[] StreamSchemes = { "http", "https", "rtsp", "rtmp", "udp", "ftp", "file" };

    List<string> RecentStreams() => RecentFiles.Deserialize(Db.KvGet("recent_streams"));

    void OpenStream()
    {
        var url = ConfirmDialog.PromptWithRecents(this, "Open a network stream",
            "Paste a web address. Direct video links, HLS and DASH playlists, FTP, and anything yt-dlp understands all work.", "Play", "https://example.com/video.m3u8",
            RecentStreams(), clearRecents: () => Db.KvDelete("recent_streams"));
        if (url == null) return;
        if (Lumina.Network.CredentialStore.ShareServer(url) != null || url.StartsWith(@"\\"))
        {
            ShowGlobalToast("That is a file share. Add it as a library folder, or open a file from it.", 4500, FloatingToast.ToastKind.Error);
            return;
        }
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || !StreamSchemes.Contains(u.Scheme))
        {
            ConfirmDialog.Tell(this, "That is not a web address", "Start it with http://, https://, ftp://, rtsp:// or rtmp://.");
            return;
        }
        _ = PlayStreamAsync(u);
    }

    string? _streamAuth;      // Authorization header value for the next stream, set by PlayStreamAsync
    string? _streamLoadUrl;   // address with credentials for schemes that cannot take a header (ftp); never shown or stored

    /// <summary>Check the address, sign in if it asks, then play. Each failure ends with a sentence the user can act on.</summary>
    async Task PlayStreamAsync(Uri uri)
    {
        var store = new Lumina.Network.CredentialStore();
        var target = Lumina.Network.CredentialStore.TargetFor(uri);
        Lumina.Network.Login? login = null;
        bool fresh = false, remember = true;
        // user:password@host inside the address is honoured once and then stripped, so it never reaches the list of recents
        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            var parts = uri.UserInfo.Split(':', 2);
            login = new Lumina.Network.Login(target, Uri.UnescapeDataString(parts[0]), parts.Length > 1 ? Uri.UnescapeDataString(parts[1]) : "");
            uri = new UriBuilder(uri) { UserName = "", Password = "" }.Uri; fresh = true;
        }
        login ??= store.Load(target);

        Lumina.Network.ProbeOutcome outcome;
        for (var attempt = 0; ; attempt++)
        {
            var checkingMsg = "Checking " + uri.Host;
            ShowGlobalToast(checkingMsg, 10000);
            outcome = await Lumina.Network.StreamProbe.CheckAsync(uri, login, AppSettings.Get("network.proxy"), AppSettings.Bool("network.verifyTls"));
            FloatingToast.DismissMatching(checkingMsg);
            if (outcome.CanPlay) break;
            if (outcome.Result is Lumina.Network.ProbeResult.NeedsLogin or Lumina.Network.ProbeResult.LoginRejected && attempt < 3)
            {
                var c = ConfirmDialog.SignIn(this, uri.Host, rejected: outcome.Result == Lumina.Network.ProbeResult.LoginRejected, knownUser: login?.User);
                if (c == null) return;
                login = new Lumina.Network.Login(target, c.User, c.Password); fresh = true; remember = c.Remember;
                continue;
            }
            ConfirmDialog.Tell(this, "Cannot open " + uri.Host, outcome.Message);
            return;
        }

        if (login != null && fresh && remember)
        {
            try { store.Save(target, login.User, login.Password); }
            catch (InvalidOperationException e) { Lumina.Diagnostics.Log.Error("Could not save a login", e); }
        }
        var clean = uri.ToString();
        try { Db.KvSet("recent_streams", RecentFiles.Serialize(RecentFiles.Add(RecentStreams(), clean))); }
        catch (Microsoft.Data.Sqlite.SqliteException e) { Lumina.Diagnostics.Log.Error("Could not remember a stream", e); }

        _streamAuth = uri.Scheme is "http" or "https" ? Lumina.Network.StreamProbe.AuthorizationFor(login) : null;
        _streamLoadUrl = login != null && uri.Scheme == "ftp"
            ? new UriBuilder(uri) { UserName = Uri.EscapeDataString(login.User), Password = Uri.EscapeDataString(login.Password) }.Uri.ToString()
            : null;
        Play(clean, null);
    }

    void PushControls()
    {
        try { _mpv?.Command("script-message", "lumina-controls", AppSettings.Get("interface.controls")); }
        catch (Exception e) when (e is ObjectDisposedException or InvalidOperationException) { }
    }

    void EditController()
    {
        EditLayout("Customise the controller", ControllerLayout.Known, ("Left", "left", "Right", "right"), fixedId: "gear",
            load: () =>
            {
                var stored = ControllerLayout.Parse(Config.Raw("interface.controls"));
                return (stored.Concat(ControllerLayout.Default.Where(d => !stored.Contains(d))).ToList(), stored.ToHashSet());   // hidden ones stay listed, after the shown
            },
            save: (order, on) =>
            {
                var text = order == null ? "" : ControllerLayout.Format(order.Where(on!.Contains));
                AppSettings.Set("interface.controls", ControllerLayout.IsDefault(text) ? "" : text);
                _settings?.Refresh("interface.controls");
                PushControls();
            },
            note: "Order is left to right on the controller. The gear always stays so Settings is one click away. Press H while playing to hide all controls.");
    }

    void OnCustomiseHome(object sender, RoutedEventArgs e) => EditHome();

    /// <summary>Customise Home (issue #15): switch between Home rows (top to bottom) and Header tabs (left to right).</summary>
    void EditHome()
    {
        var root = new StackPanel();
        var tabs = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 14) };
        var homeTab = new RadioButton { Content = "Home rows", GroupName = "customiseHomeTab", IsChecked = true, Style = (Style)FindResource("Lumina.Seg.Item"), Margin = new Thickness(0, 0, 8, 0) };
        var headerTab = new RadioButton { Content = "Header tabs", GroupName = "customiseHomeTab", Style = (Style)FindResource("Lumina.Seg.Item") };
        tabs.Children.Add(homeTab);
        tabs.Children.Add(headerTab);
        root.Children.Add(tabs);

        var body = new StackPanel();
        root.Children.Add(body);

        void RenderTab(bool isHeader)
        {
            body.Children.Clear();
            if (!isHeader)
            {
                BuildLayoutEditor(body, HomeLayout.Known, ("Up", "up", "Down", "down"), fixedId: null, minVisible: 0,
                    load: () => { var (order, hidden) = HomeLayout.Parse(Config.Raw("interface.homeRows")); return (order, order.Where(id => !hidden.Contains(id)).ToHashSet()); },
                    save: (order, on) =>
                    {
                        var text = order == null ? "" : HomeLayout.Format(order, order.Where(id => !on!.Contains(id)).ToHashSet());
                        AppSettings.Set("interface.homeRows", HomeLayout.IsDefault(text) ? "" : text);
                        _settings?.Refresh("interface.homeRows");
                        RefreshHome();
                    },
                    note: "Rows with nothing in them stay out of the way on their own, for example Favourites before you star a title.");
            }
            else
            {
                BuildLayoutEditor(body, HeaderLayout.Known, ("Left", "left", "Right", "right"), fixedId: null, minVisible: 1,
                    load: () => { var (order, hidden) = HeaderLayout.Parse(Config.Raw("interface.headerTabs")); return (order, order.Where(id => !hidden.Contains(id)).ToHashSet()); },
                    save: (order, on) =>
                    {
                        var text = order == null ? "" : HeaderLayout.Format(order, order.Where(id => !on!.Contains(id)).ToHashSet());
                        AppSettings.Set("interface.headerTabs", HeaderLayout.IsDefault(text) ? "" : text);
                        _settings?.Refresh("interface.headerTabs");
                        ApplyHeaderLayout();
                    },
                    note: "Order is left to right in the top bar. At least one tab stays visible so navigation is always available.");
            }
        }

        homeTab.Click += (_, _) => RenderTab(false);
        headerTab.Click += (_, _) => RenderTab(true);
        RenderTab(false);
        ConfirmDialog.ShowContent(this, "Customise Home", root, 560);
    }

    /// <summary>
    /// A list of named parts, each with a Show box and two move buttons, saved on every change. Used for the controller's
    /// buttons and for Home's rows. save(null, null) resets to the standard layout.
    /// </summary>
    void EditLayout(string title, IReadOnlyList<(string Id, string Label)> known, (string Back, string back, string Forward, string forward) words, string? fixedId,
        Func<(List<string> Order, HashSet<string> On)> load, Action<List<string>?, HashSet<string>?> save, string note)
    {
        var panel = new StackPanel();
        BuildLayoutEditor(panel, known, words, fixedId, minVisible: 0, load, save, note);
        ConfirmDialog.ShowContent(this, title, panel, 560);
    }

    void BuildLayoutEditor(StackPanel panel, IReadOnlyList<(string Id, string Label)> known, (string Back, string back, string Forward, string forward) words, string? fixedId, int minVisible,
        Func<(List<string> Order, HashSet<string> On)> load, Action<List<string>?, HashSet<string>?> save, string note)
    {
        string? dragId = null;
        Point dragStart = default;
        static bool IsInside<T>(DependencyObject? d) where T : DependencyObject
        {
            while (d != null)
            {
                if (d is T) return true;
                d = VisualTreeHelper.GetParent(d);
            }
            return false;
        }
        void Build()
        {
            panel.Children.Clear();
            var (order, on) = load();
            var reset = new Button { Content = "Reset to standard", Style = (Style)FindResource("Lumina.Btn.Secondary"), Margin = new Thickness(0, 0, 0, 10), HorizontalAlignment = HorizontalAlignment.Left };
            reset.Click += (_, _) => { save(null, null); Build(); };
            panel.Children.Add(reset);
            for (int i = 0; i < order.Count; i++)
            {
                var id = order[i]; var label = known.First(k => k.Id == id).Label; var at = i;
                var dock = new DockPanel();
                var grip = new TextBlock
                {
                    Text = "⋮⋮",
                    Style = (Style)FindResource("Lumina.Text.Muted"),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 8, 0),
                    Cursor = Cursors.SizeAll,
                    ToolTip = "Drag to reorder",
                };
                bool isLastVisible = minVisible > 0 && on.Contains(id) && on.Count <= minVisible;
                var show = new CheckBox { Content = label, IsChecked = on.Contains(id), IsEnabled = id != fixedId && !isLastVisible, HorizontalAlignment = HorizontalAlignment.Left };
                System.Windows.Automation.AutomationProperties.SetName(show, "Show " + label);
                var up = new Button { Content = words.Back, Style = (Style)FindResource("Lumina.Btn.Secondary"), MinHeight = 30, Margin = new Thickness(6, 0, 0, 0), IsEnabled = i > 0 };
                var down = new Button { Content = words.Forward, Style = (Style)FindResource("Lumina.Btn.Secondary"), MinHeight = 30, Margin = new Thickness(6, 0, 0, 0), IsEnabled = i < order.Count - 1 };
                System.Windows.Automation.AutomationProperties.SetName(up, $"Move {label} {words.back}");
                System.Windows.Automation.AutomationProperties.SetName(down, $"Move {label} {words.forward}");
                DockPanel.SetDock(down, Dock.Right); DockPanel.SetDock(up, Dock.Right); DockPanel.SetDock(grip, Dock.Left);
                dock.Children.Add(down); dock.Children.Add(up); dock.Children.Add(grip); dock.Children.Add(show);

                var row = new Border
                {
                    Child = dock,
                    Margin = new Thickness(0, 2, 0, 2),
                    Padding = new Thickness(6, 3, 6, 3),
                    CornerRadius = new CornerRadius(6),
                    BorderThickness = new Thickness(1),
                    BorderBrush = System.Windows.Media.Brushes.Transparent,
                    Background = System.Windows.Media.Brushes.Transparent,
                    AllowDrop = true,
                };
                row.PreviewMouseLeftButtonDown += (_, e) =>
                {
                    if (IsInside<Button>(e.OriginalSource as DependencyObject)) { dragId = null; return; }
                    dragId = id;
                    dragStart = e.GetPosition(row);
                };
                row.MouseLeftButtonDown += (_, e) => e.Handled = true; // keep ConfirmDialog.DragMove from dragging the whole modal
                row.PreviewMouseMove += (_, e) =>
                {
                    if (e.LeftButton != MouseButtonState.Pressed || dragId != id) return;
                    var delta = e.GetPosition(row) - dragStart;
                    if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;
                    dragId = null;
                    Mouse.Capture(null);
                    DragDrop.DoDragDrop(row, id, DragDropEffects.Move);
                };
                row.DragOver += (_, e) =>
                {
                    if (!e.Data.GetDataPresent(typeof(string))) { e.Effects = DragDropEffects.None; return; }
                    e.Effects = DragDropEffects.Move;
                    row.BorderBrush = (System.Windows.Media.Brush)FindResource("Lumina.Brush.Accent");
                    row.Background = (System.Windows.Media.Brush)FindResource("Lumina.Brush.AccentDim");
                    e.Handled = true;
                };
                row.DragLeave += (_, _) =>
                {
                    row.BorderBrush = System.Windows.Media.Brushes.Transparent;
                    row.Background = System.Windows.Media.Brushes.Transparent;
                };
                row.Drop += (_, e) =>
                {
                    row.BorderBrush = System.Windows.Media.Brushes.Transparent;
                    row.Background = System.Windows.Media.Brushes.Transparent;
                    if (e.Data.GetData(typeof(string)) is not string draggedId) return;
                    var from = order.IndexOf(draggedId);
                    if (from < 0 || from == at) return;
                    order.RemoveAt(from);
                    order.Insert(at, draggedId);
                    save(order, on);
                    Build();
                    e.Handled = true;
                };

                show.Click += (_, _) =>
                {
                    if (show.IsChecked == true) on.Add(id);
                    else if (on.Count > minVisible) on.Remove(id);
                    save(order, on);
                    Build();
                };
                up.Click += (_, _) => { (order[at - 1], order[at]) = (order[at], order[at - 1]); save(order, on); Build(); };
                down.Click += (_, _) => { (order[at + 1], order[at]) = (order[at], order[at + 1]); save(order, on); Build(); };
                panel.Children.Add(row);
            }
            panel.Children.Add(new TextBlock { Text = note, Style = (Style)FindResource("Lumina.Text.Muted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) });
        }
        Build();
    }

    void ShowProfiles()
    {
        var list = new ListBox { MaxHeight = 260, Background = System.Windows.Media.Brushes.Transparent, BorderThickness = new Thickness(0) };
        System.Windows.Automation.AutomationProperties.SetName(list, "Profiles");
        var note = new TextBlock { Style = (Style)FindResource("Lumina.Text.Muted"), Margin = new Thickness(2, 8, 0, 10), TextWrapping = TextWrapping.Wrap };
        Button B(string text) => new() { Content = text, Style = (Style)FindResource("Lumina.Btn.Secondary"), Margin = new Thickness(0, 0, 10, 8) };
        var apply = B("Apply"); var save = B("Save current as..."); var del = B("Delete"); var export = B("Export"); var import = B("Import"); var undo = B("Undo last apply");
        void Fill()
        {
            list.ItemsSource = Profiles.All.ToList();
            undo.IsEnabled = Profiles.UndoName() != null;
            undo.Content = undo.IsEnabled ? $"Undo {Profiles.UndoName()}" : "Undo last apply";
        }
        string? Selected() => list.SelectedItem as string;
        void AfterChange(IReadOnlyList<string> keys)
        {
            _settings?.Reload();
            ApplyAudioFx();
            note.Text = keys.Count == 0 ? "Nothing changed." : "Applied. Picture, subtitle and playback changes start with the next video.";
        }
        apply.Click += (_, _) =>
        {
            if (Selected() is not { } n) { note.Text = "Pick a profile first."; return; }
            AfterChange(Profiles.Apply(n)); Fill();
        };
        undo.Click += (_, _) => { if (Profiles.Undo()) AfterChange(new[] { "undo" }); Fill(); note.Text = "Put back the way it was."; };
        save.Click += (_, _) =>
        {
            var name = ConfirmDialog.Prompt(this, "Save current settings as a profile", "Picture, sound, subtitle and playback settings that differ from the defaults are saved.", "Save", "Profile name");
            if (name == null) return;
            try { Profiles.Save(name); note.Text = $"Saved {name.Trim()}."; } catch (ArgumentException e) { note.Text = e.Message; }
            Fill();
        };
        del.Click += (_, _) =>
        {
            if (Selected() is not { } n) return;
            if (Profiles.BuiltIn.Contains(n)) { note.Text = "Built-in profiles stay."; return; }
            Profiles.Delete(n); Fill();
        };
        export.Click += (_, _) =>
        {
            if (Selected() is not { } n) { note.Text = "Pick a profile first."; return; }
            var dlg = new Microsoft.Win32.SaveFileDialog { Filter = "Nova Media profile (*.json)|*.json", FileName = n + ".json" };
            if (dlg.ShowDialog(this) != true) return;
            try { File.WriteAllText(dlg.FileName, Profiles.Export(n)); note.Text = "Exported."; } catch (IOException e) { note.Text = "Could not write the file: " + e.Message; }
        };
        import.Click += (_, _) =>
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "Nova Media profile (*.json)|*.json" };
            if (dlg.ShowDialog(this) != true) return;
            try { note.Text = $"Imported {Profiles.Import(File.ReadAllText(dlg.FileName))}."; } catch (Exception e) when (e is IOException or FormatException) { note.Text = e.Message; }
            Fill();
        };
        Fill();
        var row = new WrapPanel { Children = { apply, save, del, export, import, undo } };
        ConfirmDialog.ShowContent(this, "Profiles", new StackPanel { Children = { list, note, row } }, 620);
    }

    void ShowLogins()
    {
        var store = new Lumina.Network.CredentialStore();
        var list = new ListBox { MaxHeight = 260, Background = System.Windows.Media.Brushes.Transparent, BorderThickness = new Thickness(0) };
        System.Windows.Automation.AutomationProperties.SetName(list, "Saved logins");
        void Fill() => list.ItemsSource = store.List().Select(l => $"{l.Target}    {l.User}").ToList();
        Fill();
        var empty = new TextBlock { Text = "No saved logins.", Style = (Style)FindResource("Lumina.Text.Muted"), Margin = new Thickness(2, 6, 0, 10) };
        var forget = new Button { Content = "Forget selected", Style = (Style)FindResource("Lumina.Btn.Secondary") };
        var add = new Button { Content = "Add login", Style = (Style)FindResource("Lumina.Btn.Secondary"), Margin = new Thickness(10, 0, 0, 0) };
        forget.Click += (_, _) =>
        {
            if (list.SelectedItem is not string row) return;
            var target = row.Split("    ")[0];
            store.Delete(target);
            if (Lumina.Network.CredentialStore.ShareServer(target) is { } server) Lumina.Network.CredentialStore.DeleteForWindowsShare(server);
            Fill();
        };
        add.Click += (_, _) =>
        {
            var addr = ConfirmDialog.Prompt(this, "Add a login", "The server address, for example https://nas.local:8443, ftp://files.example.com or \\\\nas for a Windows file share.", "Next", "Server address");
            if (addr == null) return;
            string target; string host;
            if (Lumina.Network.CredentialStore.ShareServer(addr) is { } server) { target = @"\\" + server; host = server; }
            else if (Uri.TryCreate(addr, UriKind.Absolute, out var u) && StreamSchemes.Contains(u.Scheme)) { target = Lumina.Network.CredentialStore.TargetFor(u); host = u.Host; }
            else { ConfirmDialog.Tell(this, "That is not a server address", "Start it with http://, https://, ftp:// or \\\\ for a Windows share."); return; }
            var c = ConfirmDialog.SignIn(this, host, rejected: false);
            if (c == null) return;
            try
            {
                store.Save(target, c.User, c.Password);
                if (Lumina.Network.CredentialStore.ShareServer(target) is { } sv) Lumina.Network.CredentialStore.SaveForWindowsShare(sv, c.User, c.Password);
            }
            catch (InvalidOperationException e) { ConfirmDialog.Tell(this, "Could not save the login", e.Message); }
            Fill();
        };
        var panel = new StackPanel { Children = { list, empty, new StackPanel { Orientation = Orientation.Horizontal, Children = { forget, add } } } };
        ConfirmDialog.ShowContent(this, "Saved logins", panel, 620);
    }

    // ================= updates =================

    static Uri? UpdateFeedUri()
    {
        var text = Environment.GetEnvironmentVariable("LUMINA_UPDATE_FEED") is { Length: > 0 } e ? e : AppSettings.Get("updates.feedUrl");
        return Uri.TryCreate(text.Trim(), UriKind.Absolute, out var u) ? u : null;
    }

    bool _updating;

    void OnUpdateBubbleClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (_availableUpdate is not { } ready) return;
        _updateBubbleDismissed = true;
        UpdateMenuBubble();
        ShowUpdateDialog(ready);
    }

    void UpdateMenuBubble()
    {
        bool show = _availableUpdate != null && !_updateBubbleDismissed && !_menuOpen && !_introActive && Stage.Visibility != Visibility.Visible;
        if (show)
        {
            if (!_updateBubbleShown)
            {
                _updateBubbleShown = true;
                UpdateBubble.Visibility = Visibility.Visible;
                if (SystemParameters.ClientAreaAnimation)
                {
                    var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                    UpdateBubble.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(280)) { EasingFunction = ease });
                    UpdateBubbleSlide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-14, 0, TimeSpan.FromMilliseconds(360)) { EasingFunction = ease });
                }
                else
                {
                    UpdateBubble.BeginAnimation(OpacityProperty, null);
                    UpdateBubbleSlide.BeginAnimation(TranslateTransform.YProperty, null);
                    UpdateBubble.Opacity = 1;
                    UpdateBubbleSlide.Y = 0;
                }
            }
        }
        else
        {
            if (_updateBubbleShown)
            {
                _updateBubbleShown = false;
                if (SystemParameters.ClientAreaAnimation && UpdateBubble.Visibility == Visibility.Visible)
                {
                    var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(180));
                    fade.Completed += (_, _) => { if (!_updateBubbleShown) UpdateBubble.Visibility = Visibility.Collapsed; };
                    UpdateBubble.BeginAnimation(OpacityProperty, fade);
                    UpdateBubbleSlide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-10, TimeSpan.FromMilliseconds(180)));
                }
                else
                {
                    UpdateBubble.Visibility = Visibility.Collapsed;
                    UpdateBubble.Opacity = 0;
                    UpdateBubbleSlide.Y = -14;
                }
            }
            else
            {
                UpdateBubble.Visibility = Visibility.Collapsed;
            }
        }
    }

    void SetAvailableUpdate(Lumina.Updates.UpdateInfo? info, bool persist = false)
    {
        var versionChanged = !string.Equals(_availableUpdate?.Version, info?.Version, StringComparison.OrdinalIgnoreCase);
        _availableUpdate = info;
        if (info == null) _updateBubbleDismissed = false;
        else if (versionChanged) _updateBubbleDismissed = false;
        if (persist)
        {
            try { Db.KvSet("update_available", info == null ? "" : Lumina.Updates.ReleaseNotes.Serialize(info)); }
            catch (Microsoft.Data.Sqlite.SqliteException) { }
        }

        if (info == null)
        {
            MenuUpdatesItem.Visibility = Visibility.Visible;
            MenuUpdatesBannerItem.Visibility = Visibility.Collapsed;
            System.Windows.Automation.AutomationProperties.SetName(MenuUpdatesItem, "Check for updates");
        }
        else
        {
            MenuUpdatesTitle.Text = $"Update available · v{info.Version}";
            MenuUpdatesItem.Visibility = Visibility.Collapsed;
            MenuUpdatesBannerItem.Visibility = Visibility.Visible;
            System.Windows.Automation.AutomationProperties.SetName(MenuUpdatesBannerItem, $"Update available, version {info.Version}");
        }
        UpdateMenuBubble();
    }

    void RestoreSavedUpdate()
    {
        Lumina.Updates.UpdateInfo? saved = null;
        try { saved = Lumina.Updates.ReleaseNotes.Deserialize(Db.KvGet("update_available")); }
        catch (Microsoft.Data.Sqlite.SqliteException) { }
        if (saved == null) return;

        // Already updated to this version (or newer): clear the stored notice.
        if (AppInfo.Compare(saved.Version, AppInfo.VersionText) is not > 0)
        {
            SetAvailableUpdate(null, persist: true);
            return;
        }
        string? skipped = null;
        try { skipped = Db.KvGet("update_skipped_version"); } catch (Microsoft.Data.Sqlite.SqliteException) { }
        if (string.Equals(skipped, saved.Version, StringComparison.OrdinalIgnoreCase))
        {
            SetAvailableUpdate(null, persist: false);
            return;
        }
        SetAvailableUpdate(saved, persist: false);
    }

    /// <summary>Ask the update server, light up the menu indicator silently on startup, and show the What's New dialog when the user clicks it.</summary>
    async void OnMenuCheckUpdates(object sender, RoutedEventArgs e)
    {
        if (MenuBtn.ContextMenu is { } menu) menu.IsOpen = false;
        if (_availableUpdate is { } ready)
        {
            ShowUpdateDialog(ready);
            return;
        }
        await CheckForUpdatesAsync(userAsked: true);
    }

    void ShowUpdateDialog(Lumina.Updates.UpdateInfo info)
    {
        var folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "NovaMediaUpdate");
        var dlg = new UpdateDialog(this, info, AppInfo.VersionText, async (progress, ct) =>
        {
            var file = await Lumina.Updates.UpdateCheck.DownloadAsync(info, folder, progress, ct: ct);
            Lumina.Diagnostics.Log.Info("Update downloaded and verified: " + System.IO.Path.GetFileName(file));
            if (Environment.GetEnvironmentVariable("LUMINA_UPDATE_NO_LAUNCH") == "1")
            {
                ConfirmDialog.Tell(this, "Update ready", "Downloaded and verified. (Not started: test mode.)");
                return null;
            }
            return file;
        });
        dlg.ShowDialog();

        if (dlg.Choice == UpdateDialogChoice.Skip)
        {
            try { Db.KvSet("update_skipped_version", info.Version); } catch (Microsoft.Data.Sqlite.SqliteException) { }
            SetAvailableUpdate(null, persist: false);
        }
        else if (dlg.Choice == UpdateDialogChoice.Later)
        {
            try
            {
                if (string.Equals(Db.KvGet("update_skipped_version"), info.Version, StringComparison.OrdinalIgnoreCase))
                    Db.KvSet("update_skipped_version", "");
            }
            catch (Microsoft.Data.Sqlite.SqliteException) { }
        }
        else if (dlg.Choice == UpdateDialogChoice.Installed && dlg.DownloadedInstallerPath is { } installer)
        {
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(installer, Lumina.Updates.UpdateCheck.InstallerArguments) { UseShellExecute = true });
                _quitting = true;                                         // bypass tray-hide so the installer replaces files immediately and relaunches via /RELAUNCH=1
                Close();
            }
            catch (Exception e) when (e is System.IO.IOException or System.ComponentModel.Win32Exception)
            {
                ConfirmDialog.Tell(this, "The update was not installed", e.Message);
            }
        }
    }

    async Task CheckForUpdatesAsync(bool userAsked)
    {
        if (_updating) return;
        var feed = UpdateFeedUri();
        if (feed == null)
        {
            if (userAsked) ConfirmDialog.Tell(this, "No update address", "Paste the address of the update file in Settings, Advanced, under Update address.");
            return;
        }
        _updating = true;
        try
        {
            if (userAsked) ShowAppToast("Checking for updates", 10000);
            var r = await Lumina.Updates.UpdateCheck.CheckAsync(feed, AppInfo.VersionText);
            if (userAsked) FloatingToast.DismissMatching("Checking for updates");
            if (!userAsked)
            {
                try { Db.KvSet("update_last_check", DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString()); } catch (Microsoft.Data.Sqlite.SqliteException) { }
                if (r.Status == Lumina.Updates.UpdateStatus.Available && r.Info is { } avail)
                {
                    string? skipped = null;
                    try { skipped = Db.KvGet("update_skipped_version"); } catch (Microsoft.Data.Sqlite.SqliteException) { }
                    if (string.Equals(skipped, avail.Version, StringComparison.OrdinalIgnoreCase))
                        SetAvailableUpdate(null, persist: true);
                    else
                        SetAvailableUpdate(avail, persist: true);
                }
                else if (r.Status == Lumina.Updates.UpdateStatus.UpToDate)
                {
                    SetAvailableUpdate(null, persist: true);
                }
                return;
            }
            if (r.Status != Lumina.Updates.UpdateStatus.Available)
            {
                if (r.Status == Lumina.Updates.UpdateStatus.UpToDate) SetAvailableUpdate(null, persist: true);
                ConfirmDialog.Tell(this, r.Status == Lumina.Updates.UpdateStatus.UpToDate ? "Nova Media is up to date" : "Could not check for updates", r.Message);
                return;
            }

            var info = r.Info!;
            SetAvailableUpdate(info, persist: true);
            ShowUpdateDialog(info);
        }
        finally { _updating = false; }
    }

    void MaybeCheckOnStart()
    {
        RestoreSavedUpdate();
        if (!AppSettings.Bool("updates.onStart") || UpdateFeedUri() == null) return;
        // once a day is plenty
        if (long.TryParse(Db.KvGet("update_last_check"), out var last) && DateTimeOffset.UtcNow.ToUnixTimeSeconds() - last < 86400) return;
        _ = CheckForUpdatesAsync(userAsked: false);
    }

    // ================= custom keys =================

    static Dictionary<string, string> KeyOverrides() => Shortcuts.ParseOverrides(Config.Raw("shortcuts"));

    void SaveKeyOverrides(Dictionary<string, string> previous, Dictionary<string, string> now)
    {
        AppSettings.Set("shortcuts", Shortcuts.SerializeOverrides(now));
        ApplyKeysLive(previous, now);
        _settings?.Reload();
    }

    /// <summary>
    /// Exactly one snapshot shortcut, bound directly on the running player so it holds even if
    /// input.conf loading ever fails. mpv's other screenshot keys are ignored, so plain s,
    /// Shift+S and Alt+s neither take a snapshot nor fall through to a raw mpv-shot, unless the
    /// user explicitly assigned that key in Settings.
    /// </summary>
    void BindSnapshotKeys(Mpv m)
    {
        try
        {
            var overrides = KeyOverrides();
            foreach (var k in Shortcuts.SnapshotIgnoredKeys(overrides))
                m.Command("keybind", k, "ignore");
            foreach (var k in Shortcuts.SnapshotHostKeys(overrides))
                m.Command("keybind", k, "script-message lumina-snapshot");
        }
        catch (Exception e) when (e is ObjectDisposedException or InvalidOperationException) { }
    }

    /// <summary>Rebind the running player at once so the change does not wait for the next video.</summary>
    void ApplyKeysLive(IReadOnlyDictionary<string, string> previous, IReadOnlyDictionary<string, string> now)
    {
        if (_mpv is not { } m) return;
        try
        {
            var live = new HashSet<string>(Shortcuts.Actions.SelectMany(a => Shortcuts.KeysFor(a, now)), StringComparer.Ordinal);
            foreach (var k in previous.Values) if (!live.Contains(k)) m.Command("keybind", k, "ignore");                    // a key that was custom and is not any more
            foreach (var a in Shortcuts.Actions) foreach (var k in Shortcuts.KeysFor(a, now)) m.Command("keybind", k, a.Command.Contains("lumina-skip") ? "repeatable " + a.Command : a.Command);
            foreach (var a in Shortcuts.Actions.Where(a => now.ContainsKey(a.Id)))                                         // defaults a custom key left behind
                foreach (var d in a.DefaultKeys) if (!live.Contains(d)) m.Command("keybind", d, "ignore");
            BindSnapshotKeys(m);   // one visible snapshot key; mpv screenshot keys stay ignored
        }
        catch (Exception e) when (e is ObjectDisposedException or InvalidOperationException) { }
    }

    void EditKeys()
    {
        var panel = new StackPanel();
        void Build()
        {
            panel.Children.Clear();
            var ov = KeyOverrides();
            var all = new Button { Content = "Reset all keys", Style = (Style)FindResource("Lumina.Btn.Secondary"), Margin = new Thickness(0, 0, 0, 12), HorizontalAlignment = HorizontalAlignment.Left, IsEnabled = ov.Count > 0 };
            all.Click += (_, _) => { SaveKeyOverrides(KeyOverrides(), new Dictionary<string, string>()); Build(); };
            panel.Children.Add(all);
            foreach (var a in Shortcuts.Actions)
            {
                var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
                var change = new Button { Content = "Change", Style = (Style)FindResource("Lumina.Btn.Secondary"), MinHeight = 32, Margin = new Thickness(8, 0, 0, 0) };
                System.Windows.Automation.AutomationProperties.SetName(change, "Change key for " + a.Label);
                var reset = new Button { Content = "Reset", Style = (Style)FindResource("Lumina.Btn.Link"), Margin = new Thickness(6, 0, 0, 0), Visibility = ov.ContainsKey(a.Id) ? Visibility.Visible : Visibility.Hidden };
                System.Windows.Automation.AutomationProperties.SetName(reset, "Reset key for " + a.Label);
                var chip = new Border
                {
                    Background = (System.Windows.Media.Brush)FindResource("Lumina.Brush.SurfaceHover"), CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 3, 10, 3), MinWidth = 90,
                    Child = new TextBlock { Text = string.Join(", ", Shortcuts.KeysFor(a, ov).Select(Shortcuts.Display)), Style = (Style)FindResource("Lumina.Text.Label"), FontSize = 13, HorizontalAlignment = HorizontalAlignment.Center },
                };
                DockPanel.SetDock(reset, Dock.Right); DockPanel.SetDock(change, Dock.Right); DockPanel.SetDock(chip, Dock.Right);
                row.Children.Add(reset); row.Children.Add(change); row.Children.Add(chip);
                row.Children.Add(new TextBlock { Text = a.Label, Style = (Style)FindResource("Lumina.Text"), VerticalAlignment = VerticalAlignment.Center });
                var id = a.Id;
                change.Click += (_, _) =>
                {
                    var key = ConfirmDialog.CaptureKey(this, a.Label);
                    if (key == null) return;
                    var before = KeyOverrides();
                    var holder = Shortcuts.UsersOf(key, before, except: id).FirstOrDefault();
                    if (holder != null && !ConfirmDialog.Ask(this, $"{Shortcuts.Display(key)} is already used", $"{holder.Label} uses that key. Swap, so {holder.Label} gets {Shortcuts.Display(Shortcuts.KeysFor(Shortcuts.Find(id)!, before)[0])}?", "Swap")) return;
                    SaveKeyOverrides(before, Shortcuts.Assign(before, id, key, out _));
                    Build();
                };
                reset.Click += (_, _) => { var before = KeyOverrides(); SaveKeyOverrides(before, Shortcuts.Reset(before, id)); Build(); };
                panel.Children.Add(row);
            }
        }
        Build();
        ConfirmDialog.ShowContent(this, "Customise keys", new ScrollViewer { Content = panel, MaxHeight = 560, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, 600);
    }

    Lumina.Voice.VoiceService? _voice;

    void ShowGlobalToast(string message, int ms = 3000, FloatingToast.ToastKind? kind = null) =>
        ShowToast(message, ms, kind, appOnly: false);

    void ShowAppToast(string message, int ms = 3000, FloatingToast.ToastKind? kind = null) =>
        ShowToast(message, ms, kind, appOnly: true);

    void ShowToast(string message, int ms, FloatingToast.ToastKind? kind, bool appOnly)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        if (_introActive || _introFading)
        {
            _pendingIntroToast = (message, ms, kind, appOnly);
            return;
        }
        double topOffset = Stage.Visibility == Visibility.Visible
            ? (BarTitle.Visibility == Visibility.Visible ? 44 : 20)
            : 76;
        FloatingToast.ShowMessage(message, ms, this, kind, topOffset, appOnly);
    }

    readonly Lumina.Voice.MicMonitor _micMonitor = new();

    static int SelectedMicIndex() => int.TryParse(AppSettings.Get("voice.micIndex"), out int idx) ? idx : 0;

    void ToggleMicMonitor()
    {
        bool active = _micMonitor.Toggle(SelectedMicIndex(), out var err);
        _settings?.Refresh("voice.micListen");
        if (err != null) { _settings?.Say(err); ShowGlobalToast(err, 3500, FloatingToast.ToastKind.Error); }
        else _settings?.Say(active ? "Listening to microphone. Click Stop listening to turn it off." : "Microphone preview stopped.");
    }

    internal void ApplyVoiceSettings()
    {
        var enabled = AppSettings.Bool("voice.enabled");
        if (!enabled && _voice == null) return;
        var mode = AppSettings.Get("voice.mode") == "open" ? "open" : "ptt";
        var pttKey = AppSettings.Get("voice.pttKey");
        if (string.IsNullOrWhiteSpace(pttKey)) pttKey = "v";
        var mic = SelectedMicIndex();
        var sensitivity = (int)Math.Clamp(AppSettings.Num("voice.sensitivity"), 0, 100);
        var appCmds = Lumina.Voice.VoiceCommands.ParseApp(AppSettings.Get("voice.appCommands"));
        var playerCmds = Lumina.Voice.VoiceCommands.Parse(AppSettings.Get("voice.commands"));
        var cmds = appCmds.Concat(playerCmds).ToList();
        _voice ??= new Lumina.Voice.VoiceService(
            System.IO.Path.Combine(AppContext.BaseDirectory, "voice-model"),
            OnVoiceCommand,
            listening => Dispatcher.BeginInvoke(() => { if (listening) ShowGlobalToast("Listening...", 1500, FloatingToast.ToastKind.Listening); }),
            err => Dispatcher.BeginInvoke(() => ShowGlobalToast(err, 4000, FloatingToast.ToastKind.Error)));
        _voice.ApplyConfig(new Lumina.Voice.VoiceService.Config(enabled, mode, pttKey, mic, cmds, sensitivity));
    }

    void OnVoiceCommand(Lumina.Voice.VoiceCommand cmd)
    {
        if (cmd.Kind == Lumina.Voice.VoiceActionKind.App)
        {
            Dispatcher.BeginInvoke(() => _ = ExecuteAppVoiceCommandAsync(cmd));
        }
        else if (cmd.Kind == Lumina.Voice.VoiceActionKind.Key)
        {
            Lumina.Voice.VoiceInput.SendKey(cmd.Target);
            Dispatcher.BeginInvoke(() => ShowGlobalToast($"Voice: {cmd.Phrase}", 1800));
        }
        else
        {
            Dispatcher.BeginInvoke(() =>
            {
                ExecuteLuminaVoiceAction(cmd.Target);
                ShowGlobalToast($"Voice: {cmd.Phrase}", 1800);
            });
        }
    }

    async Task ExecuteAppVoiceCommandAsync(Lumina.Voice.VoiceCommand cmd)
    {
        switch (cmd.Target)
        {
            case "find-subtitles":
            {
                ShowGlobalToast("Finding missing subtitles...", 2500);
                var all = Db.List()
                    .Where(i => File.Exists(i.Path) && (!LockStore.HasPin || _unlocked || !LockStore.IsFolderLocked(i.Path)))
                    .Select(ToBulk)
                    .ToList();
                await FindSubtitlesFor(all, "Everything in your library", confirm: false);
                break;
            }
            case "rescan":
                await Rescan();
                break;
            case "app-fullscreen":
                BringToFront();
                if (!_fs.On) _fs.Enter(keepChrome: Stage.Visibility != Visibility.Visible);
                else _fs.EnsureFullscreen();
                ShowGlobalToast("Nova Media", 2000);
                break;
            case "continue-watching":
            {
                var next = LibraryEntry.ContinueWatching(_entries).FirstOrDefault();
                if (next == null) { ShowGlobalToast("Nothing in Continue Watching", 2500); break; }
                BringToFront();
                Play(next.Next.Path, next.Next);
                ShowGlobalToast($"Playing: {next.Title}", 2500);
                break;
            }
            case "theme-light":
                AppSettings.Set("general.theme", "light");
                Lumina.Themes.ThemeManager.Apply();
                _settings?.Refresh("general.theme");
                ShowGlobalToast("Theme: Light", 2200);
                break;
            case "theme-dark":
                AppSettings.Set("general.theme", "dark");
                Lumina.Themes.ThemeManager.Apply();
                _settings?.Refresh("general.theme");
                ShowGlobalToast("Theme: Dark", 2200);
                break;
            case "theme-neon":
                AppSettings.Set("general.theme", "aurora");
                AppSettings.Set("general.accent", Accent.NeonHex);
                Lumina.Themes.ThemeManager.Apply();
                _settings?.Refresh("general.theme");
                _settings?.Refresh("general.accent");
                ShowGlobalToast("Theme: Neon Aurora", 2200);
                break;
            case "nav-home":
                BringToFront();
                if (Stage.Visibility == Visibility.Visible) Stop();
                Navigate("home");
                ShowGlobalToast("Opened Library", 1800);
                break;
            case "nav-movies":
                BringToFront();
                if (Stage.Visibility == Visibility.Visible) Stop();
                Navigate("movies");
                ShowGlobalToast("Opened Movies", 1800);
                break;
            case "nav-shows":
                BringToFront();
                if (Stage.Visibility == Visibility.Visible) Stop();
                Navigate("shows");
                ShowGlobalToast("Opened TV shows", 1800);
                break;
            case "nav-unwatched":
                BringToFront();
                if (Stage.Visibility == Visibility.Visible) Stop();
                Navigate("unwatched");
                ShowGlobalToast("Opened Unwatched", 1800);
                break;
            case "nav-folders":
                BringToFront();
                if (Stage.Visibility == Visibility.Visible) Stop();
                Navigate("folders");
                ShowGlobalToast("Opened Folders", 1800);
                break;
            case "nav-playlists":
                BringToFront();
                if (Stage.Visibility == Visibility.Visible) Stop();
                Navigate("playlists");
                ShowGlobalToast("Opened Playlists", 1800);
                break;
            case "nav-settings":
                BringToFront();
                if (Stage.Visibility == Visibility.Visible) Stop();
                Navigate("settings");
                ShowGlobalToast("Opened Settings", 1800);
                break;
            case "quick-setup":
                BringToFront();
                if (Stage.Visibility == Visibility.Visible) Stop();
                Onboarding.Show(this, PickAndAddFolder);
                ShowGlobalToast("Opened Quick Setup", 1800);
                break;
            case "minimize-app":
                _fs.RememberMonitor();
                WindowState = WindowState.Minimized;
                ShowGlobalToast("Nova Media hidden", 1800);
                break;
            case "play-random":
            {
                var pool = _entries.Where(e => !e.AllWatched).ToList();
                if (pool.Count == 0) pool = _entries.ToList();
                if (pool.Count == 0) { ShowGlobalToast("Library is empty", 2500); break; }
                var pick = pool[Random.Shared.Next(pool.Count)];
                BringToFront();
                Play(pick.Next.Path, pick.Next);
                ShowGlobalToast($"Playing: {pick.Title}", 2500);
                break;
            }
            case "watch-trailer":
            {
                if (Stage.Visibility == Visibility.Visible) { ShowGlobalToast("Close playback first", 2000); break; }
                var focusedEl = Keyboard.FocusedElement;
                if (_page == Page.DiscoverDetails)
                {
                    BringToFront();
                    if (!DiscoverDetailsPage.TriggerTrailerFromVoice())
                        ShowGlobalToast("No trailer found for this title", 2200);
                    break;
                }
                if (_page == Page.Discover)
                {
                    var discItem = DiscoverPage.GetFocusedItem();
                    if (discItem == null) { ShowGlobalToast("Select a movie or show first", 2200); break; }
                    BringToFront();
                    _ = WatchDiscoverTrailerAsync(discItem, focusedEl);
                    break;
                }
                var selected = SelectedTrailerEntry();
                if (selected == null) { ShowGlobalToast("Select a movie or show first", 2200); break; }
                BringToFront();
                _ = WatchTrailerAsync(selected, focusedEl);
                break;
            }
            case "close-trailer":
                if (_trailerFullscreen || _trailerLoadingActive || _trailerCts != null)
                {
                    CloseTrailer();
                    ShowGlobalToast("Trailer closed", 1800);
                }
                else
                {
                    ShowGlobalToast("No trailer open", 1800);
                }
                break;
        }
    }

    TrailerOverlay? _trailerOverlay;
    CancellationTokenSource? _trailerCts;
    LibraryEntry? _trailerEntry;
    IInputElement? _trailerReturnFocus;
    DependencyObject? _trailerSpinnerTarget;
    double? _trailerReturnScroll;
    Page _trailerReturnPage;
    bool _trailerWasFullscreen;
    bool _trailerFullscreen;
    bool _trailerLoadingActive;

    bool SetTrailerLoadingTarget(DependencyObject? source)
    {
        if (_trailerSpinnerTarget != null)
        {
            TrailerLoading.SetIsActive(_trailerSpinnerTarget, false);
            _trailerSpinnerTarget = null;
        }
        if (DHeroTrailerSpin.Visibility == Visibility.Visible)
        {
            DHeroSpinRot.BeginAnimation(System.Windows.Media.RotateTransform.AngleProperty, null);
            DHeroTrailerSpin.Visibility = Visibility.Collapsed;
        }
        if (source == null) return false;
        var card = (source as ListBoxItem) ?? FindAncestor<ListBoxItem>(source);
        if (card != null)
        {
            _trailerSpinnerTarget = card;
            TrailerLoading.SetIsActive(card, true);
            return true;
        }
        if (_page == Page.Details)
        {
            DHeroTrailerSpin.Visibility = Visibility.Visible;
            DHeroSpinRot.BeginAnimation(System.Windows.Media.RotateTransform.AngleProperty,
                new System.Windows.Media.Animation.DoubleAnimation(0, 360, TimeSpan.FromSeconds(0.85))
                {
                    RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever,
                });
            return true;
        }
        return false;
    }

    LibraryEntry? SelectedTrailerEntry()
    {
        if (Keyboard.FocusedElement is DependencyObject focused)
        {
            var item = ItemAt(focused);
            if (item is LibraryEntry en) return en;
            if (item is MediaItem ep && _entries.FirstOrDefault(x => x.Items.Any(i => i.Id == ep.Id)) is { } owner) return owner;
        }
        if (_page == Page.Details && _entry != null) return _entry;
        if (_page == Page.Home && Billboard.IsKeyboardFocusWithin && Billboard.CurrentSlide is { } slide) return slide.Entry;
        return null;
    }

    ScrollViewer? ActivePageScroll() => _page switch
    {
        Page.Home => HomePage,
        Page.Library => LibraryPage,
        Page.Details => DetailsPage,
        Page.Folders => FoldersPage,
        Page.Playlists => PlaylistsPage,
        _ => null,
    };

    async Task WatchTrailerAsync(LibraryEntry en, IInputElement? returnFocusOverride = null)
    {
        _trailerCts?.Cancel();
        var cts = _trailerCts = new CancellationTokenSource();
        _trailerLoadingActive = true;
        _trailerFullscreen = false;

        // Capture exact page, scroll offset, and focused element before buffering trailer.
        var returnFocus = returnFocusOverride ?? Keyboard.FocusedElement ?? (_page == Page.Details ? DMore : null);
        var returnPage = _page;
        var returnScroll = ActivePageScroll()?.VerticalOffset;
        bool hasPosterSpinner = SetTrailerLoadingTarget(returnFocus as DependencyObject);

        if (en.TmdbId <= 0)
        {
            SetTrailerLoadingTarget(null);
            _trailerLoadingActive = false;
            ShowGlobalToast("No TMDB match for trailer", 2400);
            return;
        }

        string? key = Db.GetTrailerKey(en.Kind, en.TmdbId);
        if (key == null)
        {
            if (string.IsNullOrEmpty(Config.TmdbKey))
            {
                SetTrailerLoadingTarget(null);
                _trailerLoadingActive = false;
                ShowGlobalToast("Add a TMDB key in Settings to watch trailers", 2800);
                return;
            }
            if (!hasPosterSpinner) ShowGlobalToast($"Loading trailer: {en.Title}", 2000);
            key = await Tmdb.FetchTrailerKeyAsync(en.Kind, en.TmdbId, cts.Token);
        }

        if (cts.IsCancellationRequested)
        {
            SetTrailerLoadingTarget(null);
            _trailerLoadingActive = false;
            return;
        }
        if (string.IsNullOrEmpty(key))
        {
            SetTrailerLoadingTarget(null);
            _trailerLoadingActive = false;
            ShowGlobalToast($"No trailer found for {en.Title}", 2500);
            return;
        }

        if (_trailerOverlay == null)
        {
            _trailerOverlay = new TrailerOverlay();
            _trailerOverlay.CloseRequested += CloseTrailer;
            _trailerOverlay.PlaybackStarted += PromoteTrailerToFullscreen;
            _trailerOverlay.LoadFailed += OnTrailerLoadFailed;
            _trailerOverlay.PlayMovieRequested += OnTrailerPlayMovie;
            _trailerOverlay.MoreInfoRequested += OnTrailerMoreInfo;
            TrailerHost.Child = _trailerOverlay;
        }

        _trailerEntry = en;
        _trailerReturnFocus = returnFocus;
        _trailerReturnPage = returnPage;
        _trailerReturnScroll = returnScroll;
        _trailerWasFullscreen = _fs.On;

        // Preload off-screen so no separate loading screen opens; spinner stays centered on the poster until playback starts.
        TrailerHost.Width = 640;
        TrailerHost.Height = 360;
        TrailerHost.HorizontalAlignment = HorizontalAlignment.Left;
        TrailerHost.VerticalAlignment = VerticalAlignment.Top;
        TrailerHost.Margin = new Thickness(-4000, -4000, 0, 0);
        TrailerHost.IsHitTestVisible = false;
        Panel.SetZIndex(TrailerHost, -1);
        TrailerHost.Visibility = Visibility.Visible;

        _trailerOverlay.Play(en.Title, key);
    }

    async Task WatchDiscoverTrailerAsync(Lumina.Discover.CatalogItem item, IInputElement? returnFocus)
    {
        if (_trailerCts != null || _trailerLoadingActive || _trailerFullscreen) CloseTrailer();
        var cts = new CancellationTokenSource();
        _trailerCts = cts;
        _trailerLoadingActive = true;
        _trailerFullscreen = false;
        _trailerEntry = null;
        _trailerReturnFocus = returnFocus;
        _trailerReturnPage = _page;
        _trailerReturnScroll = DiscoverPage.ScrollHost.VerticalOffset;
        _trailerWasFullscreen = _fs.On;

        SetTrailerLoadingTarget(returnFocus as DependencyObject);

        string? key = null;
        try
        {
            var detail = await Lumina.Discover.CatalogService.LoadDetailAsync(item, cts.Token);
            key = detail?.TrailerKey;
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            return;
        }
        catch
        {
            // Handled below as no trailer found.
        }
        if (cts.IsCancellationRequested || _trailerCts != cts) return;
        if (string.IsNullOrWhiteSpace(key))
        {
            SetTrailerLoadingTarget(null);
            _trailerLoadingActive = false;
            _trailerCts = null;
            ShowGlobalToast($"No trailer found for {item.Title}", 2500);
            return;
        }
        PlayDiscoverTrailer(item.Title, key, returnFocus, _page);
    }

    void PlayDiscoverTrailer(string title, string youtubeKey, IInputElement? returnFocus = null, Page returnPage = Page.DiscoverDetails)
    {
        if (string.IsNullOrWhiteSpace(youtubeKey)) return;
        if (_trailerOverlay == null)
        {
            _trailerOverlay = new TrailerOverlay();
            _trailerOverlay.CloseRequested += CloseTrailer;
            _trailerOverlay.PlaybackStarted += PromoteTrailerToFullscreen;
            _trailerOverlay.LoadFailed += OnTrailerLoadFailed;
            _trailerOverlay.PlayMovieRequested += OnTrailerPlayMovie;
            _trailerOverlay.MoreInfoRequested += OnTrailerMoreInfo;
            TrailerHost.Child = _trailerOverlay;
        }
        _trailerEntry = null;
        _trailerLoadingActive = true;
        _trailerFullscreen = false;
        _trailerReturnFocus = returnFocus ?? (DiscoverDetailsPage.FindName("TrailerBtn") as UIElement ?? DiscoverDetailsPage);
        _trailerReturnPage = returnPage;
        _trailerReturnScroll = returnPage == Page.Discover
            ? DiscoverPage.ScrollHost.VerticalOffset
            : (DiscoverDetailsPage.FindName("Scroller") is ScrollViewer sv ? sv.VerticalOffset : null);
        _trailerWasFullscreen = _fs.On;

        TrailerHost.Width = 640;
        TrailerHost.Height = 360;
        TrailerHost.HorizontalAlignment = HorizontalAlignment.Left;
        TrailerHost.VerticalAlignment = VerticalAlignment.Top;
        TrailerHost.Margin = new Thickness(-4000, -4000, 0, 0);
        TrailerHost.IsHitTestVisible = false;
        Panel.SetZIndex(TrailerHost, -1);
        TrailerHost.Visibility = Visibility.Visible;
        _trailerOverlay.Play(title, youtubeKey);
    }

    void PromoteTrailerToFullscreen()
    {
        if (!_trailerLoadingActive || _trailerFullscreen) return;
        _trailerLoadingActive = false;
        _trailerFullscreen = true;
        SetTrailerLoadingTarget(null);
        DiscoverDetailsPage.SetTrailerLoading(false);

        TrailerHost.Width = double.NaN;
        TrailerHost.Height = double.NaN;
        TrailerHost.HorizontalAlignment = HorizontalAlignment.Stretch;
        TrailerHost.VerticalAlignment = VerticalAlignment.Stretch;
        TrailerHost.Margin = new Thickness(0);
        TrailerHost.IsHitTestVisible = true;
        Panel.SetZIndex(TrailerHost, 10);
        TrailerHost.Visibility = Visibility.Visible;

        UpdateBillboardPlayback();
        if (!_fs.On) _fs.Enter(keepChrome: false);
        else _fs.SetChrome(false);
        _trailerOverlay?.FocusPlayer();
    }

    void OnTrailerLoadFailed(string reason)
    {
        var wasPreloading = _trailerLoadingActive && !_trailerFullscreen;
        CloseTrailer();
        if (wasPreloading) ShowGlobalToast(reason, 2600);
    }

    void OnTrailerPlayMovie()
    {
        var en = _trailerEntry;
        CloseTrailer();
        if (en != null) Play(en.Next.Path, en.Next);
    }

    void OnTrailerMoreInfo()
    {
        var en = _trailerEntry;
        CloseTrailer();
        if (en != null && (_page != Page.Details || _detailsKey != en.Key)) ShowDetails(en.Key);
    }

    void CloseTrailer()
    {
        _trailerCts?.Cancel();
        _trailerCts = null;
        _trailerEntry = null;
        _trailerLoadingActive = false;
        SetTrailerLoadingTarget(null);
        DiscoverDetailsPage.SetTrailerLoading(false);

        var wasFullscreen = _trailerFullscreen;
        _trailerFullscreen = false;
        _trailerOverlay?.Stop();
        TrailerHost.Visibility = Visibility.Collapsed;

        if (wasFullscreen)
        {
            if (!_trailerWasFullscreen && _fs.On) _fs.Exit();
            else if (_trailerWasFullscreen) { _fs.SetChrome(Stage.Visibility != Visibility.Visible); _fs.EnsureFullscreen(); }
        }
        UpdateBillboardPlayback();

        var returnEl = _trailerReturnFocus;
        var returnPage = _trailerReturnPage;
        var returnScroll = _trailerReturnScroll;
        _trailerReturnFocus = null;
        _trailerReturnScroll = null;

        if (!wasFullscreen) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (_page == returnPage && returnScroll is { } y && ActivePageScroll() is { } sv)
                sv.ScrollToVerticalOffset(y);
            if (returnEl is UIElement { IsVisible: true, Focusable: true } u)
            {
                if (u is ListBoxItem lbi) lbi.IsSelected = true;
                if (u is FrameworkElement fe) fe.BringIntoView();
                u.Focus();
                Keyboard.Focus(u);
            }
            else if (returnEl is UIElement uFallback && uFallback.Focusable)
            {
                uFallback.Focus();
                Keyboard.Focus(uFallback);
            }
            else
            {
                FocusFirstInPage();
            }
        }, System.Windows.Threading.DispatcherPriority.Input);
    }

    void ExecuteLuminaVoiceAction(string actionId)
    {
        if (Shortcuts.Find(actionId) is not { } act) return;
        if (_mpv is { } m && Stage.Visibility == Visibility.Visible)
        {
            var parts = act.Command.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            try { m.Command(parts); } catch (Exception e) when (e is ObjectDisposedException or InvalidOperationException) { }
        }
        else if (actionId == "fullscreen")
        {
            if (_fs.On) _fs.Exit(); else _fs.Enter(keepChrome: true);
        }
        else if (actionId == "exitfs" && _fs.On)
        {
            _fs.Exit();
        }
    }

    void PickVoicePttKey()
    {
        var key = ConfirmDialog.CaptureKey(this, "Push to talk");
        if (key == null) return;
        AppSettings.Set("voice.pttKey", key);
        ApplyVoiceSettings();
        _settings?.Refresh("voice.pttKey");
        _settings?.Say($"Push-to-talk key: {Shortcuts.Display(key)}");
    }

    void PickVoiceMic()
    {
        var mics = Lumina.Voice.VoiceInput.GetMicrophones();
        if (mics.Count == 0) { ConfirmDialog.Tell(this, "No microphone", "No audio input device was found."); return; }
        var idx = ConfirmDialog.Choose(this, "Microphone", "Choose which microphone Nova Media listens from.", mics.Select(m => m.Name).ToList(), "Use");
        if (idx < 0) return;
        AppSettings.Set("voice.micIndex", mics[idx].Index.ToString());
        ApplyVoiceSettings();
        _settings?.Say($"Microphone: {mics[idx].Name}");
    }

    void ApplyVoicePlayerPreset(string? playerId)
    {
        if (string.IsNullOrWhiteSpace(playerId)) return;
        var presets = Lumina.Voice.VoiceCommands.ForPlayer(playerId);
        AppSettings.Set("voice.commands", Lumina.Voice.VoiceCommands.Serialize(presets));
        ApplyVoiceSettings();
    }

    void EditVoiceCommands(int initialTab = 0)
    {
        if (string.IsNullOrWhiteSpace(AppSettings.Get("voice.player")))
            AppSettings.Set("voice.player", "lumina");

        var playerCmds = Lumina.Voice.VoiceCommands.Parse(AppSettings.Get("voice.commands")).ToList();
        var appCmds = Lumina.Voice.VoiceCommands.ParseApp(AppSettings.Get("voice.appCommands")).ToList();
        int activeTab = initialTab == 1 ? 1 : 0;

        void SavePlayer()
        {
            AppSettings.Set("voice.commands", Lumina.Voice.VoiceCommands.Serialize(playerCmds));
            ApplyVoiceSettings();
            _settings?.Refresh("voice.commands");
        }
        void SaveApp()
        {
            AppSettings.Set("voice.appCommands", Lumina.Voice.VoiceCommands.Serialize(appCmds));
            ApplyVoiceSettings();
            _settings?.Refresh("voice.appCommands");
        }

        var root = new StackPanel();

        // Top bar: clear segmented switcher between Playback & App commands + live search filter
        var headerBar = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        var filterBox = new TextBox
        {
            Style = (Style)FindResource("Lumina.Input"),
            Tag = "Filter commands...",
            Width = 220,
            VerticalAlignment = VerticalAlignment.Center,
        };
        System.Windows.Automation.AutomationProperties.SetName(filterBox, "Filter voice commands");
        DockPanel.SetDock(filterBox, Dock.Right);
        headerBar.Children.Add(filterBox);

        var tabsPanel = new StackPanel { Orientation = Orientation.Horizontal };
        var tabPlayback = new RadioButton
        {
            Content = "Playback & player",
            GroupName = "voice-editor-tab",
            Style = (Style)FindResource("Lumina.Seg.Item"),
            IsChecked = activeTab == 0,
        };
        var tabApp = new RadioButton
        {
            Content = "App & navigation",
            GroupName = "voice-editor-tab",
            Style = (Style)FindResource("Lumina.Seg.Item"),
            IsChecked = activeTab == 1,
        };
        tabsPanel.Children.Add(tabPlayback);
        tabsPanel.Children.Add(tabApp);
        headerBar.Children.Add(new Border
        {
            Style = (Style)FindResource("Lumina.Group"),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(3),
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = tabsPanel,
        });
        root.Children.Add(headerBar);

        var subtitle = new TextBlock
        {
            Style = (Style)FindResource("Lumina.Text.Caption"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(2, 0, 0, 12),
        };
        root.Children.Add(subtitle);

        // Contextual toolbar
        var toolbar = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        root.Children.Add(toolbar);

        var listStack = new StackPanel();
        var listCard = new Border
        {
            Style = (Style)FindResource("Lumina.Group"),
            Child = new ScrollViewer
            {
                Content = listStack,
                MaxHeight = 400,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            },
        };
        root.Children.Add(listCard);

        void BuildRows()
        {
            toolbar.Children.Clear();
            listStack.Children.Clear();
            var q = filterBox.Text.Trim();

            if (activeTab == 0)
            {
                subtitle.Text = "Speak these phrases while watching a video to control Nova Media or send hotkeys to your selected player.";
                var curPlayer = AppSettings.Get("voice.player");
                if (string.IsNullOrWhiteSpace(curPlayer)) curPlayer = "lumina";

                var resetBtn = new Button { Content = "Reset defaults", Style = (Style)FindResource("Lumina.Btn.Secondary"), MinHeight = 34 };
                var addBtn = new Button { Content = "Add command", Style = (Style)FindResource("Lumina.Btn.Primary"), MinHeight = 34, Margin = new Thickness(0, 0, 8, 0) };
                DockPanel.SetDock(resetBtn, Dock.Right);
                DockPanel.SetDock(addBtn, Dock.Right);
                toolbar.Children.Add(resetBtn);
                toolbar.Children.Add(addBtn);

                var presetLabel = new TextBlock
                {
                    Text = "Player preset:",
                    Style = (Style)FindResource("Lumina.Text.Muted"),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 10, 0),
                };
                var presetBox = new ComboBox
                {
                    Width = 180,
                    ItemsSource = Lumina.Voice.VoiceCommands.Players,
                    DisplayMemberPath = "Label",
                    SelectedValuePath = "Id",
                    SelectedValue = curPlayer,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                System.Windows.Automation.AutomationProperties.SetName(presetBox, "Player preset");
                presetBox.SelectionChanged += (_, _) =>
                {
                    if (presetBox.SelectedValue is not string pid || string.Equals(pid, curPlayer, StringComparison.OrdinalIgnoreCase)) return;
                    curPlayer = pid;
                    AppSettings.Set("voice.player", pid);
                    ApplyVoicePlayerPreset(pid);
                    playerCmds = Lumina.Voice.VoiceCommands.Parse(AppSettings.Get("voice.commands")).ToList();
                    _settings?.Refresh("voice.commands");
                    BuildRows();
                };
                var leftTools = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                leftTools.Children.Add(presetLabel);
                leftTools.Children.Add(presetBox);
                toolbar.Children.Add(leftTools);

                addBtn.Click += (_, _) =>
                {
                    if (EditSingleVoiceCommand(null) is { } created)
                    {
                        playerCmds.Add(created);
                        SavePlayer();
                        BuildRows();
                    }
                };
                resetBtn.Click += (_, _) =>
                {
                    playerCmds.Clear();
                    playerCmds.AddRange(Lumina.Voice.VoiceCommands.ForPlayer(curPlayer));
                    SavePlayer();
                    BuildRows();
                };

                bool first = true;
                for (int i = 0; i < playerCmds.Count; i++)
                {
                    int idx = i;
                    var c = playerCmds[idx];
                    var kindDesc = c.Kind == Lumina.Voice.VoiceActionKind.Key ? "Keyboard key" : "Nova Media action";
                    var targetBadge = c.Kind == Lumina.Voice.VoiceActionKind.Key
                        ? Shortcuts.Display(c.Target)
                        : (Shortcuts.Find(c.Target)?.Label ?? c.Target);
                    if (q.Length > 0 && !c.Phrase.Contains(q, StringComparison.OrdinalIgnoreCase) && !targetBadge.Contains(q, StringComparison.OrdinalIgnoreCase))
                        continue;

                    if (!first) listStack.Children.Add(new Border { Style = (Style)FindResource("Lumina.Hairline") });
                    first = false;

                    var row = new Grid { Margin = new Thickness(14, 10, 14, 10) };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                    var toggle = new CheckBox
                    {
                        IsChecked = c.Enabled,
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(0, 0, 12, 0),
                    };
                    System.Windows.Automation.AutomationProperties.SetName(toggle, "Enable " + c.Phrase);
                    Grid.SetColumn(toggle, 0);
                    row.Children.Add(toggle);

                    var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0), Opacity = c.Enabled ? 1.0 : 0.5 };
                    info.Children.Add(new TextBlock { Text = c.Phrase, Style = (Style)FindResource("Lumina.Text.Label"), FontSize = 14 });
                    info.Children.Add(new TextBlock { Text = kindDesc, Style = (Style)FindResource("Lumina.Text.Caption"), Margin = new Thickness(0, 2, 0, 0) });
                    Grid.SetColumn(info, 1);
                    row.Children.Add(info);

                    var badge = new Border
                    {
                        Background = (System.Windows.Media.Brush)FindResource("Lumina.Brush.SurfaceHover"),
                        BorderBrush = (System.Windows.Media.Brush)FindResource("Lumina.Brush.Border"),
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(8),
                        Padding = new Thickness(10, 4, 10, 4),
                        Margin = new Thickness(0, 0, 10, 0),
                        VerticalAlignment = VerticalAlignment.Center,
                        Child = new TextBlock { Text = targetBadge, Style = (Style)FindResource("Lumina.Text.Label"), FontSize = 12.5 },
                    };
                    Grid.SetColumn(badge, 2);
                    row.Children.Add(badge);

                    var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                    var edit = new Button { Content = "Edit", Style = (Style)FindResource("Lumina.Btn.Secondary"), MinHeight = 30, Padding = new Thickness(12, 0, 12, 0) };
                    var del = new Button { Content = "Remove", Style = (Style)FindResource("Lumina.Btn.Link"), Margin = new Thickness(8, 0, 0, 0) };
                    actions.Children.Add(edit);
                    actions.Children.Add(del);
                    Grid.SetColumn(actions, 3);
                    row.Children.Add(actions);

                    toggle.Click += (_, _) =>
                    {
                        playerCmds[idx] = c with { Enabled = toggle.IsChecked == true };
                        info.Opacity = toggle.IsChecked == true ? 1.0 : 0.5;
                        SavePlayer();
                    };
                    edit.Click += (_, _) =>
                    {
                        if (EditSingleVoiceCommand(playerCmds[idx]) is { } updated)
                        {
                            playerCmds[idx] = updated;
                            SavePlayer();
                            BuildRows();
                        }
                    };
                    del.Click += (_, _) =>
                    {
                        playerCmds.RemoveAt(idx);
                        SavePlayer();
                        BuildRows();
                    };
                    listStack.Children.Add(row);
                }
            }
            else
            {
                subtitle.Text = "Speak these phrases from anywhere to navigate Nova Media, watch trailers, rescan folders, find subtitles, or switch themes.";
                var resetBtn = new Button { Content = "Reset defaults", Style = (Style)FindResource("Lumina.Btn.Secondary"), MinHeight = 34 };
                DockPanel.SetDock(resetBtn, Dock.Right);
                toolbar.Children.Add(resetBtn);
                toolbar.Children.Add(new TextBlock
                {
                    Text = $"{appCmds.Count(x => x.Enabled)} of {appCmds.Count} enabled",
                    Style = (Style)FindResource("Lumina.Text.Muted"),
                    VerticalAlignment = VerticalAlignment.Center,
                });
                resetBtn.Click += (_, _) =>
                {
                    appCmds.Clear();
                    appCmds.AddRange(Lumina.Voice.VoiceCommands.DefaultAppCommands);
                    SaveApp();
                    BuildRows();
                };

                bool first = true;
                for (int i = 0; i < appCmds.Count; i++)
                {
                    int idx = i;
                    var c = appCmds[idx];
                    var actLabel = Lumina.Voice.VoiceCommands.FindAppAction(c.Target)?.Label ?? c.Target;
                    if (q.Length > 0 && !c.Phrase.Contains(q, StringComparison.OrdinalIgnoreCase) && !actLabel.Contains(q, StringComparison.OrdinalIgnoreCase))
                        continue;

                    if (!first) listStack.Children.Add(new Border { Style = (Style)FindResource("Lumina.Hairline") });
                    first = false;

                    var row = new Grid { Margin = new Thickness(14, 10, 14, 10) };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                    var toggle = new CheckBox
                    {
                        IsChecked = c.Enabled,
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(0, 0, 12, 0),
                    };
                    System.Windows.Automation.AutomationProperties.SetName(toggle, "Enable " + c.Phrase);
                    Grid.SetColumn(toggle, 0);
                    row.Children.Add(toggle);

                    var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0), Opacity = c.Enabled ? 1.0 : 0.5 };
                    info.Children.Add(new TextBlock { Text = $"\"{c.Phrase}\"", Style = (Style)FindResource("Lumina.Text.Label"), FontSize = 14 });
                    info.Children.Add(new TextBlock { Text = actLabel, Style = (Style)FindResource("Lumina.Text.Caption"), Margin = new Thickness(0, 2, 0, 0) });
                    Grid.SetColumn(info, 1);
                    row.Children.Add(info);

                    var edit = new Button { Content = "Change phrase", Style = (Style)FindResource("Lumina.Btn.Secondary"), MinHeight = 30, Padding = new Thickness(12, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
                    Grid.SetColumn(edit, 2);
                    row.Children.Add(edit);

                    toggle.Click += (_, _) =>
                    {
                        appCmds[idx] = c with { Enabled = toggle.IsChecked == true };
                        info.Opacity = toggle.IsChecked == true ? 1.0 : 0.5;
                        SaveApp();
                    };
                    edit.Click += (_, _) =>
                    {
                        var phrase = ConfirmDialog.Prompt(this, actLabel, "Say this phrase to trigger the action:", "Save", "e.g. Show Trailer", c.Phrase);
                        if (phrase == null) return;
                        appCmds[idx] = c with { Phrase = phrase.Trim() };
                        SaveApp();
                        BuildRows();
                    };
                    listStack.Children.Add(row);
                }
            }

            if (listStack.Children.Count == 0)
            {
                listStack.Children.Add(new TextBlock
                {
                    Text = "No matching commands.",
                    Style = (Style)FindResource("Lumina.Text.Muted"),
                    Margin = new Thickness(16, 20, 16, 20),
                    HorizontalAlignment = HorizontalAlignment.Center,
                });
            }
        }

        tabPlayback.Click += (_, _) => { activeTab = 0; BuildRows(); };
        tabApp.Click += (_, _) => { activeTab = 1; BuildRows(); };
        filterBox.TextChanged += (_, _) => BuildRows();

        BuildRows();
        ConfirmDialog.ShowContent(this, "Voice commands", root, 760);
        _settings?.Refresh("voice.commands");
        _settings?.Refresh("voice.appCommands");
    }

    Lumina.Voice.VoiceCommand? EditSingleVoiceCommand(Lumina.Voice.VoiceCommand? existing)
    {
        TextBlock Caption(string text, double top = 0) => new()
        {
            Text = text,
            Style = (Style)FindResource("Lumina.Text.Caption"),
            Margin = new Thickness(2, top, 0, 6),
        };

        var phraseBox = new TextBox
        {
            Style = (Style)FindResource("Lumina.Input"),
            Tag = "e.g. Pause, Mute, Next episode",
            Text = existing?.Phrase ?? "",
        };
        var kindBox = new ComboBox();
        kindBox.Items.Add("Keyboard key (works in any player)");
        kindBox.Items.Add("Nova Media built-in player action");
        kindBox.SelectedIndex = existing?.Kind == Lumina.Voice.VoiceActionKind.Lumina ? 1 : 0;

        string chosenKey = existing?.Kind == Lumina.Voice.VoiceActionKind.Key ? existing.Target : "SPACE";
        var keyCaption = Caption("Key to press", 14);
        var keyRow = new DockPanel();
        var captureBtn = new Button { Content = "Change key", Style = (Style)FindResource("Lumina.Btn.Secondary"), MinHeight = 36 };
        var keyBadge = new Border
        {
            Background = (System.Windows.Media.Brush)FindResource("Lumina.Brush.SurfaceHover"),
            BorderBrush = (System.Windows.Media.Brush)FindResource("Lumina.Brush.Border"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 6, 12, 6),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = Shortcuts.Display(chosenKey), Style = (Style)FindResource("Lumina.Text.Label") },
        };
        DockPanel.SetDock(captureBtn, Dock.Right);
        keyRow.Children.Add(captureBtn);
        keyRow.Children.Add(keyBadge);
        captureBtn.Click += (_, _) =>
        {
            if (ConfirmDialog.CaptureKey(this, "Voice action") is { } k)
            {
                chosenKey = k;
                ((TextBlock)keyBadge.Child).Text = Shortcuts.Display(chosenKey);
            }
        };

        var actionCaption = Caption("Nova Media action", 14);
        var actionBox = new ComboBox
        {
            DisplayMemberPath = "Label",
            SelectedValuePath = "Id",
            ItemsSource = Shortcuts.Actions,
            SelectedValue = existing?.Kind == Lumina.Voice.VoiceActionKind.Lumina ? existing.Target : Shortcuts.Actions[0].Id,
        };

        void SyncKind()
        {
            bool isKey = kindBox.SelectedIndex == 0;
            keyCaption.Visibility = keyRow.Visibility = isKey ? Visibility.Visible : Visibility.Collapsed;
            actionCaption.Visibility = actionBox.Visibility = isKey ? Visibility.Collapsed : Visibility.Visible;
        }
        kindBox.SelectionChanged += (_, _) => SyncKind();
        SyncKind();

        var form = new StackPanel
        {
            Children =
            {
                Caption("Spoken phrase"),
                phraseBox,
                Caption("What should it trigger?", 14),
                kindBox,
                keyCaption,
                keyRow,
                actionCaption,
                actionBox,
            },
        };
        var dlg = ConfirmDialog.Form(this, existing == null ? "Add playback voice command" : "Edit playback voice command", "Save", form, 480);
        if (dlg.ShowDialog() != true) return null;
        var phrase = phraseBox.Text.Trim();
        if (phrase.Length == 0) return null;
        if (kindBox.SelectedIndex == 0)
            return new Lumina.Voice.VoiceCommand(phrase, Lumina.Voice.VoiceActionKind.Key, chosenKey, existing?.Enabled ?? true);
        var actId = (actionBox.SelectedValue as string) ?? Shortcuts.Actions[0].Id;
        return new Lumina.Voice.VoiceCommand(phrase, Lumina.Voice.VoiceActionKind.Lumina, actId, existing?.Enabled ?? true);
    }

    void ShowAbout()
    {
        string player = "mpv";
        try
        {
            var dll = System.IO.Path.Combine(AppContext.BaseDirectory, "libmpv-2.dll");
            if (File.Exists(dll)) player = "mpv " + (System.Diagnostics.FileVersionInfo.GetVersionInfo(dll).FileVersion ?? "");
        }
        catch (IOException) { }
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var i = 0;
        foreach (var (label, value) in AppInfo.Describe(player.Trim()))
        {
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var l = new TextBlock { Text = label, Style = (Style)FindResource("Lumina.Text.Muted"), Margin = new Thickness(0, 4, 12, 4) };
            var v = new TextBlock { Text = value, Style = (Style)FindResource("Lumina.Text"), Margin = new Thickness(0, 4, 0, 4), TextWrapping = TextWrapping.Wrap };
            Grid.SetRow(l, i); Grid.SetRow(v, i); Grid.SetColumn(v, 1);
            g.Children.Add(l); g.Children.Add(v);
            i++;
        }
        ConfirmDialog.ShowContent(this, "About Nova Media", g, 640);
    }

    void ShowShortcuts()
    {
        var custom = Shortcuts.ParseOverrides(Config.Raw("shortcuts"));
        var rows = Shortcuts.Actions.Select(a => (Key: string.Join(", ", Shortcuts.KeysFor(a, custom).Select(Shortcuts.Display)), Does: a.Label))
            .Concat(new[] { (Key: "Mouse wheel", Does: "Volume or seek (Settings)"), (Key: "Double-click", Does: "Fullscreen (Settings)"), (Key: "Media keys", Does: "Play, pause, next, previous"), (Key: "Ctrl+U", Does: "Open a network stream") }).ToArray();
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var half = (rows.Length + 1) / 2;
        for (var r = 0; r < half; r++) g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (var i = 0; i < rows.Length; i++)
        {
            var line = new DockPanel { Margin = new Thickness(0, 5, 18, 5) };
            var chip = new Border
            {
                Background = (Brush)FindResource("Lumina.Brush.SurfaceHover"), CornerRadius = new CornerRadius(8), Padding = new Thickness(9, 3, 9, 3), MinWidth = 40,
                Child = new TextBlock { Text = rows[i].Key, Style = (Style)FindResource("Lumina.Text.Label"), FontSize = 12.5, HorizontalAlignment = HorizontalAlignment.Center },
            };
            DockPanel.SetDock(chip, Dock.Right);
            line.Children.Add(chip);
            line.Children.Add(new TextBlock { Text = rows[i].Does, Style = (Style)FindResource("Lumina.Text.Muted"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0), TextTrimming = TextTrimming.CharacterEllipsis });
            Grid.SetRow(line, i % half);
            Grid.SetColumn(line, i / half);
            g.Children.Add(line);
        }
        ConfirmDialog.ShowContent(this, "Keyboard shortcuts", g, 760);
    }

    void PlaybackFailed(Mpv m, string path, int error)
    {
        if (_mpv != m) return;                                    // an old player's last words
        Lumina.Diagnostics.Log.Info($"Playback failed (mpv error {error}) for {(path.Contains("://") ? new Uri(path).Host : path)}");
        var name = path.Contains("://") ? new Uri(path).Host : System.IO.Path.GetFileName(path);
        Stop();
        ConfirmDialog.Tell(this, "Could not play " + name, Mpv.FailureText(error));
    }

    void SendFullscreenState()
    {
        try { _mpv?.Command("script-message", "lumina-fullscreen-state", _fs.On ? "yes" : "no"); }
        catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException) { }
    }

    // Remember the volume the user left it at, when the setting says to.
    void SaveVolume() => SaveVolume(_mpv);

    void SaveVolume(Mpv? mpv)
    {
        if (mpv == null || AppSettings.Get("audio.startVolume") != "remember") return;
        try { if (mpv.Get("volume") is { Length: > 0 } v) AppSettings.Set("audio.lastVolume", v); }
        catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException or IOException) { }
    }

    void SaveWindow()
    {
        if (!AppSettings.Bool("interface.rememberWindow") || _fs.On) return;
        var b = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
        if (b.IsEmpty || !double.IsFinite(b.X) || !double.IsFinite(b.Y) || !double.IsFinite(b.Width) || !double.IsFinite(b.Height) || b.Width <= 0 || b.Height <= 0) return;
        try
        {
            Config.Save(new Dictionary<string, string>
            {
                ["window"] = FormattableString.Invariant($"{b.X:0},{b.Y:0},{b.Width:0},{b.Height:0},{(WindowState == WindowState.Maximized ? 1 : 0)}"),
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    void RestoreWindow()
    {
        if (AppSettings.Bool("interface.rememberWindow"))
        {
            var p = Config.Raw("window").Split(',');
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            if (p.Length == 5 && p.Take(4).All(x => double.TryParse(x, System.Globalization.NumberStyles.Float, inv, out var v) && double.IsFinite(v)))
            {
                double N(int i) => double.Parse(p[i], inv);
                var r = new Rect(N(0), N(1), Math.Max(N(2), MinWidth), Math.Max(N(3), MinHeight));
                // Ignore a saved spot that is now off every screen (monitor unplugged).
                if (r.IntersectsWith(new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight)))
                {
                    Width = r.Width; Height = r.Height;
                    if (p[4] == "1") WindowState = WindowState.Maximized;
                }
            }
        }
        if (AppSettings.Bool("interface.startFullscreen")) return; // RestoreWindow keeps normal bounds; Loaded enters borderless fullscreen over taskbar
    }

    /// <summary>
    /// Shrink the window (and its minimum size) to the usable area of its monitor and keep it inside it (issue #34).
    /// Runs once the window has a handle, so the monitor and its scaling are known.
    /// </summary>
    void FitToScreen()
    {
        var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        if (System.Windows.Interop.HwndSource.FromHwnd(hwnd)?.CompositionTarget is not { } target) return;
        var (x, y, w, h) = Fullscreen.MonitorWorkArea(hwnd);
        if (w <= 0 || h <= 0) return;
        var tl = target.TransformFromDevice.Transform(new Point(x, y));
        var br = target.TransformFromDevice.Transform(new Point(x + w, y + h));
        var work = new MiniGeometry.Box(tl.X, tl.Y, br.X - tl.X, br.Y - tl.Y);
        MinWidth = Math.Min(MinWidth, work.Width);
        MinHeight = Math.Min(MinHeight, work.Height);
        var b = Lumina.Windows.WindowFit.Fit(new MiniGeometry.Box(Left, Top, Width, Height), work, center: true);
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = b.Left; Top = b.Top; Width = b.Width; Height = b.Height;
    }

    void SendKey(string name)
    {
        try { _mpv?.Command("keypress", name); }
        catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException) { } // player closing
    }

    /// <summary>
    /// While a video plays in a window it gets its own strip above the picture for the file name: the picture would cover it, and
    /// would also swallow clicks meant for the player's Back button. In fullscreen there is no strip, so the picture fills the window.
    /// </summary>
    void UpdateTitleRow()
    {
        bool strip = Fullscreen.TitleStripVisible(Stage.IsVisible, _fs.On, AppSettings.Bool("interface.showFileName"));
        // The filename strip is the window's top bar during windowed playback, so it drags like
        // one. It used to be hidden exactly then, leaving no drag area at all over the player.
        DragStrip.Visibility = Visibility.Visible;
        DragStrip.Height = strip ? 32 : 12;
        DragStrip.IsHitTestVisible = !_fs.On;
        TitleRow.Height = new GridLength(strip ? 32 : 0);
        BarTitle.Visibility = strip ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---- touch on the video ----
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr GetMessageExtraInfo();
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)] struct TouchPoint { public int X, Y; }
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool ClientToScreen(IntPtr hwnd, ref TouchPoint p);
    bool _touchDown;

    /// <summary>
    /// A finger on the video comes to the main window only as the mouse messages Windows makes from it, and WPF discards those. Pass them to the player instead,
    /// so a tap presses the controls and a drag scrubs the seek bar and the volume.
    /// </summary>
    IntPtr TouchHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg is not (0x200 or 0x201 or 0x202) || _mpv == null || Stage.Visibility != Visibility.Visible) return IntPtr.Zero;
        if (((long)GetMessageExtraInfo() & 0xFFFFFF00) != 0xFF515700) return IntPtr.Zero;      // the mark Windows puts on mouse messages made from touch or a pen
        var pt = new TouchPoint { X = (short)((long)lParam & 0xFFFF), Y = (short)(((long)lParam >> 16) & 0xFFFF) };
        ClientToScreen(hwnd, ref pt);
        var origin = Stage.PointToScreen(new Point(0, 0));
        var dpi = VisualTreeHelper.GetDpi(this);
        int x = pt.X - (int)origin.X, y = pt.Y - (int)origin.Y;
        bool inside = x >= 0 && y >= 0 && x < Stage.ActualWidth * dpi.DpiScaleX && y < Stage.ActualHeight * dpi.DpiScaleY;
        if (msg == 0x201) { if (!inside) return IntPtr.Zero; _touchDown = true; _mouse.Touch("down", x, y); }
        else if (msg == 0x200) { if (_touchDown || inside) _mouse.Touch("move", x, y); }
        else if (_touchDown) { _touchDown = false; _mouse.Touch("up", x, y); }
        return IntPtr.Zero;
    }

    /// <summary>
    /// The frosted-glass top bar needs the window itself to blur what is behind it (Acrylic) and a clear window background. Off while a video plays:
    /// the picture hides it anyway, and the blur would only cost graphics time.
    /// </summary>
    void ApplyTranslucency()
    {
        bool on = AppSettings.Bool("interface.translucency") && Stage.Visibility != Visibility.Visible;
        // (not the window's WindowBackdropType property: changing it while running makes WPF-UI rebuild the window chrome and it throws)
        if (on) { Background = System.Windows.Media.Brushes.Transparent; Wpf.Ui.Controls.WindowBackdrop.ApplyBackdrop(this, Wpf.Ui.Controls.WindowBackdropType.Acrylic); }
        else { Wpf.Ui.Controls.WindowBackdrop.RemoveBackdrop(this); SetResourceReference(BackgroundProperty, "Lumina.Brush.Bg"); }
    }

    // A maximized window waiting to see whether this press becomes a drag. Restoring on the
    // press itself broke plain clicks and double-click-to-restore on the top bar.
    Point? _pendingDragStart;
    double _pendingDragFraction;
    double _pendingDragGrabY;

    void CancelPendingWindowDrag()
    {
        _pendingDragStart = null;
        if (Mouse.Captured == this) ReleaseMouseCapture();
    }

    void OnPendingWindowDragMove(object sender, MouseEventArgs e)
    {
        if (_pendingDragStart is not { } start) return;
        if (e.LeftButton != MouseButtonState.Pressed || WindowState != WindowState.Maximized || _fs.On)
        {
            CancelPendingWindowDrag();
            return;
        }
        var pos = e.GetPosition(this);
        if (!DragZone.PastDragThreshold(pos.X - start.X, pos.Y - start.Y,
                SystemParameters.MinimumHorizontalDragDistance, SystemParameters.MinimumVerticalDragDistance))
            return;
        var fraction = _pendingDragFraction;
        var grabY = _pendingDragGrabY;
        CancelPendingWindowDrag();
        // PointToScreen is physical pixels, Left and Top are device-independent: convert, or a
        // scaled display throws the restored window away from the cursor.
        var dpi = VisualTreeHelper.GetDpi(this);
        var cursor = DragZone.PhysicalToDip(PointToScreen(pos), dpi.DpiScaleX, dpi.DpiScaleY);
        WindowState = WindowState.Normal;
        var origin = DragZone.RestoredOrigin(cursor, RestoreBounds.Width, fraction, grabY);
        Left = origin.X;
        Top = origin.Y;
        try { DragMove(); }
        catch (InvalidOperationException) { /* the button was released before the drag began */ }
    }

    void OnDragStrip(object sender, MouseButtonEventArgs e)
    {
        if (_fs.On) return;   // a fullscreen window does not drag
        if (!DragZone.IsEmptyArea(e.OriginalSource as DependencyObject)) return;   // nav pills and buttons keep their clicks
        if (e.ClickCount == 2 && ResizeMode != ResizeMode.NoResize)
        {
            CancelPendingWindowDrag();
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
            return;
        }
        if (e.ButtonState != MouseButtonState.Pressed) return;
        if (WindowState == WindowState.Maximized)
        {
            // DragMove does nothing on a maximized window, which reads as "the window cannot be
            // moved". Arm the restore, but only once the pointer actually drags: a click stays
            // a click and a double-click still restores in place.
            var pos = e.GetPosition(this);
            _pendingDragStart = pos;
            _pendingDragFraction = ActualWidth > 0 ? pos.X / ActualWidth : 0.5;
            _pendingDragGrabY = pos.Y;
            CaptureMouse();
            return;
        }
        try { DragMove(); }
        catch (InvalidOperationException) { /* the button was released before the drag began */ }
    }

    /// <summary>The empty part of a page's header drags the window like the strip above it.</summary>
    void OnPagesHeaderDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.Handled || Stage.IsVisible || e.GetPosition(Pages).Y > DragZone.HeaderHeight || !DragZone.IsEmptyArea(e.OriginalSource as DependencyObject)) return;
        OnDragStrip(sender, e);
    }

    /// <summary>Tear down the player without touching the page the user sees. Back must feel instant, so only
    /// the cheap, order-sensitive work stays here: progress is saved before the page refreshes, the stage is
    /// hidden, and the fields are detached first. The slow part, joining mpv's event pump and destroying its
    /// handle (and finishing a recording on it), runs in the background on the captured instance, so an
    /// immediate Resume builds a fresh player that the old teardown can never null out or dispose.</summary>
    void StopPlayback(bool exitFullscreen = true, Mpv? expectedMpv = null, object? expectedChild = null)
    {
        // A deferred Back teardown must never kill a player started after it was queued.
        if (expectedChild != null && !ReferenceEquals(Stage.Child, expectedChild)) return;
        if (expectedMpv != null && !ReferenceEquals(_mpv, expectedMpv)) return;
        FlushAndStopStreamResume(expectedMpv ?? _mpv);
        if (MenuBtn.ContextMenu is { IsOpen: true } openMenu) openMenu.IsOpen = false;
        if (exitFullscreen && _fs.On && !AppSettings.Bool("interface.startFullscreen")) _fs.Exit(); // the library UI has to be reachable again
        Stage.Cursor = null;
        var mpv = _mpv;
        var session = _session;
        var recording = _recordingPath;
        _session = null;
        _recordingPath = null;
        if (ReferenceEquals(_mpv, mpv)) _mpv = null;
        session?.Stop();          // progress and scrobble, from the last polled position
        SaveVolume(mpv);
        StopThumbnails();
        StopMirror();
        LeaveMiniplayer();
        Stage.Child = null;
        Stage.Visibility = Visibility.Collapsed;
        UpdateAurora();
        BarTitle.Text = "";
        UpdateTitleRow();
        if (mpv != null && !_startingTorrentStream)
            DiscoverDetailsPage.NotifyTorrentPlaybackStopped();
        if (mpv != null)
            _ = Task.Run(() =>
            {
                FinishRecording(mpv, recording);
                try { mpv.Dispose(); } catch { /* the handle is going away either way */ }
            });
    }

    int _transitionSeq;


    void Stop()
    {
        _queue.Clear(); // the user left the player: the queue was for this viewing
        int transition = ++_transitionSeq;
        var stoppingMpv = _mpv;
        var stoppingChild = Stage.Child;
        try
        {
            // Save progress before the page refreshes, while mpv still knows the position.
            _session?.Stop();
            // Resize first, while the video still covers the window: the page then lays out
            // once, at its final size, instead of jumping after it appears.
            bool exitFullscreen = _fs.On && !AppSettings.Bool("interface.startFullscreen");
            if (exitFullscreen) _fs.Exit();
            // Prepare and lay out the destination page under the still-visible stage (the mpv
            // hwnd is airspace and stays on top), so destroying it reveals a finished page,
            // not a raw layer that paints a frame later.
            Refresh();
            if (_detailsKey != null) ShowDetails(_detailsKey);
            else ShowPage(_pageBeforePlay, animate: false);
            if (_pageBeforePlay == Page.Snapshots && _detailsKey == null) SnapshotsPage.Refresh();
            if (_pageBeforePlay == Page.Library && _libMode == "resume") RenderLibrary();
            FillHomeSnapshots();
            UpdateLayout();
        }
        catch { throw; }
        HideStreamSpinner();
        Dispatcher.BeginInvoke(() =>
        {
            if (transition != _transitionSeq) return;   // a new playback already took over
            try { StopPlayback(exitFullscreen: false, expectedMpv: stoppingMpv, expectedChild: stoppingChild); }
            finally { }
        }, System.Windows.Threading.DispatcherPriority.Render);
    }
}
