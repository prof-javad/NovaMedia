using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace Lumina;

/// <summary>
/// Mouse-wheel scrolling that eases to its target instead of jumping a notch at a time, installed once for every ScrollViewer.
/// Sideways rows scroll with a touchpad's horizontal swipe (WM_MOUSEHWHEEL, which WPF ignores) or Shift+wheel.
/// </summary>
public static class SmoothScroll
{
    sealed class State
    {
        public double Target;
        public double Speed = 16.0;
        public bool Running;
        public TimeSpan Last;
        public EventHandler? Handler;
    }
    static readonly ConditionalWeakTable<ScrollViewer, State> Vertical = new(), Horizontal = new();
    const int WM_MOUSEHWHEEL = 0x020E;

    /// <summary>
    /// A sideways row (episodes, cast) that handles the wheel itself. The page around it must not scroll first: the wheel tunnels down from the page,
    /// so without this the page took it and the row never saw it whenever the page was taller than the window (issue #42).
    /// </summary>
    public static readonly DependencyProperty OwnsWheelProperty = DependencyProperty.RegisterAttached("OwnsWheel", typeof(bool), typeof(SmoothScroll), new PropertyMetadata(false));
    public static bool GetOwnsWheel(DependencyObject d) => (bool)d.GetValue(OwnsWheelProperty);
    public static void SetOwnsWheel(DependencyObject d, bool v) => d.SetValue(OwnsWheelProperty, v);

