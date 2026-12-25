using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Linq;
using System.Windows.Media;
using System.Windows.Threading;
using Lumina.Player;
using Lumina.Settings;
using Lumina.Voice;

namespace Lumina;

/// <summary>
/// Stepped first-run setup wizard: Library folder, Player selection, Offline Voice setup, Metadata keys, and Theme.
/// Every step fits in the window without scrolling, and the whole wizard works with the arrow keys, Enter and Back
/// of an air mouse or remote: arrows walk the controls, Enter presses the one under the focus, Back goes one step back.
/// Everything is optional and live-saved.
/// </summary>
public partial class WelcomeWindow : Window
{
    readonly Func<string?> _pickFolder;
    readonly List<Button> _tabButtons = new();
    int _step;

    readonly List<string> _foldersAdded = new();
    readonly MicMonitor _micMonitor = new();
    string _lastFolderAdded = "";
    string _selectedPlayer;

    public WelcomeWindow(Window? owner, Func<string?> pickFolder)
    {
        InitializeComponent();
        if (owner != null) Owner = owner;
        DialogNav.Attach(this);
        _pickFolder = pickFolder;
        LoadExistingFolders();
        MaxHeight = Math.Max(600, SystemParameters.WorkArea.Height - 20);
        Height = Math.Clamp(SystemParameters.WorkArea.Height - 40, 600, 740);
        MinHeight = Math.Min(600, Height);

        _selectedPlayer = AppSettings.Get("player.external");
        if (string.IsNullOrWhiteSpace(_selectedPlayer) || string.Equals(_selectedPlayer, "Nova Media", StringComparison.OrdinalIgnoreCase))
            _selectedPlayer = "lumina";

        PreviewKeyDown += OnNavKey;
        BuildTabs();
        ShowStep(0);
        Loaded += (_, _) => { PositionWindow(); FocusStepStart(); };
        SizeChanged += (_, _) => PositionWindow();
        Closed += (_, _) => { _micMonitor.Dispose(); if (Owner is MainWindow mw) mw.ApplyVoiceSettings(); };
    }

    void PositionWindow()
    {
        if (ActualWidth <= 0 || ActualHeight <= 0) return;
        var wa = SystemParameters.WorkArea;
        double refLeft = Owner is { IsVisible: true } o ? o.Left : wa.Left;
        double refTop = Owner is { IsVisible: true } o2 ? o2.Top : wa.Top;
        double refW = Owner is { IsVisible: true } o3 ? o3.ActualWidth : wa.Width;
        double refH = Owner is { IsVisible: true } o4 ? o4.ActualHeight : wa.Height;
        Left = Math.Clamp(refLeft + (refW - ActualWidth) / 2, wa.Left + 8, Math.Max(wa.Left + 8, wa.Right - ActualWidth - 8));
        Top = Math.Clamp(refTop + (refH - ActualHeight) * 0.32, wa.Top + 16, Math.Max(wa.Top + 16, wa.Bottom - ActualHeight - 20));
    }

    static Style S(string key) => (Style)Application.Current.FindResource(key);
    static Brush B(string key) => (Brush)Application.Current.FindResource(key);

    void BuildTabs()
    {
        var names = new[] { "1. Library", "2. Player", "3. Voice", "4. Keys", "5. Theme" };
        for (int i = 0; i < names.Length; i++)
        {
            int idx = i;
            var btn = new Button
            {
                Content = names[i],
                Margin = new Thickness(i == 0 ? 0 : 4, 0, i == names.Length - 1 ? 0 : 4, 0),
                Padding = new Thickness(8, 8, 8, 8),
                Cursor = Cursors.Hand,
                FontSize = 13,
                FocusVisualStyle = null,
            };
            AutomationProperties.SetName(btn, "Step " + names[i]);
            btn.Click += (_, _) => ShowStep(idx);
            _tabButtons.Add(btn);
            StepTabs.Children.Add(btn);
        }
    }

    void UpdateTabStyles()
    {
        for (int i = 0; i < _tabButtons.Count; i++)
        {
            bool active = i == _step;
            var b = _tabButtons[i];
            b.Style = S(active ? "Lumina.Btn.Primary" : "Lumina.Btn.Secondary");
            b.MinHeight = 36;
            b.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
        }
        BackBtn.Visibility = _step > 0 ? Visibility.Visible : Visibility.Collapsed;
        NextBtn.Content = _step == _tabButtons.Count - 1 ? "Get started" : "Next";
    }

