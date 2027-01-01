using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Lumina.Player;

/// <summary>Plain child HWND that mpv renders into (its wid). No WinForms involved.</summary>
public sealed class MpvHost : HwndHost
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr CreateWindowEx(int exStyle, string cls, string name, int style,
        int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
    [DllImport("user32.dll")] static extern bool DestroyWindow(IntPtr hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern ushort RegisterClassEx(ref WndClassEx wc);
    [DllImport("user32.dll")] static extern IntPtr DefWindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string? name);
    [DllImport("gdi32.dll")] static extern IntPtr CreateSolidBrush(int color);

    const int WS_CHILD = 0x40000000, WS_VISIBLE = 0x10000000, WS_CLIPCHILDREN = 0x02000000;

    delegate IntPtr HostWndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
    static int _eraseColorRef = 0x1B1513;   // #13151B shipped dark page, as COLORREF 0x00BBGGRR
    static readonly HostWndProc HostProc = (h, m, w, l) =>
    {
        // Match the stock "static" class (without SS_NOTIFY): return HTTRANSPARENT so Windows/WPF
        // passes all mouse input through the HwndHost to Stage / MouseForwarder (OSD clicks & hover).
        if (m == WM_NCHITTEST) return HTTRANSPARENT;
        if (m == 0x0014)   // WM_ERASEBKGND: paint the exact theme page colour, nothing else
        {
            GetClientRect(h, out var rect);
            var brush = CreateSolidBrush(_eraseColorRef);
            FillRect(w, ref rect, brush);
            DeleteObject(brush);
            return new IntPtr(1);
        }
        return DefWindowProc(h, m, w, l);
    };
    [StructLayout(LayoutKind.Sequential)] struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr hwnd, out Rect rect);
    [DllImport("user32.dll")] static extern int FillRect(IntPtr dc, ref Rect rect, IntPtr brush);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
    static bool _classTried;
    static bool _classReady;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct WndClassEx
    {
        public uint Size, Style;
        public IntPtr WndProc;
        public int ClsExtra, WndExtra;
        public IntPtr Instance, Icon, Cursor, Background;
        public string? MenuName, ClassName;
        public IntPtr IconSm;
    }

    /// <summary>
    /// The stock "static" class erases white, which flashed for a frame before mpv painted its
    /// first picture. Our own class erases with the exact theme page background (dark blue-grey
    /// #13151B in the shipped dark theme, not pure black), so the gap between creating the hwnd
    /// and the first frame is the same colour as the page it replaced. The brush follows theme
    /// changes: each new host re-points the class background before its window is created.
    /// </summary>
    static string HostClass(System.Windows.Media.Color bg)
    {
        _eraseColorRef = bg.R | (bg.G << 8) | (bg.B << 16);   // COLORREF is 0x00BBGGRR
        if (!_classTried)
        {
            _classTried = true;
            var brush = CreateSolidBrush(_eraseColorRef);
            var wc = new WndClassEx
            {
                Size = (uint)Marshal.SizeOf<WndClassEx>(),
                WndProc = Marshal.GetFunctionPointerForDelegate(HostProc),
                Instance = GetModuleHandle(null),
                Background = brush,
                ClassName = "NovaMediaMpvHost",
            };
            _classReady = RegisterClassEx(ref wc) != 0;
        }
        return _classReady ? "NovaMediaMpvHost" : "static";
    }


    public IntPtr Hwnd { get; private set; }

    // ---- let the pointer through mpv's own window ----
    // mpv puts its picture in a window of its own inside ours. Mouse input already passes through it (it is disabled), but touch and pen input is aimed at
    // whatever window is under the finger, so a tap or drag on the video never reached Lumina. Answering "transparent" to the hit test hands it on to us.
    delegate IntPtr HitTestProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
    delegate bool EnumProc(IntPtr hwnd, IntPtr lParam);
    [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr parent, EnumProc proc, IntPtr lParam);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);
    [DllImport("user32.dll")] static extern IntPtr CallWindowProc(IntPtr previous, IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("gdi32.dll")] static extern IntPtr GetStockObject(int fnObject);
    const int GWLP_WNDPROC = -4;
    const uint WM_NCHITTEST = 0x0084;
    const uint WM_ERASEBKGND = 0x0014;
    const int BLACK_BRUSH = 4;
    static readonly IntPtr HTTRANSPARENT = new(-1);
    static readonly IntPtr BlackBrush = GetStockObject(BLACK_BRUSH);

    readonly Dictionary<IntPtr, (IntPtr Previous, HitTestProc Keep)> _subclassed = new();
    HitTestProc? _selfProc;
    IntPtr _selfPrev;

    /// <summary>Call after mpv has been given this window; mpv creates its own window a moment later, so this looks for a couple of seconds.</summary>
    public void PassInputThrough()
    {
        int tries = 0;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        timer.Tick += (_, _) =>
        {
            if (Hwnd == IntPtr.Zero) { timer.Stop(); return; }
            EnumChildWindows(Hwnd, (child, _) =>
            {
                if (!_subclassed.ContainsKey(child))
                {
                    IntPtr previous = IntPtr.Zero;
                    HitTestProc proc = (h, msg, w, l) =>
                    {
                        if (msg == WM_NCHITTEST) return HTTRANSPARENT;
                        if (msg == WM_ERASEBKGND)
                        {
                            if (GetClientRect(h, out var rc)) FillRect(w, ref rc, BlackBrush);
                            return new IntPtr(1);
                        }
                        return CallWindowProc(previous, h, msg, w, l);
                    };
                    previous = SetWindowLongPtr(child, GWLP_WNDPROC, Marshal.GetFunctionPointerForDelegate(proc));
                    _subclassed[child] = (previous, proc);
                }
                return true;
            }, IntPtr.Zero);
            if (_subclassed.Count > 0 || ++tries > 40) timer.Stop();
        };
        timer.Start();
    }

    protected override HandleRef BuildWindowCore(HandleRef parent)
    {
        Hwnd = CreateWindowEx(0, HostClass(Lumina.Themes.ThemeManager.CurrentBackground), "", WS_CHILD | WS_VISIBLE | WS_CLIPCHILDREN,
            0, 0, 16, 16, parent.Handle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        // Paint black on WM_ERASEBKGND so Windows never flashes a white child HWND before mpv renders its first frame.
        _selfProc = (h, msg, w, l) =>
        {
            if (msg == WM_ERASEBKGND)
            {
                if (GetClientRect(h, out var rc)) FillRect(w, ref rc, BlackBrush);
                return new IntPtr(1);
            }
            return CallWindowProc(_selfPrev, h, msg, w, l);
        };
        _selfPrev = SetWindowLongPtr(Hwnd, GWLP_WNDPROC, Marshal.GetFunctionPointerForDelegate(_selfProc));
        return new HandleRef(this, Hwnd);
    }

    protected override void DestroyWindowCore(HandleRef hwnd) => DestroyWindow(hwnd.Handle);
}
