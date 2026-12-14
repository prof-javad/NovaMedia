using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Lumina.Player;

/// <summary>
/// Borderless fullscreen over the whole monitor, taskbar included, and back to exactly the previous placement.
/// mpv's own fullscreen cannot be used: its window is a child of ours, so it would only fill our window.
/// </summary>
public sealed class Fullscreen(Window window, UIElement? chrome = null)
{
    [StructLayout(LayoutKind.Sequential)]
    struct Point32 { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    struct MinMaxInfo
    {
        public Point32 Reserved, MaxSize, MaxPosition, MinTrackSize, MaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct WindowPos
    {
        public IntPtr Hwnd, HwndInsertAfter;
        public int X, Y, Cx, Cy;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Rect32 { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    struct MonitorInfo { public int Size; public Rect32 Monitor, Work; public uint Flags; }

    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, uint flags);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);

    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    /// <summary>Windows 11 rounds the corners and draws a 1 px border on any top-level window; fullscreen must have neither (round = 1 off, 0 default; border = none or default).</summary>
    static void Frame(IntPtr hwnd, bool fullscreen)
    {
        int round = fullscreen ? 1 : 0, border = fullscreen ? unchecked((int)0xFFFFFFFE) : unchecked((int)0xFFFFFFFF);
        DwmSetWindowAttribute(hwnd, 33, ref round, 4);
        DwmSetWindowAttribute(hwnd, 34, ref border, 4);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct AppBarData { public uint Size; public IntPtr Hwnd; public uint Callback; public uint Edge; public Rect32 Rc; public IntPtr Param; }

    [DllImport("shell32.dll")] static extern UIntPtr SHAppBarMessage(uint message, ref AppBarData data);

    /// <summary>
    /// When the taskbar hides itself, a window that covers every pixel of the screen stops it appearing when the pointer touches that edge.
    /// Leaving a single pixel uncovered on the taskbar's side restores the hover (the same trick other players use). Nothing is left out otherwise.
    /// </summary>
    public static (int X, int Y, int W, int H) LeaveTaskbarEdge((int X, int Y, int W, int H) b)
    {
        try
        {
            var d = new AppBarData { Size = (uint)Marshal.SizeOf<AppBarData>() };
            const uint ABM_GETSTATE = 4, ABM_GETTASKBARPOS = 5, ABS_AUTOHIDE = 1;
            if (((uint)SHAppBarMessage(ABM_GETSTATE, ref d) & ABS_AUTOHIDE) == 0) return b;
            if (SHAppBarMessage(ABM_GETTASKBARPOS, ref d) == UIntPtr.Zero) return b;
            return d.Edge switch
            {
                0 => (b.X + 1, b.Y, b.W - 1, b.H),   // taskbar at the left
                1 => (b.X, b.Y + 1, b.W, b.H - 1),   // top
                2 => (b.X, b.Y, b.W - 1, b.H),       // right
                _ => (b.X, b.Y, b.W, b.H - 1),       // bottom
            };
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { return b; }
    }

    const uint MONITOR_DEFAULTTONEAREST = 2;
    const uint SWP_NOSIZE = 0x01, SWP_NOMOVE = 0x02, SWP_FRAMECHANGED = 0x20, SWP_SHOWWINDOW = 0x40;
    const int WM_GETMINMAXINFO = 0x0024, WM_WINDOWPOSCHANGING = 0x0046;
    static readonly IntPtr HWND_TOPMOST = new(-1);

    WindowState _state;
    WindowStyle _style;
    ResizeMode _resize;
    bool _topmost;
    Rect _bounds;
    HwndSource? _source;

    readonly Lumina.Windows.TaskbarReveal _reveal = new(window);

    public bool On { get; private set; }

    // Fullscreen sits above the taskbar by being topmost; while another window is chosen (Alt+Tab, a click elsewhere) it must stop being topmost,
    // or the window that was switched to opens underneath it and the switch seems to do nothing. Keep topmost while an owned window of ours is active.
    void OnDeactivated(object? s, EventArgs e)
    {
        if (!On) return;
        window.Dispatcher.BeginInvoke(() =>
        {
            if (!On || window.IsActive) return;
            foreach (Window owned in window.OwnedWindows)
                if (owned.IsActive) return;
            var fg = GetForegroundWindow();
            if (fg != IntPtr.Zero)
            {
                GetWindowThreadProcessId(fg, out var pid);
                if (pid == (uint)Environment.ProcessId) return;
            }
            window.Topmost = _topmost;
        });
    }
    void OnActivated(object? s, EventArgs e) { if (On) window.Topmost = true; }
    void OnStateChanged(object? s, EventArgs e)
    {
        if (!On || window.WindowState == WindowState.Minimized) return;
        if (window.WindowState == WindowState.Maximized) window.WindowState = WindowState.Normal;
        var hwnd = new WindowInteropHelper(window).Handle;
        var (x, y, w, h) = LeaveTaskbarEdge(MonitorBounds(hwnd));
        SetWindowPos(hwnd, HWND_TOPMOST, x, y, w, h, SWP_FRAMECHANGED | SWP_SHOWWINDOW);
    }

    IntPtr Hook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (!On || IsIconic(hwnd) || window.WindowState == WindowState.Minimized) return IntPtr.Zero;
        if (msg == WM_GETMINMAXINFO)
        {
            var (_, _, w, h) = LeaveTaskbarEdge(MonitorBounds(hwnd));
            var info = Marshal.PtrToStructure<MinMaxInfo>(lParam);
            info.MaxPosition = new Point32 { X = 0, Y = 0 };
            info.MaxSize = new Point32 { X = w, Y = h };
            info.MaxTrackSize = new Point32 { X = w, Y = h };
            Marshal.StructureToPtr(info, lParam, true);
            handled = true;
        }
        else if (msg == WM_WINDOWPOSCHANGING)
        {
            var wp = Marshal.PtrToStructure<WindowPos>(lParam);
            if ((wp.Flags & SWP_NOSIZE) == 0)
            {
                var (x, y, w, h) = LeaveTaskbarEdge(MonitorBounds(hwnd));
                // Prevent WPF / WindowChrome from clamping fullscreen bounds back to MonitorWorkArea.
                bool nearScreen = wp.Cx >= w - 100 && wp.Cy >= h - 150
                    && ((wp.Flags & SWP_NOMOVE) != 0 || (wp.X > -10000 && wp.Y > -10000));
                bool differs = (wp.Flags & SWP_NOMOVE) != 0
                    ? (wp.Cx != w || wp.Cy != h)
                    : (wp.X != x || wp.Y != y || wp.Cx != w || wp.Cy != h);
                if (nearScreen && differs)
                {
                    wp.X = x;
                    wp.Y = y;
                    wp.Cx = w;
                    wp.Cy = h;
                    wp.Flags &= ~(SWP_NOMOVE | SWP_NOSIZE);
                    Marshal.StructureToPtr(wp, lParam, true);
                }
            }
        }
        return IntPtr.Zero;
    }

    /// <summary>Full pixel bounds (not the work area) of the monitor the window is mostly on.</summary>
    public static (int X, int Y, int W, int H) MonitorBounds(IntPtr hwnd)
    {
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        GetMonitorInfo(MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST), ref info);
        var m = info.Monitor;
        return (m.Left, m.Top, m.Right - m.Left, m.Bottom - m.Top);
    }

