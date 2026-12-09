using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Lumina.Player;
using Lumina.Settings;
using Lumina.Voice;

namespace Lumina;

/// <summary>
/// Stepped first-run setup wizard: Library folder, Player selection, Offline Voice setup, Metadata keys, and Theme.
/// Everything is optional and live-saved.
/// </summary>
public partial class WelcomeWindow : Window
{
    readonly Func<string?> _pickFolder;
    readonly List<Button> _tabButtons = new();
    int _step;

    string _folderAdded = "";
    string _selectedPlayer;

    public WelcomeWindow(Window? owner, Func<string?> pickFolder)
    {
        InitializeComponent();
        if (owner != null) Owner = owner;
        DialogNav.Attach(this);
        _pickFolder = pickFolder;
        MaxHeight = Math.Max(620, SystemParameters.WorkArea.Height - 24);

        _selectedPlayer = AppSettings.Get("player.external");
        if (string.IsNullOrWhiteSpace(_selectedPlayer) || string.Equals(_selectedPlayer, "Nova Media", StringComparison.OrdinalIgnoreCase))
            _selectedPlayer = "lumina";

        BuildTabs();
        ShowStep(0);
        Loaded += (_, _) => PositionWindow();
        SizeChanged += (_, _) => PositionWindow();
        Closed += (_, _) => { if (Owner is MainWindow mw) mw.ApplyVoiceSettings(); };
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
    }

