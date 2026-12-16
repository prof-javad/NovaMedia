using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Lumina.Library;
using Lumina.Ui;

namespace Lumina;

public sealed record BillboardSlide(
    LibraryEntry Entry,
    string BackdropPath,
    string? LogoPath,
    string? ImdbRating,
    int? RuntimeMinutes,
    IReadOnlyList<string> Genres,
    string? Overview,
    string PlayText);

/// <summary>
/// Full-bleed home hero carousel inspired by dxbi-stremio: dual-layer backdrop crossfade with bounded
/// Ken Burns motion, metadata line, Play/More Info controls, and bottom-right slide progress bars.
/// </summary>
public partial class HeroBillboard : UserControl
{
    static readonly TimeSpan SlideInterval = TimeSpan.FromSeconds(9);
    static readonly TimeSpan CrossfadeTime = TimeSpan.FromMilliseconds(950);
    static readonly TimeSpan TextOutTime = TimeSpan.FromMilliseconds(180);
    static readonly TimeSpan TextInTime = TimeSpan.FromMilliseconds(320);

    readonly DispatcherTimer _timer = new() { Interval = SlideInterval };
    List<BillboardSlide> _slides = new();
    string _signature = "";
    int _index;
    bool _usingLayerA;
    bool _active;
    bool _stalled;
    Storyboard? _kenBurnsSb;
    Storyboard? _dotProgressSb;

    public Button PrimaryButton => BtnPlay;
    public Button SecondaryButton => BtnInfo;
    public int SlideCount => _slides.Count;
    public int CurrentIndex => _index;
    public BillboardSlide? CurrentSlide => _index >= 0 && _index < _slides.Count ? _slides[_index] : null;

    public event Action<LibraryEntry>? PlayRequested;
    public event Action<LibraryEntry>? InfoRequested;

    public HeroBillboard()
    {
        InitializeComponent();
        _timer.Tick += (_, _) => AdvanceFromTimer();
        Loaded += (_, _) => UpdatePlaybackState();
        Unloaded += (_, _) => StopAnimations();
        IsKeyboardFocusWithinChanged += (_, _) => UpdateTimerPause();
        BtnPlay.MouseEnter += (_, _) => UpdateTimerPause();
        BtnPlay.MouseLeave += (_, _) => UpdateTimerPause();
        BtnInfo.MouseEnter += (_, _) => UpdateTimerPause();
        BtnInfo.MouseLeave += (_, _) => UpdateTimerPause();
    }

    public void SetSlides(IReadOnlyList<BillboardSlide> slides)
    {
        var sig = string.Join("|", slides.Select(s => $"{s.Entry.Key}:{s.BackdropPath}:{s.LogoPath}:{s.PlayText}:{s.ImdbRating}"));
        if (sig == _signature && _slides.Count == slides.Count) return;
        _signature = sig;

        var currentKey = _index >= 0 && _index < _slides.Count ? _slides[_index].Entry.Key : null;
        _slides = slides.ToList();
        if (_slides.Count == 0)
        {
            _index = 0;
            Visibility = Visibility.Collapsed;
            StopAnimations();
            ImageA.Source = null;
            ImageB.Source = null;
            return;
        }

        Visibility = Visibility.Visible;
        var keep = currentKey != null ? _slides.FindIndex(s => s.Entry.Key == currentKey) : -1;
        _index = keep >= 0 ? keep : 0;
        BuildDots();
        ShowSlide(_index, instant: true);
    }

    public void SetActive(bool active)
    {
        _active = active;
        UpdatePlaybackState();
    }

    public void JumpTo(int index)
    {
        if (_slides.Count == 0) return;
        ShowSlide((index % _slides.Count + _slides.Count) % _slides.Count, instant: false);
    }

    void AdvanceFromTimer()
    {
        if (!_active || _slides.Count < 2 || !IsVisible)
        {
            _stalled = true;
            _timer.Stop();
            return;
        }
        if (IsInteractionPaused()) return;
        ShowSlide((_index + 1) % _slides.Count, instant: false);
    }

