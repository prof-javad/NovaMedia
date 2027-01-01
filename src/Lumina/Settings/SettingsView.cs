using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Lumina.Metadata;
using Lumina.Voice;

namespace Lumina.Settings;

/// <summary>
/// The settings page, built from <see cref="Catalog"/>: category list and search on the left, rows on the right.
/// Every change is written to config.json straight away and announced through <see cref="Changed"/>.
/// </summary>
public sealed class SettingsView : UserControl
{
    public event Action<string>? Changed;          // setting key
    public event Action<string>? ActionRequested;  // SettingDef.Action of a button row
    public event Action<string>? CategoryChanged;  // active category id (or "" when searching)
    public event Action<string>? PreviewIntroRequested;
    public Func<bool>? IsMicMonitoring { get; set; }

    readonly StackPanel _rows = new() { Margin = new Thickness(0, 0, 0, 56) };
    readonly System.Windows.Controls.TextBox _search;
    readonly TextBlock _status = new() { Style = Res<Style>("Lumina.Text.Muted"), Margin = new Thickness(0, 0, 0, 14) };
    readonly Dictionary<string, System.Windows.Controls.RadioButton> _nav = new();
    SubtitlePreview? _subPreview;
    TextBlock? _namingWarning;
    string _category = Environment.GetEnvironmentVariable("LUMINA_CATEGORY") is { Length: > 0 } c0 && Catalog.Categories.Any(c => c.Id == c0) ? c0 : "general";

    static T Res<T>(string key) => (T)Application.Current.FindResource(key);

