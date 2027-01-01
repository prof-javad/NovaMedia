using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using Lumina.Library;
using Lumina.Settings;
using Lumina.Torrent;

namespace Lumina;

/// <summary>
/// Full Torrent Download Manager (TDM) page.
/// Uses a single ListCollectionView over <see cref="TorrentDownloadManager.Items"/> so live updates
/// only mutate changed cells in place (zero list rebuilds, zero flicker, zero idle overhead).
/// </summary>
public partial class TdmPage : UserControl
{
    public event Action? OpenDiscoverRequested;
    public event Action? OpenSettingsRequested;
    public event Action<string>? PlayLocalFileRequested;
    public event Action<string>? Notify;

    readonly ListCollectionView _view;
    string _filter = "all";
    string _search = "";
    string _sort = "queue";
    string _lastStateSignature = "";
    Point? _dragStart;
    TorrentDownloadItem? _dragItem;

    public TdmPage()
    {
        InitializeComponent();
        _view = new ListCollectionView(TorrentDownloadManager.Shared.Items) { Filter = MatchFilter };
        ApplySort();
        DownloadsList.ItemsSource = _view;
        TorrentDownloadManager.Shared.SnapshotChanged += OnSnapshotChanged;
    }

    public bool FocusFirst()
    {
        if (DownloadsList.Visibility == Visibility.Visible && DownloadsList.Items.Count > 0)
        {
            DownloadsList.SelectedIndex = Math.Max(0, DownloadsList.SelectedIndex);
            DownloadsList.UpdateLayout();
            if (DownloadsList.ItemContainerGenerator.ContainerFromIndex(DownloadsList.SelectedIndex) is ListBoxItem lbi)
                return lbi.Focus();
            return DownloadsList.Focus();
        }
        return AddMagnetBtn.Focus();
    }

    public void Open()
    {
        TorrentDownloadManager.Shared.SetTdmVisible(true);
        FolderPathText.Text = $"Saving to: {TorrentService.Shared.DownloadFolder}";
        _view.Refresh();
        RefreshSummaryAndEmptyStates(force: true);
    }

    public void Deactivate() => TorrentDownloadManager.Shared.SetTdmVisible(false);

    bool MatchFilter(object obj)
    {
        if (obj is not TorrentDownloadItem item) return false;
        bool stateOk = _filter switch
        {
            "downloading" => item.IsDownloading,
            "paused" => item.IsPaused,
            "completed" => item.IsCompleted,
            "error" => item.IsError,
            _ => true,
        };
        if (!stateOk) return false;
        if (_search.Length == 0) return true;
        return item.Name.Contains(_search, StringComparison.OrdinalIgnoreCase)
               || item.SaveFolder.Contains(_search, StringComparison.OrdinalIgnoreCase)
               || item.StateLabel.Contains(_search, StringComparison.OrdinalIgnoreCase);
    }

    void OnSnapshotChanged()
    {
        if (!IsVisible) return;
        RefreshSummaryAndEmptyStates(force: false);
    }

    void RefreshSummaryAndEmptyStates(bool force)
    {
        var s = TorrentDownloadManager.Shared.Summary;
        int total = TorrentDownloadManager.Shared.Items.Count;

        // Refresh filtered/sorted view when membership or states change (and on Progress/Speed changes when sorted by them).
        var stateSig = _sort switch
        {
            "progress" => string.Join("|", TorrentDownloadManager.Shared.Items.Select(i => $"{i.Id}:{i.State}:{i.ProgressPct}")),
            "speed" => string.Join("|", TorrentDownloadManager.Shared.Items.Select(i => $"{i.Id}:{i.State}:{(int)(i.DownloadSpeedMBps * 10)}")),
            _ => string.Join("|", TorrentDownloadManager.Shared.Items.Select(i => $"{i.Id}:{i.State}")),
        };
        if (force || stateSig != _lastStateSignature)
        {
            _lastStateSignature = stateSig;
            _view.Refresh();
        }

        KpiActive.Text = s.ActiveCount.ToString();
        KpiDownSpeed.Text = s.TotalDownloadMBps >= 0.01 ? $"{s.TotalDownloadMBps:0.0} MB/s" : "0.0 MB/s";
        KpiUpSpeed.Text = s.TotalUploadMBps >= 0.01 ? $"{s.TotalUploadMBps:0.0} MB/s" : "0.0 MB/s";
        KpiCompleted.Text = s.CompletedCount.ToString();

        FilterAll.Content = total > 0 ? $"All ({total})" : "All";
        FilterDownloading.Content = s.ActiveCount > 0 ? $"Downloading ({s.ActiveCount})" : "Downloading";
        FilterPaused.Content = s.PausedCount > 0 ? $"Paused ({s.PausedCount})" : "Paused";
        FilterCompleted.Content = s.CompletedCount > 0 ? $"Completed ({s.CompletedCount})" : "Completed";
        FilterErrors.Content = s.ErrorCount > 0 ? $"Errors ({s.ErrorCount})" : "Errors";

        PauseAllBtn.IsEnabled = s.HasActive;
        ResumeAllBtn.IsEnabled = s.HasPaused;
        ClearCompletedBtn.IsEnabled = s.CompletedCount > 0;

        bool hasAny = total > 0;
        bool hasVisible = _view.Count > 0;
        EmptyAllState.Visibility = !hasAny ? Visibility.Visible : Visibility.Collapsed;
        EmptyFilterState.Visibility = hasAny && !hasVisible ? Visibility.Visible : Visibility.Collapsed;
        DownloadsList.Visibility = hasVisible ? Visibility.Visible : Visibility.Collapsed;
    }

