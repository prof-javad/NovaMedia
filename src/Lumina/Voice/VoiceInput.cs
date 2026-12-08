using System.Diagnostics;
using System.Runtime.InteropServices;
using NAudio.Wave;

namespace Lumina.Voice;

/// <summary>Global Windows keyboard input synthesis (SendInput), Push-to-Talk low-level key hook, and microphone enumeration.</summary>
public static class VoiceInput
{
    public sealed record MicDevice(int Index, string Name);

    public static IReadOnlyList<MicDevice> GetMicrophones()
    {
        var list = new List<MicDevice>();
        try
        {
            int count = WaveInEvent.DeviceCount;
            for (int i = 0; i < count; i++)
            {
                var caps = WaveInEvent.GetCapabilities(i);
                list.Add(new MicDevice(i, caps.ProductName));
            }
        }
        catch { }
        return list;
    }

    /// <summary>Parses a Lumina/mpv key name (e.g. "SPACE", "Ctrl+b", "Shift+F5", "m") into a virtual-key code and modifiers.</summary>
    public static bool TryParseKey(string? keyName, out ushort vk, out bool ctrl, out bool shift, out bool alt)
    {
        vk = 0; ctrl = false; shift = false; alt = false;
        if (string.IsNullOrWhiteSpace(keyName)) return false;
        var k = keyName.Trim();
        while (true)
        {
            if (k.StartsWith("Ctrl+", StringComparison.OrdinalIgnoreCase)) { ctrl = true; k = k[5..]; }
            else if (k.StartsWith("Shift+", StringComparison.OrdinalIgnoreCase)) { shift = true; k = k[6..]; }
            else if (k.StartsWith("Alt+", StringComparison.OrdinalIgnoreCase)) { alt = true; k = k[4..]; }
            else break;
        }
        if (k.Length == 0) return false;

        vk = k.ToUpperInvariant() switch
        {
            "SPACE" => 0x20,
            "ENTER" or "RETURN" => 0x0D,
            "ESC" or "ESCAPE" => 0x1B,
            "TAB" => 0x09,
            "BS" or "BACKSPACE" => 0x08,
            "DEL" or "DELETE" => 0x2E,
            "INS" or "INSERT" => 0x2D,
            "HOME" => 0x24,
            "END" => 0x23,
            "PGUP" or "PAGEUP" => 0x21,
            "PGDWN" or "PAGEDOWN" => 0x22,
            "LEFT" => 0x25,
            "UP" => 0x26,
            "RIGHT" => 0x27,
            "DOWN" => 0x28,
            _ => 0
        };
        if (vk != 0) return true;
        if (k.Equals("SHARP", StringComparison.OrdinalIgnoreCase)) k = "#";

        if (k.Length >= 2 && (k[0] == 'F' || k[0] == 'f') && int.TryParse(k[1..], out int fn) && fn is >= 1 and <= 24)
        {
            vk = (ushort)(0x6F + fn);
            return true;
        }

        if (k.Length == 1)
        {
            char ch = k[0];
            if (ch is >= 'a' and <= 'z') { vk = (ushort)char.ToUpperInvariant(ch); return true; }
            if (ch is >= 'A' and <= 'Z') { vk = (ushort)ch; shift = true; return true; }
            if (ch is >= '0' and <= '9') { vk = (ushort)ch; return true; }
            short res = VkKeyScanW(ch);
            if (res != -1)
            {
                vk = (ushort)(res & 0xFF);
                if ((res & 0x100) != 0) shift = true;
                if ((res & 0x200) != 0) ctrl = true;
                if ((res & 0x400) != 0) alt = true;
                return vk != 0;
            }
        }
        return false;
    }

    /// <summary>Sends a key press and release globally to Windows using SendInput.</summary>
    public static bool SendKey(string keyName)
    {
        if (!TryParseKey(keyName, out var vk, out var ctrl, out var shift, out var alt)) return false;

        var inputs = new List<INPUT>(8);
        void Add(ushort key, bool up)
        {
            uint flags = up ? KEYEVENTF_KEYUP : 0u;
            if (IsExtendedKey(key)) flags |= KEYEVENTF_EXTENDEDKEY;
            inputs.Add(new INPUT
            {
                type = INPUT_KEYBOARD,
                U = new InputUnion
                {
                    ki = new KEYBDINPUT { wVk = key, wScan = (ushort)MapVirtualKeyW(key, 0), dwFlags = flags }
                }
            });
        }

        if (ctrl) Add(VK_CONTROL, false);
        if (shift) Add(VK_SHIFT, false);
        if (alt) Add(VK_MENU, false);
        Add(vk, false);
        Add(vk, true);
        if (alt) Add(VK_MENU, true);
        if (shift) Add(VK_SHIFT, true);
        if (ctrl) Add(VK_CONTROL, true);

        var arr = inputs.ToArray();
        return SendInput((uint)arr.Length, arr, Marshal.SizeOf<INPUT>()) > 0;
    }

