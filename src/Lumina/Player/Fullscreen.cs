using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Shell;

namespace Lumina.Player;

/// <summary>
/// Borderless fullscreen over the whole monitor, taskbar included, and back to exactly the previous placement.
/// mpv's own fullscreen cannot be used: its window is a child of ours, so it would only fill our window.
/// </summary>
public sealed class Fullscreen(Window window, UIElement? chrome = null, bool centerOnExit = false)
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
    [DllImport("user32.dll")] static extern bool GetCursorPos(out Point32 pt);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vKey);
    [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, uint flags);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out Rect32 rect);
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll")] static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string? cls, string? title);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumWindowsProc proc, IntPtr lParam);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr hwnd, uint cmd);
    [DllImport("user32.dll")] static extern bool AttachThreadInput(uint from, uint to, bool attach);
    [DllImport("user32.dll")] static extern bool BringWindowToTop(IntPtr h);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr hwnd, System.Text.StringBuilder name, int max);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint RegisterWindowMessage(string name);
    [DllImport("user32.dll")] static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr module, WinEventProc proc, uint pid, uint tid, uint flags);
    [DllImport("user32.dll")] static extern bool UnhookWinEvent(IntPtr hook);

    [ComImport, Guid("602D4995-B13A-429b-A66E-1935E44F4317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ITaskbarList2
    {
        [PreserveSig] int HrInit();
        [PreserveSig] int AddTab(IntPtr hwnd);
        [PreserveSig] int DeleteTab(IntPtr hwnd);
        [PreserveSig] int ActivateTab(IntPtr hwnd);
        [PreserveSig] int SetActiveAlt(IntPtr hwnd);
        [PreserveSig] int MarkFullscreenWindow(IntPtr hwnd, [MarshalAs(UnmanagedType.Bool)] bool fFullscreen);
    }

    [ComImport, Guid("56FDF344-FD6D-11d0-958A-006097C9A090")]
    class TaskbarList { }

    delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);
    delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);
    const uint EVENT_SYSTEM_FOREGROUND = 0x0003, WINEVENT_OUTOFCONTEXT = 0, OBJID_WINDOW = 0;
    const uint GW_HWNDPREV = 3;
    const int GWL_EXSTYLE = -20, WS_EX_TOPMOST = 0x00000008, WS_EX_TOOLWINDOW = 0x00000080;
    const int VK_LWIN = 0x5B, VK_RWIN = 0x5C, VK_D = 0x44;
    const uint WM_SETTINGCHANGE = 0x001A, WM_DISPLAYCHANGE = 0x007E, SPI_SETWORKAREA = 0x002F;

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
    const uint SWP_NOSIZE = 0x01, SWP_NOMOVE = 0x02, SWP_FRAMECHANGED = 0x20, SWP_SHOWWINDOW = 0x40, SWP_NOACTIVATE = 0x10;
    const int WM_GETMINMAXINFO = 0x0024, WM_WINDOWPOSCHANGING = 0x0046;
    static readonly IntPtr HWND_TOPMOST = new(-1), HWND_BOTTOM = new(1);

    WindowState _state;
    WindowStyle _style;
    ResizeMode _resize;
    Thickness _resizeBorder;
    Thickness _glassFrame;
    double _captionHeight;
    bool _chromeSaved;
    bool _topmost;
    bool _wasActivatedSinceEnter;
    long _enteredAt;
    long _lastShowDesktopSignalAt;
    string _lastShowDesktopSignal = "";
    Rect _bounds;
    (int X, int Y, int W, int H)? _fsBounds;
    HwndSource? _source;
    WinEventProc? _foregroundProc;    // the system holds only the pointer, so it must stay alive as a field
    IntPtr _foregroundHook;
    ITaskbarList2? _taskbarList;
    readonly uint _taskbarCreatedMsg = RegisterWindowMessage("TaskbarCreated");
    System.Windows.Threading.DispatcherTimer? _startupGuardTimer;
    int _startupGuardTicksLeft;

    readonly Lumina.Windows.TaskbarReveal _reveal = new(window);

    public bool On { get; private set; }

    /// <summary>Raised after every enter and exit, however it was triggered, so layout that depends on
    /// fullscreen (the file name strip above the picture) can never be left in the previous state.</summary>
    public event Action? Changed;

    /// <summary>The file name strip above the picture exists only for windowed playback with the setting on.
    /// In fullscreen it is always collapsed, whatever came before.</summary>
    public static bool TitleStripVisible(bool stageVisible, bool fullscreen, bool showFileName) =>
        stageVisible && !fullscreen && showFileName;

    /// <summary>
    /// Auto-fullscreen is a start-of-playback choice, not a state the player keeps forcing:
    /// it applies only when playback starts from a page and the setting is on. Next episode,
    /// queue and return-to-scene inside the player keep whatever the user chose there, and
    /// with the setting off a windowed window stays exactly its size.
    /// </summary>
    public static bool ShouldEnterForPlayback(bool explicitFullscreen, bool setting, bool alreadyFullscreen, bool wasPlaying) =>
        !alreadyFullscreen && (explicitFullscreen || (setting && !wasPlaying));

    /// <summary>While the startup intro plays, another program taking the foreground must not push the intro aside.</summary>
    public bool HoldForeground { get; set; }

    // Fullscreen covers the taskbar by being topmost. A topmost window also stays over the window the user switches to (Alt+Tab, Win+D, a click),
    // and dropping the topmost flag alone is not enough: Windows then keeps it above every ordinary window, so the switch still seems to do nothing.
    // The window has to step down to the bottom of the order, and come back up when it is chosen again.
    void OnDeactivated(object? s, EventArgs e)
    {
        CaptureShowDesktopSignals();
        Post(FollowForeground);
    }

    void OnForegroundEvent(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (ev == EVENT_SYSTEM_FOREGROUND && idObject == OBJID_WINDOW)
        {
            CaptureShowDesktopSignals();
            Post(FollowForeground);
        }
    }

    void Post(Action action) => window.Dispatcher.BeginInvoke(action, System.Windows.Threading.DispatcherPriority.Background);

    /// <summary>Ignore premature foreground bounces right after entering fullscreen or before the window has ever been activated.</summary>
    public static bool ShouldIgnoreForegroundChange(bool wasActivatedSinceEnter, long elapsedMs, long graceMs = 1200) =>
        !wasActivatedSinceEnter || elapsedMs < graceMs;

    /// <summary>Decides whether a desktop foreground event (Progman/WorkerW) represents a real Show Desktop action (Win+D / corner button / raised desktop).</summary>
    public static bool ShouldMinimizeForDesktop(bool hasRecentShowDesktopSignal, bool desktopRaisedOverNormalWindows) =>
        hasRecentShowDesktopSignal || desktopRaisedOverNormalWindows;

    /// <summary>True for shell/display messages that mean the taskbar or monitor geometry may have just initialized or changed.</summary>
    public static bool ShouldHandleShellRefresh(uint msg, uint taskbarCreatedMsg, IntPtr wParam) =>
        (taskbarCreatedMsg != 0 && msg == taskbarCreatedMsg)
        || msg == WM_DISPLAYCHANGE
        || (msg == WM_SETTINGCHANGE && wParam.ToInt64() == SPI_SETWORKAREA);

    /// <summary>True when startup stabilization should re-assert fullscreen over the taskbar.</summary>
    public static bool ShouldReassertOverTaskbar(bool taskbarAbove, bool boundsMatch, bool isTopmost) =>
        taskbarAbove || !boundsMatch || !isTopmost;

    /// <summary>True when two integer rectangles overlap by at least 1 pixel.</summary>
    public static bool RectsIntersect((int X, int Y, int W, int H) a, (int X, int Y, int W, int H) b) =>
        a.X < b.X + b.W && a.X + a.W > b.X && a.Y < b.Y + b.H && a.Y + a.H > b.Y;

    void MarkFullscreen(IntPtr hwnd, bool fullscreen)
    {
        if (hwnd == IntPtr.Zero) return;
        try
        {
            if (_taskbarList == null)
            {
                var list = (ITaskbarList2)new TaskbarList();
                list.HrInit();
                _taskbarList = list;
            }
            _taskbarList.MarkFullscreenWindow(hwnd, fullscreen);
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or NotImplementedException or EntryPointNotFoundException)
        {
            _taskbarList = null;
        }
    }

    static bool IsForegroundShellOrSelf()
    {
        var fg = GetForegroundWindow();
        if (fg == IntPtr.Zero) return true;
        GetWindowThreadProcessId(fg, out var pid);
        if (pid == (uint)Environment.ProcessId) return true;
        var cls = new System.Text.StringBuilder(64);
        GetClassName(fg, cls, cls.Capacity);
        return IsShellSurface(cls.ToString());
    }

    static void ForceForeground(IntPtr hwnd)
    {
        var fg = GetForegroundWindow();
        uint fgThread = fg != IntPtr.Zero ? GetWindowThreadProcessId(fg, out _) : 0;
        uint me = GetCurrentThreadId();
        bool attached = fgThread != 0 && fgThread != me && AttachThreadInput(me, fgThread, true);
        try
        {
            BringWindowToTop(hwnd);
            SetForegroundWindow(hwnd);
        }
        finally
        {
            if (attached) AttachThreadInput(me, fgThread, false);
        }
    }

    bool IsTaskbarAbove(IntPtr selfHwnd)
    {
        var bounds = TargetBounds(selfHwnd);
        var cur = GetWindow(selfHwnd, GW_HWNDPREV);
        int steps = 0;
        while (cur != IntPtr.Zero && steps++ < 512)
        {
            if (IsWindowVisible(cur))
            {
                var cls = new System.Text.StringBuilder(64);
                GetClassName(cur, cls, cls.Capacity);
                if (cls.ToString() is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd"
                    && GetWindowRect(cur, out var rc)
                    && RectsIntersect((rc.Left, rc.Top, rc.Right - rc.Left, rc.Bottom - rc.Top), bounds))
                    return true;
            }
            cur = GetWindow(cur, GW_HWNDPREV);
        }
        return false;
    }

    static bool MatchesBounds(IntPtr hwnd, int x, int y, int w, int h) =>
        GetWindowRect(hwnd, out var rc)
        && rc.Left == x && rc.Top == y && (rc.Right - rc.Left) == w && (rc.Bottom - rc.Top) == h;

    void StopStartupGuard()
    {
        _startupGuardTimer?.Stop();
        _startupGuardTicksLeft = 0;
    }

    /// <summary>
    /// Watches the taskbar briefly right after startup fullscreen entry so late Explorer/taskbar initialization
    /// (common with Task Scheduler logon launches) cannot leave the taskbar painted over Nova Media.
    /// Stops immediately once the window exits fullscreen, minimizes, or the user focuses another app.
    /// </summary>
    public void WatchTaskbarAfterStart()
    {
        if (!On) return;
        _startupGuardTicksLeft = 30; // ~18s at 600ms intervals
        if (_startupGuardTimer == null)
        {
            _startupGuardTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
            _startupGuardTimer.Tick += (_, _) =>
            {
                if (!On || !window.IsVisible || window.WindowState == WindowState.Minimized || _startupGuardTicksLeft-- <= 0)
                {
                    StopStartupGuard();
                    return;
                }
                if (!IsForegroundShellOrSelf())
                {
                    StopStartupGuard();
                    return;
                }
                var hwnd = new WindowInteropHelper(window).Handle;
                if (hwnd == IntPtr.Zero || IsIconic(hwnd))
                {
                    StopStartupGuard();
                    return;
                }
                _fsBounds = MonitorBounds(hwnd);
                var (x, y, w, h) = LeaveTaskbarEdge(TargetBounds(hwnd));
                bool tbAbove = IsTaskbarAbove(hwnd);
                bool boundsMatch = MatchesBounds(hwnd, x, y, w, h);
                if (!ShouldReassertOverTaskbar(tbAbove, boundsMatch, window.Topmost)) return;

                Lumina.Diagnostics.Log.Info($"Re-asserting startup fullscreen over taskbar (taskbarAbove={tbAbove}, boundsMatch={boundsMatch}, topmost={window.Topmost})");
                MarkFullscreen(hwnd, true);
                window.Topmost = true;
                SetWindowPos(hwnd, HWND_TOPMOST, x, y, w, h, SWP_FRAMECHANGED | SWP_SHOWWINDOW | (window.IsActive ? SWP_NOACTIVATE : 0u));
                if (!window.IsActive && IsForegroundShellOrSelf())
                {
                    ForceForeground(hwnd);
                    window.Activate();
                }
            };
        }
        _startupGuardTimer.Stop();
        _startupGuardTimer.Start();
    }

    void CaptureShowDesktopSignals()
    {
        bool winDown = (GetAsyncKeyState(VK_LWIN) & 0x8000) != 0 || (GetAsyncKeyState(VK_RWIN) & 0x8000) != 0;
        bool dDown = (GetAsyncKeyState(VK_D) & 0x8000) != 0;
        if (winDown && dDown)
        {
            _lastShowDesktopSignalAt = Environment.TickCount64;
            _lastShowDesktopSignal = "Win+D";
            return;
        }
        if (IsCursorOverShowDesktopButton())
        {
            _lastShowDesktopSignalAt = Environment.TickCount64;
            _lastShowDesktopSignal = "ShowDesktopButton";
        }
    }

    static bool IsCursorOverShowDesktopButton()
    {
        if (!GetCursorPos(out var pt)) return false;
        IntPtr tray = IntPtr.Zero;
        while ((tray = FindWindowEx(IntPtr.Zero, tray, "Shell_TrayWnd", null)) != IntPtr.Zero)
            if (IsCursorOverShowDesktopInTray(tray, pt)) return true;
        IntPtr sec = IntPtr.Zero;
        while ((sec = FindWindowEx(IntPtr.Zero, sec, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero)
            if (IsCursorOverShowDesktopInTray(sec, pt)) return true;
        return false;
    }

    static bool IsCursorOverShowDesktopInTray(IntPtr trayHwnd, Point32 pt)
    {
        var notify = FindWindowEx(trayHwnd, IntPtr.Zero, "TrayNotifyWnd", null);
        if (notify == IntPtr.Zero) return false;
        var btn = FindWindowEx(notify, IntPtr.Zero, "TrayShowDesktopButtonWClass", null);
        if (btn == IntPtr.Zero || !GetWindowRect(btn, out var rc)) return false;
        return pt.X >= rc.Left - 2 && pt.X <= rc.Right + 2 && pt.Y >= rc.Top - 2 && pt.Y <= rc.Bottom + 2;
    }

    /// <summary>True when Windows actually lowered or covered all normal app windows under the desktop (Show Desktop mode).</summary>
    static bool IsDesktopRaisedOverNormalWindows(IntPtr desktopHwnd, IntPtr selfHwnd)
    {
        bool seenDesktop = false;
        int normalAbove = 0;
        int normalTotal = 0;

        EnumWindows((h, _) =>
        {
            if (h == desktopHwnd) { seenDesktop = true; return true; }
            if (h == selfHwnd || !IsWindowVisible(h)) return true;

            int ex = GetWindowLong(h, GWL_EXSTYLE);
            if ((ex & (WS_EX_TOPMOST | WS_EX_TOOLWINDOW)) != 0) return true;

            var cls = new System.Text.StringBuilder(64);
            GetClassName(h, cls, cls.Capacity);
            if (IsShellSurface(cls.ToString())) return true;

            GetWindowThreadProcessId(h, out var pid);
            if (pid == (uint)Environment.ProcessId) return true;

            normalTotal++;
            if (!IsIconic(h) && !seenDesktop) normalAbove++;
            return true;
        }, IntPtr.Zero);

        // Only count as raised when other ordinary app windows exist and none remain un-minimized above the desktop.
        return normalTotal > 0 && normalAbove == 0;
    }

    /// <summary>Move with the window that is in front: our own windows put fullscreen back on top, another program's send it behind.</summary>
    void FollowForeground()
    {
        if (!On) return;
        if (ShouldIgnoreForegroundChange(_wasActivatedSinceEnter, Environment.TickCount64 - _enteredAt)) return;
        var fg = GetForegroundWindow();
        if (fg == IntPtr.Zero) return;
        GetWindowThreadProcessId(fg, out var pid);
        var cls = new System.Text.StringBuilder(64);
        GetClassName(fg, cls, cls.Capacity);
        var name = cls.ToString();
        if (pid == (uint)Environment.ProcessId)
        {
            if (!window.Topmost) window.Topmost = true;
            MarkFullscreen(new WindowInteropHelper(window).Handle, true);
            return;
        }
        // Only minimize on Progman/WorkerW when Show Desktop (Win+D, taskbar corner button, or raised desktop) actually happened —
        // never on ordinary desktop focus, dual-monitor desktop clicks, or launch/console-exit focus bounces.
        if (name is "Progman" or "WorkerW")
        {
            CaptureShowDesktopSignals();
            bool recentSignal = _lastShowDesktopSignalAt != 0 && Environment.TickCount64 - _lastShowDesktopSignalAt < 1000;
            var hwnd = new WindowInteropHelper(window).Handle;
            bool raised = hwnd != IntPtr.Zero && IsDesktopRaisedOverNormalWindows(fg, hwnd);
            if (!ShouldMinimizeForDesktop(recentSignal, raised)) return;
            var reason = recentSignal ? _lastShowDesktopSignal : "DesktopRaised";
            _lastShowDesktopSignalAt = 0;
            Lumina.Diagnostics.Log.Info($"Fullscreen minimized for {name} ({reason})");
            StopStartupGuard();
            if (hwnd != IntPtr.Zero) MarkFullscreen(hwnd, false);
            if (window.WindowState != WindowState.Minimized) window.WindowState = WindowState.Minimized;
            return;
        }
        if (HoldForeground) { ClaimForegroundAfterIntro(); return; }
        if (StepAsideFor(name)) StepBehind();
    }

    /// <summary>
    /// The taskbar and the desktop are not "another program": the taskbar reveal makes the taskbar the front window for a moment while the video keeps playing.
    /// </summary>
    public static bool IsShellSurface(string windowClass) => windowClass is
        "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "Progman" or "WorkerW" or "TaskListThumbnailWnd" or
        "Windows.UI.Core.CoreWindow" or "XamlExplorerHostIslandWindow" or "MultitaskingViewFrame" or "ForegroundStaging";

    /// <summary>True when fullscreen must stop covering the screen because another program's window is in front.</summary>
    public static bool StepAsideFor(string windowClass) => !IsShellSurface(windowClass);

    /// <summary>Drop the topmost flag and put the window under every other window, so the window that was switched to is really visible.</summary>
    void StepBehind()
    {
        StopStartupGuard();
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;
        MarkFullscreen(hwnd, false);
        if (window.Topmost) window.Topmost = false;
        SetWindowPos(hwnd, HWND_BOTTOM, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
    }

    void OnActivated(object? s, EventArgs e)
    {
        if (!On || window.WindowState == WindowState.Minimized) return;
        _wasActivatedSinceEnter = true;
        window.Topmost = true;
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero || IsIconic(hwnd)) return;
        MarkFullscreen(hwnd, true);
        var (x, y, w, h) = LeaveTaskbarEdge(TargetBounds(hwnd));
        SetWindowPos(hwnd, HWND_TOPMOST, x, y, w, h, SWP_NOACTIVATE | SWP_SHOWWINDOW);
    }

    /// <summary>Brings a newly entered fullscreen window to the foreground so Windows places it above the taskbar without requiring a click.</summary>
    public void RaiseOverTaskbar(bool onlyIfShellOrSelf = false)
    {
        if (!On || !window.IsVisible || window.WindowState == WindowState.Minimized) return;
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero || IsIconic(hwnd)) return;
        bool shellOrSelf = IsForegroundShellOrSelf();
        if (onlyIfShellOrSelf && !shellOrSelf) return;
        _fsBounds = MonitorBounds(hwnd);
        var (x, y, w, h) = LeaveTaskbarEdge(TargetBounds(hwnd));
        MarkFullscreen(hwnd, true);
        window.Topmost = true;
        SetWindowPos(hwnd, HWND_TOPMOST, x, y, w, h, SWP_FRAMECHANGED | SWP_SHOWWINDOW);
        if (shellOrSelf) ForceForeground(hwnd);
        else SetForegroundWindow(hwnd);
        window.Activate();
    }

    /// <summary>
    /// Right after the startup intro ends the window must be the front window again: over the taskbar and with the keyboard.
    /// At Windows sign-in Explorer, the taskbar or another logon app can hold the foreground while the intro plays,
    /// so this claims it unconditionally instead of only from a shell foreground.
    /// </summary>
    public void ClaimForegroundAfterIntro()
    {
        if (!On || !window.IsVisible || window.WindowState == WindowState.Minimized) return;
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero || IsIconic(hwnd)) return;
        _wasActivatedSinceEnter = true;
        _enteredAt = Environment.TickCount64;
        _fsBounds = MonitorBounds(hwnd);
        var (x, y, w, h) = LeaveTaskbarEdge(TargetBounds(hwnd));
        MarkFullscreen(hwnd, true);
        window.Topmost = true;
        SetWindowPos(hwnd, HWND_TOPMOST, x, y, w, h, SWP_FRAMECHANGED | SWP_SHOWWINDOW);
        ForceForeground(hwnd);
        window.Activate();
    }

    /// <summary>Records the monitor the window currently occupies so restoring from minimized returns to the same monitor.</summary>
    public void RememberMonitor()
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd != IntPtr.Zero && !IsIconic(hwnd))
            _fsBounds = MonitorBounds(hwnd);
    }

    (int X, int Y, int W, int H) TargetBounds(IntPtr hwnd) => _fsBounds ?? MonitorBounds(hwnd);

    /// <summary>Re-asserts fullscreen bounds and topmost z-order when already in fullscreen (e.g. after restoring from minimized).</summary>
    public void EnsureFullscreen()
    {
        if (!On) return;
        if (window.WindowState != WindowState.Normal) window.WindowState = WindowState.Normal;
        window.Topmost = true;
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;
        MarkFullscreen(hwnd, true);
        var (x, y, w, h) = LeaveTaskbarEdge(TargetBounds(hwnd));
        SetWindowPos(hwnd, HWND_TOPMOST, x, y, w, h, SWP_FRAMECHANGED | SWP_SHOWWINDOW);
    }
    void OnStateChanged(object? s, EventArgs e)
    {
        if (!On || window.WindowState == WindowState.Minimized) return;
        if (window.WindowState == WindowState.Maximized) window.WindowState = WindowState.Normal;
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero || IsIconic(hwnd)) return;
        var (x, y, w, h) = LeaveTaskbarEdge(TargetBounds(hwnd));
        SetWindowPos(hwnd, HWND_TOPMOST, x, y, w, h, SWP_FRAMECHANGED | SWP_SHOWWINDOW);
    }

    IntPtr Hook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (!On || IsIconic(hwnd) || window.WindowState == WindowState.Minimized) return IntPtr.Zero;
        const int WM_NCCALCSIZE = 0x0083;
        if (msg == WM_NCCALCSIZE && wParam != IntPtr.Zero && On)
        {
            // Keep 100% of the fullscreen monitor rectangle as client area so WindowChrome/DWM never
            // leaves a 1px gap down the left, right, or bottom edges showing the window underneath.
            handled = true;
            return IntPtr.Zero;
        }
        if (msg == WM_GETMINMAXINFO)
        {
            var (_, _, w, h) = LeaveTaskbarEdge(TargetBounds(hwnd));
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
                var (x, y, w, h) = LeaveTaskbarEdge(TargetBounds(hwnd));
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
        else if (ShouldHandleShellRefresh((uint)msg, _taskbarCreatedMsg, wParam))
        {
            bool isTaskbarCreated = _taskbarCreatedMsg != 0 && (uint)msg == _taskbarCreatedMsg;
            window.Dispatcher.BeginInvoke(() =>
            {
                if (!On || !window.IsVisible || window.WindowState == WindowState.Minimized || IsIconic(hwnd)) return;
                _fsBounds = MonitorBounds(hwnd);
                if (isTaskbarCreated)
                {
                    _taskbarList = null; // Explorer started/restarted: recreate ITaskbarList2 proxy
                    RaiseOverTaskbar(onlyIfShellOrSelf: true);
                }
                else if (IsForegroundShellOrSelf())
                {
                    RaiseOverTaskbar(onlyIfShellOrSelf: true);
                }
                else if (window.Topmost)
                {
                    var (x, y, w, h) = LeaveTaskbarEdge(TargetBounds(hwnd));
                    MarkFullscreen(hwnd, true);
                    SetWindowPos(hwnd, HWND_TOPMOST, x, y, w, h, SWP_FRAMECHANGED | SWP_SHOWWINDOW | SWP_NOACTIVATE);
                }
            }, System.Windows.Threading.DispatcherPriority.Background);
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

        // The custom chrome keeps an invisible resize border (and caption strip) around the window even when
        // ResizeMode is NoResize, so in fullscreen the screen edges still show resize arrows and the idle
        // cursor never hides there: that strip is non-client area, outside the video surface that hides it.
        // Zero both for fullscreen only; Exit restores them, so windowed resizing is untouched.
        var windowChrome = WindowChrome.GetWindowChrome(window);
        _chromeSaved = windowChrome != null;
        if (windowChrome != null)
        {
            _resizeBorder = windowChrome.ResizeBorderThickness;
            _glassFrame = windowChrome.GlassFrameThickness;
            _captionHeight = windowChrome.CaptionHeight;
            windowChrome.ResizeBorderThickness = new Thickness(0);
            windowChrome.GlassFrameThickness = new Thickness(0);
            windowChrome.CaptionHeight = 0;
        }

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
        if (_fsBounds == null && !IsIconic(hwnd)) _fsBounds = MonitorBounds(hwnd);
        var (x, y, w, h) = LeaveTaskbarEdge(TargetBounds(hwnd));
        _reveal.Start();
        On = true;
        _wasActivatedSinceEnter = window.IsActive;
        _enteredAt = Environment.TickCount64;
        _lastShowDesktopSignalAt = 0;
        _foregroundProc = OnForegroundEvent;
        _foregroundHook = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, _foregroundProc, 0, 0, WINEVENT_OUTOFCONTEXT);
        _source = HwndSource.FromHwnd(hwnd);
        _source?.AddHook(Hook);
        Frame(hwnd, true);
        MarkFullscreen(hwnd, true);
        SetWindowPos(hwnd, HWND_TOPMOST, x, y, w, h, SWP_FRAMECHANGED | SWP_SHOWWINDOW);
        Changed?.Invoke();
    }

    public void Exit()
    {
        if (!On) return;
        On = false;
        StopStartupGuard();
        _wasActivatedSinceEnter = false;
        _enteredAt = 0;
        _lastShowDesktopSignalAt = 0;
        _fsBounds = null;
        if (_foregroundHook != IntPtr.Zero) { UnhookWinEvent(_foregroundHook); _foregroundHook = IntPtr.Zero; }
        _foregroundProc = null;
        _source?.RemoveHook(Hook);
        _source = null;
        _reveal.Stop();
        window.Deactivated -= OnDeactivated;
        window.Activated -= OnActivated;
        window.StateChanged -= OnStateChanged;
        if (chrome != null) chrome.Visibility = Visibility.Visible;
        var exitHwnd = new WindowInteropHelper(window).Handle;
        MarkFullscreen(exitHwnd, false);
        Frame(exitHwnd, false);
        window.Topmost = _topmost;
        window.ResizeMode = _resize;
        if (_chromeSaved && WindowChrome.GetWindowChrome(window) is { } windowChrome)
        {
            windowChrome.ResizeBorderThickness = _resizeBorder;
            windowChrome.GlassFrameThickness = _glassFrame;
            windowChrome.CaptionHeight = _captionHeight;
        }
        _chromeSaved = false;
        window.WindowStyle = _style;
        window.WindowState = WindowState.Normal;
        // Put the normal bounds back centered on the monitor before maximizing, or "restore" would later mean fullscreen-sized.
        var hwnd = new WindowInteropHelper(window).Handle;
        var (mx, my, mw, mh) = MonitorWorkArea(hwnd);
        if (mw > 0 && mh > 0 && HwndSource.FromHwnd(hwnd)?.CompositionTarget is { } target)
        {
            var tl = target.TransformFromDevice.Transform(new Point(mx, my));
            var br = target.TransformFromDevice.Transform(new Point(mx + mw, my + mh));
            var work = new MiniGeometry.Box(tl.X, tl.Y, br.X - tl.X, br.Y - tl.Y);
            var fit = Lumina.Windows.WindowFit.Fit(new MiniGeometry.Box(_bounds.Left, _bounds.Top, _bounds.Width, _bounds.Height), work, center: centerOnExit);
            window.Left = fit.Left;
            window.Top = fit.Top;
            window.Width = fit.Width;
            window.Height = fit.Height;
        }
        else
        {
            window.Left = _bounds.Left;
            window.Top = _bounds.Top;
            window.Width = _bounds.Width;
            window.Height = _bounds.Height;
        }
        if (_state == WindowState.Maximized) window.WindowState = WindowState.Maximized;
        Changed?.Invoke();
    }
}