    void OnFilterChanged(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { Tag: string tag })
        {
            _filter = tag;
            RefreshSummaryAndEmptyStates(force: true);
        }
    }

    void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        _search = SearchInput.Text.Trim();
        RefreshSummaryAndEmptyStates(force: true);
    }

    void OnSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && SearchInput.Text.Length > 0)
        {
            SearchInput.Text = "";
            e.Handled = true;
        }
    }

    sealed class TdmItemComparer(string sort) : System.Collections.IComparer
    {
        public int Compare(object? x, object? y)
        {
            if (x is not TorrentDownloadItem a || y is not TorrentDownloadItem b) return 0;
            int cmp = sort switch
            {
                "name" => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase),
                "progress" => b.ProgressPct.CompareTo(a.ProgressPct),
                "size" => b.TotalBytes.CompareTo(a.TotalBytes),
                "speed" => b.DownloadSpeedMBps.CompareTo(a.DownloadSpeedMBps),
                "newest" => b.UpdatedAtUnix.CompareTo(a.UpdatedAtUnix),
                "queue" => a.QueueOrder.CompareTo(b.QueueOrder),
                _ => a.QueueOrder.CompareTo(b.QueueOrder),
            };
            if (cmp != 0) return cmp;
            cmp = string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            return cmp != 0 ? cmp : string.Compare(a.Id, b.Id, StringComparison.OrdinalIgnoreCase);
        }
    }

    void OnSortMenuClick(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { MinWidth = 175 };
        void AddOpt(string key, string label)
        {
            bool active = _sort == key;
            var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var checkSlot = new Grid { Width = 18, Height = 18, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            if (active)
            {
                checkSlot.Children.Add(new Wpf.Ui.Controls.SymbolIcon
                {
                    Symbol = Wpf.Ui.Controls.SymbolRegular.Checkmark16,
                    FontSize = 13,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                });
            }
            row.Children.Add(checkSlot);
            row.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 13,
                FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal,
                VerticalAlignment = VerticalAlignment.Center,
            });
            var mi = new MenuItem { Header = row };
            mi.Click += (_, _) =>
            {
                _sort = key;
                SortLabel.Text = label;
                ApplySort();
                RefreshSummaryAndEmptyStates(force: true);
            };
            menu.Items.Add(mi);
        }
        AddOpt("queue", "Queue Order");
        AddOpt("newest", "Newest");
        AddOpt("name", "Name");
        AddOpt("progress", "Progress");
        AddOpt("size", "Size");
        AddOpt("speed", "Speed");
        menu.PlacementTarget = SortBtn;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    void ApplySort()
    {
        _view.SortDescriptions.Clear();
        _view.CustomSort = new TdmItemComparer(_sort);
    }

    void OnResetFilterClick(object sender, RoutedEventArgs e)
    {
        _filter = "all";
        _search = "";
        FilterAll.IsChecked = true;
        SearchInput.Text = "";
        RefreshSummaryAndEmptyStates(force: true);
    }

    async void OnPauseAllClick(object sender, RoutedEventArgs e)
    {
        await TorrentDownloadManager.Shared.PauseAllAsync();
        Notify?.Invoke("Paused active downloads.");
    }

    async void OnResumeAllClick(object sender, RoutedEventArgs e)
    {
        await TorrentDownloadManager.Shared.ResumeAllAsync();
        Notify?.Invoke("Resumed paused downloads.");
    }

    void OnClearCompletedClick(object sender, RoutedEventArgs e)
    {
        TorrentDownloadManager.Shared.ClearCompleted();
        Notify?.Invoke("Cleared completed items from list.");
    }

    void OnBrowseDiscoverClick(object sender, RoutedEventArgs e) => OpenDiscoverRequested?.Invoke();
    void OnOpenSettingsClick(object sender, RoutedEventArgs e) => OpenSettingsRequested?.Invoke();

    void OnOpenDownloadsFolderClick(object sender, RoutedEventArgs e) =>
        OpenFolder(TorrentService.Shared.DownloadFolder);

    void OpenFolder(string path)
    {
        try
        {
            var dir = string.IsNullOrWhiteSpace(path) ? TorrentService.Shared.DownloadFolder : path;
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
        }
        catch (Exception ex) { Notify?.Invoke("Could not open folder: " + ex.Message); }
    }

    static string? ResolvePlayableVideo(TorrentDownloadItem item)
    {
        var path = item.ResolvedFilePath;
        if (path != null && File.Exists(path) && Scanner.IsVideo(path)) return path;
        if (path != null && Directory.Exists(path))
        {
            return Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories)
                .Where(Scanner.IsVideo)
                .OrderByDescending(f => { try { return new FileInfo(f).Length; } catch { return 0; } })
                .FirstOrDefault();
        }
        if (!string.IsNullOrWhiteSpace(item.SaveFolder) && Directory.Exists(item.SaveFolder))
        {
            return Directory.EnumerateFiles(item.SaveFolder, "*", SearchOption.AllDirectories)
                .Where(Scanner.IsVideo)
                .OrderByDescending(f => { try { return new FileInfo(f).Length; } catch { return 0; } })
                .FirstOrDefault();
        }
        return null;
    }

    void OnRowPlayClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not TorrentDownloadItem item) return;
        e.Handled = true;
        var file = ResolvePlayableVideo(item);
        if (file == null) { Notify?.Invoke("Video file not found on disk."); return; }
        PlayLocalFileRequested?.Invoke(file);
    }

    async void OnRowToggleClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not TorrentDownloadItem item) return;
        e.Handled = true;
        await ToggleItemAsync(item);
    }

    async Task ToggleItemAsync(TorrentDownloadItem item)
    {
        try
        {
            if (item.IsDownloading)
            {
                await TorrentDownloadManager.Shared.PauseAsync(item.Id, item.Name);
                Notify?.Invoke($"Paused: {item.Name}");
            }
            else if (item.IsPaused || item.IsError)
            {
                var st = await TorrentDownloadManager.Shared.ResumeAsync(item.Id, item.Name);
                if (st == null && !string.IsNullOrWhiteSpace(item.Magnet))
                {
                    var subDir = ComputeSubDir(item.SaveFolder);
                    var res = await TorrentService.Shared.AddAsync(item.Magnet, null, "download", null, default, subDir);
                    TorrentDownloadManager.Shared.RegisterStarted(res, item.Magnet, !string.IsNullOrWhiteSpace(res.OutputFolder) ? res.OutputFolder! : item.SaveFolder);
                    Notify?.Invoke($"Resumed: {item.Name}");
                }
                else if (st != null)
                {
                    Notify?.Invoke($"Resumed: {item.Name}");
                }
                else
                {
                    Notify?.Invoke("Could not resume — magnet link is missing.");
                }
            }
        }
        catch (Exception ex) { Notify?.Invoke("Action failed: " + ex.Message); }
    }

    void OnRowFolderClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not TorrentDownloadItem item) return;
        e.Handled = true;
        OpenFolder(item.SaveFolder);
    }

    void OnRowMoreClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.DataContext is not TorrentDownloadItem item) return;
        e.Handled = true;
        DownloadsList.SelectedItem = item;

        var menu = new ContextMenu { MinWidth = 195 };
        if (item.IsCompleted)
        {
            var play = new MenuItem { Header = "Play video" };
            play.Click += (_, _) =>
            {
                var file = ResolvePlayableVideo(item);
                if (file == null) Notify?.Invoke("Video file not found on disk.");
                else PlayLocalFileRequested?.Invoke(file);
            };
            menu.Items.Add(play);
        }
        else
        {
            var toggle = new MenuItem { Header = item.IsDownloading ? "Pause" : item.IsError ? "Retry" : "Resume" };
            toggle.Click += async (_, _) => await ToggleItemAsync(item);
            menu.Items.Add(toggle);
        }

        if (!string.IsNullOrWhiteSpace(item.Magnet))
        {
            var copy = new MenuItem { Header = "Copy magnet link" };
            copy.Click += (_, _) =>
            {
                try { Clipboard.SetText(item.Magnet); Notify?.Invoke("Magnet link copied."); }
                catch { Notify?.Invoke("Could not copy magnet link."); }
            };
            menu.Items.Add(copy);
        }

        var folder = new MenuItem { Header = "Open folder" };
        folder.Click += (_, _) => OpenFolder(item.SaveFolder);
        menu.Items.Add(folder);

        menu.Items.Add(new Separator());

        var remove = new MenuItem { Header = "Remove from list" };
        remove.Click += async (_, _) =>
        {
            await TorrentDownloadManager.Shared.RemoveAsync(item.Id, item.Id, deleteFiles: false);
            Notify?.Invoke("Removed from list.");
        };
        menu.Items.Add(remove);

        var removeFiles = new MenuItem { Header = "Remove & delete files" };
        removeFiles.Click += async (_, _) =>
        {
            await TorrentDownloadManager.Shared.RemoveAsync(item.Id, item.Id, deleteFiles: true);
            Notify?.Invoke("Removed download and deleted files.");
        };
        menu.Items.Add(removeFiles);

        menu.PlacementTarget = btn;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    void OnDownloadsPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        _dragStart = null;
        _dragItem = null;
        if (e.OriginalSource is DependencyObject src && FindAncestor<ButtonBase>(src) != null) return;
        if (e.OriginalSource is DependencyObject d && FindAncestor<ListBoxItem>(d)?.DataContext is TorrentDownloadItem item)
        {
            _dragStart = e.GetPosition(DownloadsList);
            _dragItem = item;
        }
    }

    void OnDownloadsPreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _dragStart is not Point start || _dragItem is not { } item) return;
        var pos = e.GetPosition(DownloadsList);
        if (Math.Abs(pos.X - start.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(pos.Y - start.Y) < SystemParameters.MinimumVerticalDragDistance)
            return;

        _dragStart = null;
        _dragItem = null;
        DragDrop.DoDragDrop(DownloadsList, new DataObject(typeof(TorrentDownloadItem), item), DragDropEffects.Move);
    }

    void OnDownloadsDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(typeof(TorrentDownloadItem)) ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    void OnDownloadsDrop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(typeof(TorrentDownloadItem))) return;
        if (e.Data.GetData(typeof(TorrentDownloadItem)) is not TorrentDownloadItem dragged) return;
        if (e.OriginalSource is not DependencyObject d) return;
        var targetItem = FindAncestor<ListBoxItem>(d)?.DataContext as TorrentDownloadItem;
        if (targetItem == null || ReferenceEquals(dragged, targetItem)) return;

        if (_sort != "queue")
        {
            _sort = "queue";
            SortLabel.Text = "Queue Order";
            ApplySort();
        }
        TorrentDownloadManager.Shared.MoveItem(dragged.Id, targetItem.QueueOrder);
        RefreshSummaryAndEmptyStates(force: true);
        e.Handled = true;
    }

    static T? FindAncestor<T>(DependencyObject? d) where T : DependencyObject
    {
        for (; d != null; d = VisualTreeHelper.GetParent(d))
            if (d is T match) return match;
        return null;
    }

    async void OnDownloadsKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Up or Key.Down && (Keyboard.Modifiers & ModifierKeys.Alt) == ModifierKeys.Alt
            && DownloadsList.SelectedItem is TorrentDownloadItem moveItem)
        {
            e.Handled = true;
            if (_sort != "queue")
            {
                _sort = "queue";
                SortLabel.Text = "Queue Order";
                ApplySort();
            }
            int delta = e.Key == Key.Up ? -1 : 1;
            TorrentDownloadManager.Shared.MoveItem(moveItem.Id, moveItem.QueueOrder + delta);
            RefreshSummaryAndEmptyStates(force: true);
            DownloadsList.SelectedItem = moveItem;
            return;
        }
        if (e.Key is not (Key.Enter or Key.Space)) return;
        if (e.OriginalSource is ButtonBase || Keyboard.FocusedElement is ButtonBase) return;
        if (DownloadsList.SelectedItem is not TorrentDownloadItem item) return;
        e.Handled = true;
        if (e.Key == Key.Space)
        {
            if (!item.IsCompleted) await ToggleItemAsync(item);
            return;
        }
        if (item.IsCompleted)
        {
            var file = ResolvePlayableVideo(item);
            if (file == null) Notify?.Invoke("Video file not found on disk.");
            else PlayLocalFileRequested?.Invoke(file);
        }
        else
        {
            await ToggleItemAsync(item);
        }
    }

    bool EnsureDownloadFolder()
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
        FolderPathText.Text = $"Saving to: {TorrentService.Shared.DownloadFolder}";
        return true;
    }

    void OnAddMagnetClick(object sender, RoutedEventArgs e)
    {
        var owner = Window.GetWindow(this);
        var dlg = new Window
        {
            Title = "Add Magnet or .torrent file",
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

        var header = new Grid { Margin = new Thickness(0, 0, 0, 14) };
        var titleStack = new StackPanel();
        titleStack.Children.Add(new TextBlock
        {
            Text = "Add Magnet or .torrent file",
            FontSize = 17,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("Lumina.Brush.Text"),
        });
        titleStack.Children.Add(new TextBlock
        {
            Text = "Paste a magnet link or choose a .torrent file to add it to your download queue.",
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

        var input = new TextBox
        {
            Style = (Style)FindResource("Lumina.Input"),
            Tag = "Paste a magnet link here (magnet:?xt=urn:btih:...)",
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

        var btnRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 16, 0, 0) };
        var dlBtn = new Button { Height = 40, Padding = new Thickness(20, 0, 20, 0), Style = (Style)FindResource("Lumina.Btn.Primary"), Content = "Start Download" };
        var fileBtn = new Button { Height = 40, Padding = new Thickness(14, 0, 14, 0), Margin = new Thickness(8, 0, 0, 0), Style = (Style)FindResource("Lumina.Btn.Link"), Content = "Choose .torrent file" };

        fileBtn.Click += (_, _) =>
        {
            var fd = new Microsoft.Win32.OpenFileDialog { Filter = "Torrent files|*.torrent", Multiselect = false, Title = "Choose a .torrent file" };
            if (fd.ShowDialog(dlg) == true) { input.Text = fd.FileName; errText.Visibility = Visibility.Collapsed; }
        };

        dlBtn.Click += async (_, _) =>
        {
            var src = input.Text.Trim();
            string? magnet = null;
            byte[]? bytes = null;
            if (src.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase)) magnet = src;
            else if (src.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase) && File.Exists(src))
            {
                try { bytes = File.ReadAllBytes(src); }
                catch (Exception ex) { errText.Text = "Could not read file: " + ex.Message; errText.Visibility = Visibility.Visible; return; }
            }
            else
            {
                errText.Text = "Enter a valid magnet link (magnet:...) or choose an existing .torrent file.";
                errText.Visibility = Visibility.Visible;
                return;
            }
            if (!EnsureDownloadFolder()) return;
            dlg.Close();
            Notify?.Invoke("Adding torrent to download queue...");
            try
            {
                var res = await TorrentService.Shared.AddAsync(magnet, bytes, "download");
                var saveDir = !string.IsNullOrWhiteSpace(res.OutputFolder) ? res.OutputFolder! : TorrentService.Shared.DownloadFolder;
                TorrentDownloadManager.Shared.RegisterStarted(res, magnet, saveDir);
                Notify?.Invoke($"Downloading: {res.Name}");
            }
            catch (Exception ex) { Notify?.Invoke("Could not add torrent: " + ex.Message); }
        };

        btnRow.Children.Add(dlBtn);
        btnRow.Children.Add(fileBtn);
        root.Children.Add(btnRow);

        dlg.PreviewKeyDown += (_, ke) => { if (ke.Key == Key.Escape) { dlg.Close(); ke.Handled = true; } };
        dlg.Loaded += (_, _) => input.Focus();
        dlg.ShowDialog();
    }

    static string? ComputeSubDir(string? saveFolder)
    {
        if (string.IsNullOrWhiteSpace(saveFolder)) return null;
        try
        {
            var root = Path.GetFullPath(TorrentService.Shared.DownloadFolder).TrimEnd(Path.DirectorySeparatorChar);
            var full = Path.GetFullPath(saveFolder).TrimEnd(Path.DirectorySeparatorChar);
            if (full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                return full[(root.Length + 1)..].Replace(Path.DirectorySeparatorChar, '/');
        }
        catch { }
        return null;
    }
}