    /// <summary>Whether the wheel came from inside a row below this viewer that scrolls it on its own.</summary>
    public static bool InOwnRow(ScrollViewer page, object? source)
    {
        for (var d = source as DependencyObject; d != null && d != page; d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            if (GetOwnsWheel(d)) return true;
        return false;
    }

    public static void Install()
    {
        EventManager.RegisterClassHandler(typeof(ScrollViewer), UIElement.PreviewMouseWheelEvent, new MouseWheelEventHandler(OnWheel));
        // Touch: a scroll viewer only follows a finger when its panning mode says so, and the default is "none". Each one pans in the directions it can
        // really scroll right now: a viewer that cannot scroll must not take the gesture (a list inside a page), or the page never gets it.
        EventManager.RegisterClassHandler(typeof(ScrollViewer), FrameworkElement.LoadedEvent, new RoutedEventHandler((s, _) => UpdatePanning((ScrollViewer)s)));
        EventManager.RegisterClassHandler(typeof(ScrollViewer), ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((s, _) => UpdatePanning((ScrollViewer)s)));
    }

    static void UpdatePanning(ScrollViewer sv)
    {
        bool v = sv.ScrollableHeight > 0 && sv.VerticalScrollBarVisibility != ScrollBarVisibility.Disabled;
        bool h = sv.ScrollableWidth > 0 && sv.HorizontalScrollBarVisibility != ScrollBarVisibility.Disabled;
        var mode = v && h ? PanningMode.Both : v ? PanningMode.VerticalOnly : h ? PanningMode.HorizontalOnly : PanningMode.None;
        if (ScrollViewer.GetPanningMode(sv) != mode) ScrollViewer.SetPanningMode(sv, mode);
    }

    /// <summary>Let a window receive horizontal wheel and touchpad swipes.</summary>
    public static void Attach(Window w)
    {
        void Hook() => HwndSource.FromHwnd(new WindowInteropHelper(w).Handle)?.AddHook(WndProc);
        if (new WindowInteropHelper(w).Handle != IntPtr.Zero) Hook(); else w.SourceInitialized += (_, _) => Hook();
    }

    static IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != WM_MOUSEHWHEEL) return IntPtr.Zero;
        var source = HwndSource.FromHwnd(hwnd);
        if (source?.RootVisual is not UIElement root) return IntPtr.Zero;
        int delta = (short)((long)wParam >> 16);
        var screen = new Point((short)((long)lParam & 0xFFFF), (short)(((long)lParam >> 16) & 0xFFFF));
        var hit = VisualTreeHelper.HitTest(root, root.PointFromScreen(screen))?.VisualHit;
        var hitSv = FindSideways(hit);
        var focusedSv = FindSideways(Keyboard.FocusedElement as DependencyObject);
        // After keyboard navigation the cursor is hidden (OverrideCursor == None) and often parked over TopBar or margin,
        // so let two-finger horizontal swipes drive the focused shelf/row instead of silently dropping the gesture.
        var sv = Mouse.OverrideCursor == Cursors.None ? (focusedSv ?? hitSv) : (hitSv ?? focusedSv);
        if (sv != null) { By(sv, delta, true); handled = true; }
        return IntPtr.Zero;
    }

    /// <summary>The nearest ancestor that has more content to the side.</summary>
    static ScrollViewer? FindSideways(DependencyObject? d)
    {
        for (; d != null; d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            if (d is ScrollViewer sv && sv.ScrollableWidth > 0 && sv.HorizontalScrollBarVisibility != ScrollBarVisibility.Disabled) return sv;
        return null;
    }

    static void OnWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled || sender is not ScrollViewer sv) return;
        if (Keyboard.Modifiers == ModifierKeys.Shift && sv.ScrollableWidth > 0 && sv.HorizontalScrollBarVisibility != ScrollBarVisibility.Disabled)
        {
            By(sv, -e.Delta, true); e.Handled = true; return;
        }
        if (Keyboard.Modifiers != ModifierKeys.None || InOwnRow(sv, e.OriginalSource)) return;
        if (sv.CanContentScroll || sv.VerticalScrollBarVisibility == ScrollBarVisibility.Disabled || sv.ScrollableHeight <= 0) return;
        By(sv, -e.Delta);
        e.Handled = true;
    }

    static double GetOffset(ScrollViewer sv, bool horizontal) => horizontal ? sv.HorizontalOffset : sv.VerticalOffset;
    static double GetMax(ScrollViewer sv, bool horizontal) => horizontal ? sv.ScrollableWidth : sv.ScrollableHeight;
    static void SetOffset(ScrollViewer sv, bool horizontal, double v) { if (horizontal) sv.ScrollToHorizontalOffset(v); else sv.ScrollToVerticalOffset(v); }

    /// <summary>True while a smooth scroll animation is actively running on the specified axis.</summary>
    public static bool IsAnimating(ScrollViewer sv, bool horizontal = false)
    {
        var table = horizontal ? Horizontal : Vertical;
        return table.TryGetValue(sv, out var st) && st.Running;
    }

    /// <summary>The target offset an active scroll animation is heading toward, or the current offset when idle.</summary>
    public static double TargetOffset(ScrollViewer sv, bool horizontal = false)
    {
        var table = horizontal ? Horizontal : Vertical;
        return table.TryGetValue(sv, out var st) && st.Running ? st.Target : GetOffset(sv, horizontal);
    }

    /// <summary>Stops any running scroll animation on the specified axis.</summary>
    public static void Cancel(ScrollViewer sv, bool horizontal = false)
    {
        var table = horizontal ? Horizontal : Vertical;
        if (!table.TryGetValue(sv, out var st) || !st.Running) return;
        st.Running = false;
        if (st.Handler != null)
        {
            CompositionTarget.Rendering -= st.Handler;
            st.Handler = null;
        }
    }

    /// <summary>Cancels both vertical and horizontal animations on the viewer.</summary>
    public static void CancelAll(ScrollViewer sv)
    {
        Cancel(sv, false);
        Cancel(sv, true);
    }

    /// <summary>Stops any active animation and jumps immediately to the requested offset.</summary>
    public static void SnapTo(ScrollViewer sv, double offset, bool horizontal = false)
    {
        if (horizontal && sv.CanContentScroll) sv.CanContentScroll = false;
        Cancel(sv, horizontal);
        SetOffset(sv, horizontal, Math.Clamp(offset, 0, GetMax(sv, horizontal)));
    }

    /// <summary>Scroll the viewer to an absolute offset, easing smoothly and retargeting cleanly if already animating.</summary>
    public static void To(ScrollViewer sv, double target, bool horizontal = false, double speed = 14.0)
    {
        if (horizontal && sv.CanContentScroll) sv.CanContentScroll = false;
        double clamped = Math.Clamp(target, 0, GetMax(sv, horizontal));
        if (!SystemParameters.ClientAreaAnimation)
        {
            SnapTo(sv, clamped, horizontal);
            return;
        }
        var st = (horizontal ? Horizontal : Vertical).GetOrCreateValue(sv);
        st.Target = clamped;
        st.Speed = speed;
        if (Math.Abs(st.Target - GetOffset(sv, horizontal)) < 0.5)
        {
            Cancel(sv, horizontal);
            SetOffset(sv, horizontal, clamped);
            return;
        }
        if (st.Running) return;
        StartLoop(sv, st, horizontal);
    }

    /// <summary>Scroll the viewer by this many pixels, eased. Positive goes down, or right when horizontal.</summary>
    public static void By(ScrollViewer sv, double pixels, bool horizontal = false)
    {
        // a list scrolling by item counts would take pixel offsets as items and fly to the end: scroll it by pixels
        if (horizontal && sv.CanContentScroll) sv.CanContentScroll = false;
        var st = (horizontal ? Horizontal : Vertical).GetOrCreateValue(sv);
        double max = GetMax(sv, horizontal);
        double next = Math.Clamp((st.Running ? st.Target : GetOffset(sv, horizontal)) + pixels, 0, max);
        st.Target = next;
        st.Speed = 16.0;
        if (!SystemParameters.ClientAreaAnimation)
        {
            Cancel(sv, horizontal);
            SetOffset(sv, horizontal, next);
            return;
        }
        if (st.Running) return;
        StartLoop(sv, st, horizontal);
    }

    static void StartLoop(ScrollViewer sv, State st, bool horizontal)
    {
        st.Running = true;
        st.Last = TimeSpan.MinValue;
        void Tick(object? _, EventArgs a)
        {
            var now = ((RenderingEventArgs)a).RenderingTime;
            double dt = st.Last == TimeSpan.MinValue ? 1.0 / 60 : Math.Min(0.05, (now - st.Last).TotalSeconds);
            st.Last = now;
            if (!sv.IsVisible)
            {
                Cancel(sv, horizontal);
                return;
            }
            double clamped = Math.Clamp(st.Target, 0, GetMax(sv, horizontal));
            st.Target = clamped;
            double current = GetOffset(sv, horizontal);
            double diff = clamped - current;
            if (Math.Abs(diff) < 0.5)
            {
                SetOffset(sv, horizontal, clamped);
                Cancel(sv, horizontal);
                return;
            }
            SetOffset(sv, horizontal, current + diff * (1 - Math.Exp(-dt * st.Speed)));
        }
        st.Handler = Tick;
        CompositionTarget.Rendering += Tick;
    }
}
