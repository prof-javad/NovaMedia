using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Lumina.Player;
using Lumina.Themes;
using Microsoft.Win32;
using Wpf.Ui.Controls;

namespace Lumina;

/// <summary>
/// Minimal, non-focus-stealing Discord-style floating toast anchored at the top-left (below the app header when browsing).
/// Renders cleanly above Nova Media, libmpv child video, all external players, fullscreen windows, and HDR/SDR switches.
/// </summary>
public sealed class FloatingToast : Window
{
    public enum ToastKind { Action, Listening, Error }

    const double MarginFromEdge = 20;
    const double WindowPad = 12;

    const int GwlExStyle = -20;
    const int WsExTransparent = 0x00000020;
    const int WsExToolWindow = 0x00000080;
    const int WsExNoActivate = 0x08000000;

    const uint MonitorDefaultToNearest = 2;
    const uint SwpNoSize = 0x0001;
    const uint SwpNoMove = 0x0002;
    const uint SwpNoActivate = 0x0010;
    const uint SwpShowWindow = 0x0040;
    static readonly IntPtr HwndTopmost = new(-1);

    [StructLayout(LayoutKind.Sequential)]
    struct Rect32 { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    struct MonitorInfo { public int Size; public Rect32 Monitor, Work; public uint Flags; }

    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr hwnd, int index, int value);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out Rect32 rect);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr hwnd, System.Text.StringBuilder name, int maxCount);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

    static FloatingToast? _current;

    readonly Border _card;
    readonly Border _badge;
    readonly SymbolIcon _icon;
    readonly System.Windows.Controls.TextBlock _text;
    readonly DispatcherTimer _timer;
    readonly DoubleAnimation _pulse;

    Window? _anchor;
    double _topOffset = MarginFromEdge;
    ToastKind _kind = ToastKind.Action;
    string _rawMessage = "";
    bool _appOnly;
    int _animToken;
    bool _isHiding;

    FloatingToast()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Focusable = false;
        IsHitTestVisible = false;
        SizeToContent = SizeToContent.WidthAndHeight;

        _icon = new SymbolIcon { Symbol = SymbolRegular.Mic24, FontSize = 13, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };

        _badge = new Border
        {
            Width = 24,
            Height = 24,
            CornerRadius = new CornerRadius(12),
            Margin = new Thickness(0, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = _icon,
        };

        _text = new System.Windows.Controls.TextBlock
        {
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            MaxWidth = 340,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        _text.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "Lumina.Brush.Text");
        _text.SetResourceReference(System.Windows.Controls.TextBlock.FontFamilyProperty, "Lumina.Font.Text");

        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(_badge);
        row.Children.Add(_text);

        _card = new Border
        {
            Margin = new Thickness(WindowPad),
            Padding = new Thickness(11, 8, 14, 8),
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            Opacity = 0,
            Child = row,
        };

        Content = _card;

        _pulse = new DoubleAnimation(1.0, 0.42, TimeSpan.FromMilliseconds(650))
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
        };

        _timer = new DispatcherTimer();
        _timer.Tick += (_, _) => { _timer.Stop(); BeginHide(); };

        ThemeManager.ThemeChanged += OnThemeChanged;
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        ApplyVisualTheme();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
            SetWindowLong(hwnd, GwlExStyle, GetWindowLong(hwnd, GwlExStyle) | WsExTransparent | WsExNoActivate | WsExToolWindow);
    }

    protected override void OnClosed(EventArgs e)
    {
        _timer.Stop();
        _icon.BeginAnimation(OpacityProperty, null);
        ThemeManager.ThemeChanged -= OnThemeChanged;
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        base.OnClosed(e);
    }

    void OnThemeChanged() => Dispatcher.BeginInvoke(ApplyVisualTheme);

    void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (_current != this) return;
            // After an HDR/SDR toggle or DPI/monitor change while idle, recreate the layered surface on next show.
            if (!IsVisible) { CloseCurrent(); return; }
            if (_appOnly && !IsAppForeground(_anchor)) { HideImmediately(); return; }
            ApplyVisualTheme();
            PositionToast();
            PromoteTopmost();
        });
    }

    void ApplyVisualTheme()
    {
        var app = Application.Current;
        if (app == null) return;

        var surface = TryColor(app, "Lumina.Color.SurfaceRaised", Color.FromRgb(0x1D, 0x20, 0x27));
        var accent = TryColor(app, "Lumina.Color.Accent", Color.FromRgb(0x5C, 0xE1, 0xC6));
        var danger = TryColor(app, "Lumina.Color.Danger", Color.FromRgb(0xFF, 0x7A, 0x7A));
        var border = TryColor(app, "Lumina.Color.Border", Color.FromRgb(0x27, 0x2B, 0x35));

        byte bgAlpha = ThemeManager.IsLight ? (byte)0xF2 : (byte)0xE8;
        var bgBrush = new SolidColorBrush(Color.FromArgb(bgAlpha, surface.R, surface.G, surface.B));
        bgBrush.Freeze();
        _card.Background = bgBrush;

        if (_kind == ToastKind.Error)
        {
            var errBorder = new SolidColorBrush(Color.FromArgb(0x99, danger.R, danger.G, danger.B));
            var errBadge = new SolidColorBrush(Color.FromArgb(0x28, danger.R, danger.G, danger.B));
            var errFg = new SolidColorBrush(danger);
            errBorder.Freeze(); errBadge.Freeze(); errFg.Freeze();
            _card.BorderBrush = errBorder;
            _badge.Background = errBadge;
            _icon.Foreground = errFg;
        }
        else
        {
            if (ThemeManager.IsAurora)
                _card.SetResourceReference(Border.BorderBrushProperty, "Lumina.Brush.AuroraBorder");
            else if (_kind == ToastKind.Listening)
            {
                var listenBorder = new SolidColorBrush(Color.FromArgb(0x99, accent.R, accent.G, accent.B));
                listenBorder.Freeze();
                _card.BorderBrush = listenBorder;
            }
            else
            {
                var normBorder = new SolidColorBrush(Color.FromArgb(0xCC, border.R, border.G, border.B));
                normBorder.Freeze();
                _card.BorderBrush = normBorder;
            }

            var badgeAlpha = _kind == ToastKind.Listening ? (byte)0x30 : (byte)0x22;
            var badgeBrush = new SolidColorBrush(Color.FromArgb(badgeAlpha, accent.R, accent.G, accent.B));
            var iconBrush = new SolidColorBrush(accent);
            badgeBrush.Freeze(); iconBrush.Freeze();
            _badge.Background = badgeBrush;
            _icon.Foreground = iconBrush;
        }
    }

    static Color TryColor(Application app, string key, Color fallback) =>
        app.TryFindResource(key) is Color c ? c : fallback;

    static bool IsAppForeground(Window? anchor)
    {
        if (anchor != null && (!anchor.IsVisible || anchor.WindowState == WindowState.Minimized)) return false;
        var fg = GetForegroundWindow();
        if (fg == IntPtr.Zero) return anchor == null || anchor.IsActive;
        GetWindowThreadProcessId(fg, out var pid);
        return pid == (uint)Environment.ProcessId;
    }

    public static void HideAppOnly()
    {
        if (_current is not { _appOnly: true, IsVisible: true } t) return;
        if (IsAppForeground(t._anchor)) return;
        t.HideImmediately();
    }

    public static void DismissMatching(string message)
    {
        if (_current is not { IsVisible: true } t) return;
        if (string.Equals(t._rawMessage, message, StringComparison.Ordinal)) t.HideImmediately();
    }

    public static void ShowMessage(string message, int ms = 3000, Window? anchor = null, ToastKind? kind = null, double topOffset = MarginFromEdge, bool appOnly = false)
    {
        if (Application.Current == null || string.IsNullOrWhiteSpace(message)) return;
        if (appOnly && !IsAppForeground(anchor))
        {
            if (_current is { _appOnly: true, IsVisible: true } existing) existing.HideImmediately();
            return;
        }
        _current ??= new FloatingToast();
        _current.ShowInternal(message, ms, anchor, kind, topOffset, appOnly);
    }

    void ShowInternal(string message, int ms, Window? anchor, ToastKind? kind, double topOffset, bool appOnly)
    {
        _anchor = anchor;
        _rawMessage = message;
        _appOnly = appOnly;
        _topOffset = Math.Max(MarginFromEdge, topOffset);
        var resolvedKind = kind ?? InferKind(message);
        var display = FormatMessage(message, resolvedKind);

        _kind = resolvedKind;
        _text.Text = display;
        _icon.Symbol = resolvedKind switch
        {
            ToastKind.Listening => SymbolRegular.Mic24,
            ToastKind.Error => SymbolRegular.Warning24,
            _ when message.StartsWith("Playing:", StringComparison.OrdinalIgnoreCase) => SymbolRegular.Play24,
            _ when message.StartsWith("Voice:", StringComparison.OrdinalIgnoreCase) => SymbolRegular.Mic24,
            _ => SymbolRegular.Checkmark20,
        };

        if (resolvedKind == ToastKind.Listening) _icon.BeginAnimation(OpacityProperty, _pulse);
        else { _icon.BeginAnimation(OpacityProperty, null); _icon.Opacity = 1; }

        ApplyVisualTheme();

        _animToken++;
        bool wasVisible = IsVisible && !_isHiding;
        _isHiding = false;

        if (!IsVisible)
        {
            _card.BeginAnimation(OpacityProperty, null);
            _card.Opacity = 0;
            Show();
        }

        UpdateLayout();
        PositionToast();
        PromoteTopmost();

        if (!wasVisible)
        {
            var fadeIn = new DoubleAnimation(1, TimeSpan.FromMilliseconds(170))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            };
            _card.BeginAnimation(OpacityProperty, fadeIn);
        }
        else
        {
            _card.BeginAnimation(OpacityProperty, null);
            _card.Opacity = 1;
        }

        _timer.Stop();
        _timer.Interval = TimeSpan.FromMilliseconds(Math.Max(400, ms));
        _timer.Start();
    }

    static ToastKind InferKind(string message)
    {
        if (string.Equals(message, "Listening...", StringComparison.OrdinalIgnoreCase)) return ToastKind.Listening;
        if (message.Contains("error", StringComparison.OrdinalIgnoreCase)
            || message.Contains("failed", StringComparison.OrdinalIgnoreCase)
            || message.Contains("not found", StringComparison.OrdinalIgnoreCase)
            || message.Contains("missing", StringComparison.OrdinalIgnoreCase) && !message.StartsWith("Finding", StringComparison.OrdinalIgnoreCase)
            || message.Contains("no microphone", StringComparison.OrdinalIgnoreCase)
            || message.Contains("could not", StringComparison.OrdinalIgnoreCase))
            return ToastKind.Error;
        return ToastKind.Action;
    }

    static string FormatMessage(string message, ToastKind kind)
    {
        if (kind == ToastKind.Action && message.StartsWith("Voice:", StringComparison.OrdinalIgnoreCase))
            return message["Voice:".Length..].Trim();
        return message;
    }

    void HideImmediately()
    {
        _timer.Stop();
        _animToken++;
        _isHiding = false;
        _icon.BeginAnimation(OpacityProperty, null);
        _card.BeginAnimation(OpacityProperty, null);
        _card.Opacity = 0;
        Hide();
    }

    void BeginHide()
    {
        if (!IsVisible || _isHiding) return;
        _isHiding = true;
        int token = ++_animToken;

        var fadeOut = new DoubleAnimation(0, TimeSpan.FromMilliseconds(210))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn },
        };
        fadeOut.Completed += (_, _) =>
        {
            if (token != _animToken) return;
            _isHiding = false;
            _icon.BeginAnimation(OpacityProperty, null);
            _card.BeginAnimation(OpacityProperty, null);
            _card.Opacity = 0;
            Hide();
        };
        _card.BeginAnimation(OpacityProperty, fadeOut);
    }

    void PositionToast()
    {
        var targetHwnd = ResolveTargetHwnd();
        var mon = MonitorFromWindow(targetHwnd, MonitorDefaultToNearest);
        var mi = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (mon != IntPtr.Zero && GetMonitorInfo(mon, ref mi))
        {
            bool fullscreen = IsFullscreenTarget(targetHwnd, mi.Monitor);
            var rc = fullscreen ? mi.Monitor : mi.Work;
            var bounds = rc;
            double topOffset = MarginFromEdge;
            if (_anchor is { Visibility: Visibility.Visible } a && a.WindowState != WindowState.Minimized)
            {
                var ah = new WindowInteropHelper(a).Handle;
                if (ah != IntPtr.Zero && (a.IsActive || ah == targetHwnd || targetHwnd == IntPtr.Zero) && GetWindowRect(ah, out var wr))
                {
                    bounds = new Rect32
                    {
                        Left = Math.Max(rc.Left, wr.Left),
                        Top = Math.Max(rc.Top, wr.Top),
                        Right = Math.Min(rc.Right, wr.Right),
                        Bottom = Math.Min(rc.Bottom, wr.Bottom),
                    };
                    topOffset = _topOffset;
                }
            }
            var topLeft = ToDip(bounds.Left, bounds.Top);
            Left = topLeft.X + MarginFromEdge - WindowPad;
            Top = topLeft.Y + topOffset - WindowPad;
        }
        else
        {
            var wa = SystemParameters.WorkArea;
            Left = wa.Left + MarginFromEdge - WindowPad;
            Top = wa.Top + MarginFromEdge - WindowPad;
        }
    }

    IntPtr ResolveTargetHwnd()
    {
        if (_appOnly && _anchor is { Visibility: Visibility.Visible } appWin && appWin.WindowState != WindowState.Minimized)
        {
            var ah = new WindowInteropHelper(appWin).Handle;
            if (ah != IntPtr.Zero) return ah;
        }
        var fg = GetForegroundWindow();
        if (fg != IntPtr.Zero)
        {
            var cls = new System.Text.StringBuilder(64);
            GetClassName(fg, cls, cls.Capacity);
            if (!Fullscreen.IsShellSurface(cls.ToString())) return fg;
        }
        if (_anchor is { Visibility: Visibility.Visible } a && a.WindowState != WindowState.Minimized)
        {
            var ah = new WindowInteropHelper(a).Handle;
            if (ah != IntPtr.Zero) return ah;
        }
        return fg;
    }

    bool IsFullscreenTarget(IntPtr hwnd, Rect32 monitor)
    {
        if (hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out var wr)) return false;
        return wr.Left <= monitor.Left + 2
            && wr.Top <= monitor.Top + 2
            && wr.Right >= monitor.Right - 2
            && wr.Bottom >= monitor.Bottom - 2;
    }

    Point ToDip(int xPx, int yPx)
    {
        var src = PresentationSource.FromVisual(this);
        if (src?.CompositionTarget != null)
            return src.CompositionTarget.TransformFromDevice.Transform(new Point(xPx, yPx));
        var dpi = VisualTreeHelper.GetDpi(this);
        return new Point(xPx / dpi.DpiScaleX, yPx / dpi.DpiScaleY);
    }

    void PromoteTopmost()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
            SetWindowPos(hwnd, HwndTopmost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate | SwpShowWindow);
    }

    public static void CloseCurrent()
    {
        if (_current == null) return;
        var old = _current;
        _current = null;
        old.Close();
    }
}
