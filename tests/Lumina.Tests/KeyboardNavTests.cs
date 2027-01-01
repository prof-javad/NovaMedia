using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Lumina.Library;
using Lumina.Metadata;
using Lumina.Settings;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Lumina.Tests;

[Collection("db")]
public class KeyboardNavTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "lumina-knav-" + Guid.NewGuid().ToString("N"));
    readonly Dictionary<string, string?> _old = new();

    public KeyboardNavTests()
    {
        Directory.CreateDirectory(_dir);
        var mediaDir = Path.Combine(_dir, "media");
        Directory.CreateDirectory(mediaDir);
        File.WriteAllBytes(Path.Combine(mediaDir, "Movie One (2024).mkv"), new byte[32]);
        File.WriteAllBytes(Path.Combine(mediaDir, "Movie Two (2023).mkv"), new byte[32]);
        File.WriteAllBytes(Path.Combine(mediaDir, "Show S01E01.mkv"), new byte[32]);
        File.WriteAllBytes(Path.Combine(mediaDir, "Show S02E01.mkv"), new byte[32]);

        foreach (var (k, v) in new Dictionary<string, string>
        {
            ["LUMINA_DB"] = Path.Combine(_dir, "lib.db"),
            ["LUMINA_CONFIG"] = Path.Combine(_dir, "cfg.json"),
            ["LUMINA_LOG"] = Path.Combine(_dir, "logs"),
            ["LUMINA_ART"] = Path.Combine(_dir, "art"),
            ["LUMINA_NO_INTRO"] = "1",
        })
        {
            _old[k] = Environment.GetEnvironmentVariable(k);
            Environment.SetEnvironmentVariable(k, v);
        }

        Config.Save(new Dictionary<string, string>
        {
            ["general.tour"] = "false",
            ["general.scanOnStart"] = "true",
            ["updates.onStart"] = "false",
            ["privacy.fetchArtwork"] = "false",
        });
        Db.Init();
        Db.AddRoot(mediaDir);
        Scanner.ScanAll();
        foreach (var (mTitle, mYear, mTmdb) in new[] { ("Movie One", 2024, 999L), ("Movie Two", 2023, 998L) })
        {
            Db.SetMatch("movie", mTitle, mYear, new Meta("movie", mTmdb, mTitle, "", null, null, 7, mYear));
            Db.SetDetail("movie", mTmdb, Detail.Empty with
            {
                Cast = new[]
                {
                    new Credit("Actor One", "Lead", null, 101),
                    new Credit("Actor Two", "Support", null, 102),
                },
            });
        }
        var all = Db.List();
        // Mark one watched so Continue Watching / Unwatched / Recently Added shelves are populated
        Db.SaveWatch(all[0].Id, 120, 600, watched: false);
        Db.SaveWatch(all[1].Id, 600, 600, watched: true);
    }

    public void Dispose()
    {
        foreach (var (k, v) in _old) Environment.SetEnvironmentVariable(k, v);
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch { }
    }

    static void Pump(int ms = 150)
    {
        var frame = new DispatcherFrame();
        var t = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(ms) };
        t.Tick += (_, _) => { t.Stop(); frame.Continue = false; };
        t.Start();
        Dispatcher.PushFrame(frame);
    }

    static void WaitScroll(ScrollViewer sv, bool horizontal = false, int maxMs = 900)
    {
        int waited = 0;
        while (SmoothScroll.IsAnimating(sv, horizontal) && waited < maxMs)
        {
            Pump(25);
            waited += 25;
        }
        Pump(20);
    }

    static void Press(MainWindow win, Key key)
    {
        var target = Keyboard.FocusedElement ?? win;
        var args = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(win)!, 0, key)
        {
            RoutedEvent = UIElement.PreviewKeyDownEvent,
        };
        target.RaiseEvent(args);
        if (!args.Handled)
        {
            var kd = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(win)!, 0, key)
            {
                RoutedEvent = UIElement.KeyDownEvent,
            };
            target.RaiseEvent(kd);
        }
        Pump(80);
    }

    [System.Runtime.CompilerServices.ModuleInitializer]
    internal static void InitResources()
    {
        try { Application.ResourceAssembly = typeof(MainWindow).Assembly; } catch { }
    }

    static readonly Lazy<Dispatcher> StaDispatcher = new(() =>
    {
        Dispatcher? d = null;
        using var ready = new ManualResetEventSlim();
        var t = new Thread(() =>
        {
            d = Dispatcher.CurrentDispatcher;
            ready.Set();
            Dispatcher.Run();
        });
        t.SetApartmentState(ApartmentState.STA);
        t.IsBackground = true;
        t.Start();
        ready.Wait();
        return d!;
    });

    static void RunSta(Action body)
    {
        Exception? err = null;
        StaDispatcher.Value.Invoke(() =>
        {
            try
            {
                if (Application.Current == null)
                {
                    var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                    app.Resources.MergedDictionaries.Add(new Wpf.Ui.Markup.ThemesDictionary { Theme = Wpf.Ui.Appearance.ApplicationTheme.Dark });
                    app.Resources.MergedDictionaries.Add(new Wpf.Ui.Markup.ControlsDictionary());
                    app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/NovaMedia;component/Theme/Tokens.xaml") });
                    app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/NovaMedia;component/Theme/BrandMark.xaml") });
                    app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/NovaMedia;component/Theme/RatingLogos.xaml") });
                    app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/NovaMedia;component/Theme/Controls.xaml") });
                    app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/NovaMedia;component/Theme/Templates.xaml") });
                }
                body();
            }
            catch (Exception ex) { err = ex; }
        });
        if (err != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(err).Throw();
    }

    [Fact]
    public void StartupFocusAndDpadNavigationWorkWithoutMouseOrTab()
    {
        var report = new List<string>();
        try
        {
            RunSta(() =>
            {

                var win = new MainWindow();
                win.Show();
                Pump(800); // allow scanOnStart Rescan() to complete

                string Desc()
                {
                    var f = Keyboard.FocusedElement;
                    if (f == null) return "<null>";
                    var name = f is FrameworkElement fe ? $"{fe.GetType().Name}({fe.Name})" : f.GetType().Name;
                    return name;
                }

                report.Add("Initial: " + Desc());
                Assert.Equal(WindowStyle.None, win.WindowStyle);
                var hwnd = new System.Windows.Interop.WindowInteropHelper(win).Handle;
                GetWindowRect(hwnd, out var fsRect);
                Assert.Equal(
                    Lumina.Player.Fullscreen.LeaveTaskbarEdge(Lumina.Player.Fullscreen.MonitorBounds(hwnd)),
                    (fsRect.Left, fsRect.Top, fsRect.Right - fsRect.Left, fsRect.Bottom - fsRect.Top));
                Assert.True(FocusMode.GetKeyboard(win));
                Assert.Equal("NavHome", (Keyboard.FocusedElement as FrameworkElement)?.Name);

                Press(win, Key.Down);
                report.Add("After Down (into Home): " + Desc());
                Assert.IsType<ListBoxItem>(Keyboard.FocusedElement);
                Assert.Equal(Cursors.None, Mouse.OverrideCursor);

                // Hovering a card in another shelf should move keyboard focus there so D-Pad continues from it.
                var shelves = (win.FindName("HomeRows") as StackPanel)?.Children.OfType<Shelf>().Where(s => s.Visibility == Visibility.Visible).ToList() ?? new List<Shelf>();
                if (shelves.Count >= 2 && (shelves[1].FindName("List") as ListBox)?.ItemContainerGenerator.ContainerFromIndex(0) is ListBoxItem hoverTarget)
                {
                    hoverTarget.IsSelected = true;
                    hoverTarget.Focus();
                    Pump(50);
                    Assert.Same(hoverTarget, Keyboard.FocusedElement);
                }

                var firstItem = Keyboard.FocusedElement;
                Press(win, Key.Down);
                report.Add("After Down1: " + Desc());
                Assert.IsType<ListBoxItem>(Keyboard.FocusedElement);
                Assert.NotSame(firstItem, Keyboard.FocusedElement);

                Press(win, Key.Up);
                report.Add("After Up1: " + Desc());
                Assert.Same(firstItem, Keyboard.FocusedElement);

                // Up from the top shelf reaches the top bar; Up again stays there; Right moves to the next pill; Down drops back into the page.
                Press(win, Key.Up);
                if (Keyboard.FocusedElement is ListBoxItem) Press(win, Key.Up); // if hoverTarget was on shelf 1, one more Up reaches the bar
                Assert.IsType<RadioButton>(Keyboard.FocusedElement);
                var currentPill = Keyboard.FocusedElement;
                Press(win, Key.Up);
                Assert.Same(currentPill, Keyboard.FocusedElement);
                Press(win, Key.Right);
                Assert.NotSame(currentPill, Keyboard.FocusedElement);
                var nextPill = Keyboard.FocusedElement;
                Assert.IsType<RadioButton>(nextPill);
                Press(win, Key.Down);
                Assert.IsType<ListBoxItem>(Keyboard.FocusedElement);

                Press(win, Key.Up);
                report.Add("After Up (to the top bar): " + Desc());
                Assert.IsType<RadioButton>(Keyboard.FocusedElement);

                Press(win, Key.Right);
                report.Add("After Right along the top bar: " + Desc());
                Assert.IsType<RadioButton>(Keyboard.FocusedElement);

                Press(win, Key.Down);
                report.Add("After Down (back into the page): " + Desc());
                Assert.IsType<ListBoxItem>(Keyboard.FocusedElement);

                Press(win, Key.Enter);
                Pump(250);
                report.Add("After Enter (Details): " + Desc());
                Assert.Equal("DPlay", (Keyboard.FocusedElement as FrameworkElement)?.Name);

                Press(win, Key.Down);
                report.Add("After Down from DPlay: " + Desc());
                Assert.Equal("DWatched", (Keyboard.FocusedElement as FrameworkElement)?.Name);
                Press(win, Key.Right);
                Assert.Equal("DFavourite", (Keyboard.FocusedElement as FrameworkElement)?.Name);
                Press(win, Key.Up);
                Assert.Equal("DPlay", (Keyboard.FocusedElement as FrameworkElement)?.Name);

                Press(win, Key.Escape);
                Pump(250);
                report.Add("After Escape (Back to Home): " + Desc());
                Assert.IsType<ListBoxItem>(Keyboard.FocusedElement);

                // Navigate to TV Show ("Show") via the top bar -> TV shows -> Enter -> Down into Episodes
                Press(win, Key.Up); // top bar (Library is current)
                Press(win, Key.Right); // Discover
                Press(win, Key.Right); // Movies
                Press(win, Key.Right); // TV shows
                Press(win, Key.Enter); // Activate TV shows
                Pump(150);
                Assert.IsType<ListBoxItem>(Keyboard.FocusedElement);
                Press(win, Key.Enter); // Details of TV show
                Pump(250);
                Assert.Equal("DPlay", (Keyboard.FocusedElement as FrameworkElement)?.Name);
                Press(win, Key.Down); // DWatched row
                Assert.Equal("DWatched", (Keyboard.FocusedElement as FrameworkElement)?.Name);
                Press(win, Key.Down); // into DSeasons (Season 1)
                Assert.IsType<RadioButton>(Keyboard.FocusedElement);
                var s1 = Keyboard.FocusedElement;
                Press(win, Key.Right); // Season 2
                Assert.IsType<RadioButton>(Keyboard.FocusedElement);
                Assert.NotSame(s1, Keyboard.FocusedElement);
                Press(win, Key.Enter); // select Season 2
                Press(win, Key.Down); // into DEpisodes
                report.Add("After Down in Show Details: " + Desc());
                Assert.IsType<ListBoxItem>(Keyboard.FocusedElement);

                // Navigate to a Movie with Cast -> verify Cast row D-Pad navigation and clamping
                Press(win, Key.Escape); // back to TV shows library
                Pump(150);
                Press(win, Key.Up); // FilterAll
                Press(win, Key.Up); // top bar (TV shows is current)
                Press(win, Key.Left); // Movies
                Press(win, Key.Enter); // Activate Movies
                Pump(150);
                Press(win, Key.Enter); // Details of Movie One
                Pump(250);
                Assert.Equal("DPlay", (Keyboard.FocusedElement as FrameworkElement)?.Name);

                var dCast = Assert.IsType<ListBox>(win.FindName("DCast"));

                // Down from DPlay lands on DWatched, then Down lands directly on the first actor ListBoxItem
                Press(win, Key.Down);
                Assert.Equal("DWatched", (Keyboard.FocusedElement as FrameworkElement)?.Name);
                Press(win, Key.Down);
                var firstActor = Assert.IsType<ListBoxItem>(Keyboard.FocusedElement);
                Assert.Equal(0, dCast.SelectedIndex);

                // Right moves to the second actor
                Press(win, Key.Right);
                var secondActor = Assert.IsType<ListBoxItem>(Keyboard.FocusedElement);
                Assert.NotSame(firstActor, secondActor);
                Assert.Equal(1, dCast.SelectedIndex);

                // Down on the last section (Cast) must stay on the same actor
                Press(win, Key.Down);
                Assert.Same(secondActor, Keyboard.FocusedElement);
                Assert.Equal(1, dCast.SelectedIndex);

                // Left back to first actor, then Escape to Movies library and Up twice to the top bar
                Press(win, Key.Left);
                Assert.Equal(0, dCast.SelectedIndex);
                Press(win, Key.Escape);
                Pump(150);
                Press(win, Key.Up);
                Press(win, Key.Up);
                Assert.IsType<RadioButton>(Keyboard.FocusedElement);

                // Back to Movies Library -> test Library header D-Pad traversal & top clamping
                Assert.Equal("NavMovies", (Keyboard.FocusedElement as FrameworkElement)?.Name);
                Press(win, Key.Enter);
                Pump(150);
                Assert.IsType<ListBoxItem>(Keyboard.FocusedElement);
                Press(win, Key.Up); // into Library header (FilterAll)
                Assert.Equal("FilterAll", (Keyboard.FocusedElement as FrameworkElement)?.Name);
                Press(win, Key.Up); // Up from Library header returns to top bar
                Assert.Equal("NavMovies", (Keyboard.FocusedElement as FrameworkElement)?.Name);
                Press(win, Key.Down); // back into LibGrid
                Assert.IsType<ListBoxItem>(Keyboard.FocusedElement);
                Press(win, Key.Up); // back into Library header (FilterAll)
                Assert.Equal("FilterAll", (Keyboard.FocusedElement as FrameworkElement)?.Name);
                Press(win, Key.Right);
                Assert.Equal("FilterUnwatched", (Keyboard.FocusedElement as FrameworkElement)?.Name);
                Press(win, Key.Right);
                Assert.Equal("FilterProgress", (Keyboard.FocusedElement as FrameworkElement)?.Name);
                Press(win, Key.Right);
                Assert.Equal("SortBox", (Keyboard.FocusedElement as FrameworkElement)?.Name);
                Press(win, Key.Right);
                Assert.Equal("ViewGrid", (Keyboard.FocusedElement as FrameworkElement)?.Name);
                Press(win, Key.Right);
                Assert.Equal("ViewList", (Keyboard.FocusedElement as FrameworkElement)?.Name);
                Press(win, Key.Down); // back into LibGrid
                Assert.IsType<ListBoxItem>(Keyboard.FocusedElement);

                // Folders page -> test CheckBox row, action buttons row, folder row, and Up/Down clamping
                // Folders lives behind the overflow menu now: Up twice to the top bar, Right along it to More, then pick Folders.
                Press(win, Key.Up); // FilterAll
                Press(win, Key.Up); // top bar
                Assert.IsType<RadioButton>(Keyboard.FocusedElement);
                Press(win, Key.Right); // TV shows
                Press(win, Key.Right); // Resume
                Press(win, Key.Right); // Unwatched
                Press(win, Key.Right); // Playlists
                Press(win, Key.Right); // Snapshots
                Press(win, Key.Right); // TDM
                Press(win, Key.Right); // Search
                Press(win, Key.Right); // More
                Assert.Equal("MenuBtn", (Keyboard.FocusedElement as FrameworkElement)?.Name);
                Press(win, Key.Enter); // opens the menu
                Pump(250);
                Assert.True(Keyboard.FocusedElement is ContextMenu or MenuItem);
                string FocusName() => Keyboard.FocusedElement is DependencyObject d ? System.Windows.Automation.AutomationProperties.GetName(d) : "";
                if (Keyboard.FocusedElement is ContextMenu) Press(win, Key.Down); // step into the menu
                for (int i = 0; i < 4 && FocusName() != "Folders"; i++) Press(win, Key.Down);
                Assert.Equal("Folders", FocusName());
                Press(win, Key.Enter);
                Pump(150);
                Assert.Equal("FolderShowMovies", (Keyboard.FocusedElement as FrameworkElement)?.Name);
                Press(win, Key.Up); // Up from top of Folders returns to top bar
                Assert.IsType<RadioButton>(Keyboard.FocusedElement);
                Press(win, Key.Down); // back into Folders
                Assert.Equal("FolderShowMovies", (Keyboard.FocusedElement as FrameworkElement)?.Name);
                Press(win, Key.Right);
                Assert.Equal("FolderShowShows", (Keyboard.FocusedElement as FrameworkElement)?.Name);
                Press(win, Key.Left);
                Assert.Equal("FolderShowMovies", (Keyboard.FocusedElement as FrameworkElement)?.Name);
                Press(win, Key.Down); // Add folder
                Assert.IsType<Button>(Keyboard.FocusedElement);
                var addBtn = Keyboard.FocusedElement;
                Press(win, Key.Right); // Scan now
                Assert.IsType<Button>(Keyboard.FocusedElement);
                Assert.NotSame(addBtn, Keyboard.FocusedElement);
                Press(win, Key.Down); // Folder row buttons
                var rowBtn = Assert.IsType<Button>(Keyboard.FocusedElement);
                Press(win, Key.Down); // clamped at bottom row
                Assert.Same(rowBtn, Keyboard.FocusedElement);
                Press(win, Key.Left); // column 0 (Subtitles)
                Assert.IsType<Button>(Keyboard.FocusedElement);
                Press(win, Key.Up); // Add folder
                Press(win, Key.Up); // FolderShowMovies
                Press(win, Key.Up); // back to top bar
                Assert.IsType<RadioButton>(Keyboard.FocusedElement);

                // Modal ConfirmDialog: inherits keyboard focus ring and navigates Cancel <-> OK with Left/Right
                win.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
                {
                    var dlg = win.OwnedWindows.OfType<ConfirmDialog>().FirstOrDefault();
                    Assert.NotNull(dlg);
                    Assert.True(FocusMode.GetKeyboard(dlg));
                    var okBtn = Assert.IsType<Button>(dlg.FindName("OkBtn"));
                    var cancelBtn = Assert.IsType<Button>(dlg.FindName("CancelBtn"));
                    Assert.Same(okBtn, Keyboard.FocusedElement);

                    okBtn.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(dlg)!, 0, Key.Left) { RoutedEvent = UIElement.PreviewKeyDownEvent });
                    Assert.Same(cancelBtn, Keyboard.FocusedElement);

                    cancelBtn.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(dlg)!, 0, Key.Right) { RoutedEvent = UIElement.PreviewKeyDownEvent });
                    Assert.Same(okBtn, Keyboard.FocusedElement);

                    dlg.DialogResult = false;
                });
                Assert.False(ConfirmDialog.Question(win, "Did you finish it?", "Body", "Mark as watched"));

                // WelcomeWindow: verify all 5 wizard steps construct cleanly with valid resources
                var welcome = new WelcomeWindow(win, () => null);
                welcome.Show();
                Pump(50);
                var nextBtn = Assert.IsType<Button>(welcome.FindName("NextBtn"));
                for (int s = 0; s < 4; s++)
                {
                    nextBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    Pump(30);
                }
                welcome.Close();

                win.Close();
            });
        }
        catch (Exception ex) { throw new Exception(string.Join(" | ", report), ex); }
    }

    [Fact]
    public void HoveringClippedShelfCardDoesNotScrollHorizontally()
    {
        var mediaDir = Path.Combine(_dir, "media");
        for (int i = 3; i <= 14; i++)
            File.WriteAllBytes(Path.Combine(mediaDir, $"Extra Film {i:00} (2024).mkv"), new byte[32]);
        Scanner.ScanAll();

        AppSettings.Set("general.scanOnStart", "false");
        RunSta(() =>
        {

                var win = new MainWindow();
                win.Width = 1000;
                win.Height = 720;
                win.Show();
                Pump(800);

                var shelf = Assert.IsType<Shelf>(win.FindName("ShelfRecent"));
                var lb = Assert.IsType<ListBox>(shelf.FindName("List"));
                lb.UpdateLayout();
                var sv = ScrollForward.FindScroller(lb);
                Assert.NotNull(sv);
                Assert.True(sv!.ScrollableWidth > 0, "Expected shelf to overflow horizontally");
                Assert.Equal(0, sv.HorizontalOffset);

                // Find the first item whose right edge extends past the viewport (the partially visible card).
                ListBoxItem? clipped = null;
                for (int i = 0; i < lb.Items.Count; i++)
                {
                    if (lb.ItemContainerGenerator.ContainerFromIndex(i) is ListBoxItem lbi)
                    {
                        var x = lbi.TransformToAncestor(sv).Transform(new Point(0, 0)).X;
                        if (x < sv.ViewportWidth && x + lbi.ActualWidth > sv.ViewportWidth)
                        {
                            clipped = lbi;
                            break;
                        }
                    }
                }
                clipped ??= lb.ItemContainerGenerator.ContainerFromIndex(Math.Min(5, lb.Items.Count - 1)) as ListBoxItem;
                Assert.NotNull(clipped);

                // Simulate a real mouse hover over that partially clipped poster.
                Mouse.OverrideCursor = null;
                FocusMode.SetKeyboard(win, false);
                var pages = Assert.IsType<Grid>(win.FindName("Pages"));
                var move = new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = UIElement.PreviewMouseMoveEvent, Source = clipped };
                clipped!.RaiseEvent(move);
                Pump(100);

                Assert.Equal(0, sv.HorizontalOffset);
                win.Close();
        });
    }

    [Fact]
    public void HamburgerMenuKeyboardNavigationWorksEndToEnd()
    {
        AppSettings.Set("general.scanOnStart", "false");
        RunSta(() =>
        {

                var win = new MainWindow();
                win.Show();
                Pump(400);

                var menuBtn = Assert.IsType<Button>(win.FindName("MenuBtn"));
                var menu = Assert.IsType<ContextMenu>(menuBtn.ContextMenu);
                FocusMode.SetKeyboard(win, true);
                Keyboard.Focus(menuBtn);
                menuBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Pump(200);
                Assert.True(menu.IsOpen);

                string NameOf(IInputElement? el) => el is DependencyObject d
                    ? (el is FrameworkElement fe && !string.IsNullOrEmpty(fe.Name) ? fe.Name : System.Windows.Automation.AutomationProperties.GetName(d))
                    : "";

                // Helper to send a key directly into the open ContextMenu popup
                void MenuKey(Key k)
                {
                    var src = PresentationSource.FromVisual(menu) ?? PresentationSource.FromVisual(win)!;
                    var tgt = (Keyboard.FocusedElement as UIElement) ?? menu;
                    tgt.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, src, 0, k) { RoutedEvent = UIElement.PreviewKeyDownEvent });
                    Pump(50);
                }

                // 1. Opens directly on first enabled MenuItem ("Rescan folders")
                Assert.Equal("Rescan folders", NameOf(Keyboard.FocusedElement));

                // 2. Down walks to "Shut down" without wrapping
                var seen = new List<string>();
                for (int i = 0; i < 15; i++)
                {
                    seen.Add(NameOf(Keyboard.FocusedElement));
                    MenuKey(Key.Down);
                }
                Assert.Equal("MenuShutdownPc", NameOf(Keyboard.FocusedElement));
                MenuKey(Key.Down);
                Assert.Equal("MenuShutdownPc", NameOf(Keyboard.FocusedElement)); // no wrap!
                Assert.Contains("Quick Setup", seen);
                Assert.Contains("Customise Home", seen);
                Assert.True(seen.IndexOf("Quick Setup") < seen.IndexOf("Customise Home"));
                Assert.DoesNotContain("Restart computer", seen);
                Assert.DoesNotContain("Shut down computer", seen);

                // 3. Up walks back to "Rescan folders", then up to top caption row (MenuMinBtn)
                for (int i = 0; i < 15 && NameOf(Keyboard.FocusedElement) != "Rescan folders"; i++)
                    MenuKey(Key.Up);
                Assert.Equal("Rescan folders", NameOf(Keyboard.FocusedElement));
                MenuKey(Key.Up);
                Assert.Equal("MenuMinBtn", NameOf(Keyboard.FocusedElement));
                MenuKey(Key.Up); // clamped on top row
                Assert.Equal("MenuMinBtn", NameOf(Keyboard.FocusedElement));

                // 4. Right/Left clamped on top caption row
                MenuKey(Key.Left);
                Assert.Equal("MenuMinBtn", NameOf(Keyboard.FocusedElement));
                MenuKey(Key.Right);
                Assert.Equal("MenuFsBtn", NameOf(Keyboard.FocusedElement));
                MenuKey(Key.Right);
                Assert.Equal("MenuCloseBtn", NameOf(Keyboard.FocusedElement));
                MenuKey(Key.Right);
                Assert.Equal("MenuCloseBtn", NameOf(Keyboard.FocusedElement));

                // 5. Down from MenuCloseBtn lands on "Rescan folders"; Up remembers MenuCloseBtn
                MenuKey(Key.Down);
                Assert.Equal("Rescan folders", NameOf(Keyboard.FocusedElement));
                MenuKey(Key.Up);
                Assert.Equal("MenuCloseBtn", NameOf(Keyboard.FocusedElement));

                // 6. Escape closes menu and returns focus to MenuBtn
                MenuKey(Key.Escape);
                Assert.False(menu.IsOpen);
                Assert.Same(menuBtn, Keyboard.FocusedElement);

                win.Close();
        });
    }

    [Fact]
    public void ReturningFromHomeGenreRestoresScrollAndSelectedTile()
    {
        var mediaDir = Path.Combine(_dir, "media");
        var genres = new[] { "Action", "Comedy", "Drama", "Sci-Fi", "Thriller" };
        for (int i = 0; i < genres.Length; i++)
            File.WriteAllBytes(Path.Combine(mediaDir, $"Genre Film {i + 1} (2024).mkv"), new byte[32]);
        Scanner.ScanAll();
        for (int i = 0; i < genres.Length; i++)
        {
            var title = $"Genre Film {i + 1}";
            Db.SetMatch("movie", title, 2024, new Meta("movie", 5000 + i, title, "", null, null, 7.5, 2024));
            Db.SetDetail("movie", 5000 + i, Detail.Empty with { Genres = new[] { genres[i] } });
        }

        AppSettings.Set("general.scanOnStart", "false");
        RunSta(() =>
        {

                var win = new MainWindow();
                win.Width = 1100;
                win.Height = 620;
                win.Show();
                Pump(800);

                var homePage = Assert.IsType<ScrollViewer>(win.FindName("HomePage"));
                var libPage = Assert.IsType<ScrollViewer>(win.FindName("LibraryPage"));
                var genreShelf = Assert.IsType<Shelf>(win.FindName("ShelfFilmGenres"));
                var genreList = Assert.IsType<ListBox>(genreShelf.FindName("List"));
                Assert.Equal(Visibility.Visible, genreShelf.Visibility);

                // Focus the 3rd genre card (index 2) and scroll Home down to it.
                genreShelf.BringIntoView();
                homePage.UpdateLayout();
                var lbi = Assert.IsType<ListBoxItem>(genreList.ItemContainerGenerator.ContainerFromIndex(2));
                lbi.IsSelected = true;
                lbi.Focus();
                Pump(100);
                var savedOffset = homePage.VerticalOffset;
                Assert.True(savedOffset > 10, $"Expected HomePage to be scrolled down, got {savedOffset}");

                // Press Enter to open the genre page.
                Press(win, Key.Enter);
                Pump(250);
                Assert.Equal(Visibility.Visible, libPage.Visibility);
                Assert.Equal(Visibility.Collapsed, homePage.Visibility);

                // Press Escape to go back to Home.
                Press(win, Key.Escape);
                Pump(300);

                Assert.Equal(Visibility.Visible, homePage.Visibility);
                Assert.True(Math.Abs(homePage.VerticalOffset - savedOffset) < 2.0, $"Expected scroll ~{savedOffset}, got {homePage.VerticalOffset}");
                Assert.Same(lbi, Keyboard.FocusedElement);
                Assert.Equal(2, genreList.SelectedIndex);
                Assert.True(FocusMode.GetKeyboard(win));

                // Open the same genre again and test BrowserBack (air-mouse Back).
                Press(win, Key.Enter);
                Pump(250);
                Assert.Equal(Visibility.Visible, libPage.Visibility);
                Press(win, Key.BrowserBack);
                Pump(300);

                Assert.Equal(Visibility.Visible, homePage.Visibility);
                Assert.True(Math.Abs(homePage.VerticalOffset - savedOffset) < 2.0, $"Expected scroll ~{savedOffset} after BrowserBack, got {homePage.VerticalOffset}");
                Assert.Same(lbi, Keyboard.FocusedElement);

                win.Close();
        });
    }

    [Fact]
    public void ReturningFromCastPersonRestoresDetailsScrollAndActorFocus()
    {
        AppSettings.Set("general.scanOnStart", "false");
        AppSettings.Set("interface.startFullscreen", "false");
        RunSta(() =>
        {
            var win = new MainWindow();
            win.Width = 1100;
            win.Height = 460;
            win.Show();
            Pump(400);

            var detailsPage = Assert.IsType<ScrollViewer>(win.FindName("DetailsPage"));
            var libPage = Assert.IsType<ScrollViewer>(win.FindName("LibraryPage"));
            var homePage = Assert.IsType<ScrollViewer>(win.FindName("HomePage"));
            var dCast = Assert.IsType<ListBox>(win.FindName("DCast"));

            // Open Movies -> Movie One -> Details
            Press(win, Key.Left); // top bar (NavHome / Library)
            Press(win, Key.Right); // NavDiscover
            Press(win, Key.Right); // NavMovies
            Press(win, Key.Enter); // Activate Movies
            Pump(200);
            Assert.Equal(Visibility.Visible, libPage.Visibility);
            Press(win, Key.Enter); // Details of first movie
            Pump(250);
            Assert.Equal(Visibility.Visible, detailsPage.Visibility);

            // Scroll DetailsPage down to DCast and focus the 2nd actor (index 1).
            dCast.BringIntoView();
            detailsPage.UpdateLayout();
            var actor2 = Assert.IsType<ListBoxItem>(dCast.ItemContainerGenerator.ContainerFromIndex(1));
            actor2.IsSelected = true;
            actor2.Focus();
            Pump(100);
            var savedY = detailsPage.VerticalOffset;
            Assert.True(savedY > 10, $"Expected DetailsPage to be scrolled down, got {savedY}");

            // Open the actor's filmography.
            Press(win, Key.Enter);
            Pump(250);
            Assert.Equal(Visibility.Visible, libPage.Visibility);
            Assert.Equal(Visibility.Collapsed, detailsPage.Visibility);
            Assert.Equal(Visibility.Collapsed, homePage.Visibility);

            // Press Escape -> must return to DetailsPage at savedY with focus on Actor Two!
            Press(win, Key.Escape);
            Pump(300);
            Assert.Equal(Visibility.Visible, detailsPage.Visibility);
            Assert.True(Math.Abs(detailsPage.VerticalOffset - savedY) < 2.0, $"Expected scroll ~{savedY}, got {detailsPage.VerticalOffset}");
            Assert.Same(actor2, Keyboard.FocusedElement);
            Assert.Equal(1, dCast.SelectedIndex);
            Assert.True(FocusMode.GetKeyboard(win));

            // Open actor again and test BrowserBack.
            Press(win, Key.Enter);
            Pump(250);
            Assert.Equal(Visibility.Visible, libPage.Visibility);
            Press(win, Key.BrowserBack);
            Pump(300);
            Assert.Equal(Visibility.Visible, detailsPage.Visibility);
            Assert.True(Math.Abs(detailsPage.VerticalOffset - savedY) < 2.0, $"Expected scroll ~{savedY} after BrowserBack, got {detailsPage.VerticalOffset}");
            Assert.Same(actor2, Keyboard.FocusedElement);

            // Pressing Escape once more from Details returns to Movies library (not Home!).
            Press(win, Key.Escape);
            Pump(250);
            Assert.Equal(Visibility.Visible, libPage.Visibility);
            Assert.Equal(Visibility.Collapsed, homePage.Visibility);

            win.Close();
        });
    }

    [Fact]
    public void FloatingToastAdaptsToThemesAndStaysTopLeft()
    {
        RunSta(() =>
        {
            FloatingToast.CloseCurrent();
            Lumina.Themes.ThemeManager.Apply("dark");
            FloatingToast.ShowMessage("Voice: Nova Play", 1500);
            Pump(220);

            var toast = Application.Current.Windows.OfType<FloatingToast>().SingleOrDefault();
            Assert.NotNull(toast);
            Assert.True(toast!.IsVisible);
            Assert.False(toast.ShowActivated);
            Assert.False(toast.Focusable);
            Assert.False(toast.IsHitTestVisible);
            var card = Assert.IsType<Border>(toast.Content);
            var darkBg = Assert.IsType<System.Windows.Media.SolidColorBrush>(card.Background).Color;

            // Switching to Light and Neon Aurora updates the visible toast live
            Lumina.Themes.ThemeManager.Apply("light");
            Pump(60);
            var lightBg = Assert.IsType<System.Windows.Media.SolidColorBrush>(card.Background).Color;
            Assert.NotEqual(darkBg, lightBg);

            Lumina.Themes.ThemeManager.Apply("aurora");
            Pump(60);
            var auroraBg = Assert.IsType<System.Windows.Media.SolidColorBrush>(card.Background).Color;
            Assert.NotEqual(lightBg, auroraBg);

            // Listening and Error states work cleanly
            FloatingToast.ShowMessage("Listening...", 1200, kind: FloatingToast.ToastKind.Listening);
            Pump(60);
            FloatingToast.ShowMessage("No microphone found", 1200, kind: FloatingToast.ToastKind.Error);
            Pump(60);

            // Top-left anchored near edge without overlapping bottom subtitle area
            Assert.InRange(toast.Top, SystemParameters.WorkArea.Top - 20, SystemParameters.WorkArea.Top + 120);
            Assert.InRange(toast.Left, SystemParameters.WorkArea.Left - 20, SystemParameters.WorkArea.Left + 120);

            FloatingToast.CloseCurrent();
            Lumina.Themes.ThemeManager.Apply("dark");
        });
    }

    [Fact]
    public void KeyboardArrowNavigationKeepsFocusedCardsFullyInView()
    {
        var trace = new List<string>();
        try
        {
            RunSta(() =>
            {
                Config.Save(new Dictionary<string, string>
                {
                    ["general.tour"] = "false",
                    ["general.scanOnStart"] = "false",
                    ["updates.onStart"] = "false",
                    ["privacy.fetchArtwork"] = "false",
                    ["interface.startFullscreen"] = "false",
                });
                var mediaDir = Path.Combine(_dir, "media");
                for (int i = 1; i <= 24; i++)
                {
                    File.WriteAllBytes(Path.Combine(mediaDir, $"Film {i:00} (2024).mkv"), new byte[32]);
                    if (i <= 6) File.WriteAllBytes(Path.Combine(mediaDir, $"Series {i:00} S01E01.mkv"), new byte[32]);
                }
                Scanner.ScanAll();
                for (int i = 1; i <= 24; i++)
                {
                    Db.SetMatch("movie", $"Film {i:00}", 2024, new Meta("movie", 5000 + i, $"Film {i:00}", "", null, null, 7.5, 2024));
                    Db.SetDetail("movie", 5000 + i, Detail.Empty with { Genres = new[] { "Action", "Drama", "Sci-Fi", "Thriller" } });
                }
                for (int i = 1; i <= 6; i++)
                {
                    Db.SetMatch("tv", $"Series {i:00}", null, new Meta("tv", 6000 + i, $"Series {i:00}", "", null, null, 8.0, 2024));
                    Db.SetDetail("tv", 6000 + i, Detail.Empty with { Genres = new[] { "Thriller", "Mystery", "Crime" } });
                }

                var win = new MainWindow { Width = 1280, Height = 760 };
                win.Show();
                Pump(250);

                var homePage = (ScrollViewer)win.FindName("HomePage");
                var libPage = (ScrollViewer)win.FindName("LibraryPage");
                var libGrid = (ListBox)win.FindName("LibGrid");
                var navMovies = (RadioButton)win.FindName("NavMovies");

                void CheckFocused(string step, ScrollViewer scroller)
                {
                    WaitScroll(scroller, horizontal: false);
                    if (Keyboard.FocusedElement is not ListBoxItem lbi) { trace.Add($"{step}: not LBI ({Keyboard.FocusedElement?.GetType().Name})"); return; }
                    // Account for 1.04x CardRoot scale (~8px visual overhang around layout box)
                    var topLeft = lbi.TranslatePoint(new Point(0, -8), scroller);
                    var botRight = lbi.TranslatePoint(new Point(lbi.ActualWidth, lbi.ActualHeight + 8), scroller);
                    trace.Add($"{step}: y=[{topLeft.Y:0.0}..{botRight.Y:0.0}] vp=[0..{scroller.ViewportHeight:0.0}] off={scroller.VerticalOffset:0.0}/{scroller.ScrollableHeight:0.0}");
                    Assert.True(topLeft.Y >= -1.0, $"{step} clipped at top: {topLeft.Y:0.0} (scroll={scroller.VerticalOffset:0.0})");
                    Assert.True(botRight.Y <= scroller.ViewportHeight + 1.0, $"{step} clipped at bottom: {botRight.Y:0.0} > vp {scroller.ViewportHeight:0.0} (scroll={scroller.VerticalOffset:0.0})");
                    DependencyObject? cur = lbi;
                    while (cur != null && cur is not Shelf) cur = System.Windows.Media.VisualTreeHelper.GetParent(cur);
                    if (cur is Shelf shelf)
                    {
                        var shelfTop = shelf.TranslatePoint(new Point(0, 0), scroller).Y;
                        Assert.True(shelfTop >= -1.0, $"{step} shelf '{shelf.Title}' heading clipped at top: {shelfTop:0.0}");
                    }
                }

                // Enter HomePage first shelf and walk Down across all shelves
                Press(win, Key.Down);
                CheckFocused("Home Down #1", homePage);
                var firstShelf = ((StackPanel)win.FindName("HomeRows")).Children.OfType<Shelf>().First(s => s.IsVisible);
                var firstShelfSv = ScrollForward.FindScroller(firstShelf.FindName("List") as DependencyObject ?? firstShelf);
                Assert.NotNull(firstShelfSv);
                Assert.Equal(0.0, firstShelfSv!.HorizontalOffset, 1.0);
                // Pressing Right stays smoothly near the start, then scrolls horizontally without jumping straight to the end
                Press(win, Key.Right);
                Assert.Equal(0.0, firstShelfSv.HorizontalOffset, 1.0);
                for (int i = 0; i < 6; i++) Press(win, Key.Right);
                WaitScroll(firstShelfSv, horizontal: true);
                Assert.True(firstShelfSv.HorizontalOffset > 0 && firstShelfSv.HorizontalOffset < firstShelfSv.ScrollableWidth,
                    $"Expected partial horizontal scroll, got {firstShelfSv.HorizontalOffset}/{firstShelfSv.ScrollableWidth}");
                for (int i = 0; i < 7; i++) Press(win, Key.Left);
                WaitScroll(firstShelfSv, horizontal: true);
                Assert.Equal(0.0, firstShelfSv.HorizontalOffset, 1.0);
                // After keyboard navigation (hidden cursor / pointer over top bar), a two-finger horizontal swipe (WM_MOUSEHWHEEL) still scrolls the focused shelf.
                var hWnd = new System.Windows.Interop.WindowInteropHelper(win).Handle;
                int sx = (int)(win.Left + 20), sy = (int)(win.Top + 10);
                SendMessage(hWnd, 0x020E, (IntPtr)(120 << 16), (IntPtr)((sy << 16) | (sx & 0xFFFF)));
                Pump(250);
                Assert.True(firstShelfSv.HorizontalOffset > 0, "Expected horizontal touchpad swipe (WM_MOUSEHWHEEL) after keyboard use to scroll the focused shelf");
                firstShelfSv.ScrollToHorizontalOffset(0);
                Pump(50);
                for (int i = 2; i <= 8; i++)
                {
                    Press(win, Key.Down);
                    CheckFocused($"Home Down #{i}", homePage);
                }
                for (int i = 1; i <= 7; i++)
                {
                    Press(win, Key.Up);
                    CheckFocused($"Home Up #{i}", homePage);
                }

                // Switch to Movies and walk Down then Up through LibGrid rows
                navMovies.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Pump(150);
                // Move from top bar -> FilterAll -> LibGrid row 0
                Press(win, Key.Down);
                Press(win, Key.Down);
                for (int i = 0; i < 6; i++)
                {
                    CheckFocused($"Movies Down row {i}", libPage);
                    Press(win, Key.Down);
                }
                for (int i = 0; i < 5; i++)
                {
                    Press(win, Key.Up);
                    CheckFocused($"Movies Up step {i}", libPage);
                }

                win.Close();
            });
        }
        catch (Exception ex)
        {
            throw new Exception(string.Join("\n", trace), ex);
        }
    }

    [Fact]
    public void HomeBillboardDisplaysSlidesAndSupportsDpadNavigation()
    {
        RunSta(() =>
        {
            Config.Save(new Dictionary<string, string>
            {
                ["general.tour"] = "false",
                ["general.scanOnStart"] = "false",
                ["updates.onStart"] = "false",
                ["privacy.fetchArtwork"] = "false",
                ["interface.startFullscreen"] = "false",
            });

            var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+ip1sAAAAASUVORK5CYII=");
            foreach (var name in new[] { "/bb1.png", "/bb2.png", "/bb1logo.png" })
            {
                var fp = Db.ArtPath(name);
                Directory.CreateDirectory(Path.GetDirectoryName(fp)!);
                File.WriteAllBytes(fp, png);
            }

            Db.SetMatch("movie", "Movie One", 2024, new Meta("movie", 999, "Movie One", "An epic adventure across uncharted worlds.", null, "/bb1.png", 8.4, 2024));
            Db.SetDetail("movie", 999, Detail.Empty with { Runtime = 173, Logo = "/bb1logo.png", Genres = new[] { "Action", "Adventure", "Drama" } });
            Db.SetRatings("movie", 999, new Ratings("8.4", "92%"));

            Db.SetMatch("movie", "Movie Two", 2023, new Meta("movie", 998, "Movie Two", "A quiet mystery in winter.", null, "/bb2.png", 7.8, 2023));
            Db.SetDetail("movie", 998, Detail.Empty with { Runtime = 112, Genres = new[] { "Mystery", "Drama" } });

            var win = new MainWindow { Width = 1280, Height = 760 };
            win.Show();
            Pump(250);

            var billboard = Assert.IsType<HeroBillboard>(win.FindName("Billboard"));
            var homePage = (ScrollViewer)win.FindName("HomePage");
            var navHome = (RadioButton)win.FindName("NavHome");
            var detailsPage = (ScrollViewer)win.FindName("DetailsPage");
            var dotsPanel = Assert.IsType<StackPanel>(billboard.FindName("DotsPanel"));

            Assert.Equal(Visibility.Visible, billboard.Visibility);
            Assert.Equal(2, billboard.SlideCount);
            Assert.Equal(0, billboard.CurrentIndex);
            Assert.Equal(0.0, homePage.Margin.Top);

            // Verify active slide dot has a colored fill that actually animates forward
            if (SystemParameters.ClientAreaAnimation)
            {
                var dot0 = Assert.IsType<Border>(dotsPanel.Children[0]);
                var fill0 = Assert.IsType<Border>(dot0.Child);
                Assert.Equal(Visibility.Visible, fill0.Visibility);
                var tt0 = Assert.IsType<System.Windows.Media.TranslateTransform>(fill0.RenderTransform);
                Assert.True(tt0.X > -56.0, $"Expected active dot loading progress to advance from -56, got {tt0.X}");
            }

            // Down from header lands on Billboard Play button and applies the Details Play gradient style
            Press(win, Key.Down);
            Assert.Same(billboard.PrimaryButton, Keyboard.FocusedElement);
            var playRoot = Assert.IsType<Border>(billboard.PrimaryButton.Template.FindName("Root", billboard.PrimaryButton));
            Assert.Same(Application.Current.FindResource("Lumina.Brush.PlayGradient"), playRoot.Background);
            Assert.Same(Application.Current.FindResource("Lumina.Brush.OnPlay"), billboard.PrimaryButton.Foreground);

            // Right moves to More Info (which also takes the Details Play gradient), Right again clamps cleanly; Left goes back to Play
            Press(win, Key.Right);
            Assert.Same(billboard.SecondaryButton, Keyboard.FocusedElement);
            var infoRoot = Assert.IsType<Border>(billboard.SecondaryButton.Template.FindName("Root", billboard.SecondaryButton));
            Assert.Same(Application.Current.FindResource("Lumina.Brush.PlayGradient"), infoRoot.Background);
            Assert.Same(Application.Current.FindResource("Lumina.Brush.OnPlay"), billboard.SecondaryButton.Foreground);
            Press(win, Key.Right);
            Assert.Same(billboard.SecondaryButton, Keyboard.FocusedElement);
            Press(win, Key.Left);
            Assert.Same(billboard.PrimaryButton, Keyboard.FocusedElement);

            // Down drops into the first shelf below Billboard; Up returns to Billboard Play smoothly to scroll 0
            Press(win, Key.Down);
            WaitScroll(homePage, horizontal: false);
            Assert.IsType<ListBoxItem>(Keyboard.FocusedElement);
            Press(win, Key.Up);
            WaitScroll(homePage, horizontal: false);
            Assert.Same(billboard.PrimaryButton, Keyboard.FocusedElement);
            Assert.Equal(0.0, homePage.VerticalOffset);

            // Up from Billboard returns to top header
            Press(win, Key.Up);
            Assert.Same(navHome, Keyboard.FocusedElement);

            // Slide switching and More Info -> Details -> Escape return
            billboard.JumpTo(1);
            Pump(450);
            Assert.Equal(1, billboard.CurrentIndex);

            Press(win, Key.Down);
            Press(win, Key.Right);
            Assert.Same(billboard.SecondaryButton, Keyboard.FocusedElement);
            billboard.SecondaryButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Pump(250);
            Assert.Equal(Visibility.Visible, detailsPage.Visibility);

            Press(win, Key.Escape);
            Pump(250);
            Assert.Equal(Visibility.Visible, homePage.Visibility);
            Assert.Same(billboard.SecondaryButton, Keyboard.FocusedElement);

            // Switching across Dark / Light / Neon Aurora keeps Billboard healthy
            Lumina.Themes.ThemeManager.Apply("light");
            Pump(60);
            Lumina.Themes.ThemeManager.Apply("aurora");
            Pump(60);
            Lumina.Themes.ThemeManager.Apply("dark");
            Pump(60);

            win.Close();
        });
    }

    [Fact]
    public void LowResBackdropUpgradesOnceWithoutFileLockAndSecondCheckSkips()
    {
        RunSta(() =>
        {
            static void SavePng(string path, int w, int h)
            {
                var bmp = System.Windows.Media.Imaging.BitmapSource.Create(w, h, 96, 96,
                    System.Windows.Media.PixelFormats.Bgra32, null, new byte[w * h * 4], w * 4);
                var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                using var fs = File.Create(path);
                enc.Save(fs);
            }

            var fp780 = Path.Combine(_dir, "bd780.png");
            var fp1000 = Path.Combine(_dir, "bd1000.png");
            var fp1920 = Path.Combine(_dir, "bd1920.png");
            SavePng(fp780, 780, 439);
            SavePng(fp1000, 1000, 562);
            SavePng(fp1920, 1920, 1080);

            Assert.True(Tmdb.IsLowResBackdrop(fp780));
            Assert.False(Tmdb.IsLowResBackdrop(fp1000));
            Assert.False(Tmdb.IsLowResBackdrop(fp1920));

            // Loading via Conv.SharedImage keeps ZERO OS file lock so replacing the file with 1920px HD succeeds immediately.
            var loaded = Assert.IsType<System.Windows.Media.Imaging.BitmapImage>(
                Conv.SharedImage.Convert(fp780, typeof(System.Windows.Media.ImageSource), "640", System.Globalization.CultureInfo.InvariantCulture));
            Assert.Equal(640, loaded.PixelWidth);

            var replacement = Path.Combine(_dir, "bd_new.png");
            SavePng(replacement, 1920, 1080);
            File.Move(replacement, fp780, overwrite: true);

            Assert.False(Tmdb.IsLowResBackdrop(fp780));
        });
    }

    [Fact]
    public void CollapsibleSearchExpandsWithKeyboardAndCollapsesOnClose()
    {
        RunSta(() =>
        {
            Config.Save(new Dictionary<string, string>
            {
                ["general.tour"] = "false",
                ["general.scanOnStart"] = "false",
                ["updates.onStart"] = "false",
                ["privacy.fetchArtwork"] = "false",
                ["interface.startFullscreen"] = "false",
            });

            var win = new MainWindow { Width = 1320, Height = 760 };
            win.Show();
            Pump(200);

            var searchField = (Grid)win.FindName("SearchField");
            var searchInputWrap = (Grid)win.FindName("SearchInputWrap");
            var searchBox = (TextBox)win.FindName("SearchBox");
            var menuBtn = (Button)win.FindName("MenuBtn");
            var keyPadHost = (Border)win.FindName("KeyPadHost");
            var libGrid = (ListBox)win.FindName("LibGrid");

            // Collapsed at startup: only the 38px magnifying-glass icon shows
            Assert.Equal(38.0, searchField.Width, 0.5);
            Assert.Equal(0.0, searchInputWrap.Opacity, 0.05);
            Assert.Equal(Visibility.Collapsed, keyPadHost.Visibility);

            // Walking right along top bar (9 nav pills: Library..TDM) reaches SearchBox (still collapsed) and continues smoothly to MenuBtn
            for (int i = 0; i < 9; i++) Press(win, Key.Right);
            Assert.Same(searchBox, Keyboard.FocusedElement);
            Assert.Equal(38.0, searchField.Width, 0.5);

            Press(win, Key.Right);
            Assert.Same(menuBtn, Keyboard.FocusedElement);
            Press(win, Key.Left);
            Assert.Same(searchBox, Keyboard.FocusedElement);

            // Pressing Enter expands the search box beside the icon and opens the on-screen keyboard
            Press(win, Key.Enter);
            Pump(320);
            Assert.Equal(win.ActualWidth >= 1260 ? 260.0 : 210.0, searchField.Width, 0.5);
            Assert.Equal(1.0, searchInputWrap.Opacity, 0.05);
            Assert.Equal(Visibility.Visible, keyPadHost.Visibility);

            // Typing shows the query in SearchBox and renders results
            searchBox.Text = "Movie";
            Pump(150);
            Assert.True(libGrid.Items.Count >= 1);

            // Closing the keyboard collapses SearchField back to 38px while keeping search results and moving focus to first poster
            Press(win, Key.Escape);
            Pump(300);
            Assert.Equal(Visibility.Collapsed, keyPadHost.Visibility);
            Assert.Equal(38.0, searchField.Width, 0.5);
            Assert.Equal(0.0, searchInputWrap.Opacity, 0.05);
            Assert.IsType<ListBoxItem>(Keyboard.FocusedElement);

            // Returning to TopBar with existing query lets Left/Right traverse past the collapsed search icon without caret trapping
            Press(win, Key.Escape);
            Pump(100);
            menuBtn.Focus();
            Press(win, Key.Left);
            Assert.Same(searchBox, Keyboard.FocusedElement);
            Press(win, Key.Left);
            Assert.NotSame(searchBox, Keyboard.FocusedElement);

            win.Close();
        });
    }

    [Fact]
    public void TrailerVoiceCommandsAndContextMenuPreservePageScrollAndFocus()
    {
        var oldNoWeb = Environment.GetEnvironmentVariable("LUMINA_TRAILER_NO_WEBVIEW");
        Environment.SetEnvironmentVariable("LUMINA_TRAILER_NO_WEBVIEW", "1");
        try
        {
            RunSta(() =>
            {
                Config.Save(new Dictionary<string, string>
                {
                    ["general.tour"] = "false",
                    ["general.scanOnStart"] = "false",
                    ["updates.onStart"] = "false",
                    ["privacy.fetchArtwork"] = "false",
                    ["interface.startFullscreen"] = "false",
                });

                Db.SetTrailerKey("movie", 998L, "dQw4w9WgXcQ");

                Assert.Contains(Lumina.Voice.VoiceCommands.AppActions, a => a.Id == "watch-trailer" && a.DefaultPhrase == "Show Trailer");
                Assert.Contains(Lumina.Voice.VoiceCommands.AppActions, a => a.Id == "close-trailer");

                var win = new MainWindow { Width = 1280, Height = 720 };
                win.Show();
                Pump(200);

                // Navigate to Movies page and focus second movie poster ("Movie Two", TmdbId 998)
                var navMovies = (RadioButton)win.FindName("NavMovies");
                navMovies.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Pump(180);

                var libGrid = (ListBox)win.FindName("LibGrid");
                var targetItem = (ListBoxItem?)libGrid.ItemContainerGenerator.ContainerFromIndex(1);
                if (targetItem == null)
                {
                    targetItem = (ListBoxItem)libGrid.ItemContainerGenerator.ContainerFromIndex(0);
                }
                Assert.NotNull(targetItem);
                var entry = Assert.IsType<LibraryEntry>(targetItem!.DataContext);
                Db.SetTrailerKey(entry.Kind, entry.TmdbId, "abc123XYZ");
                targetItem.Focus();
                Keyboard.Focus(targetItem);
                Pump(60);

                // Verify poster right-click menu puts "Watch Trailer" first
                var showMenu = typeof(MainWindow).GetMethod("ShowItemMenu",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
                showMenu.Invoke(win, new object[] { entry, targetItem, true });
                Pump(60);
                var openMenus = PresentationSource.CurrentSources.OfType<System.Windows.Interop.HwndSource>()
                    .Where(s => s.Dispatcher == System.Windows.Threading.Dispatcher.CurrentDispatcher)
                    .Select(s => s.RootVisual)
                    .OfType<FrameworkElement>()
                    .Select(r => FindVisual<ContextMenu>(r))
                    .Where(m => m != null && m.IsOpen)
                    .ToList();
                var ctx = openMenus.FirstOrDefault();
                Assert.NotNull(ctx);
                var headers = ctx!.Items.OfType<object>()
                    .Select(x => x is Separator ? "---" : (x as MenuItem)?.Header?.ToString() ?? "")
                    .ToList();
                Assert.Equal("Watch Trailer", headers[0]);
                Assert.Equal(entry.IsShow ? "Find subtitles for all episodes..." : "Find subtitles...", headers[1]);
                Assert.Equal("Play with", headers[2]);
                Assert.Equal("Refresh info", headers[3]);
                Assert.Equal("Show in Explorer", headers[4]);
                Assert.Equal(entry.PlayLabel, headers[5]);
                Assert.Equal("---", headers[6]);
                Assert.Equal("Hide from library...", headers[^1]);
                ctx.IsOpen = false;
                Pump(60);

                // Also verify MediaItem (details ... menu) order
                showMenu.Invoke(win, new object[] { entry.Next, targetItem, true });
                Pump(60);
                var epMenu = PresentationSource.CurrentSources.OfType<System.Windows.Interop.HwndSource>()
                    .Where(s => s.Dispatcher == System.Windows.Threading.Dispatcher.CurrentDispatcher)
                    .Select(s => s.RootVisual)
                    .OfType<FrameworkElement>()
                    .Select(r => FindVisual<ContextMenu>(r))
                    .FirstOrDefault(m => m != null && m.IsOpen);
                Assert.NotNull(epMenu);
                var epHeaders = epMenu!.Items.OfType<object>()
                    .Select(x => x is Separator ? "---" : (x as MenuItem)?.Header?.ToString() ?? "")
                    .ToList();
                Assert.Equal("Watch Trailer", epHeaders[0]);
                Assert.Equal("Find subtitles", epHeaders[1]);
                Assert.Equal("Play with", epHeaders[2]);
                Assert.Equal("Refresh info", epHeaders[3]);
                Assert.Equal("Show in Explorer", epHeaders[4]);
                Assert.Equal(entry.Next.PlayText, epHeaders[5]);
                Assert.Equal("---", epHeaders[6]);
                Assert.Equal("Hide from library...", epHeaders[^1]);
                epMenu.IsOpen = false;
                Pump(60);
                targetItem.IsSelected = true;
                targetItem.Focus();
                Keyboard.Focus(targetItem);
                Pump(40);

                var trailerHost = (Border)win.FindName("TrailerHost");
                Assert.Equal(Visibility.Collapsed, trailerHost.Visibility);

                // Invoke voice command "watch-trailer": while preloading, spinner sits inside the poster (no separate fullscreen loading page)
                var execVoice = typeof(MainWindow).GetMethod("ExecuteAppVoiceCommandAsync",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
                var watchCmd = new Lumina.Voice.VoiceCommand("Show Trailer", Lumina.Voice.VoiceActionKind.App, "watch-trailer");
                execVoice.Invoke(win, new object[] { watchCmd });

                Assert.True(TrailerLoading.GetIsActive(targetItem));
                Assert.NotEqual(ResizeMode.NoResize, win.ResizeMode);
                Assert.True(trailerHost.Margin.Left < -1000);

                // Once video playback starts, in-poster spinner clears and trailer promotes seamlessly to fullscreen
                Pump(260);
                Assert.False(TrailerLoading.GetIsActive(targetItem));
                Assert.Equal(Visibility.Visible, trailerHost.Visibility);
                Assert.Equal(0, trailerHost.Margin.Left);
                Assert.Equal(ResizeMode.NoResize, win.ResizeMode);

                // Invoke voice command "close-trailer" and assert exact return to Movies + exact focused poster
                var closeCmd = new Lumina.Voice.VoiceCommand("Close Trailer", Lumina.Voice.VoiceActionKind.App, "close-trailer");
                execVoice.Invoke(win, new object[] { closeCmd });
                Pump(180);

                Assert.Equal(Visibility.Collapsed, trailerHost.Visibility);
                Assert.True(navMovies.IsChecked == true);
                Assert.Same(targetItem, Keyboard.FocusedElement);

                win.Close();
            });
        }
        finally
        {
            Environment.SetEnvironmentVariable("LUMINA_TRAILER_NO_WEBVIEW", oldNoWeb);
        }
    }

    [Fact]
    public void QuietRescanHidesStatusBarWhenNothingChangedAndMatchesSubtitleBar()
    {
        RunSta(() =>
        {
            Config.Save(new Dictionary<string, string>
            {
                ["general.tour"] = "false",
                ["general.scanOnStart"] = "false",
                ["updates.onStart"] = "false",
                ["privacy.fetchArtwork"] = "false",
                ["interface.startFullscreen"] = "false",
            });
            var win = new MainWindow { Width = 1280, Height = 720 };
            win.Show();
            Pump(120);

            var status = (TextBlock)win.FindName("Status");
            var statusBar = (Border)win.FindName("StatusBar");
            var scanBar = (Grid)win.FindName("ScanBar");
            var rescan = typeof(MainWindow).GetMethod("Rescan",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;

            // Quiet startup rescan with no roots/changes never shows the bottom bar
            var tQuiet = (Task)rescan.Invoke(win, new object[] { false, true })!;
            Pump(40);
            Assert.Equal("", status.Text);
            Assert.Equal(Visibility.Collapsed, statusBar.Visibility);
            Assert.Equal(Visibility.Collapsed, scanBar.Visibility);
            while (!tQuiet.IsCompleted) Pump(30);
            Assert.Equal("", status.Text);
            Assert.Equal(Visibility.Collapsed, statusBar.Visibility);

            // Manual rescan also keeps the bottom StatusBar collapsed and reports "No changes found" via app-only FloatingToast
            FloatingToast.CloseCurrent();
            var tManual = (Task)rescan.Invoke(win, new object[] { false, false })!;
            Pump(20);
            Assert.Equal(Visibility.Collapsed, scanBar.Visibility);
            while (!tManual.IsCompleted) Pump(30);
            Assert.Equal("", status.Text);
            Assert.Equal(Visibility.Collapsed, statusBar.Visibility);
            var manualToast = Application.Current.Windows.OfType<FloatingToast>().SingleOrDefault();
            if (manualToast != null && manualToast.IsVisible)
                Assert.True(manualToast.Top + 12 >= win.Top + 64);

            // App-only toast never appears while the main window is minimized
            var showApp = typeof(MainWindow).GetMethod("ShowAppToast",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
            win.WindowState = WindowState.Minimized;
            Pump(40);
            showApp.Invoke(win, new object?[] { "Scanning folders", 2000, null });
            Pump(40);
            var afterMin = Application.Current.Windows.OfType<FloatingToast>().SingleOrDefault();
            Assert.True(afterMin == null || !afterMin.IsVisible);
            win.WindowState = WindowState.Normal;
            Pump(60);

            // ScanResult tracks added, updated, and removed separately
            Assert.Equal("2 added", new Lumina.Library.Db.ScanResult(2, 0, 0).Summary);
            Assert.Equal("1 removed", new Lumina.Library.Db.ScanResult(0, 0, 1).Summary);
            Assert.Equal("2 added, 1 updated, 3 removed", new Lumina.Library.Db.ScanResult(2, 1, 3).Summary);

            // Unified toast replaces AppToast and renders top-left below the 64px header (not over logo/subtitles)
            Assert.Null(win.FindName("AppToast"));
            FloatingToast.CloseCurrent();
            var showGlobal = typeof(MainWindow).GetMethod("ShowGlobalToast",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
            showGlobal.Invoke(win, new object?[] { "No changes found", 1500, null });
            Pump(120);
            var unified = Application.Current.Windows.OfType<FloatingToast>().SingleOrDefault();
            Assert.NotNull(unified);
            Assert.True(unified!.IsVisible);
            Assert.True(unified.Top + 12 >= win.Top + 64, $"Expected toast below 64px header: toastTop={unified.Top}, winTop={win.Top}");
            Assert.True(unified.Left < win.Left + 120, $"Expected toast on left side: toastLeft={unified.Left}, winLeft={win.Left}");
            FloatingToast.CloseCurrent();

            win.Close();
            Pump(100);
        });
    }

    [Fact]
    public void VoiceSettingsPageShowsValuesHasNoRunButtonsAndDimsPttInAlwaysListeningMode()
    {
        RunSta(() =>
        {
            Config.Save(new Dictionary<string, string>
            {
                ["general.tour"] = "false",
                ["general.scanOnStart"] = "false",
                ["updates.onStart"] = "false",
                ["privacy.fetchArtwork"] = "false",
                ["interface.startFullscreen"] = "false",
                ["voice.mode"] = "ptt",
                ["voice.pttKey"] = "v",
            });
            var prevCat = Environment.GetEnvironmentVariable("LUMINA_CATEGORY");
            Environment.SetEnvironmentVariable("LUMINA_CATEGORY", "voice");
            try
            {
                var view = new Lumina.Settings.SettingsView();
                var host = new Window { Width = 1000, Height = 720, Content = view };
                host.Show();
                Pump(100);

                var buttons = new List<Button>();
                var texts = new List<TextBlock>();
                var combos = new List<ComboBox>();
                void Walk(DependencyObject d)
                {
                    if (d is Button b) buttons.Add(b);
                    if (d is TextBlock tb) texts.Add(tb);
                    if (d is ComboBox cb) combos.Add(cb);
                    for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(d); i++)
                        Walk(System.Windows.Media.VisualTreeHelper.GetChild(d, i));
                }
                Walk(view);

                Assert.DoesNotContain(buttons, b => string.Equals(b.Content?.ToString(), "Run", StringComparison.OrdinalIgnoreCase));
                Assert.Contains(buttons, b => b.Content?.ToString() == "Change key");
                Assert.Contains(buttons, b => b.Content?.ToString() == "Manage");
                Assert.Contains(combos, cb => System.Windows.Automation.AutomationProperties.GetName(cb) == "Microphone");
                Assert.Contains(texts, t => t.Text == "Always listening");
                Assert.Contains(texts, t => t.Text.Contains("active", StringComparison.OrdinalIgnoreCase));

                // Switching Listening mode to Always listening disables/dims the Push-to-talk key row
                AppSettings.Set("voice.mode", "open");
                view.Refresh("voice.pttKey");
                var pttBtn = Assert.Single(buttons, b => b.Content?.ToString() == "Change key");
                var pttPanel = Assert.IsType<StackPanel>(pttBtn.Parent);
                Assert.False(pttPanel.IsEnabled);
                Assert.True(pttPanel.Opacity < 0.6);

                host.Close();
                Pump(60);

                // Verify the unified Voice Commands dialog opens cleanly without forcing a player popup first,
                // switches between Playback & App tabs, filters rows, and closes cleanly.
                var win = new MainWindow { Width = 1280, Height = 720 };
                win.Show();
                Pump(120);
                var editVoice = typeof(MainWindow).GetMethod("EditVoiceCommands",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
                bool inspectedDialog = false;
                win.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, new Action(() =>
                {
                    var dlg = Application.Current.Windows.OfType<ConfirmDialog>().FirstOrDefault(w => w.IsVisible);
                    Assert.NotNull(dlg);
                    var dlgTabs = new List<RadioButton>();
                    var dlgBoxes = new List<TextBox>();
                    void WalkDlg(DependencyObject d)
                    {
                        if (d is RadioButton rb) dlgTabs.Add(rb);
                        if (d is TextBox tb) dlgBoxes.Add(tb);
                        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(d); i++)
                            WalkDlg(System.Windows.Media.VisualTreeHelper.GetChild(d, i));
                    }
                    WalkDlg(dlg!);
                    Assert.Contains(dlgTabs, t => t.Content?.ToString() == "Playback & player");
                    Assert.Contains(dlgTabs, t => t.Content?.ToString() == "App & navigation");
                    var appTab = dlgTabs.First(t => t.Content?.ToString() == "App & navigation");
                    appTab.IsChecked = true;
                    appTab.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    var filter = dlgBoxes.First(tb => tb.Tag?.ToString() == "Filter commands...");
                    filter.Text = "Trailer";
                    inspectedDialog = true;
                    dlg!.DialogResult = true;
                }));
                editVoice.Invoke(win, new object[] { 0 });
                Assert.True(inspectedDialog);
                win.Close();
                Pump(80);
            }
            finally
            {
                Environment.SetEnvironmentVariable("LUMINA_CATEGORY", prevCat);
            }
        });
    }

    [Fact]
    public void StartupIntroOverlayShowsWhenEnabledAndSkipsCleanly()
    {
        var oldNoIntro = Environment.GetEnvironmentVariable("LUMINA_NO_INTRO");
        Environment.SetEnvironmentVariable("LUMINA_NO_INTRO", Fixtures.HasMpv ? null : "1");
        try
        {
            RunSta(() =>
            {
                Config.Save(new Dictionary<string, string>
                {
                    ["general.tour"] = "false",
                    ["general.scanOnStart"] = "false",
                    ["updates.onStart"] = "false",
                    ["privacy.fetchArtwork"] = "false",
                    ["interface.startFullscreen"] = "false",
                    ["interface.playIntro"] = "true",
                });

                var win = new MainWindow { Width = 1280, Height = 720 };
                win.Show();
                Pump(150);

                // On CI runners without libmpv-2.dll, StartIntro() catches DllNotFoundException and fades out in 180ms.
                // Arm IntroHost directly via PrepareIntro() so overlay visibility, toast deferral, and skip are still tested without libmpv.
                if (!Fixtures.HasMpv)
                {
                    Environment.SetEnvironmentVariable("LUMINA_NO_INTRO", null);
                    typeof(MainWindow).GetMethod("PrepareIntro", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(win, null);
                }

                var introHost = (Grid)win.FindName("IntroHost");
                Assert.Equal(Visibility.Visible, introHost.Visibility);

                // Toasts raised while the intro is visible stay hidden and only appear after the intro finishes
                FloatingToast.CloseCurrent();
                var showGlobal = typeof(MainWindow).GetMethod("ShowGlobalToast",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
                showGlobal.Invoke(win, new object?[] { "No microphone detected.", 1800, FloatingToast.ToastKind.Error });
                Pump(80);
                var duringIntro = Application.Current.Windows.OfType<FloatingToast>().SingleOrDefault();
                Assert.True(duringIntro == null || !duringIntro.IsVisible);

                // Any key cleanly triggers smooth skip fade-out, releases IntroHost, and then shows the deferred toast
                Press(win, Key.Space);
                Pump(500);
                Assert.Equal(Visibility.Collapsed, introHost.Visibility);
                var afterIntro = Application.Current.Windows.OfType<FloatingToast>().SingleOrDefault();
                Assert.NotNull(afterIntro);
                Assert.True(afterIntro!.IsVisible);
                FloatingToast.CloseCurrent();
                win.Close();
            });
        }
        finally
        {
            Environment.SetEnvironmentVariable("LUMINA_NO_INTRO", oldNoIntro);
        }
    }

    [Fact]
    public void StartupIntroSkipSwallowsMouseReleaseAndKeyRepeat()
    {
        var oldNoIntro = Environment.GetEnvironmentVariable("LUMINA_NO_INTRO");
        Environment.SetEnvironmentVariable("LUMINA_NO_INTRO", "1");
        try
        {
            RunSta(() =>
            {
                Config.Save(new Dictionary<string, string>
                {
                    ["general.tour"] = "false",
                    ["general.scanOnStart"] = "false",
                    ["updates.onStart"] = "false",
                    ["privacy.fetchArtwork"] = "false",
                    ["interface.startFullscreen"] = "false",
                    ["interface.playIntro"] = "true",
                });

                var win = new MainWindow { Width = 1280, Height = 720 };
                win.Show();
                Pump(150);

                // Arm IntroHost directly so this input-swallowing test works identically on CI runners without libmpv-2.dll.
                Environment.SetEnvironmentVariable("LUMINA_NO_INTRO", null);
                var prepare = typeof(MainWindow).GetMethod("PrepareIntro", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
                prepare.Invoke(win, null);

                var introHost = (Grid)win.FindName("IntroHost");
                Assert.Equal(Visibility.Visible, introHost.Visibility);
                Assert.True(introHost.IsHitTestVisible);

                // Mouse click down skips intro, keeps IntroHost hit-testable through fade, and swallows the matching release
                // even after the fade completes (simulating holding the button down past the fade).
                var down = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                {
                    RoutedEvent = UIElement.PreviewMouseDownEvent,
                    Source = introHost,
                };
                win.RaiseEvent(down);
                Assert.True(down.Handled);
                // When animations are enabled, IntroHost stays hit-testable through the fade;
                // on headless VMs with ClientAreaAnimation == false, Complete() runs synchronously while _introSwallowButtons still swallows the release.
                if (SystemParameters.ClientAreaAnimation)
                    Assert.True(introHost.IsHitTestVisible);

                Pump(450);
                Assert.Equal(Visibility.Collapsed, introHost.Visibility);
                Assert.False(introHost.IsHitTestVisible);

                bool childSawLeftUp = false;
                win.AddHandler(UIElement.PreviewMouseLeftButtonUpEvent, new MouseButtonEventHandler((_, _) => childSawLeftUp = true), handledEventsToo: false);

                var up = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                {
                    RoutedEvent = UIElement.PreviewMouseUpEvent,
                    Source = win,
                };
                win.RaiseEvent(up);
                Assert.True(up.Handled);
                Assert.False(childSawLeftUp);

                // Subsequent fresh mouse release is NOT swallowed.
                var nextUp = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                {
                    RoutedEvent = UIElement.PreviewMouseLeftButtonUpEvent,
                    Source = win,
                };
                win.RaiseEvent(nextUp);
                Assert.False(nextUp.Handled);
                Assert.True(childSawLeftUp);

                // Re-arm intro and verify right-click release is also swallowed.
                prepare.Invoke(win, null);
                Assert.Equal(Visibility.Visible, introHost.Visibility);

                bool childSawRightUp = false;
                win.AddHandler(UIElement.PreviewMouseRightButtonUpEvent, new MouseButtonEventHandler((_, _) => childSawRightUp = true), handledEventsToo: false);
                var rDown = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Right)
                {
                    RoutedEvent = UIElement.PreviewMouseDownEvent,
                    Source = introHost,
                };
                win.RaiseEvent(rDown);
                Assert.True(rDown.Handled);
                Pump(450);
                var rUp = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Right)
                {
                    RoutedEvent = UIElement.PreviewMouseUpEvent,
                    Source = win,
                };
                win.RaiseEvent(rUp);
                Assert.True(rUp.Handled);
                Assert.False(childSawRightUp);

                // Re-arm intro and verify Enter repeat & KeyUp are swallowed.
                prepare.Invoke(win, null);
                Assert.Equal(Visibility.Visible, introHost.Visibility);

                var src = PresentationSource.FromVisual(win)!;
                var keyDown = new KeyEventArgs(Keyboard.PrimaryDevice, src, 0, Key.Enter)
                {
                    RoutedEvent = UIElement.PreviewKeyDownEvent,
                    Source = win,
                };
                win.RaiseEvent(keyDown);
                Assert.True(keyDown.Handled);

                Pump(450);
                Assert.Equal(Visibility.Collapsed, introHost.Visibility);

                // Repeated Enter after fade is swallowed until KeyUp.
                var repeatDown = new KeyEventArgs(Keyboard.PrimaryDevice, src, 0, Key.Enter)
                {
                    RoutedEvent = UIElement.PreviewKeyDownEvent,
                    Source = win,
                };
                typeof(KeyEventArgs).GetField("_isRepeat", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.SetValue(repeatDown, true);
                win.RaiseEvent(repeatDown);
                Assert.True(repeatDown.Handled);

                var keyUp = new KeyEventArgs(Keyboard.PrimaryDevice, src, 0, Key.Enter)
                {
                    RoutedEvent = UIElement.PreviewKeyUpEvent,
                    Source = win,
                };
                win.RaiseEvent(keyUp);
                Assert.True(keyUp.Handled);

                // Fresh Enter KeyUp after release is NOT swallowed.
                var nextKeyUp = new KeyEventArgs(Keyboard.PrimaryDevice, src, 0, Key.Enter)
                {
                    RoutedEvent = UIElement.PreviewKeyUpEvent,
                    Source = win,
                };
                win.RaiseEvent(nextKeyUp);
                Assert.False(nextKeyUp.Handled);

                win.Close();
            });
        }
        finally
        {
            Environment.SetEnvironmentVariable("LUMINA_NO_INTRO", oldNoIntro);
        }
    }

    [Fact]
    public void RapidHorizontalAndVerticalNavigationEasesSmoothlyAndStaysSynchronized()
    {
        var mediaDir = Path.Combine(_dir, "media");
        for (int i = 1; i <= 16; i++)
            File.WriteAllBytes(Path.Combine(mediaDir, $"Smooth Film {i:00} (2024).mkv"), new byte[32]);
        Scanner.ScanAll();
        for (int i = 1; i <= 16; i++)
        {
            Db.SetMatch("movie", $"Smooth Film {i:00}", 2024, new Meta("movie", 8000 + i, $"Smooth Film {i:00}", "", null, null, 7.8, 2024));
            Db.SetDetail("movie", 8000 + i, Detail.Empty with { Genres = new[] { "Action", "Sci-Fi", "Drama" } });
        }
        AppSettings.Set("general.scanOnStart", "false");

        RunSta(() =>
        {
            var win = new MainWindow { Width = 1280, Height = 720 };
            win.Show();
            Pump(300);

            var homePage = Assert.IsType<ScrollViewer>(win.FindName("HomePage"));
            var shelves = ((StackPanel)win.FindName("HomeRows")).Children.OfType<Shelf>().Where(s => s.IsVisible).ToList();
            Assert.True(shelves.Count >= 3);

            // Drop into the first shelf (wait for vertical ease to settle).
            Press(win, Key.Down);
            WaitScroll(homePage, horizontal: false);
            var firstShelf = shelves[0];
            var firstList = (ListBox)firstShelf.FindName("List")!;
            var hSv = ScrollForward.FindScroller(firstList);
            Assert.NotNull(hSv);
            Assert.True(hSv!.ScrollableWidth > 200);

            // Rapid consecutive Right presses with minimal delay (15ms) must not stall or overshoot,
            // and when ClientAreaAnimation is enabled should ease smoothly instead of snapping instantly.
            void RapidKey(Key k)
            {
                var target = Keyboard.FocusedElement ?? win;
                var args = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(win)!, 0, k)
                {
                    RoutedEvent = UIElement.PreviewKeyDownEvent,
                };
                target.RaiseEvent(args);
                if (!args.Handled)
                {
                    target.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(win)!, 0, k)
                    {
                        RoutedEvent = UIElement.KeyDownEvent,
                    });
                }
                Pump(15);
            }

            for (int i = 0; i < 8; i++) RapidKey(Key.Right);
            if (SystemParameters.ClientAreaAnimation)
            {
                // Mid-flight: should still be easing toward a target further right (continuous slide, not instant jump).
                var targetX = SmoothScroll.TargetOffset(hSv, horizontal: true);
                Assert.True(targetX > hSv.HorizontalOffset || SmoothScroll.IsAnimating(hSv, horizontal: true),
                    $"Expected smooth horizontal animation in flight (off={hSv.HorizontalOffset:0.0}, target={targetX:0.0})");
            }
            WaitScroll(hSv, horizontal: true);
            Assert.True(hSv.HorizontalOffset > 0);
            var focusedRight = Assert.IsType<ListBoxItem>(Keyboard.FocusedElement);
            Assert.True(focusedRight.TranslatePoint(new Point(0, 0), hSv).X >= -2.0);
            Assert.True(focusedRight.TranslatePoint(new Point(focusedRight.ActualWidth, 0), hSv).X <= hSv.ViewportWidth + 2.0);

            // Rapid Down across rows and then back Left/Up keeps focus and scroll synchronized.
            for (int i = 0; i < 3; i++) RapidKey(Key.Down);
            WaitScroll(homePage, horizontal: false);
            var rowFocused = Assert.IsType<ListBoxItem>(Keyboard.FocusedElement);
            Assert.True(rowFocused.TranslatePoint(new Point(0, -8), homePage).Y >= -2.0);
            Assert.True(rowFocused.TranslatePoint(new Point(0, rowFocused.ActualHeight + 8), homePage).Y <= homePage.ViewportHeight + 2.0);

            // Rapid Up all the way back to top billboard/header settles cleanly at y=0.
            for (int i = 0; i < 5; i++) RapidKey(Key.Up);
            WaitScroll(homePage, horizontal: false);
            Assert.Equal(0.0, homePage.VerticalOffset, 1.0);

            // SmoothScroll.To seamlessly retargets without throwing or leaving dangling animation when cancelled/snapped.
            SmoothScroll.To(homePage, 300, horizontal: false, speed: 12.0);
            SmoothScroll.SnapTo(homePage, 0, horizontal: false);
            Assert.False(SmoothScroll.IsAnimating(homePage, horizontal: false));
            Assert.Equal(0.0, homePage.VerticalOffset, 0.5);

            win.Close();
        });
    }

    [Fact]
    public void QuickSetupLibraryStepListsMultipleAddedFolders()
    {
        RunSta(() =>
        {
            var existing = Db.Roots().Single();
            var picks = new Queue<string?>(new[]
            {
                @"D:\Media\Movies",
                @"d:\media\movies",
                @"E:\Media\TV Shows",
            });
            var welcome = new WelcomeWindow(null, () => picks.Count > 0 ? picks.Dequeue() : null);
            welcome.Show();
            Pump(150);

            IEnumerable<TextBlock> AllTexts(DependencyObject root)
            {
                if (root is TextBlock tb) yield return tb;
                for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
                    foreach (var child in AllTexts(System.Windows.Media.VisualTreeHelper.GetChild(root, i)))
                        yield return child;
            }

            var initialTexts = AllTexts(welcome).Select(t => t.Text).ToList();
            Assert.Contains(existing, initialTexts);
            Assert.Contains("Added folder (1)", initialTexts);

            var stepHost = (ContentPresenter)welcome.FindName("StepHost");
            var addBtn = FindVisual<Button>(stepHost)!;
            Assert.NotNull(addBtn);

            addBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(60);
            var afterSecond = AllTexts(welcome).Select(t => t.Text).ToList();
            Assert.Contains(existing, afterSecond);
            Assert.Contains(@"D:\Media\Movies", afterSecond);
            Assert.Contains("Added folders (2)", afterSecond);

            addBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(60);
            var afterDup = AllTexts(welcome).Select(t => t.Text).ToList();
            Assert.Contains("Added folders (2)", afterDup);
            Assert.Contains(afterDup, t => t.Contains("already in your library", StringComparison.OrdinalIgnoreCase));

            addBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(60);
            var afterThird = AllTexts(welcome).Select(t => t.Text).ToList();
            Assert.Contains(existing, afterThird);
            Assert.Contains(@"D:\Media\Movies", afterThird);
            Assert.Contains(@"E:\Media\TV Shows", afterThird);
            Assert.Contains("Added folders (3)", afterThird);

            welcome.Close();
        });
    }

    static T? FindVisual<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T match) return match;
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var found = FindVisual<T>(System.Windows.Media.VisualTreeHelper.GetChild(root, i));
            if (found != null) return found;
        }
        return null;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool GetWindowRect(IntPtr hwnd, out RECT r);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
    struct RECT { public int Left, Top, Right, Bottom; }
}