    void UpdatePlaybackState()
    {
        if (!_active || _slides.Count == 0 || !IsVisible)
        {
            _timer.Stop();
            _kenBurnsSb?.Pause(this);
            _dotProgressSb?.Pause(this);
            return;
        }
        if (_stalled && _slides.Count > 1)
        {
            _stalled = false;
            ShowSlide((_index + 1) % _slides.Count, instant: false);
            return;
        }
        _kenBurnsSb?.Resume(this);
        UpdateTimerPause();
    }

    bool IsInteractionPaused() => IsKeyboardFocusWithin || BtnPlay.IsMouseOver || BtnInfo.IsMouseOver || DotsPanel.IsMouseOver;

    void UpdateTimerPause()
    {
        if (!_active || _slides.Count < 2 || !IsVisible)
        {
            _timer.Stop();
            _dotProgressSb?.Pause(this);
            return;
        }
        if (IsInteractionPaused())
        {
            _timer.Stop();
            _dotProgressSb?.Pause(this);
        }
        else
        {
            if (_dotProgressSb != null)
                _dotProgressSb.Resume(this);
            else if (!_timer.IsEnabled)
                _timer.Start();
        }
    }

    void StopAnimations()
    {
        _timer.Stop();
        _kenBurnsSb?.Stop(this);
        _kenBurnsSb = null;
        _dotProgressSb?.Stop(this);
        _dotProgressSb = null;
    }

    void ShowSlide(int index, bool instant)
    {
        if (index < 0 || index >= _slides.Count) return;
        _index = index;
        var slide = _slides[index];

        // Load only into the incoming layer and clear the hidden layer cleanly once the fade completes.
        _usingLayerA = !_usingLayerA;
        var inLayer = _usingLayerA ? LayerA : LayerB;
        var outLayer = _usingLayerA ? LayerB : LayerA;
        var inImg = _usingLayerA ? ImageA : ImageB;
        var outImg = _usingLayerA ? ImageB : ImageA;
        var inScale = _usingLayerA ? ScaleA : ScaleB;
        var inPan = _usingLayerA ? PanA : PanB;

        inImg.Source = LoadBackdrop(slide.BackdropPath);
        Panel.SetZIndex(inLayer, 1);
        Panel.SetZIndex(outLayer, 0);

        if (instant || !SystemParameters.ClientAreaAnimation)
        {
            inLayer.BeginAnimation(OpacityProperty, null);
            outLayer.BeginAnimation(OpacityProperty, null);
            inLayer.Opacity = 1;
            outLayer.Opacity = 0;
            outImg.Source = null;
            PopulateContent(slide);
        }
        else
        {
            var expectedIndex = index;
            var fadeIn = new DoubleAnimation(0, 1, CrossfadeTime) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut } };
            inLayer.BeginAnimation(OpacityProperty, fadeIn);