    static StackPanel StepHeader(string title, string body) => new()
    {
        Margin = new Thickness(0, 0, 0, 16),
        Children =
        {
            new TextBlock { Text = title, Style = S("Lumina.Text.Section"), FontSize = 18 },
            new TextBlock { Text = body, Style = S("Lumina.Text.Muted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0), LineHeight = 20 },
        },
    };

    UIElement BuildLibraryStep()
    {
        var panel = new StackPanel();
        panel.Children.Add(StepHeader(
            "Point Nova Media at your videos",
            "Choose the folder or NAS share where your films and shows live. Nova Media only reads it — no file is ever moved, renamed, or uploaded."));

        var btn = new Button
        {
            Content = string.IsNullOrEmpty(_folderAdded) ? "Choose a folder..." : "Add another folder...",
            Style = S("Lumina.Btn.Primary"),
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        var note = new TextBlock
        {
            Style = S("Lumina.Text.Label"),
            Margin = new Thickness(0, 12, 0, 0),
            TextWrapping = TextWrapping.Wrap,
            Text = string.IsNullOrEmpty(_folderAdded) ? "" : $"Added {_folderAdded}. Nova Media is scanning it quietly in the background.",
            Visibility = string.IsNullOrEmpty(_folderAdded) ? Visibility.Collapsed : Visibility.Visible,
        };
        btn.Click += (_, _) =>
        {
            var path = _pickFolder();
            if (path == null) return;
            _folderAdded = path;
            note.Text = $"Added {path}. Nova Media is scanning it quietly in the background.";
            note.Visibility = Visibility.Visible;
            btn.Content = "Add another folder...";
        };
        panel.Children.Add(btn);
        panel.Children.Add(note);
        return panel;
    }

    UIElement BuildPlayerStep()
    {
        var panel = new StackPanel();
        panel.Children.Add(StepHeader(
            "Which player do you want to use?",
            "Nova Media includes a built-in player, or you can play files in your preferred external player. This also configures default Voice Command hotkeys."));

        var grid = new UniformGrid { Columns = 2 };
        var cards = new List<(string Id, Border Card, TextBlock Sub)>();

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
            MinHeight = 32,
            Padding = new Thickness(12, 4, 12, 4),
            Margin = new Thickness(12, 0, 0, 0),
        };
        var pathGrid = new Grid();
        pathGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        pathGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        pathGrid.Children.Add(pathLabel);
        Grid.SetColumn(browseBtn, 1);
        pathGrid.Children.Add(browseBtn);
        var pathBar = new Border
        {
            Margin = new Thickness(0, 4, 10, 0),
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
                card.SetResourceReference(Border.BorderBrushProperty, sel ? "Lumina.Brush.AccentGradient" : "Lumina.Brush.AuroraBorder");
                card.SetResourceReference(Border.BackgroundProperty, sel ? "Lumina.Brush.AccentDim" : "Lumina.Brush.SurfaceRaised");
                card.BorderThickness = new Thickness(sel ? 2 : 1);
                if (id == "lumina")
                {
                    sub.Text = sel ? "Selected · Built-in" : "Built-in player (recommended)";
                }
                else
                {
                    var found = ResolvePlayerPath(id);
                    if (sel)
                        sub.Text = found != null ? "Selected · Ready" : (id == "custom" ? "Selected · Choose .exe below" : "Selected · Not found (browse below)");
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
            var title = new TextBlock { Text = p.Label, Style = S("Lumina.Text.Label"), FontWeight = FontWeights.SemiBold, FontSize = 15 };
            var sub = new TextBlock { Style = S("Lumina.Text.Caption"), Margin = new Thickness(0, 3, 0, 0) };
            var card = new Border
            {
                Margin = new Thickness(0, 0, 10, 10),
                Padding = new Thickness(16, 12, 16, 12),
                CornerRadius = new CornerRadius(12),
                Cursor = Cursors.Hand,
                Child = new StackPanel { Children = { title, sub } },
            };
            card.MouseLeftButtonUp += (_, _) =>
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
            "100% offline speech recognition on your PC. It stays completely off unless you enable it below."));

        // Master enable toggle
        var enableBox = new CheckBox
        {
            Content = "Enable voice commands",
            IsChecked = AppSettings.Bool("voice.enabled"),
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Foreground = B("Lumina.Brush.Text"),
            Margin = new Thickness(0, 0, 0, 14),
        };
        panel.Children.Add(enableBox);

        var offNote = new TextBlock
        {
            Text = "Voice recognition is off. No microphone is opened and no speech model is loaded until you turn it on.",
            Style = S("Lumina.Text.Muted"),
            TextWrapping = TextWrapping.Wrap,
        };

        var details = new StackPanel();

        // Mode selector (Push to talk vs Open) + PTT key
        var modeRow = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        var pttKey = AppSettings.Get("voice.pttKey");
        if (string.IsNullOrWhiteSpace(pttKey)) pttKey = "v";

        var pttRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var pttBtn = new Button
        {
            Content = $"Push-to-talk key: {Shortcuts.Display(pttKey)}",
            Style = S("Lumina.Btn.Secondary"),
            MinHeight = 34,
            Margin = new Thickness(12, 0, 0, 0),
        };
        pttBtn.Click += (_, _) =>
        {
            if (ConfirmDialog.CaptureKey(this, "Push to talk") is { } k)
            {
                pttKey = k;
                AppSettings.Set("voice.pttKey", k);
                pttBtn.Content = $"Push-to-talk key: {Shortcuts.Display(k)}";
            }
        };
        pttRow.Children.Add(pttBtn);

        var modePanel = new StackPanel { Orientation = Orientation.Horizontal };
        var curMode = AppSettings.Get("voice.mode") == "open" ? "open" : "ptt";
        foreach (var (mVal, mLabel) in new[] { ("ptt", "Push to talk"), ("open", "Open (Always listening)") })
        {
            var rb = new RadioButton { Content = mLabel, GroupName = "welcome-vmode", Style = S("Lumina.Seg.Item"), IsChecked = mVal == curMode };
            rb.Click += (_, _) =>
            {
                AppSettings.Set("voice.mode", mVal);
                pttRow.Visibility = mVal == "ptt" ? Visibility.Visible : Visibility.Collapsed;
            };
            modePanel.Children.Add(rb);
        }
        pttRow.Visibility = curMode == "ptt" ? Visibility.Visible : Visibility.Collapsed;
        var modeGroup = new Border { Style = S("Lumina.Group"), CornerRadius = new CornerRadius(12), Padding = new Thickness(3), Child = modePanel };
        modeRow.Children.Add(modeGroup);
        modeRow.Children.Add(pttRow);
        details.Children.Add(modeRow);

        // Microphone selector
        var micGrid = new Grid { Margin = new Thickness(0, 0, 0, 16) };
        micGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        micGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        micGrid.Children.Add(new TextBlock { Text = "Microphone:", Style = S("Lumina.Text.Label"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) });

        var mics = VoiceInput.GetMicrophones();
        var micBox = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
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
                    AppSettings.Set("voice.micIndex", mics[micBox.SelectedIndex].Index.ToString());
            };
        }
        Grid.SetColumn(micBox, 1);
        micGrid.Children.Add(micBox);
        details.Children.Add(micGrid);

        // Ensure player preset commands match the chosen player
        if (string.IsNullOrWhiteSpace(AppSettings.Get("voice.player")))
        {
            AppSettings.Set("voice.player", _selectedPlayer);
            AppSettings.Set("voice.commands", VoiceCommands.Serialize(VoiceCommands.ForPlayer(_selectedPlayer)));
        }

        // Player commands preview
        var playerCmds = VoiceCommands.Parse(AppSettings.Get("voice.commands"));
        details.Children.Add(new TextBlock
        {
            Text = $"Voice commands for {playerLabel}",
            Style = S("Lumina.Text.Label"),
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 2, 0, 8),
        });
        var pGrid = new UniformGrid { Columns = 2, Margin = new Thickness(0, 0, 0, 14) };
        foreach (var c in playerCmds.Where(x => x.Enabled))
            pGrid.Children.Add(CommandChip(c.Phrase, Shortcuts.Display(c.Target)));
        details.Children.Add(pGrid);