    void ShowStep(int step)
    {
        if (step != 2) _micMonitor.Stop();
        _step = Math.Clamp(step, 0, _tabButtons.Count - 1);
        UpdateTabStyles();
        StepScroller.ScrollToTop();
        StepHost.Content = _step switch
        {
            0 => BuildLibraryStep(),
            1 => BuildPlayerStep(),
            2 => BuildVoiceStep(),
            3 => BuildKeysStep(),
            _ => BuildThemeStep(),
        };
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(FocusStepStart));
    }

    static StackPanel StepHeader(string title, string body) => new()
    {
        Margin = new Thickness(0, 0, 0, 14),
        Children =
        {
            new TextBlock { Text = title, Style = S("Lumina.Text.Section"), FontSize = 17 },
            new TextBlock { Text = body, Style = S("Lumina.Text.Muted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0), FontSize = 13, LineHeight = 19 },
        },
    };

    /// <summary>A raised surface that holds a group of settings.</summary>
    static Border PanelBox(UIElement content, Thickness? margin = null) => new()
    {
        Margin = margin ?? new Thickness(0),
        Padding = new Thickness(16, 14, 16, 12),
        CornerRadius = new CornerRadius(12),
        BorderThickness = new Thickness(1),
        Background = B("Lumina.Brush.SurfaceRaised"),
        BorderBrush = B("Lumina.Brush.Border"),
        Child = content,
    };

    static TextBlock FieldCaption(string text) => new()
    {
        Text = text,
        Style = S("Lumina.Text.Caption"),
        Margin = new Thickness(0, 0, 0, 5),
    };

    static Grid TwoColumns(double gap)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(gap) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        return grid;
    }

    static void Put(Grid grid, UIElement child, int column)
    {
        Grid.SetColumn(child, column * 2);
        grid.Children.Add(child);
    }

    void LoadExistingFolders()
    {
        try
        {
            foreach (var root in Lumina.Library.Db.Roots())
                AddFolderUnique(root);
        }
        catch { }
    }

    bool AddFolderUnique(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        if (_foldersAdded.Any(f => string.Equals(f, path, StringComparison.OrdinalIgnoreCase))) return false;
        _foldersAdded.Add(path);
        return true;
    }

    UIElement BuildLibraryStep()
    {
        var panel = new StackPanel();
        panel.Children.Add(StepHeader(
            "Point Nova Media at your videos",
            "Choose the folder or NAS share where your films and shows live. Nova Media only reads it — no file is ever moved, renamed, or uploaded."));

        var btnTitle = new TextBlock
        {
            Text = _foldersAdded.Count == 0 ? "Choose a folder..." : "Add another folder...",
            Style = S("Lumina.Text.Label"),
            FontWeight = FontWeights.SemiBold,
            FontSize = 15,
        };
        var btn = new Button
        {
            Style = S("Lumina.Btn.Card"),
            Padding = new Thickness(18, 14, 18, 14),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Content = new StackPanel
            {
                Children =
                {
                    btnTitle,
                    new TextBlock { Text = "Films and shows, on this PC or a NAS share", Style = S("Lumina.Text.Caption"), Margin = new Thickness(0, 3, 0, 0) },
                },
            },
        };
        AutomationProperties.SetName(btn, "Choose a folder");

        var note = new TextBlock
        {
            Style = S("Lumina.Text.Caption"),
            Margin = new Thickness(0, 10, 0, 0),
            TextWrapping = TextWrapping.Wrap,
            Foreground = B("Lumina.Brush.Accent"),
            Text = string.IsNullOrEmpty(_lastFolderAdded) ? "" : $"Added {_lastFolderAdded}. Nova Media is scanning it quietly in the background.",
            Visibility = string.IsNullOrEmpty(_lastFolderAdded) ? Visibility.Collapsed : Visibility.Visible,
        };

        var listCaption = new TextBlock
        {
            Style = S("Lumina.Text.Caption"),
            Margin = new Thickness(0, 0, 0, 8),
        };
        var listRows = new StackPanel();
        var listBox = PanelBox(new StackPanel { Children = { listCaption, listRows } }, new Thickness(0, 12, 0, 0));

        void RefreshFolderList()
        {
            btnTitle.Text = _foldersAdded.Count == 0 ? "Choose a folder..." : "Add another folder...";
            listRows.Children.Clear();
            if (_foldersAdded.Count == 0)
            {
                listBox.Visibility = Visibility.Collapsed;
                return;
            }
            listBox.Visibility = Visibility.Visible;
            listCaption.Text = _foldersAdded.Count == 1 ? "Added folder (1)" : $"Added folders ({_foldersAdded.Count})";
            for (int i = 0; i < _foldersAdded.Count; i++)
            {
                var folder = _foldersAdded[i];
                if (i > 0)
                {
                    listRows.Children.Add(new Border
                    {
                        Height = 1,
                        Margin = new Thickness(0, 8, 0, 8),
                        Background = B("Lumina.Brush.Border"),
                    });
                }

                var row = new Grid();
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                var iconBadge = new Border
                {
                    Width = 32,
                    Height = 32,
                    CornerRadius = new CornerRadius(8),
                    Margin = new Thickness(0, 0, 12, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Background = B("Lumina.Brush.AccentDim"),
                    Child = new Wpf.Ui.Controls.SymbolIcon
                    {
                        Symbol = Wpf.Ui.Controls.SymbolRegular.FolderOpen24,
                        FontSize = 16,
                        Foreground = B("Lumina.Brush.Accent"),
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                    },
                };
                row.Children.Add(iconBadge);

                var pathText = new TextBlock
                {
                    Text = folder,
                    ToolTip = folder,
                    Style = S("Lumina.Text.Label"),
                    FontSize = 13,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                };
                Grid.SetColumn(pathText, 1);
                row.Children.Add(pathText);

                listRows.Children.Add(row);
            }
        }

        btn.Click += (_, _) =>
        {
            var path = _pickFolder();
            if (path == null) return;
            var added = AddFolderUnique(path);
            _lastFolderAdded = path;
            note.Text = added
                ? $"Added {path}. Nova Media is scanning it quietly in the background."
                : $"{path} is already in your library.";
            note.Visibility = Visibility.Visible;
            RefreshFolderList();
        };

        RefreshFolderList();
        panel.Children.Add(btn);
        panel.Children.Add(note);
        panel.Children.Add(listBox);
        panel.Children.Add(new TextBlock
        {
            Text = "You can add or remove folders later from the menu, then Folders.",
            Style = S("Lumina.Text.Caption"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 12, 0, 0),
        });
        return panel;
    }

    UIElement BuildPlayerStep()
    {
        var panel = new StackPanel();
        panel.Children.Add(StepHeader(
            "Which player do you want to use?",
            "Nova Media's built-in player is ready as it is. Pick another program if you prefer to open films in it."));

        var grid = new UniformGrid { Columns = 4 };
        var cards = new List<(string Id, Button Card, TextBlock Sub)>();

        var pathLabel = new TextBlock
        {
            Style = S("Lumina.Text.Caption"),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var browseBtn = new Button
        {
            Content = "Browse...",
            Style = S("Lumina.Btn.Secondary"),
            MinHeight = 34,
            Padding = new Thickness(14, 4, 14, 4),
            Margin = new Thickness(12, 0, 0, 0),
        };
        AutomationProperties.SetName(browseBtn, "Browse for the player program");
        var pathGrid = new Grid();
        pathGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        pathGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        pathGrid.Children.Add(pathLabel);
        Grid.SetColumn(browseBtn, 1);
        pathGrid.Children.Add(browseBtn);
        var pathBar = new Border
        {
            Margin = new Thickness(0, 6, 10, 0),
            Padding = new Thickness(14, 10, 14, 10),
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1),
            Child = pathGrid,
        };
        pathBar.SetResourceReference(Border.BackgroundProperty, "Lumina.Brush.SurfaceRaised");
        pathBar.SetResourceReference(Border.BorderBrushProperty, "Lumina.Brush.AuroraBorder");

        string? ResolvePlayerPath(string id)
        {
            if (id == "lumina") return null;
            if (string.Equals(id, _selectedPlayer, StringComparison.OrdinalIgnoreCase))
            {
                var custom = AppSettings.Get("player.externalPath");
                if (!string.IsNullOrWhiteSpace(custom) && System.IO.File.Exists(custom)) return custom;
            }
            return ExternalPlayer.Get(id) is { } k ? ExternalPlayer.Locate(k) : null;
        }

        void RefreshSelection()
        {
            foreach (var (id, card, sub) in cards)
            {
                bool sel = string.Equals(id, _selectedPlayer, StringComparison.OrdinalIgnoreCase);
                card.SetResourceReference(Control.BackgroundProperty, sel ? "Lumina.Brush.AccentDim" : "Lumina.Brush.SurfaceRaised");
                card.SetResourceReference(Control.BorderBrushProperty, sel ? "Lumina.Brush.Accent" : "Lumina.Brush.AuroraBorder");
                card.BorderThickness = new Thickness(sel ? 2 : 1);
                if (id == "lumina")
                {
                    sub.Text = sel ? "Selected · Built-in" : "Built-in (recommended)";
                }
                else
                {
                    var found = ResolvePlayerPath(id);
                    if (sel)
                        sub.Text = found != null ? "Selected · Ready" : (id == "custom" ? "Selected · Choose .exe" : "Selected · Not found");
                    else
                        sub.Text = found != null ? "Installed" : (id == "custom" ? "Choose any .exe" : "Not detected");
                }
            }
            if (_selectedPlayer == "lumina")
            {
                pathBar.Visibility = Visibility.Collapsed;
            }
            else
            {
                pathBar.Visibility = Visibility.Visible;
                var resolved = ResolvePlayerPath(_selectedPlayer);
                var playerName = VoiceCommands.Players.FirstOrDefault(p => string.Equals(p.Id, _selectedPlayer, StringComparison.OrdinalIgnoreCase))?.Label ?? _selectedPlayer;
                pathLabel.Text = resolved != null
                    ? $"{playerName}: {resolved}"
                    : $"{playerName} was not found automatically. Choose its .exe file:";
                pathLabel.ToolTip = resolved;
            }
        }

        browseBtn.Click += (_, _) =>
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Choose player program",
                Filter = "Programs (*.exe)|*.exe|All files (*.*)|*.*",
            };
            if (dlg.ShowDialog(this) == true && System.IO.File.Exists(dlg.FileName))
            {
                AppSettings.Set("player.externalPath", dlg.FileName);
                RefreshSelection();
            }
        };

        foreach (var p in VoiceCommands.Players)
        {
            var title = new TextBlock { Text = p.Label, Style = S("Lumina.Text.Label"), FontWeight = FontWeights.SemiBold, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis };
            var sub = new TextBlock { Style = S("Lumina.Text.Caption"), Margin = new Thickness(0, 3, 0, 0), FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis };
            var card = new Button
            {
                Style = S("Lumina.Btn.Card"),
                Margin = new Thickness(0, 0, 10, 10),
                Padding = new Thickness(14, 10, 14, 10),
                BorderThickness = new Thickness(1),
                Content = new StackPanel { Children = { title, sub } },
            };
            AutomationProperties.SetName(card, "Use " + p.Label);
            card.Click += (_, _) =>
            {
                if (!string.Equals(_selectedPlayer, p.Id, StringComparison.OrdinalIgnoreCase))
                    AppSettings.Set("player.externalPath", "");
                _selectedPlayer = p.Id;
                AppSettings.Set("player.external", p.Id);
                AppSettings.Set("voice.player", p.Id);
                AppSettings.Set("voice.commands", VoiceCommands.Serialize(VoiceCommands.ForPlayer(p.Id)));
                RefreshSelection();
            };
            cards.Add((p.Id, card, sub));
            grid.Children.Add(card);
        }
        RefreshSelection();
        panel.Children.Add(grid);
        panel.Children.Add(pathBar);
        return panel;
    }

    UIElement BuildVoiceStep()
    {
        var panel = new StackPanel();
        var playerLabel = VoiceCommands.Players.FirstOrDefault(p => string.Equals(p.Id, _selectedPlayer, StringComparison.OrdinalIgnoreCase))?.Label ?? "Nova Media";
        panel.Children.Add(StepHeader(
            "Offline Voice Control (Nova)",
            "Speech recognition runs on this PC and needs no internet. It stays completely off unless you enable it."));

        var columns = TwoColumns(16);

        // Left: on/off, mode, push-to-talk key and microphone
        var left = new StackPanel();
        left.Children.Add(FieldCaption("Voice control"));
        var offNote = new TextBlock
        {
            Text = "Voice recognition is off. No microphone is opened and no speech model is loaded until you turn it on.",
            Style = S("Lumina.Text.Muted"),
            TextWrapping = TextWrapping.Wrap,
        };
        var details = new StackPanel();
        var onPanel = new StackPanel { Orientation = Orientation.Horizontal };
        var voiceOn = AppSettings.Bool("voice.enabled");
        var onButtons = new List<RadioButton>();
        foreach (var (val, label) in new[] { (true, "On"), (false, "Off") })
        {
            var rb = new RadioButton { Content = label, GroupName = "welcome-voice", Style = S("Lumina.Seg.Item"), IsChecked = val == voiceOn };
            AutomationProperties.SetName(rb, "Voice control " + label);
            rb.Click += (_, _) => SyncEnabled();
            onButtons.Add(rb);
            onPanel.Children.Add(rb);
        }
        var onSeg = new Border { Style = S("Lumina.Group"), CornerRadius = new CornerRadius(12), Padding = new Thickness(3), Child = onPanel, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 10) };
        left.Children.Add(onSeg);
        left.Children.Add(offNote);

        var pttKey = AppSettings.Get("voice.pttKey");
        if (string.IsNullOrWhiteSpace(pttKey)) pttKey = "v";

        var pttRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
        var pttBtn = new Button
        {
            Content = $"Key: {Shortcuts.Display(pttKey)}",
            Style = S("Lumina.Btn.Secondary"),
            MinHeight = 34,
            Padding = new Thickness(14, 0, 14, 0),
        };
        AutomationProperties.SetName(pttBtn, "Push-to-talk key");
        pttBtn.Click += (_, _) =>
        {
            if (ConfirmDialog.CaptureKey(this, "Push to talk") is { } k)
            {
                pttKey = k;
                AppSettings.Set("voice.pttKey", k);
                pttBtn.Content = $"Key: {Shortcuts.Display(k)}";
            }
        };
        pttRow.Children.Add(pttBtn);

        var modePanel = new StackPanel { Orientation = Orientation.Horizontal };
        var curMode = AppSettings.Get("voice.mode") == "open" ? "open" : "ptt";
        foreach (var (mVal, mLabel) in new[] { ("ptt", "Push to talk"), ("open", "Always listening") })
        {
            var rb = new RadioButton { Content = mLabel, GroupName = "welcome-vmode", Style = S("Lumina.Seg.Item"), IsChecked = mVal == curMode };
            AutomationProperties.SetName(rb, mLabel);
            rb.Click += (_, _) =>
            {
                AppSettings.Set("voice.mode", mVal);
                pttRow.Visibility = mVal == "ptt" ? Visibility.Visible : Visibility.Collapsed;
            };
            modePanel.Children.Add(rb);
        }
        pttRow.Visibility = curMode == "ptt" ? Visibility.Visible : Visibility.Collapsed;
        var modeGroup = new Border { Style = S("Lumina.Group"), CornerRadius = new CornerRadius(12), Padding = new Thickness(3), Child = modePanel, HorizontalAlignment = HorizontalAlignment.Left };
        var modeLine = new StackPanel { Orientation = Orientation.Horizontal };
        modeLine.Children.Add(modeGroup);
        modeLine.Children.Add(pttRow);
        details.Children.Add(FieldCaption("How it listens"));
        details.Children.Add(modeLine);

        var micLine = new StackPanel { Margin = new Thickness(0, 14, 0, 0) };
        micLine.Children.Add(FieldCaption("Microphone"));
        var mics = VoiceInput.GetMicrophones();
        var micBox = new ComboBox { HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 240, MinHeight = 34 };
        AutomationProperties.SetName(micBox, "Microphone");
        if (mics.Count == 0)
        {
            micBox.Items.Add("No microphone detected");
            micBox.SelectedIndex = 0;
            micBox.IsEnabled = false;
        }
        else
        {
            foreach (var m in mics) micBox.Items.Add(m.Name);
            int savedMic = int.TryParse(AppSettings.Get("voice.micIndex"), out int mi) ? mi : 0;
            micBox.SelectedIndex = Math.Clamp(savedMic, 0, mics.Count - 1);
            micBox.SelectionChanged += (_, _) =>
            {
                if (micBox.SelectedIndex >= 0 && micBox.SelectedIndex < mics.Count)
                {
                    var selectedMic = mics[micBox.SelectedIndex].Index;
                    AppSettings.Set("voice.micIndex", selectedMic.ToString());
                    _micMonitor.SwitchDeviceIfRunning(selectedMic);
                }
            };
        }
        micLine.Children.Add(micBox);

        var sensHeader = new Grid { Margin = new Thickness(0, 12, 0, 4) };
        sensHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        sensHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var sensCaption = FieldCaption("Microphone sensitivity");
        sensCaption.Margin = new Thickness(0);
        var sensValue = new TextBlock { Style = S("Lumina.Text.Caption"), VerticalAlignment = VerticalAlignment.Center };
        sensHeader.Children.Add(sensCaption);
        Grid.SetColumn(sensValue, 1);
        sensHeader.Children.Add(sensValue);

        var sensSlider = new Slider
        {
            Style = S("Lumina.Slider"),
            Minimum = 0,
            Maximum = 100,
            SmallChange = 5,
            LargeChange = 10,
            TickFrequency = 5,
            IsSnapToTickEnabled = true,
            Value = Math.Clamp(AppSettings.Num("voice.sensitivity"), 0, 100),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetName(sensSlider, "Microphone sensitivity");
        void PaintSensFill()
        {
            if (sensSlider.Template?.FindName("Fill", sensSlider) is not Border fill) return;
            var frac = (sensSlider.Value - sensSlider.Minimum) / (sensSlider.Maximum - sensSlider.Minimum);
            fill.Width = Math.Max(0, frac * (sensSlider.ActualWidth - 16) + 8);
        }
        void UpdateSensText() => sensValue.Text = $"{(int)Math.Round(sensSlider.Value)}%";
        UpdateSensText();
        sensSlider.Loaded += (_, _) => PaintSensFill();
        sensSlider.SizeChanged += (_, _) => PaintSensFill();
        sensSlider.ValueChanged += (_, _) =>
        {
            UpdateSensText();
            PaintSensFill();
            AppSettings.Set("voice.sensitivity", ((int)Math.Round(sensSlider.Value)).ToString());
        };

        var listenBtn = new Button
        {
            Content = _micMonitor.IsRunning ? "Stop listening" : "Listen",
            Style = S(_micMonitor.IsRunning ? "Lumina.Btn.Primary" : "Lumina.Btn.Secondary"),
            MinHeight = 34,
            Padding = new Thickness(14, 0, 14, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 10, 0, 0),
            IsEnabled = mics.Count > 0,
        };
        AutomationProperties.SetName(listenBtn, "Listen to microphone");
        var listenStatus = new TextBlock
        {
            Style = S("Lumina.Text.Caption"),
            Margin = new Thickness(0, 6, 0, 0),
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed,
        };
        void SyncListenBtn()
        {
            bool active = _micMonitor.IsRunning;
            listenBtn.Content = active ? "Stop listening" : "Listen";
            listenBtn.Style = S(active ? "Lumina.Btn.Primary" : "Lumina.Btn.Secondary");
        }
        listenBtn.Click += (_, _) =>
        {
            int micIdx = int.TryParse(AppSettings.Get("voice.micIndex"), out int mi2) ? mi2 : 0;
            bool active = _micMonitor.Toggle(micIdx, out var err);
            SyncListenBtn();
            if (err != null)
            {
                listenStatus.Text = err;
                listenStatus.Visibility = Visibility.Visible;
            }
            else if (active)
            {
                listenStatus.Text = "Listening to microphone. Click Stop listening to turn it off.";
                listenStatus.Visibility = Visibility.Visible;
            }
            else
            {
                listenStatus.Text = "";
                listenStatus.Visibility = Visibility.Collapsed;
            }
        };

        micLine.Children.Add(sensHeader);
        micLine.Children.Add(sensSlider);
        micLine.Children.Add(listenBtn);
        micLine.Children.Add(listenStatus);
        details.Children.Add(micLine);
        details.Children.Add(new TextBlock
        {
            Text = "Nova Media opens the microphone only while voice control is on.",
            Style = S("Lumina.Text.Caption"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 12, 0, 0),
        });

        if (string.IsNullOrWhiteSpace(AppSettings.Get("voice.player")))
        {
            AppSettings.Set("voice.player", _selectedPlayer);
            AppSettings.Set("voice.commands", VoiceCommands.Serialize(VoiceCommands.ForPlayer(_selectedPlayer)));
        }

        void SyncEnabled()
        {
            bool on = onButtons[0].IsChecked == true;
            AppSettings.Set("voice.enabled", on ? "true" : "false");
            details.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            offNote.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        }
        SyncEnabled();
        left.Children.Add(details);
        Put(columns, left, 0);

        // Right: toggle between the chosen player's commands (default) and Nova Media app-wide commands
        var playerCmds = VoiceCommands.Parse(AppSettings.Get("voice.commands")).Where(x => x.Enabled).ToList();
        var appCmds = VoiceCommands.ParseApp(AppSettings.Get("voice.appCommands")).Where(x => x.Enabled).ToList();

        var right = new StackPanel();
        var tabRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 0, 0, 12),
        };
        var tabPlayer = new RadioButton
        {
            Content = playerLabel + " Commands",
            GroupName = "welcome-voice-cmds",
            Style = S("Lumina.Seg.Item"),
            IsChecked = true,
            Margin = new Thickness(0, 0, 6, 0),
        };
        AutomationProperties.SetName(tabPlayer, playerLabel + " Commands");
        var tabNova = new RadioButton
        {
            Content = "NOVA Command",
            GroupName = "welcome-voice-cmds",
            Style = S("Lumina.Seg.Item"),
            IsChecked = false,
        };
        AutomationProperties.SetName(tabNova, "NOVA Command");
        tabRow.Children.Add(tabPlayer);
        tabRow.Children.Add(tabNova);
        right.Children.Add(tabRow);

        var cmdHeading = new TextBlock
        {
            Style = S("Lumina.Text.Label"),
            FontWeight = FontWeights.SemiBold,
            FontSize = 14,
            Margin = new Thickness(0, 0, 0, 10),
        };
        right.Children.Add(cmdHeading);

        var chips = new UniformGrid { Columns = 2 };
        right.Children.Add(chips);

        void RenderCommands(bool showNova)
        {
            chips.Children.Clear();
            chips.Columns = showNova ? 1 : 2;
            if (showNova)
            {
                cmdHeading.Text = "Say this to control Nova Media";
                foreach (var c in appCmds)
                    chips.Children.Add(CommandChip(c.Phrase, VoiceCommands.FindAppAction(c.Target)?.Label ?? c.Target, wide: true));
            }
            else
            {
                cmdHeading.Text = "Say this to control " + playerLabel;
                foreach (var c in playerCmds)
                    chips.Children.Add(CommandChip(c.Phrase, Shortcuts.Display(c.Target), wide: false));
            }
        }
        tabPlayer.Checked += (_, _) => RenderCommands(showNova: false);
        tabNova.Checked += (_, _) => RenderCommands(showNova: true);
        RenderCommands(showNova: false);

        right.Children.Add(new TextBlock
        {
            Text = "Change phrases and customise commands in Settings, Voice.",
            Style = S("Lumina.Text.Caption"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 6, 0, 0),
        });
        Put(columns, PanelBox(right), 1);

        panel.Children.Add(columns);
        return panel;
    }

    static Border CommandChip(string phrase, string action, bool wide = false)
    {
        if (wide)
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12, GridUnitType.Pixel) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.15, GridUnitType.Star) });

            var pText = new TextBlock
            {
                Text = phrase,
                Style = S("Lumina.Text.Label"),
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
            };
            var aText = new TextBlock
            {
                Text = action,
                Style = S("Lumina.Text.Caption"),
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Right,
                TextAlignment = TextAlignment.Right,
                TextWrapping = TextWrapping.Wrap,
            };
            Grid.SetColumn(pText, 0);
            Grid.SetColumn(aText, 2);
            grid.Children.Add(pText);
            grid.Children.Add(aText);

            return new Border
            {
                Margin = new Thickness(0, 0, 0, 5),
                Padding = new Thickness(10, 5, 10, 5),
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(1),
                Background = B("Lumina.Brush.Surface"),
                BorderBrush = B("Lumina.Brush.Border"),
                Child = grid,
            };
        }

        var act = new TextBlock
        {
            Text = action,
            Style = S("Lumina.Text.Caption"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 0, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 120,
        };
        DockPanel.SetDock(act, Dock.Right);
        var dp = new DockPanel();
        dp.Children.Add(act);
        dp.Children.Add(new TextBlock
        {
            Text = phrase,
            Style = S("Lumina.Text.Label"),
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        return new Border
        {
            Margin = new Thickness(0, 0, 8, 6),
            Padding = new Thickness(9, 5, 9, 5),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Background = B("Lumina.Brush.Surface"),
            BorderBrush = B("Lumina.Brush.Border"),
            Child = dp,
        };
    }

    UIElement BuildKeysStep()
    {
        var panel = new StackPanel();
        panel.Children.Add(StepHeader(
            "Artwork, ratings & subtitles (optional)",
            "Choose your subtitle service and language, and paste free keys if you want artwork, ratings and downloads."));

        var columns = TwoColumns(14);

        // Left: artwork and ratings
        var metaStack = new StackPanel();
        metaStack.Children.Add(new TextBlock
        {
            Text = "Artwork & ratings",
            Style = S("Lumina.Text.Label"),
            FontWeight = FontWeights.SemiBold,
            FontSize = 14,
            Margin = new Thickness(0, 0, 0, 10),
        });
        foreach (var svc in Lumina.Metadata.KeyCheck.Services.Where(s => s.Key is "tmdbKey" or "omdbKey"))
            metaStack.Children.Add(KeyRow(svc));
        Put(columns, PanelBox(metaStack), 0);

        // Right: subtitles (source, language and the active service key)
        var subStack = new StackPanel();
        subStack.Children.Add(new TextBlock
        {
            Text = "Subtitles",
            Style = S("Lumina.Text.Label"),
            FontWeight = FontWeights.SemiBold,
            FontSize = 14,
            Margin = new Thickness(0, 0, 0, 10),
        });

        var curSource = AppSettings.Get("subtitles.source") == "subsource" ? "subsource" : "opensubtitles";
        var keySlot = new ContentPresenter { Margin = new Thickness(0, 12, 0, 0) };
        void ShowActiveSubKey(string src)
        {
            var svcKey = src == "subsource" ? "subsourceKey" : "openSubtitlesKey";
            var svc = Lumina.Metadata.KeyCheck.Services.FirstOrDefault(s => s.Key == svcKey);
            keySlot.Content = svc != null ? KeyRow(svc) : null;
        }

        subStack.Children.Add(FieldCaption("Service"));
        var srcPanel = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var (val, label) in new[] { ("opensubtitles", "OpenSubtitles"), ("subsource", "Subsource") })
        {
            var rb = new RadioButton { Content = label, GroupName = "welcome-subsrc", Style = S("Lumina.Seg.Item"), IsChecked = val == curSource };
            AutomationProperties.SetName(rb, "Subtitle service " + label);
            rb.Click += (_, _) =>
            {
                AppSettings.Set("subtitles.source", val);
                ShowActiveSubKey(val);
            };
            srcPanel.Children.Add(rb);
        }
        var srcSeg = new Border { Style = S("Lumina.Group"), CornerRadius = new CornerRadius(12), Padding = new Thickness(3), Child = srcPanel, HorizontalAlignment = HorizontalAlignment.Left };
        subStack.Children.Add(srcSeg);

        var langPresets = new (string Code, string Name)[]
        {
            ("fa,en", "Persian + English (fa,en)"),
            ("fa", "Persian (fa)"),
            ("en", "English (en)"),
            ("en,fa", "English + Persian (en,fa)"),
            ("ar", "Arabic (ar)"),
            ("tr", "Turkish (tr)"),
            ("es", "Spanish (es)"),
            ("fr", "French (fr)"),
            ("de", "German (de)"),
        };
        var curLang = AppSettings.Get("subtitleLanguages");
        if (string.IsNullOrWhiteSpace(curLang)) curLang = "en";

        var langCodeBox = new TextBox
        {
            Style = S("Lumina.Input"),
            Width = 84,
            MinHeight = 34,
            Text = curLang,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0),
            ToolTip = "Language codes (e.g. fa,en)",
        };
        AutomationProperties.SetName(langCodeBox, "Subtitle language code");
        langCodeBox.LostFocus += (_, _) =>
        {
            var v = langCodeBox.Text.Trim();
            if (v.Length > 0) AppSettings.Set("subtitleLanguages", v);
        };

        var langBox = new ComboBox { MinWidth = 210, MinHeight = 34 };
        AutomationProperties.SetName(langBox, "Download language");
        foreach (var p in langPresets) langBox.Items.Add(p.Name);
        int matchIdx = Array.FindIndex(langPresets, p => string.Equals(p.Code, curLang, StringComparison.OrdinalIgnoreCase));
        if (matchIdx >= 0) langBox.SelectedIndex = matchIdx;
        langBox.SelectionChanged += (_, _) =>
        {
            if (langBox.SelectedIndex >= 0 && langBox.SelectedIndex < langPresets.Length)
            {
                var code = langPresets[langBox.SelectedIndex].Code;
                langCodeBox.Text = code;
                AppSettings.Set("subtitleLanguages", code);
            }
        };
        var langLine = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0) };
        langLine.Children.Add(langBox);
        langLine.Children.Add(langCodeBox);
        subStack.Children.Add(FieldCaption("Download language"));
        subStack.Children.Add(langLine);

        ShowActiveSubKey(curSource);
        subStack.Children.Add(keySlot);
        Put(columns, PanelBox(subStack), 1);

        panel.Children.Add(columns);
        return panel;
    }

    UIElement BuildThemeStep()
    {
        var panel = new StackPanel();
        panel.Children.Add(StepHeader(
            "Make it yours",
            "Choose a theme and an accent colour. Changes apply immediately."));

        var theme = new StackPanel { Orientation = Orientation.Horizontal };
        var current = AppSettings.Get("general.theme");
        var accents = SettingsView.AccentRow(AppSettings.Get("general.accent"), hex => { AppSettings.Set("general.accent", hex); Accent.Apply(hex); }, "welcome-accent");
        accents.Margin = new Thickness(0, 14, 0, 0);
        foreach (var (v, label) in new[] { ("dark", "Dark"), ("light", "Light"), ("aurora", "Neon Aurora"), ("system", "Match Windows") })
        {
            var rb = new RadioButton { Content = label, GroupName = "welcome-theme", Style = S("Lumina.Seg.Item"), IsChecked = v == current };
            AutomationProperties.SetName(rb, "Theme " + label);
            rb.Click += (_, _) =>
            {
                AppSettings.Set("general.theme", v);
                if (v == "aurora")
                {
                    AppSettings.Set("general.accent", Accent.NeonHex);
                    SettingsView.SelectAccent(accents, Accent.NeonHex);
                }
                Lumina.Themes.ThemeManager.Apply();
            };
            theme.Children.Add(rb);
        }
        var segmented = new Border { Style = S("Lumina.Group"), CornerRadius = new CornerRadius(12), Padding = new Thickness(3), Child = theme, HorizontalAlignment = HorizontalAlignment.Left };
        panel.Children.Add(segmented);
        panel.Children.Add(accents);
        return panel;
    }

    /// <summary>One service: its name, the key (saved as it is typed), Test, and a link to get a free key.</summary>
    FrameworkElement KeyRow(Lumina.Metadata.KeyCheck.Service svc)
    {
        var box = new Wpf.Ui.Controls.PasswordBox { RevealButtonEnabled = true, Password = Lumina.Metadata.Config.Raw(svc.Key), PlaceholderText = svc.Name + " key", MinWidth = 0, MinHeight = 34 };
        AutomationProperties.SetName(box, svc.Name + " key");
        var test = new Button { Content = "Test", Style = S("Lumina.Btn.Secondary"), MinHeight = 34, Padding = new Thickness(14, 0, 14, 0), Margin = new Thickness(8, 0, 0, 0) };
        AutomationProperties.SetName(test, "Test " + svc.Name + " key");

        var link = new TextBlock { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
        var a = new System.Windows.Documents.Hyperlink(new System.Windows.Documents.Run("Get a key")) { NavigateUri = new Uri(svc.SignUp) };
        a.RequestNavigate += (_, e) => { try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true }); } catch (System.ComponentModel.Win32Exception) { } };
        AutomationProperties.SetName(a, "Get a key for " + svc.Name);
        a.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "Lumina.Brush.Accent");
        link.Inlines.Add(a);

        var note = new TextBlock { Text = svc.What, Style = S("Lumina.Text.Caption"), Margin = new Thickness(0, 5, 0, 0), TextWrapping = TextWrapping.Wrap, MaxHeight = 34 };

        void Save()
        {
            var v = box.Password.Trim();
            if (svc.Key == "omdbKey")
            {
                var extracted = Lumina.Metadata.Omdb.ExtractKey(v);
                if (extracted != v) { v = extracted; box.Password = v; }
            }
            if (v != Lumina.Metadata.Config.Raw(svc.Key)) AppSettings.Set(svc.Key, v);
        }
        box.LostFocus += (_, _) => Save();
        test.Click += async (_, _) =>
        {
            Save();
            test.IsEnabled = false; note.Text = "Checking " + svc.Name + "...";
            var problem = await Lumina.Metadata.KeyCheck.TestAsync(svc);
            note.Text = problem ?? svc.Name + " key works";
            note.SetResourceReference(TextBlock.ForegroundProperty, problem == null ? "Lumina.Brush.Text" : "Lumina.Brush.Danger");
            test.IsEnabled = true;
        };

        var head = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(new TextBlock { Text = svc.Name, Style = S("Lumina.Text.Label"), FontWeight = FontWeights.Medium, FontSize = 13, VerticalAlignment = VerticalAlignment.Center });
        Grid.SetColumn(link, 1);
        head.Children.Add(link);

        var line = new Grid();
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        line.Children.Add(box);
        Grid.SetColumn(test, 1);
        line.Children.Add(test);

        return new StackPanel { Margin = new Thickness(0, 0, 0, 12), Children = { head, line, note } };
    }

    // ===== Air mouse / remote navigation: arrows walk the controls, Enter presses, Back goes one step back =====

    void OnNavKey(object sender, KeyEventArgs e)
    {
        var focused = Keyboard.FocusedElement as DependencyObject;

        // An open drop-down owns the arrows, Enter and Escape until it closes.
        if (focused != null && FindAncestor<ComboBox>(focused) is { IsDropDownOpen: true } combo)
        {
            if (e.Key == Key.Escape) { combo.IsDropDownOpen = false; e.Handled = true; }
            return;
        }

        switch (e.Key)
        {
            case Key.Escape:
            case Key.BrowserBack:
                if (_step > 0) ShowStep(_step - 1); else Close();
                e.Handled = true;
                return;

            case Key.Left or Key.Right or Key.Up or Key.Down:
                if (ArrowBelongsToField(focused, e.Key)) return;
                MoveFocus(focused as FrameworkElement, e.Key);
                e.Handled = true;
                return;

            case Key.Enter:
                if (focused is ComboBox closed) { closed.IsDropDownOpen = true; e.Handled = true; return; }
                e.Handled = ActivateFocused(focused as FrameworkElement);
                return;
        }
    }

    /// <summary>Left and Right move the caret inside a text field, so they are left to the field.</summary>
    static bool ArrowBelongsToField(DependencyObject? focused, Key key)
    {
        if (focused == null) return false;
        if (focused is Slider)
            return key is Key.Left or Key.Right;
        if (FindAncestor<Wpf.Ui.Controls.PasswordBox>(focused) != null)
            return key is Key.Left or Key.Right;
        if (focused is TextBox tb)
        {
            return key switch
            {
                Key.Left => tb.CaretIndex > 0 || tb.SelectionLength > 0,
                Key.Right => tb.CaretIndex < tb.Text.Length || tb.SelectionLength > 0,
                _ => false,
            };
        }
        return false;
    }

    /// <summary>Presses the control under the focus: buttons, switches, cards, and drop-downs.</summary>
    bool ActivateFocused(FrameworkElement? focused)
    {
        switch (focused)
        {
            case ComboBox cb:
                cb.IsDropDownOpen = true;
                return true;
            case RadioButton rb when rb.IsEnabled:
                rb.IsChecked = true;
                rb.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                return true;
            case CheckBox cb when cb.IsEnabled:
                cb.IsChecked = !(cb.IsChecked ?? false);
                cb.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                return true;
            case ButtonBase b when b.IsEnabled:
                if (UIElementAutomationPeer.CreatePeerForElement(b) is { } bp && bp.GetPattern(PatternInterface.Invoke) is IInvokeProvider invoke)
                    invoke.Invoke();
                else
                    b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                return true;
        }
        if (focused == null) { NextBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); return true; }
        return false;
    }

    void FocusStepStart()
    {
        if (StepHost.Content is not DependencyObject content) return;
        var items = new List<FrameworkElement>();
        CollectNav(content, items);
        items.FirstOrDefault()?.Focus();
    }

    static List<FrameworkElement> NavItems(DependencyObject root)
    {
        var list = new List<FrameworkElement>();
        CollectNav(root, list);
        return list;
    }

    static void CollectNav(DependencyObject root, List<FrameworkElement> into)
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is FrameworkElement fe && fe.Focusable && fe.IsVisible && fe.IsEnabled && fe.IsHitTestVisible
                && fe.ActualWidth > 0 && fe.ActualHeight > 0 && fe.TemplatedParent == null)
                into.Add(fe);
            if (child is UIElement { IsVisible: true })
                CollectNav(child, into);
        }
    }

    /// <summary>Moves the focus to the nearest control in the pressed direction, measured on screen.</summary>
    void MoveFocus(FrameworkElement? from, Key key)
    {
        if (Content is not DependencyObject root) return;
        var items = NavItems(root);
        if (from == null || !items.Contains(from))
        {
            var start = StepHost.Content is DependencyObject content ? NavItems(content).FirstOrDefault() : items.FirstOrDefault();
            start?.Focus();
            return;
        }

        var origin = Bounds(from);
        if (origin.IsEmpty) return;
        var originCentre = new Point(origin.Left + origin.Width / 2, origin.Top + origin.Height / 2);
        bool horizontal = key is Key.Left or Key.Right;

        // Only the controls on the pressed side, nearest first.
        var candidates = new List<(FrameworkElement Item, double Score)>();
        foreach (var item in items)
        {
            if (ReferenceEquals(item, from)) continue;
            var r = Bounds(item);
            if (r.IsEmpty) continue;
            var centre = new Point(r.Left + r.Width / 2, r.Top + r.Height / 2);
            double primary, secondary;
            switch (key)
            {
                case Key.Left:
                    if (centre.X >= originCentre.X) continue;
                    primary = Math.Abs(originCentre.X - centre.X); secondary = Math.Abs(originCentre.Y - centre.Y);
                    break;
                case Key.Right:
                    if (centre.X <= originCentre.X) continue;
                    primary = Math.Abs(centre.X - originCentre.X); secondary = Math.Abs(originCentre.Y - centre.Y);
                    break;
                case Key.Up:
                    if (centre.Y >= originCentre.Y) continue;
                    primary = Math.Abs(originCentre.Y - centre.Y); secondary = Math.Abs(originCentre.X - centre.X);
                    break;
                default:
                    if (centre.Y <= originCentre.Y) continue;
                    primary = Math.Abs(centre.Y - originCentre.Y); secondary = Math.Abs(centre.X - originCentre.X);
                    break;
            }
            candidates.Add((item, primary + secondary * 2));
        }

        // A row of choices (a horizontal StackPanel) keeps Left and Right to itself, so the arrows walk the row
        // and never jump sideways into another group. Up and Down leave the row.
        if (horizontal)
        {
            var row = HorizontalRow(from);
            if (row != null)
            {
                var inside = candidates.Where(c => IsInside(c.Item, row)).ToList();
                if (inside.Count > 0)
                {
                    candidates = inside;
                }
                else
                {
                    // At the edge of a choice row: allow crossing into a neighbouring column inside the step (e.g. Voice settings -> Command tabs).
                    var inStep = candidates.Where(c => IsInside(c.Item, StepHost) && !IsInside(c.Item, row)).ToList();
                    candidates = inStep;
                }
            }
        }
        else
        {
            // Up and Down stay in the step content while it has a control in that direction, so the tab bar and the
            // footer buttons are only reached at the edges.
            var inStep = candidates.Where(c => IsInside(c.Item, StepHost)).ToList();
            if (inStep.Count > 0)
            {
                // Coming from the tab bar or the footer, land on the nearest edge line of the step, so the
                // arrows walk the content in reading order instead of jumping to a far corner.
                if (!IsInside(from, StepHost))
                {
                    double Edge(Rect r) => key == Key.Down ? r.Top : r.Bottom;
                    var edge = key == Key.Down ? inStep.Min(c => Edge(Bounds(c.Item))) : inStep.Max(c => Edge(Bounds(c.Item)));
                    var line = inStep.Where(c => Math.Abs(Edge(Bounds(c.Item)) - edge) <= 10).ToList();
                    if (line.Count > 0) inStep = line;
                }
                candidates = inStep;
            }
        }

        FrameworkElement? best = null;
        double bestScore = double.MaxValue;
        foreach (var (item, score) in candidates)
        {
            if (score < bestScore) { bestScore = score; best = item; }
        }
        if (best == null) return;
        best.Focus();
        best.BringIntoView();
    }

    /// <summary>The horizontal panel that holds the control, when that panel is a row of choices.</summary>
    static StackPanel? HorizontalRow(DependencyObject? from)
    {
        var d = from;
        while (d != null)
        {
            var parent = VisualTreeHelper.GetParent(d);
            if (parent is StackPanel sp && sp.Orientation == Orientation.Horizontal && sp.Children.Count > 1) return sp;
            d = parent;
        }
        return null;
    }

    static bool IsInside(DependencyObject? child, DependencyObject? container)
    {
        while (child != null)
        {
            if (ReferenceEquals(child, container)) return true;
            child = VisualTreeHelper.GetParent(child);
        }
        return false;
    }

    Rect Bounds(FrameworkElement fe)
    {
        if (Content is not Visual root) return Rect.Empty;
        try
        {
            var p = fe.TransformToAncestor(root);
            return p.TransformBounds(new Rect(0, 0, fe.ActualWidth, fe.ActualHeight));
        }
        catch (InvalidOperationException)
        {
            return Rect.Empty;
        }
    }

    static T? FindAncestor<T>(DependencyObject? d) where T : DependencyObject
    {
        while (d != null)
        {
            if (d is T t) return t;
            d = VisualTreeHelper.GetParent(d);
        }
        return null;
    }

    void OnSkip(object sender, RoutedEventArgs e) => Close();
    void OnBack(object sender, RoutedEventArgs e) => ShowStep(_step - 1);
    void OnNext(object sender, RoutedEventArgs e)
    {
        if (_step < _tabButtons.Count - 1) ShowStep(_step + 1);
        else Close();
    }
}
