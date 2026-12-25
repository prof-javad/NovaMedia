using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using Lumina.Updates;

namespace Lumina;

public enum UpdateDialogChoice { Later, Skip, Installed }

/// <summary>Modern "What's new" update sheet with categorized release notes and an inline download progress bar.</summary>
public partial class UpdateDialog : Window
{
    readonly UpdateInfo _info;
    readonly Func<IProgress<double>, CancellationToken, Task<string?>> _downloadAndInstall;
    CancellationTokenSource? _cts;
    bool _busy;

    public UpdateDialogChoice Choice { get; private set; } = UpdateDialogChoice.Later;
    public string? DownloadedInstallerPath { get; private set; }

    public UpdateDialog(Window? owner, UpdateInfo info, string currentVersion, Func<IProgress<double>, CancellationToken, Task<string?>> downloadAndInstall)
    {
        InitializeComponent();
        Owner = owner;
        _info = info;
        _downloadAndInstall = downloadAndInstall;

        TitleText.Text = $"Nova Media {info.Version}";
        var size = ReleaseNotes.FormatSize(info.Size);
        SubText.Text = string.IsNullOrEmpty(size)
            ? $"Your version: {currentVersion}"
            : $"Your version: {currentVersion}  ·  {size}";

        PopulateNotes(info.Notes);
        MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) DragMove(); };
        DialogNav.Attach(this);
        Loaded += (_, _) => UpdateBtn.Focus();
        PreviewKeyDown += OnDialogKeyDown;
        Closing += (_, _) =>
        {
            if (_busy) _cts?.Cancel();
        };
    }

    void OnDialogKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Up or Key.Down)
        {
            if (NotesScroll.ScrollableHeight > 0)
            {
                NotesScroll.ScrollToVerticalOffset(Math.Clamp(NotesScroll.VerticalOffset + (e.Key == Key.Down ? 48 : -48), 0, NotesScroll.ScrollableHeight));
                e.Handled = true;
            }
            return;
        }
        if (e.Key is Key.Left or Key.Right)
        {
            var buttons = new[] { SkipBtn, LaterBtn, UpdateBtn }.Where(b => b.IsEnabled && b.IsVisible).ToArray();
            if (buttons.Length == 0) return;
            var cur = Array.IndexOf(buttons, Keyboard.FocusedElement as Button);
            if (cur < 0) cur = buttons.Length - 1;
            var next = Math.Clamp(cur + (e.Key == Key.Right ? 1 : -1), 0, buttons.Length - 1);
            buttons[next].Focus();
            e.Handled = true;
        }
    }

    void PopulateNotes(string? rawNotes)
    {
        var sections = ReleaseNotes.Parse(rawNotes);
        if (sections.Count == 0)
        {
            NotesHost.Children.Add(new TextBlock
            {
                Text = "A newer version of Nova Media is ready to download and install. It is verified with its SHA-256 checksum before closing the app and updating automatically.",
                Style = (Style)FindResource("Lumina.Text.Muted"),
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 21,
            });
            return;
        }

        for (int s = 0; s < sections.Count; s++)
        {
            var sec = sections[s];
            var (bgHex, fgHex) = sec.Kind switch
            {
                "new" => ("#2622C55E", "#4ADE80"),
                "improved" => ("#263B82F6", "#60A5FA"),
                "fixed" => ("#26F59E0B", "#FBBF24"),
                _ => ("#2694A3B8", "#CBD5E1"),
            };

            var pill = new Border
            {
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(8, 2, 8, 2),
                Margin = new Thickness(0, s == 0 ? 0 : 14, 0, 8),
                HorizontalAlignment = HorizontalAlignment.Left,
                Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(bgHex)),
                Child = new TextBlock
                {
                    Text = sec.Title.ToUpperInvariant(),
                    FontSize = 10.5,
                    FontWeight = FontWeights.Bold,
                    Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(fgHex)),
                },
            };
            NotesHost.Children.Add(pill);

            foreach (var item in sec.Items)
            {
                var row = new Grid { Margin = new Thickness(2, 0, 0, 6) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                row.Children.Add(new TextBlock
                {
                    Text = "•",
                    FontSize = 13,
                    Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(fgHex)),
                    Margin = new Thickness(0, 1, 0, 0),
                });

                var tb = new TextBlock
                {
                    TextWrapping = TextWrapping.Wrap,
                    FontSize = 13,
                    LineHeight = 19,
                };
                tb.SetResourceReference(TextBlock.ForegroundProperty, "Lumina.Brush.TextMuted");
                if (!string.IsNullOrEmpty(item.Lead))
                {
                    var lead = new Run(item.Lead + (string.IsNullOrEmpty(item.Detail) ? "" : ": ")) { FontWeight = FontWeights.SemiBold };
                    lead.SetResourceReference(TextElement.ForegroundProperty, "Lumina.Brush.Text");
                    tb.Inlines.Add(lead);
                }
                if (!string.IsNullOrEmpty(item.Detail))
                    tb.Inlines.Add(new Run(item.Detail));

                Grid.SetColumn(tb, 1);
                row.Children.Add(tb);
                NotesHost.Children.Add(row);
            }
        }
    }

    void OnSkip(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        Choice = UpdateDialogChoice.Skip;
        Close();
    }

    void OnLater(object sender, RoutedEventArgs e)
    {
        if (_busy) { _cts?.Cancel(); return; }
        Choice = UpdateDialogChoice.Later;
        Close();
    }

    async void OnUpdate(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        _busy = true;
        _cts = new CancellationTokenSource();
        ErrorText.Visibility = Visibility.Collapsed;
        ProgressPanel.Visibility = Visibility.Visible;
        ProgressBar.Value = 0;
        ProgressLabel.Text = "Downloading and verifying update...";
        ProgressPct.Text = "0%";
        UpdateBtn.IsEnabled = false;
        SkipBtn.IsEnabled = false;
        LaterBtn.Content = "Cancel";

        var progress = new Progress<double>(p =>
        {
            var pct = (int)Math.Clamp(p * 100, 0, 100);
            ProgressBar.Value = pct;
            ProgressPct.Text = $"{pct}%";
        });

        try
        {
            var path = await _downloadAndInstall(progress, _cts.Token);
            if (path == null)
            {
                // Test mode or cancelled without error
                _busy = false;
                Choice = UpdateDialogChoice.Later;
                Close();
                return;
            }
            DownloadedInstallerPath = path;
            Choice = UpdateDialogChoice.Installed;
            _busy = false;
            Close();
        }
        catch (OperationCanceledException)
        {
            ResetAfterError("Download cancelled.");
        }
        catch (Exception ex) when (ex is UpdateException or System.IO.IOException or System.ComponentModel.Win32Exception)
        {
            ResetAfterError(ex.Message);
        }
        finally
        {
            _cts?.Dispose();
            _cts = null;
        }
    }

    void ResetAfterError(string message)
    {
        _busy = false;
        ProgressPanel.Visibility = Visibility.Hidden;
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
        UpdateBtn.IsEnabled = true;
        SkipBtn.IsEnabled = true;
        LaterBtn.Content = "Later";
    }
}