        // App control voice commands preview
        details.Children.Add(new TextBlock
        {
            Text = "Nova Media app control commands (work from any app)",
            Style = S("Lumina.Text.Label"),
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 2, 0, 8),
        });
        var aGrid = new UniformGrid { Columns = 2 };
        foreach (var a in VoiceCommands.AppActions)
            aGrid.Children.Add(CommandChip(a.DefaultPhrase, a.Label));
        details.Children.Add(aGrid);

        void SyncEnabled()
        {
            bool on = enableBox.IsChecked == true;
            AppSettings.Set("voice.enabled", on ? "true" : "false");
            details.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            offNote.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        }
        enableBox.Click += (_, _) => SyncEnabled();
        SyncEnabled();

        panel.Children.Add(offNote);
        panel.Children.Add(details);
        return panel;
    }

    static Border CommandChip(string phrase, string action)
    {
        var act = new TextBlock
        {
            Text = action,
            Style = S("Lumina.Text.Caption"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 175,
        };
        DockPanel.SetDock(act, Dock.Right);
        var dp = new DockPanel();
        dp.Children.Add(act);
        dp.Children.Add(new TextBlock
        {
            Text = phrase,
            Style = S("Lumina.Text.Label"),
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        return new Border
        {
            Margin = new Thickness(0, 0, 8, 6),
            Padding = new Thickness(10, 6, 10, 6),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Background = B("Lumina.Brush.SurfaceRaised"),
            BorderBrush = B("Lumina.Brush.Border"),
            Child = dp,
        };
    }

    UIElement BuildKeysStep()
    {
        var panel = new StackPanel();
        panel.Children.Add(StepHeader(
            "Artwork, ratings & subtitles (optional)",
            "Choose your subtitle service and preferred language, and optionally paste free API keys."));

        // Card 1: Artwork & Ratings (TMDB, OMDb)
        var metaCard = new Border
        {
            Margin = new Thickness(0, 0, 0, 14),
            Padding = new Thickness(16, 14, 16, 10),
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            Background = B("Lumina.Brush.SurfaceRaised"),
            BorderBrush = B("Lumina.Brush.Border"),
        };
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
        metaCard.Child = metaStack;
        panel.Children.Add(metaCard);

        // Card 2: Subtitles (Source + Language + Active Service Key)
        var subCard = new Border
        {
            Padding = new Thickness(16, 14, 16, 12),
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            Background = B("Lumina.Brush.SurfaceRaised"),
            BorderBrush = B("Lumina.Brush.Border"),
        };
        var subStack = new StackPanel();
        subStack.Children.Add(new TextBlock
        {
            Text = "Subtitles",
            Style = S("Lumina.Text.Label"),
            FontWeight = FontWeights.SemiBold,
            FontSize = 14,
            Margin = new Thickness(0, 0, 0, 10),
        });

        // Subtitle source segmented selector + active key slot
        var curSource = AppSettings.Get("subtitles.source") == "subsource" ? "subsource" : "opensubtitles";
        var keySlot = new ContentPresenter { Margin = new Thickness(0, 12, 0, 0) };
        void ShowActiveSubKey(string src)
        {
            var svcKey = src == "subsource" ? "subsourceKey" : "openSubtitlesKey";
            var svc = Lumina.Metadata.KeyCheck.Services.FirstOrDefault(s => s.Key == svcKey);
            keySlot.Content = svc != null ? KeyRow(svc) : null;
        }

        var srcPanel = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var (val, label) in new[] { ("opensubtitles", "OpenSubtitles"), ("subsource", "Subsource") })
        {
            var rb = new RadioButton { Content = label, GroupName = "welcome-subsrc", Style = S("Lumina.Seg.Item"), IsChecked = val == curSource };
            rb.Click += (_, _) =>
            {
                AppSettings.Set("subtitles.source", val);
                ShowActiveSubKey(val);
            };
            srcPanel.Children.Add(rb);
        }
        var srcSeg = new Border { Style = S("Lumina.Group"), CornerRadius = new CornerRadius(12), Padding = new Thickness(3), Child = srcPanel, HorizontalAlignment = HorizontalAlignment.Left };

        // Preferred language selector (preset ComboBox + editable custom code box)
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
            Width = 96,
            Text = curLang,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0),
            ToolTip = "Language codes (e.g. fa,en)",
        };
        System.Windows.Automation.AutomationProperties.SetName(langCodeBox, "Subtitle language code");
        langCodeBox.LostFocus += (_, _) =>
        {
            var v = langCodeBox.Text.Trim();
            if (v.Length > 0) AppSettings.Set("subtitleLanguages", v);
        };

        var langBox = new ComboBox { MinWidth = 200 };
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

        var topGrid = new Grid();
        topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var srcCol = new StackPanel { Margin = new Thickness(0, 0, 20, 0) };
        srcCol.Children.Add(new TextBlock { Text = "Service", Style = S("Lumina.Text.Caption"), Margin = new Thickness(0, 0, 0, 6) });
        srcCol.Children.Add(srcSeg);

        var langCol = new StackPanel();
        langCol.Children.Add(new TextBlock { Text = "Download language", Style = S("Lumina.Text.Caption"), Margin = new Thickness(0, 0, 0, 6) });
        var langRow = new DockPanel();
        DockPanel.SetDock(langCodeBox, Dock.Right);
        langRow.Children.Add(langCodeBox);
        langRow.Children.Add(langBox);
        langCol.Children.Add(langRow);

        Grid.SetColumn(langCol, 1);
        topGrid.Children.Add(srcCol);
        topGrid.Children.Add(langCol);

        ShowActiveSubKey(curSource);
        subStack.Children.Add(topGrid);
        subStack.Children.Add(keySlot);
        subCard.Child = subStack;
        panel.Children.Add(subCard);
        return panel;
    }

    UIElement BuildThemeStep()
    {
        var panel = new StackPanel();
        panel.Children.Add(StepHeader(
            "Make it yours",
            "Choose a theme and accent color. Changes apply immediately."));

        var theme = new StackPanel { Orientation = Orientation.Horizontal };
        var current = AppSettings.Get("general.theme");
        foreach (var (v, label) in new[] { ("dark", "Dark"), ("light", "Light"), ("aurora", "Neon Aurora"), ("system", "Match Windows") })
        {
            var rb = new RadioButton { Content = label, GroupName = "welcome-theme", Style = S("Lumina.Seg.Item"), IsChecked = v == current };
            System.Windows.Automation.AutomationProperties.SetName(rb, "Theme " + label);
            rb.Click += (_, _) => { AppSettings.Set("general.theme", v); Lumina.Themes.ThemeManager.Apply(); };
            theme.Children.Add(rb);
        }
        var segmented = new Border { Style = S("Lumina.Group"), CornerRadius = new CornerRadius(12), Padding = new Thickness(3), Child = theme, HorizontalAlignment = HorizontalAlignment.Left };
        var accents = SettingsView.AccentRow(AppSettings.Get("general.accent"), hex => { AppSettings.Set("general.accent", hex); Accent.Apply(hex); }, "welcome-accent");
        accents.Margin = new Thickness(0, 16, 0, 0);
        panel.Children.Add(segmented);
        panel.Children.Add(accents);
        return panel;
    }

    /// <summary>One service: its name and what it adds, the key (saved as it is typed), Test, and a link to get a free key.</summary>
    FrameworkElement KeyRow(Lumina.Metadata.KeyCheck.Service svc)
    {
        var box = new Wpf.Ui.Controls.PasswordBox { RevealButtonEnabled = true, Password = Lumina.Metadata.Config.Raw(svc.Key), PlaceholderText = svc.Name + " key", MinWidth = 0 };
        System.Windows.Automation.AutomationProperties.SetName(box, svc.Name + " key");
        var test = new Button { Content = "Test", Style = S("Lumina.Btn.Secondary"), MinHeight = 34, Margin = new Thickness(8, 0, 0, 0) };
        System.Windows.Automation.AutomationProperties.SetName(test, "Test " + svc.Name + " key");
        var link = new TextBlock { Margin = new Thickness(10, 0, 2, 0), VerticalAlignment = VerticalAlignment.Center };
        var a = new System.Windows.Documents.Hyperlink(new System.Windows.Documents.Run("Get a key")) { NavigateUri = new Uri(svc.SignUp) };
        a.RequestNavigate += (_, e) => { try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true }); } catch (System.ComponentModel.Win32Exception) { } };
        System.Windows.Automation.AutomationProperties.SetName(a, "Get a key for " + svc.Name);
        a.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "Lumina.Brush.Accent");
        link.Inlines.Add(a);
        var note = new TextBlock { Text = svc.What, Style = S("Lumina.Text.Caption"), Margin = new Thickness(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap };

        void Save() { if (box.Password.Trim() != Lumina.Metadata.Config.Raw(svc.Key)) AppSettings.Set(svc.Key, box.Password.Trim()); }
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

        var line = new Grid();
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var title = new TextBlock { Text = svc.Name, Style = S("Lumina.Text.Label"), FontWeight = FontWeights.Medium, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(box, 1); Grid.SetColumn(test, 2); Grid.SetColumn(link, 3);
        line.Children.Add(title); line.Children.Add(box); line.Children.Add(test); line.Children.Add(link);
        return new StackPanel { Margin = new Thickness(0, 0, 0, 10), Children = { line, note } };
    }

    void OnKey(object sender, KeyEventArgs e) { if (e.Key == Key.Escape) Close(); }
    void OnSkip(object sender, RoutedEventArgs e) => Close();
    void OnBack(object sender, RoutedEventArgs e) => ShowStep(_step - 1);
    void OnNext(object sender, RoutedEventArgs e)
    {
        if (_step < _tabButtons.Count - 1) ShowStep(_step + 1);
        else Close();
    }
}