    static bool IsExtendedKey(ushort vk) => vk is 0x21 or 0x22 or 0x23 or 0x24 or 0x25 or 0x26 or 0x27 or 0x28 or 0x2D or 0x2E;

    /// <summary>Lightweight global keyboard hook installed only while Push-to-Talk mode is active.</summary>
    public sealed class GlobalKeyHold : IDisposable
    {
        readonly ushort _vk;
        readonly bool _ctrl, _shift, _alt;
        readonly Action<bool> _onHoldChanged;
        readonly LowLevelKeyboardProc _proc;
        IntPtr _hook;
        bool _held;

        public GlobalKeyHold(string keyName, Action<bool> onHoldChanged)
        {
            if (!TryParseKey(keyName, out _vk, out _ctrl, out _shift, out _alt)) _vk = 0x56; // default V
            _onHoldChanged = onHoldChanged;
            _proc = HookCallback;
            using var curProcess = Process.GetCurrentProcess();
            using var curModule = curProcess.MainModule;
            _hook = SetWindowsHookExW(WH_KEYBOARD_LL, _proc, GetModuleHandleW(curModule?.ModuleName), 0);
        }

        IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                int msg = wParam.ToInt32();
                bool isDown = msg is WM_KEYDOWN or WM_SYSKEYDOWN;
                bool isUp = msg is WM_KEYUP or WM_SYSKEYUP;
                if (isDown || isUp)
                {
                    int vkCode = Marshal.ReadInt32(lParam);
                    if (vkCode == _vk)
                    {
                        if (isDown && !_held && ModifiersMatch())
                        {
                            _held = true;
                            _onHoldChanged(true);
                        }
                        else if (isUp && _held)
                        {
                            _held = false;
                            _onHoldChanged(false);
                        }
                    }
                }
            }
            return CallNextHookEx(_hook, nCode, wParam, lParam);
        }

        bool ModifiersMatch() =>
            (!_ctrl || (GetAsyncKeyState(VK_CONTROL) & 0x8000) != 0) &&
            (!_shift || (GetAsyncKeyState(VK_SHIFT) & 0x8000) != 0) &&
            (!_alt || (GetAsyncKeyState(VK_MENU) & 0x8000) != 0);

        public void Dispose()
        {
            if (_hook != IntPtr.Zero) { UnhookWindowsHookEx(_hook); _hook = IntPtr.Zero; }
            if (_held) { _held = false; _onHoldChanged(false); }
        }
    }

    const int WH_KEYBOARD_LL = 13;
    const int WM_KEYDOWN = 0x0100;
    const int WM_KEYUP = 0x0101;
    const int WM_SYSKEYDOWN = 0x0104;
    const int WM_SYSKEYUP = 0x0105;
    const uint INPUT_KEYBOARD = 1;
    const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
    const uint KEYEVENTF_KEYUP = 0x0002;
    const ushort VK_SHIFT = 0x10;
    const ushort VK_CONTROL = 0x11;
    const ushort VK_MENU = 0x12;

    delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    struct INPUT { public uint type; public InputUnion U; }

    [StructLayout(LayoutKind.Explicit)]
    struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
        [FieldOffset(0)] public HARDWAREINPUT hi;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }

    [StructLayout(LayoutKind.Sequential)]
    struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }

    [StructLayout(LayoutKind.Sequential)]
    struct HARDWAREINPUT { public uint uMsg; public ushort wParamL, wParamH; }

    [DllImport("user32.dll", SetLastError = true)]
    static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [DllImport("user32.dll")]
    static extern uint MapVirtualKeyW(uint uCode, uint uMapType);

    [DllImport("user32.dll")]
    static extern short VkKeyScanW(char ch);

    [DllImport("user32.dll")]
    static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll", SetLastError = true)]
    static extern IntPtr SetWindowsHookExW(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr GetModuleHandleW(string? lpModuleName);
}