            var fadeOut = new DoubleAnimation(outLayer.Opacity, 0, CrossfadeTime) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut } };
            fadeOut.Completed += (_, _) =>
            {
                if (_usingLayerA == ReferenceEquals(inLayer, LayerA)) outImg.Source = null;
            };
            outLayer.BeginAnimation(OpacityProperty, fadeOut);

            var textOut = new DoubleAnimation(ContentPanel.Opacity, 0, TextOutTime);
            textOut.Completed += (_, _) =>
            {
                if (_index != expectedIndex || expectedIndex >= _slides.Count) return;
                PopulateContent(_slides[expectedIndex]);
                var textIn = new DoubleAnimation(0, 1, TextInTime) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
                ContentPanel.BeginAnimation(OpacityProperty, textIn);
            };
            ContentPanel.BeginAnimation(OpacityProperty, textOut);
        }

        StartKenBurns(inScale, inPan);
        UpdateDots();
        _timer.Stop();
        // When ClientAreaAnimation is off there is no dot Storyboard to fire Completed, so fall back to DispatcherTimer.
        if (_active && _slides.Count > 1 && !IsInteractionPaused() && _dotProgressSb == null) _timer.Start();
    }

    void StartKenBurns(ScaleTransform scale, TranslateTransform pan)
    {
        _kenBurnsSb?.Stop(this);
        _kenBurnsSb = null;
        scale.ScaleX = 1.04;
        scale.ScaleY = 1.04;
        pan.X = 0;
        pan.Y = 0;
        if (!SystemParameters.ClientAreaAnimation) return;

        var dur = TimeSpan.FromSeconds(14);
        var sb = new Storyboard();
        Timeline.SetDesiredFrameRate(sb, 24);
        void Add(DependencyObject target, DependencyProperty prop, double from, double to)
        {
            var a = new DoubleAnimation(from, to, dur);
            Storyboard.SetTarget(a, target);
            Storyboard.SetTargetProperty(a, new PropertyPath(prop));
            sb.Children.Add(a);
        }
        Add(scale, ScaleTransform.ScaleXProperty, 1.04, 1.10);
        Add(scale, ScaleTransform.ScaleYProperty, 1.04, 1.10);
        Add(pan, TranslateTransform.XProperty, 0, -14);
        Add(pan, TranslateTransform.YProperty, 0, -8);
        _kenBurnsSb = sb;
        sb.Begin(this, isControllable: true);
        if (!_active) sb.Pause(this);
    }

    void PopulateContent(BillboardSlide slide)
    {
        var en = slide.Entry;

        BitmapImage? logo = null;
        if (slide.LogoPath is { } lp && File.Exists(lp)) logo = LoadLogo(lp);
        LogoImg.Source = logo;
        LogoImg.Visibility = logo != null ? Visibility.Visible : Visibility.Collapsed;
        TitleText.Text = en.Title;
        TitleText.Visibility = logo != null ? Visibility.Collapsed : Visibility.Visible;

        BuildMeta(slide);

        OverviewText.Text = slide.Overview ?? "";
        OverviewText.FlowDirection = TextDirection.For(slide.Overview);
        OverviewText.Visibility = string.IsNullOrWhiteSpace(slide.Overview) ? Visibility.Collapsed : Visibility.Visible;

        PlayLabel.Text = slide.PlayText;
        System.Windows.Automation.AutomationProperties.SetName(BtnPlay, $"{slide.PlayText} {en.Title}");
        System.Windows.Automation.AutomationProperties.SetName(BtnInfo, $"More Info {en.Title}");
    }

    void BuildMeta(BillboardSlide slide)
    {
        MetaPanel.Children.Clear();
        var en = slide.Entry;

        if (!string.IsNullOrWhiteSpace(slide.ImdbRating))
        {
            var imdbRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 2) };
            imdbRow.Children.Add(new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(0xF5, 0xC5, 0x18)),
                CornerRadius = new CornerRadius(3),
                Padding = new Thickness(5, 1, 5, 1),
                Margin = new Thickness(0, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = "IMDb",
                    FontFamily = (FontFamily)FindResource("Lumina.Font.Text"),
                    FontSize = 10.5,
                    FontWeight = FontWeights.Black,
                    Foreground = Brushes.Black,
                },
            });
            var imdbScore = new TextBlock
            {
                Text = slide.ImdbRating,
                FontFamily = (FontFamily)FindResource("Lumina.Font.Text"),
                FontSize = 14,
                FontWeight = FontWeights.Bold,
                VerticalAlignment = VerticalAlignment.Center,
            };
            imdbScore.SetResourceReference(TextBlock.ForegroundProperty, "Lumina.Brush.Text");
            imdbRow.Children.Add(imdbScore);
            MetaPanel.Children.Add(imdbRow);
        }
        else if (en.Rating is > 0)
        {
            MetaPanel.Children.Add(MetaText($"{en.Rating:0.0} ★", bold: true));
        }

        if (en.Year is { } yr)
            MetaPanel.Children.Add(MetaText(yr.ToString()));

        if (slide.RuntimeMinutes is > 0 && DetailsText.Runtime(slide.RuntimeMinutes.Value) is { Length: > 0 } rt)
            MetaPanel.Children.Add(MetaText(rt));

        var novaText = new TextBlock
        {
            Text = "NOVA",
            FontFamily = (FontFamily)FindResource("Lumina.Font.Display"),
            FontSize = 11.5,
            FontWeight = FontWeights.ExtraBold,
            Margin = new Thickness(0, 0, 5, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        novaText.SetResourceReference(TextBlock.ForegroundProperty, "Lumina.Brush.AccentGradient");
        var kindText = new TextBlock
        {
            Text = en.IsShow ? "TV SHOW" : "FILM",
            FontFamily = (FontFamily)FindResource("Lumina.Font.Text"),
            FontSize = 11.5,
            FontWeight = FontWeights.Bold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        kindText.SetResourceReference(TextBlock.ForegroundProperty, "Lumina.Brush.TextMuted");
        var badgeRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 14, 2),
        };
        badgeRow.Children.Add(novaText);
        badgeRow.Children.Add(kindText);
        MetaPanel.Children.Add(badgeRow);

        var genres = slide.Genres.Take(3).ToList();
        if (genres.Count > 0)
            MetaPanel.Children.Add(MetaText(string.Join(" · ", genres)));
    }

    TextBlock MetaText(string text, bool bold = false)
    {
        var tb = new TextBlock
        {
            Text = text,
            FontFamily = (FontFamily)FindResource("Lumina.Font.Text"),
            FontSize = 14,
            FontWeight = bold ? FontWeights.Bold : FontWeights.Medium,
            Margin = new Thickness(0, 0, 14, 2),
            VerticalAlignment = VerticalAlignment.Center,
        };
        tb.SetResourceReference(TextBlock.ForegroundProperty, bold ? "Lumina.Brush.Text" : "Lumina.Brush.TextMuted");
        return tb;
    }

    const double ActiveDotWidth = 56;
    const double InactiveDotWidth = 22;
    const double DotHeight = 3;
    const double DotRadius = 1.5;

    void BuildDots()
    {
        DotsPanel.Children.Clear();
        if (_slides.Count <= 1) return;
        for (int i = 0; i < _slides.Count; i++)
        {
            var idx = i;
            var track = new Border
            {
                Width = InactiveDotWidth,
                Height = DotHeight,
                CornerRadius = new CornerRadius(DotRadius),
                Margin = new Thickness(6, 0, 0, 0),
                Background = new SolidColorBrush(Color.FromArgb(0x52, 0x90, 0x98, 0xAA)),
                Cursor = Cursors.Hand,
                Clip = new RectangleGeometry(new Rect(0, 0, InactiveDotWidth, DotHeight), DotRadius, DotRadius),
                UseLayoutRounding = false,
                SnapsToDevicePixels = false,
                Tag = idx,
            };
            var fill = new Border
            {
                Width = ActiveDotWidth,
                Height = DotHeight,
                CornerRadius = new CornerRadius(DotRadius),
                HorizontalAlignment = HorizontalAlignment.Left,
                UseLayoutRounding = false,
                SnapsToDevicePixels = false,
                RenderTransform = new TranslateTransform(-ActiveDotWidth, 0),
                Visibility = Visibility.Collapsed,
            };
            fill.SetResourceReference(Border.BackgroundProperty, "Lumina.Brush.AccentGradient");
            track.Child = fill;
            track.MouseLeftButtonUp += (_, _) => JumpTo(idx);
            track.MouseEnter += (_, _) => UpdateTimerPause();
            track.MouseLeave += (_, _) => UpdateTimerPause();
            DotsPanel.Children.Add(track);
        }
    }

    void UpdateDots()
    {
        _dotProgressSb?.Stop(this);
        _dotProgressSb = null;
        for (int i = 0; i < DotsPanel.Children.Count; i++)
        {
            if (DotsPanel.Children[i] is not Border track || track.Child is not Border fill) continue;
            bool current = i == _index;
            var w = current ? ActiveDotWidth : InactiveDotWidth;
            track.Width = w;
            track.Clip = new RectangleGeometry(new Rect(0, 0, w, DotHeight), DotRadius, DotRadius);
            fill.Visibility = current ? Visibility.Visible : Visibility.Collapsed;
            if (current && fill.RenderTransform is TranslateTransform tt)
            {
                if (!SystemParameters.ClientAreaAnimation)
                {
                    tt.X = 0;
                }
                else
                {
                    tt.X = -ActiveDotWidth;
                    var expectedIndex = _index;
                    var sb = new Storyboard();
                    // Sub-pixel TranslateTransform avoids the 1px-snap stepping seen on slow ScaleX bars.
                    var anim = new DoubleAnimation(-ActiveDotWidth, 0, SlideInterval);
                    Storyboard.SetTarget(anim, fill);
                    Storyboard.SetTargetProperty(anim, new PropertyPath("(UIElement.RenderTransform).(TranslateTransform.X)"));
                    sb.Children.Add(anim);
                    sb.Completed += (_, _) =>
                    {
                        if (_dotProgressSb != sb || _index != expectedIndex) return;
                        AdvanceFromTimer();
                    };
                    _dotProgressSb = sb;
                    sb.Begin(this, isControllable: true);
                    if (!_active || IsInteractionPaused()) sb.Pause(this);
                }
            }
        }
    }

    public void ReloadBackdropIfCurrent(string backdropPath)
    {
        if (_slides.Count == 0 || _index < 0 || _index >= _slides.Count) return;
        if (!string.Equals(_slides[_index].BackdropPath, backdropPath, StringComparison.OrdinalIgnoreCase)) return;
        var activeImg = _usingLayerA ? ImageA : ImageB;
        activeImg.Source = LoadBackdrop(backdropPath);
    }

    static BitmapImage? LoadBackdrop(string path)
    {
        try
        {
            var bytes = ReadAllBytesShared(path);
            if (bytes == null || bytes.Length == 0) return null;

            int srcWidth = 0;
            try
            {
                using var headerMs = new MemoryStream(bytes, writable: false);
                var decoder = BitmapDecoder.Create(headerMs, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
                if (decoder.Frames.Count > 0) srcWidth = decoder.Frames[0].PixelWidth;
            }
            catch (Exception e) when (e is IOException or NotSupportedException) { }

            var img = new BitmapImage();
            img.BeginInit();
            img.CacheOption = BitmapCacheOption.OnLoad;
            // Only downscale images larger than 1920px; never prematurely upscale smaller cached files during decode.
            if (srcWidth > 1920) img.DecodePixelWidth = 1920;
            using var ms = new MemoryStream(bytes, writable: false);
            img.StreamSource = ms;
            img.EndInit();
            img.Freeze();
            return img;
        }
        catch (Exception e) when (e is IOException or NotSupportedException or UnauthorizedAccessException) { return null; }
    }

    static byte[]? ReadAllBytesShared(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var ms = new MemoryStream((int)Math.Min(fs.Length, int.MaxValue));
            fs.CopyTo(ms);
            return ms.ToArray();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    static BitmapImage? LoadLogo(string path)
    {
        try
        {
            var img = new BitmapImage();
            img.BeginInit();
            img.CacheOption = BitmapCacheOption.OnLoad;
            img.UriSource = new Uri(path);
            img.EndInit();
            img.Freeze();
            return img;
        }
        catch (Exception e) when (e is IOException or NotSupportedException) { return null; }
    }

    void OnPlayClick(object sender, RoutedEventArgs e)
    {
        if (_index >= 0 && _index < _slides.Count) PlayRequested?.Invoke(_slides[_index].Entry);
    }

    void OnInfoClick(object sender, RoutedEventArgs e)
    {
        if (_index >= 0 && _index < _slides.Count) InfoRequested?.Invoke(_slides[_index].Entry);
    }
}