    /// <summary>Pixel bounds of the usable area (without the taskbar) of the monitor the window is mostly on.</summary>
    public static (int X, int Y, int W, int H) MonitorWorkArea(IntPtr hwnd)
    {
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        GetMonitorInfo(MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST), ref info);
        var m = info.Work;
        return (m.Left, m.Top, m.Right - m.Left, m.Bottom - m.Top);
    }

    public void Toggle(bool keepChrome = false)
    {
        if (On) Exit(); else Enter(keepChrome);
    }

    public void SetChrome(bool visible)
    {
        if (chrome != null) chrome.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
    }

    public void Enter(bool keepChrome = false)
    {
        if (On)
        {
            SetChrome(keepChrome);
            return;
        }
        _state = window.WindowState;
        _style = window.WindowStyle;
        _resize = window.ResizeMode;
        _topmost = window.Topmost;
        _bounds = window.WindowState == WindowState.Normal
            ? new Rect(window.Left, window.Top, window.Width, window.Height)
            : window.RestoreBounds;

        // Normal first: a maximized window would keep clamping itself to the work area.
        window.WindowState = WindowState.Normal;
        window.WindowStyle = WindowStyle.None;
        window.ResizeMode = ResizeMode.NoResize;
        window.Topmost = true;
        window.Deactivated += OnDeactivated;
        window.Activated += OnActivated;
        window.StateChanged += OnStateChanged;
        if (chrome != null) chrome.Visibility = keepChrome ? Visibility.Visible : Visibility.Collapsed;

        var hwnd = new WindowInteropHelper(window).Handle;
        var (x, y, w, h) = LeaveTaskbarEdge(MonitorBounds(hwnd));
        _reveal.Start();
        On = true;
        _source = HwndSource.FromHwnd(hwnd);
        _source?.AddHook(Hook);
        Frame(hwnd, true);
        SetWindowPos(hwnd, HWND_TOPMOST, x, y, w, h, SWP_FRAMECHANGED | SWP_SHOWWINDOW);
    }

    public void Exit()
    {
        if (!On) return;
        On = false;
        _source?.RemoveHook(Hook);
        _source = null;
        _reveal.Stop();
        window.Deactivated -= OnDeactivated;
        window.Activated -= OnActivated;
        window.StateChanged -= OnStateChanged;
        if (chrome != null) chrome.Visibility = Visibility.Visible;
        Frame(new WindowInteropHelper(window).Handle, false);
        window.Topmost = _topmost;
        window.ResizeMode = _resize;
        window.WindowStyle = _style;
        window.WindowState = WindowState.Normal;
        // Put the normal bounds back before maximizing, or "restore" would later mean fullscreen-sized.
        window.Left = _bounds.Left;
        window.Top = _bounds.Top;
        window.Width = _bounds.Width;
        window.Height = _bounds.Height;
        if (_state == WindowState.Maximized) window.WindowState = WindowState.Maximized;
    }
}