    public SettingsView()
    {
        var root = new Grid();
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(244) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var left = new DockPanel { Margin = new Thickness(0, 32, 20, 0) };
        _search = new System.Windows.Controls.TextBox { Style = Res<Style>("Lumina.Search"), Tag = "Search settings", Margin = new Thickness(0, 0, 0, 14) };
        System.Windows.Automation.AutomationProperties.SetName(_search, "Search settings");
        _search.TextChanged += (_, _) => { CategoryChanged?.Invoke(_search.Text.Trim().Length == 0 ? _category : ""); Rebuild(); };
        // same field as the top-bar search: Lumina.Search leaves a slot on the left for the magnifier
        var glass = new Wpf.Ui.Controls.SymbolIcon
        {
            Symbol = Wpf.Ui.Controls.SymbolRegular.Search20, FontSize = 16, HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0), IsHitTestVisible = false,
        };
        glass.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty, "Lumina.Brush.TextMuted");   // follows a theme switch
        var searchField = new Grid { Margin = _search.Margin, Children = { _search, glass } };
        _search.Margin = new Thickness(0);
        DockPanel.SetDock(searchField, Dock.Top);
        left.Children.Add(searchField);
        var navStack = new StackPanel { Margin = new Thickness(0, 0, 12, 16) };
        string? group = null;
        foreach (var c in Catalog.Categories)
        {
            if (c.Group != group)
            {
                group = c.Group;
                navStack.Children.Add(new TextBlock { Text = group, Style = Res<Style>("Lumina.Text.Caption"), Margin = new Thickness(12, navStack.Children.Count == 0 ? 0 : 16, 0, 6) });
            }
            var rb = new System.Windows.Controls.RadioButton
            {
                Content = c.Title, GroupName = "settings-nav", Style = Res<Style>("Lumina.Nav.Item"), Margin = new Thickness(0, 0, 0, 2),
                Tag = new Wpf.Ui.Controls.SymbolIcon { Symbol = Enum.Parse<Wpf.Ui.Controls.SymbolRegular>(c.Symbol), FontSize = 18 },
                IsChecked = c.Id == _category,
            };
            var id = c.Id;
            rb.Click += (_, _) => { _category = id; _search.Text = ""; CategoryChanged?.Invoke(id); Rebuild(); };
            _nav[id] = rb;
            navStack.Children.Add(rb);
        }
        left.Children.Add(new ScrollViewer { Content = navStack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        root.Children.Add(left);

        // Fixed-width column up to 820 so every category lines up, shrinking with the window below that.
        var page = new Grid { Margin = new Thickness(0, 0, 18, 0) };      // its own gutter, so the scroll bar never sits on the cards
        page.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MaxWidth = 820 });
        page.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var body = new StackPanel { Children = { _status, _rows } };
        page.Children.Add(body);
        var right = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = page };
        Grid.SetColumn(right, 1);
        root.Children.Add(right);
        Content = root;
        Rebuild();
    }

    /// <summary>Show a short message above the rows (validation, confirmation).</summary>
    public void Say(string text) => _status.Text = text;

    /// <summary>Redraw every row from the stored values, for example after "Reset picture".</summary>
    public void Reload() => Rebuild();

    /// <summary>Opens one category by id, for example "torrents" from the Discover Torrent panel.</summary>
    public void OpenCategory(string id)
    {
        if (!Catalog.Categories.Any(c => c.Id == id)) return;
        _category = id;
        if (_search.Text.Length > 0) _search.Text = "";
        foreach (var kv in _nav) kv.Value.IsChecked = kv.Key == id;
        CategoryChanged?.Invoke(id);
        Rebuild();
    }

    // ---------- layout ----------

    void Rebuild()
    {
        _rows.Children.Clear();
        _updaters.Clear();
        _status.Text = "";
        var q = _search.Text.Trim();
        IEnumerable<SettingDef> defs;
        if (q.Length == 0)
        {
            var cat = Catalog.Categories.First(c => c.Id == _category);
            _rows.Children.Add(new TextBlock { Text = cat.Heading, Style = Res<Style>("Lumina.Text.Page"), Margin = new Thickness(0, 0, 0, 22) });
            defs = Catalog.In(_category);
        }
        else
        {
            foreach (var r in _nav.Values) r.IsChecked = false;
            defs = Catalog.All.Where(d =>
                d.Label.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                (d.Help?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false) ||
                d.Section.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
            _rows.Children.Add(new TextBlock { Text = defs.Any() ? "Results" : "Nothing matches", Style = Res<Style>("Lumina.Text.Page"), Margin = new Thickness(0, 0, 0, 22) });
        }

        foreach (var section in defs.GroupBy(d => (d.Category, d.Section)))
        {
            var title = q.Length == 0 ? section.Key.Section : $"{Catalog.Categories.First(c => c.Id == section.Key.Category).Title}  ·  {section.Key.Section}";
            _rows.Children.Add(new TextBlock { Text = title, Style = Res<Style>("Lumina.Text.Caption"), Margin = new Thickness(6, 0, 0, 8) });
            if (section.Key is ("subtitles", "Appearance"))
            {
                // The sample line sits above the controls it reflects, and follows every change below.
                _subPreview = new SubtitlePreview { Margin = new Thickness(0, 0, 0, 14) };
                _rows.Children.Add(_subPreview);
            }
            var stack = new StackPanel();
            var first = true;
            foreach (var d in section)
            {
                if (!first) stack.Children.Add(new Border { Style = Res<Style>("Lumina.Hairline") });
                first = false;
                stack.Children.Add(Row(d));
            }
            _rows.Children.Add(new Border { Style = Res<Style>("Lumina.Group"), Margin = new Thickness(0, 0, 0, 28), Child = stack });
            if (section.Key is ("snapshots", "File names"))
            {
                // Live warning: a naming choice whose names do not describe themselves may
                // leave imported snapshots unrecognized, ungrouped and without Play from here.
                _namingWarning = new TextBlock
                {
                    Style = Res<Style>("Lumina.Text.Caption"), TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(6, -18, 6, 28),
                };
                _namingWarning.SetResourceReference(TextBlock.ForegroundProperty, "Lumina.Brush.Danger");
                _rows.Children.Add(_namingWarning);
                RefreshNamingWarning();
            }
        }
    }

    UIElement Row(SettingDef d)
    {
        var multiline = d.Kind == Kind.Multiline;
        var grid = new Grid { Margin = new Thickness(20, 14, 20, 14) };
        var labels = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 24, 0) };
        labels.Children.Add(new TextBlock { Text = d.Label, Style = Res<Style>("Lumina.Text.Label"), TextWrapping = TextWrapping.Wrap });
        if (d.Help is not null)
            labels.Children.Add(new TextBlock { Text = d.Help, Style = Res<Style>("Lumina.Text.Caption"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) });

        var svc = Lumina.Metadata.KeyCheck.Services.FirstOrDefault(s => s.Key == d.Key);
        TextBlock? keyStatus = null;
        if (svc is not null)
        {
            var metaLine = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 5, 0, 0) };
            var linkBlock = new TextBlock { FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
            linkBlock.Inlines.Add(KeyLink("Get a key", svc.SignUp, "Get a key for " + svc.Name));
            metaLine.Children.Add(linkBlock);
            keyStatus = new TextBlock { Style = Res<Style>("Lumina.Text.Caption"), FontSize = 12, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
            metaLine.Children.Add(keyStatus);
            labels.Children.Add(metaLine);
        }
        else if (d.Key == "traktClientId")
        {
            var linkBlock = new TextBlock { FontSize = 12, Margin = new Thickness(0, 5, 0, 0) };
            linkBlock.Inlines.Add(KeyLink("Open Trakt apps", "https://developer.trakt.tv/apps", "Open Trakt apps page"));
            labels.Children.Add(linkBlock);
        }

        var ctl = Control(d, svc, keyStatus);
        if (multiline || d.Kind == Kind.Swatches || d.Key == "interface.introVideo")
        {
            grid.Children.Add(new StackPanel { Children = { labels, ctl } });
            ctl.SetValue(MarginProperty, new Thickness(0, 12, 0, 0));
            return grid;
        }
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(labels);
        Grid.SetColumn((FrameworkElement)ctl, 1);
        ((FrameworkElement)ctl).VerticalAlignment = VerticalAlignment.Center;
        grid.Children.Add(ctl);
        return grid;
    }

    // Lets the host move a visible control when it changes a setting itself (a preset filling the bands).
    readonly Dictionary<string, Action<string>> _updaters = new();

    public void Refresh(string key) { if (_updaters.TryGetValue(key, out var u)) u(AppSettings.Get(key)); }

    void Commit(SettingDef d, string value)
    {
        if (d.Kind != Kind.Text && d.Kind != Kind.Secret && d.Kind != Kind.Multiline && AppSettings.Get(d.Key) == AppSettings.Normalize(d, value)) return;   // nothing changed, nothing to announce
        try { AppSettings.Set(d.Key, value); }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { Say("Could not save: " + ex.Message); return; }
        Changed?.Invoke(d.Key);
        if (d.Key == "voice.mode") Refresh("voice.pttKey");
        if (Lumina.Subtitles.SubtitleAppearance.IsAppearanceKey(d.Key))
            _subPreview?.Refresh(Lumina.Subtitles.SubtitleAppearance.FromSettings());
        if (d.Key is "snapshots.naming" or "snapshots.timeFormat" or "snapshots.template")
            RefreshNamingWarning();
    }

    void RefreshNamingWarning()
    {
        if (_namingWarning is null) return;
        var warning = Lumina.Snapshots.SnapshotNaming.NamingWarning(
            AppSettings.Get("snapshots.naming"), AppSettings.Get("snapshots.template"),
            AppSettings.Get("snapshots.timeFormat"));
        _namingWarning.Text = warning ?? "";
        _namingWarning.Visibility = warning is null ? Visibility.Collapsed : Visibility.Visible;
    }

    // ---------- controls ----------

    UIElement Control(SettingDef d, Lumina.Metadata.KeyCheck.Service? svc = null, TextBlock? keyStatus = null)
    {
        var value = AppSettings.Get(d.Key);
        if (d.Key == "subtitles.font") return FontRow(d, value);
        switch (d.Kind)
        {
            case Kind.Toggle:
            {
                var t = new ToggleButton { Style = Res<Style>("Lumina.Toggle"), IsChecked = value == "true" };
                System.Windows.Automation.AutomationProperties.SetName(t, d.Label);
                t.Click += (_, _) => Commit(d, t.IsChecked == true ? "true" : "false");
                return t;
            }
            case Kind.Choice:
            {
                var cb = new System.Windows.Controls.ComboBox
                {
                    Width = 300, ItemsSource = d.Choices, DisplayMemberPath = "Label", SelectedValuePath = "Value", SelectedValue = value,
                };
                System.Windows.Automation.AutomationProperties.SetName(cb, d.Label);
                cb.ToolTip = d.Choices!.FirstOrDefault(c => c.Value == value)?.Label;
                cb.SelectionChanged += (_, _) =>
                {
                    cb.ToolTip = (cb.SelectedItem as Choice)?.Label;
                    if (cb.SelectedValue is string s) Commit(d, s);
                };
                _updaters[d.Key] = v => cb.SelectedValue = v;
                return cb;
            }
            case Kind.Segmented:
            {
                var p = new StackPanel { Orientation = Orientation.Horizontal };
                foreach (var c in d.Choices!)
                {
                    var rb = new System.Windows.Controls.RadioButton { Content = c.Label, GroupName = d.Key, Style = Res<Style>("Lumina.Seg.Item"), IsChecked = c.Value == value };
                    rb.Click += (_, _) => Commit(d, c.Value);
                    p.Children.Add(rb);
                }
                return new Border { Style = Res<Style>("Lumina.Group"), CornerRadius = new CornerRadius(12), Padding = new Thickness(3), Child = p };
            }
            case Kind.Slider:
                return SliderRow(d);
            case Kind.Secret:
            {
                var pb = new Wpf.Ui.Controls.PasswordBox { Width = svc is null ? 300 : 236, RevealButtonEnabled = true, Password = Config.Raw(d.Key) };
                System.Windows.Automation.AutomationProperties.SetName(pb, d.Label);
                pb.LostFocus += (_, _) => CommitText(d, pb.Password, s => pb.Password = s);
                // WPF-UI's reveal button has no accessible name of its own.
                pb.Loaded += (_, _) => { if (pb.Template?.FindName("RevealButton", pb) is DependencyObject b) System.Windows.Automation.AutomationProperties.SetName(b, "Show or hide " + d.Label); };
                if (svc is null) return pb;

                var test = new System.Windows.Controls.Button { Content = "Test", Style = Res<Style>("Lumina.Btn.Secondary"), MinHeight = 34, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                System.Windows.Automation.AutomationProperties.SetName(test, "Test " + svc.Name + " key");
                test.Click += async (_, _) =>
                {
                    CommitText(d, pb.Password, s => pb.Password = s);
                    test.IsEnabled = false;
                    if (keyStatus is not null)
                    {
                        keyStatus.Text = "Checking " + svc.Name + "...";
                        keyStatus.SetResourceReference(TextBlock.ForegroundProperty, "Lumina.Brush.TextMuted");
                    }
                    var problem = await Lumina.Metadata.KeyCheck.TestAsync(svc);
                    if (keyStatus is not null)
                    {
                        keyStatus.Text = problem ?? svc.Name + " key works";
                        keyStatus.SetResourceReference(TextBlock.ForegroundProperty, problem == null ? "Lumina.Brush.Text" : "Lumina.Brush.Danger");
                    }
                    test.IsEnabled = true;
                };
                var line = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                line.Children.Add(pb);
                line.Children.Add(test);
                return line;
            }
            case Kind.Text:
            case Kind.Multiline:
            case Kind.Color:
            {
                var multi = d.Kind == Kind.Multiline;
                var tb = new System.Windows.Controls.TextBox
                {
                    Style = Res<Style>("Lumina.Input"), Tag = d.Placeholder, Text = d.Kind == Kind.Color ? "#" + value : d.Kind == Kind.Multiline ? Config.Raw(d.Key) : value,
                };
                if (multi) { tb.AcceptsReturn = true; tb.TextWrapping = TextWrapping.Wrap; tb.MinHeight = 96; tb.VerticalScrollBarVisibility = ScrollBarVisibility.Auto; tb.FontFamily = Res<FontFamily>("Lumina.Font.Mono"); }
                else tb.Width = d.Kind == Kind.Color ? 140 : 300;
                System.Windows.Automation.AutomationProperties.SetName(tb, d.Label);
                tb.LostFocus += (_, _) => CommitText(d, tb.Text, s => tb.Text = s);
                if (d.Key == "snapshots.template")
                    tb.TextChanged += (_, _) =>
                    {
                        if (_namingWarning is null) return;
                        var warning = Lumina.Snapshots.SnapshotNaming.NamingWarning(
                            AppSettings.Get("snapshots.naming"), tb.Text,
                            AppSettings.Get("snapshots.timeFormat"));
                        _namingWarning.Text = warning ?? "";
                        _namingWarning.Visibility = warning is null ? Visibility.Collapsed : Visibility.Visible;
                    };
                if (!multi) tb.KeyDown += (_, e) => { if (e.Key == Key.Enter) CommitText(d, tb.Text, s => tb.Text = s); };
                if (d.Kind != Kind.Color) return tb;
                var sw = new Border { Width = 28, Height = 28, CornerRadius = new CornerRadius(14), BorderBrush = Res<Brush>("Lumina.Brush.BorderInput"), BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 10, 0) };
                void Paint() { try { sw.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(tb.Text.StartsWith('#') ? tb.Text : "#" + tb.Text)); } catch (FormatException) { } }
                tb.TextChanged += (_, _) => Paint();
                Paint();
                return new StackPanel { Orientation = Orientation.Horizontal, Children = { sw, tb } };
            }
            case Kind.Swatches:
            {
                var row = AccentRow(value, hex => Commit(d, hex), d.Key);
                _updaters[d.Key] = v => SelectAccent(row, v);
                return row;
            }
            default: // Button (and custom inline Voice / Intro rows)
            {
                if (d.Key == "interface.introVideo")
                    return IntroVideoRow();
                if (d.Key == "voice.mic")
                {
                    var mics = VoiceInput.GetMicrophones();
                    var cb = new System.Windows.Controls.ComboBox { Width = 300 };
                    System.Windows.Automation.AutomationProperties.SetName(cb, d.Label);
                    if (mics.Count == 0)
                    {
                        cb.Items.Add("No microphone detected");
                        cb.SelectedIndex = 0;
                        cb.IsEnabled = false;
                    }
                    else
                    {
                        foreach (var m in mics) cb.Items.Add(m.Name);
                        int saved = int.TryParse(AppSettings.Get("voice.micIndex"), out int mi) ? mi : 0;
                        cb.SelectedIndex = Math.Clamp(saved, 0, mics.Count - 1);
                        cb.SelectionChanged += (_, _) =>
                        {
                            if (cb.SelectedIndex < 0 || cb.SelectedIndex >= mics.Count) return;
                            AppSettings.Set("voice.micIndex", mics[cb.SelectedIndex].Index.ToString());
                            Changed?.Invoke("voice.micIndex");
                        };
                    }
                    return cb;
                }

                var btn = new System.Windows.Controls.Button { Content = Verbs.GetValueOrDefault(d.Action!, "Open"), Style = Res<Style>("Lumina.Btn.Secondary") };
                System.Windows.Automation.AutomationProperties.SetName(btn, d.Label);
                btn.Click += (_, _) => ActionRequested?.Invoke(d.Action!);

                if (d.Key == "voice.micListen")
                {
                    void SyncListen()
                    {
                        bool active = IsMicMonitoring?.Invoke() == true;
                        btn.Content = active ? "Stop listening" : "Listen";
                        btn.Style = Res<Style>(active ? "Lumina.Btn.Primary" : "Lumina.Btn.Secondary");
                    }
                    SyncListen();
                    _updaters[d.Key] = _ => SyncListen();
                    return btn;
                }
                if (d.Key is "voice.pttKey" or "voice.commands" or "voice.appCommands")
                {
                    var chipText = new TextBlock { Style = Res<Style>("Lumina.Text.Caption"), VerticalAlignment = VerticalAlignment.Center };
                    var chip = new Border
                    {
                        Background = Res<Brush>("Lumina.Brush.SurfaceHover"),
                        BorderBrush = Res<Brush>("Lumina.Brush.Border"),
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(8),
                        Padding = new Thickness(10, 5, 10, 5),
                        Margin = new Thickness(0, 0, 10, 0),
                        VerticalAlignment = VerticalAlignment.Center,
                        Child = chipText,
                    };
                    var rowPanel = new StackPanel { Orientation = Orientation.Horizontal, Children = { chip, btn } };
                    void SyncVoiceSummary()
                    {
                        if (d.Key == "voice.pttKey")
                        {
                            var k = AppSettings.Get("voice.pttKey");
                            if (string.IsNullOrWhiteSpace(k)) k = "v";
                            chipText.Text = Lumina.Player.Shortcuts.Display(k);
                            chipText.Foreground = Res<Brush>("Lumina.Brush.Text");
                            bool pttActive = AppSettings.Get("voice.mode") != "open";
                            rowPanel.IsEnabled = pttActive;
                            rowPanel.Opacity = pttActive ? 1.0 : 0.45;
                        }
                        else if (d.Key == "voice.commands")
                        {
                            var pId = AppSettings.Get("voice.player");
                            if (string.IsNullOrWhiteSpace(pId)) pId = "lumina";
                            var pLabel = VoiceCommands.Players.FirstOrDefault(p => string.Equals(p.Id, pId, StringComparison.OrdinalIgnoreCase))?.Label ?? "Nova Media";
                            var active = VoiceCommands.Parse(AppSettings.Get("voice.commands")).Count(c => c.Enabled);
                            chipText.Text = $"{pLabel} · {active} active";
                        }
                        else
                        {
                            var active = VoiceCommands.ParseApp(AppSettings.Get("voice.appCommands")).Count(c => c.Enabled);
                            chipText.Text = $"{active} active";
                        }
                    }
                    SyncVoiceSummary();
                    _updaters[d.Key] = _ => SyncVoiceSummary();
                    return rowPanel;
                }
                return btn;
            }
        }
    }

    /// <summary>The subtitle font row: the current name set in itself, and a button into the picker.</summary>
    UIElement FontRow(SettingDef d, string value)
    {
        var name = new TextBlock
        {
            FontSize = 16,
            MaxWidth = 210,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            Style = Res<Style>("Lumina.Text.Label"),
        };
        void Show(string font)
        {
            name.Text = font;
            // An added font is not installed in Windows; draw its name from its file.
            name.FontFamily = Lumina.Subtitles.UserFonts.PreviewFamilyFor(font) ?? new FontFamily(font);
            name.ToolTip = font;
        }
        Show(value);
        var choose = new System.Windows.Controls.Button
        {
            Content = "Choose...",
            Style = Res<Style>("Lumina.Btn.Secondary"),
            Margin = new Thickness(14, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        System.Windows.Automation.AutomationProperties.SetName(choose, "Choose subtitle font");
        choose.Click += (_, _) =>
        {
            var picked = FontPickerDialog.Pick(Window.GetWindow(this), AppSettings.Get(d.Key), removed =>
            {
                // The added font in use was removed inside the picker: fall back at once, say so.
                var fallback = Lumina.Subtitles.UserFonts.FallbackAfterRemoval(AppSettings.Get(d.Key), removed, d.Default);
                Show(fallback);
                Commit(d, fallback);
                Say($"\"{removed}\" was removed, so subtitles are back to {d.Default}.");
            });
            if (picked is not { Length: > 0 }) return;
            Show(picked);
            Commit(d, picked);
        };
        _updaters[d.Key] = Show;
        return new StackPanel { Orientation = Orientation.Horizontal, Children = { name, choose } };
    }

    // Text fields validate on the way out: bad input snaps back to the stored value and says why.
    void CommitText(SettingDef d, string text, Action<string> reset)
    {
        text = text.Trim();
        if (d.Key == "omdbKey")
        {
            var extracted = Lumina.Metadata.Omdb.ExtractKey(text);
            if (extracted != text) { text = extracted; reset(text); }
        }
        if (d.Key == "subtitleLanguages" && text.Length > 0)
        {
            if (Config.NormalizeLanguages(text) is not { } langs) { reset(AppSettings.Get(d.Key)); Say("Languages must be codes like en, es or pt-br"); return; }
            text = langs;
        }
        if (d.Kind == Kind.Color && Normalize(d, text) is var n && n == d.Default && text.TrimStart('#').ToUpperInvariant() != d.Default) { reset("#" + AppSettings.Get(d.Key)); Say("Colors are six hex digits, like FFCC00"); return; }
        if (d.Kind == Kind.Color) text = text.TrimStart('#');
        if (text == (d.Kind == Kind.Multiline ? Config.Raw(d.Key) : AppSettings.Get(d.Key))) return;
        Commit(d, text);
    }

    static readonly Dictionary<string, string> Verbs = new()
    {
        ["clear-history"] = "Clear", ["show-shortcuts"] = "Show", ["open-folders"] = "Open", ["rescan"] = "Scan", ["reset-picture"] = "Reset", ["open-logs"] = "Open", ["report-problem"] = "Report", ["edit-keys"] = "Customise", ["check-updates"] = "Check", ["show-about"] = "Show", ["show-logins"] = "Manage", ["unhide"] = "Show", ["unhide-boxsets"] = "Show", ["show-profiles"] = "Manage", ["edit-controller"] = "Customise", ["edit-home"] = "Customise", ["set-pin"] = "Set or change", ["remove-pin"] = "Remove", ["lock-now"] = "Lock", ["assoc-add"] = "Add", ["assoc-default"] = "Open", ["assoc-remove"] = "Remove", ["intro-video"] = "Preview", ["voice-ptt-key"] = "Change key", ["voice-mic"] = "Choose", ["voice-mic-listen"] = "Listen", ["voice-commands"] = "Manage", ["voice-app-commands"] = "Manage",
    };

    static System.Windows.Documents.Hyperlink KeyLink(string label, string url, string accessibleName)
    {
        var a = new System.Windows.Documents.Hyperlink(new System.Windows.Documents.Run(label)) { NavigateUri = new Uri(url) };
        a.RequestNavigate += (_, e) =>
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true }); }
            catch (System.ComponentModel.Win32Exception) { }
        };
        System.Windows.Automation.AutomationProperties.SetName(a, accessibleName);
        a.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "Lumina.Brush.Accent");
        return a;
    }

    static string Normalize(SettingDef d, string v) => AppSettings.Normalize(d, v);

    UIElement IntroVideoRow()
    {
        var combo = new System.Windows.Controls.ComboBox { Width = 280, VerticalAlignment = VerticalAlignment.Center };
        System.Windows.Automation.AutomationProperties.SetName(combo, "Intro video");

        var previewBtn = new System.Windows.Controls.Button
        {
            Content = "Preview",
            Style = Res<Style>("Lumina.Btn.Primary"),
            Margin = new Thickness(10, 0, 0, 0),
        };
        System.Windows.Automation.AutomationProperties.SetName(previewBtn, "Preview intro video");

        var addBtn = new System.Windows.Controls.Button
        {
            Content = "Add...",
            Style = Res<Style>("Lumina.Btn.Secondary"),
            Margin = new Thickness(8, 0, 0, 0),
        };
        System.Windows.Automation.AutomationProperties.SetName(addBtn, "Add custom intro video");

        var removeBtn = new System.Windows.Controls.Button
        {
            Content = "Remove",
            Style = Res<Style>("Lumina.Btn.Secondary"),
            Margin = new Thickness(8, 0, 0, 0),
        };
        System.Windows.Automation.AutomationProperties.SetName(removeBtn, "Remove custom intro video");

        var items = new List<IntroOption>();
        bool updating = false;

        void Reload(string? preferId = null)
        {
            updating = true;
            try
            {
                items = IntroLibrary.ListAll().ToList();
                combo.Items.Clear();
                foreach (var it in items)
                    combo.Items.Add(it.IsCustom ? $"{it.Label} (Custom)" : it.Label);

                var active = IntroLibrary.Resolve(preferId ?? AppSettings.Get("interface.introVideo"));
                var idx = active != null ? items.FindIndex(x => string.Equals(x.Id, active.Id, StringComparison.OrdinalIgnoreCase)) : -1;
                if (idx >= 0) combo.SelectedIndex = idx;
                else if (items.Count > 0) combo.SelectedIndex = 0;

                bool hasAny = combo.SelectedIndex >= 0 && combo.SelectedIndex < items.Count;
                combo.IsEnabled = hasAny;
                previewBtn.IsEnabled = hasAny;
                removeBtn.IsEnabled = hasAny && items[combo.SelectedIndex].IsCustom;
            }
            finally { updating = false; }
        }

        combo.SelectionChanged += (_, _) =>
        {
            if (updating || combo.SelectedIndex < 0 || combo.SelectedIndex >= items.Count) return;
            var picked = items[combo.SelectedIndex];
            AppSettings.Set("interface.introVideo", picked.Id);
            removeBtn.IsEnabled = picked.IsCustom;
            Changed?.Invoke("interface.introVideo");
        };

        previewBtn.Click += (_, _) =>
        {
            if (combo.SelectedIndex < 0 || combo.SelectedIndex >= items.Count) return;
            PreviewIntroRequested?.Invoke(items[combo.SelectedIndex].Path);
        };

        addBtn.Click += (_, _) =>
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Add intro video",
                Filter = IntroLibrary.FileFilter,
            };
            if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
            try
            {
                var added = IntroLibrary.AddCustom(dlg.FileName);
                AppSettings.Set("interface.introVideo", added.Id);
                Reload(added.Id);
                Say($"Added intro: {added.Label}");
                Changed?.Invoke("interface.introVideo");
            }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or NotSupportedException)
            {
                Say("Could not add intro: " + ex.Message);
            }
        };

        removeBtn.Click += (_, _) =>
        {
            if (combo.SelectedIndex < 0 || combo.SelectedIndex >= items.Count) return;
            var picked = items[combo.SelectedIndex];
            if (!picked.IsCustom) return;
            if (!ConfirmDialog.ConfirmNo(Window.GetWindow(this), "Remove custom intro?", $"Remove \"{picked.Label}\" from your custom intros?", yesText: "Remove", noText: "No"))
                return;
            try
            {
                IntroLibrary.RemoveCustom(picked.Id);
                AppSettings.Set("interface.introVideo", "");
                Reload("");
                Say($"Removed intro: {picked.Label}");
                Changed?.Invoke("interface.introVideo");
            }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
            {
                Say("Could not remove intro: " + ex.Message);
            }
        };

        Reload();
        _updaters["interface.introVideo"] = v => Reload(v);
        return new WrapPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Children = { combo, previewBtn, addBtn, removeBtn } };
    }

    UIElement SliderRow(SettingDef d)
    {
        var s = new Slider
        {
            Style = Res<Style>("Lumina.Slider"), Minimum = d.Min, Maximum = d.Max, SmallChange = d.Step, LargeChange = d.Step * 5,
            TickFrequency = d.Step, IsSnapToTickEnabled = true, Value = AppSettings.Num(d.Key), Width = 220,
        };
        System.Windows.Automation.AutomationProperties.SetName(s, d.Label);
        var read = new TextBlock { Style = Res<Style>("Lumina.Text.Label"), Width = 64, TextAlignment = TextAlignment.Right, Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        void Show() => read.Text = Catalog.Num(s.Value) + d.Unit;
        Show();
        // The template's Fill border follows the thumb: width is the value's share of the track plus half a thumb.
        void Paint()
        {
            if (s.Template?.FindName("Fill", s) is not Border fill) return;
            var frac = (s.Value - s.Minimum) / (s.Maximum - s.Minimum);
            fill.Width = Math.Max(0, frac * (s.ActualWidth - 16) + 8);
        }
        s.Loaded += (_, _) => Paint();
        s.SizeChanged += (_, _) => Paint();
        // Dragging fires dozens of changes a second; write once the value has been still for a moment.
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        timer.Tick += (_, _) => { timer.Stop(); Commit(d, Catalog.Num(s.Value)); };
        _updaters[d.Key] = v => { if (double.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var n)) s.Value = n; };
        s.ValueChanged += (_, _) => { Show(); Paint(); timer.Stop(); timer.Start(); };
        s.Unloaded += (_, _) => { if (timer.IsEnabled) { timer.Stop(); Commit(d, Catalog.Num(s.Value)); } };
        return new StackPanel { Orientation = Orientation.Horizontal, Children = { s, read } };
    }

    /// <summary>The accent swatches as a row of radio buttons: named, with a ring and a check mark on the chosen one. Used here and in the welcome.</summary>
    public static StackPanel AccentRow(string current, Action<string> picked, string group)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var hex in Catalog.AccentSwatches)
        {
            var rb = new System.Windows.Controls.RadioButton
            {
                GroupName = group, Tag = hex, IsChecked = string.Equals(hex, current, StringComparison.OrdinalIgnoreCase), Cursor = Cursors.Hand,
                Margin = new Thickness(0, 0, 12, 0), MinWidth = 0, Width = 30, Height = 30, Padding = new Thickness(0), Template = Swatch(hex), ToolTip = Catalog.AccentName(hex),
            };
            System.Windows.Automation.AutomationProperties.SetName(rb, "Accent " + Catalog.AccentName(hex));
            rb.Click += (_, _) => picked(hex);
            p.Children.Add(rb);
        }
        return p;
    }

    public static void SelectAccent(StackPanel row, string hex)
    {
        foreach (var rb in row.Children.OfType<System.Windows.Controls.RadioButton>())
            rb.IsChecked = rb.Tag is string tag && string.Equals(tag, hex, StringComparison.OrdinalIgnoreCase);
    }

    static ControlTemplate Swatch(string hex)
    {
        if (string.Equals(hex, Accent.NeonHex, StringComparison.OrdinalIgnoreCase))
        {
            const string neonGrad = "<LinearGradientBrush StartPoint='0,0' EndPoint='1,1'><GradientStop Color='#22D3EE' Offset='0'/><GradientStop Color='#3B82F6' Offset='0.35'/><GradientStop Color='#A855F7' Offset='0.7'/><GradientStop Color='#EC4899' Offset='1'/></LinearGradientBrush>";
            var neonXaml = $@"<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='RadioButton'>
  <Grid Width='30' Height='30'>
    <Ellipse x:Name='Ring' Stroke='Transparent' StrokeThickness='2' />
    <Ellipse Margin='5'><Ellipse.Fill>{neonGrad}</Ellipse.Fill></Ellipse>
    <Path x:Name='Tick' Data='M 9,15.5 L 13.2,19.5 L 21,10.5' Stroke='#FFFFFF' StrokeThickness='2.4' StrokeStartLineCap='Round' StrokeEndLineCap='Round' StrokeLineJoin='Round' Visibility='Collapsed' />
  </Grid>
  <ControlTemplate.Triggers>
    <Trigger Property='IsChecked' Value='True'><Setter TargetName='Ring' Property='Stroke'><Setter.Value>{neonGrad}</Setter.Value></Setter><Setter TargetName='Tick' Property='Visibility' Value='Visible' /></Trigger>
  </ControlTemplate.Triggers>
</ControlTemplate>";
            return (ControlTemplate)System.Windows.Markup.XamlReader.Parse(neonXaml);
        }
        // the check mark sits on the swatch, so its colour is whichever of near-black and white reads better on that swatch
        var chosen = (Color)ColorConverter.ConvertFromString("#" + hex);
        var tick = Accent.Contrast(Colors.Black, chosen) >= Accent.Contrast(Colors.White, chosen) ? "#0C0D10" : "#FFFFFF";
        var xaml = $@"<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='RadioButton'>
  <Grid Width='30' Height='30'>
    <Ellipse x:Name='Ring' Stroke='Transparent' StrokeThickness='2' />
    <Ellipse Fill='#{hex}' Margin='5' />
    <Path x:Name='Tick' Data='M 9,15.5 L 13.2,19.5 L 21,10.5' Stroke='{tick}' StrokeThickness='2.4' StrokeStartLineCap='Round' StrokeEndLineCap='Round' StrokeLineJoin='Round' Visibility='Collapsed' />
  </Grid>
  <ControlTemplate.Triggers>
    <Trigger Property='IsChecked' Value='True'><Setter TargetName='Ring' Property='Stroke' Value='#{hex}' /><Setter TargetName='Tick' Property='Visibility' Value='Visible' /></Trigger>
  </ControlTemplate.Triggers>
</ControlTemplate>";
        return (ControlTemplate)System.Windows.Markup.XamlReader.Parse(xaml);
    }
}
