using System.Runtime.InteropServices;

// Windows acts on Alt+Tab and the Windows key before any app sees them. While the pointer is over
// the remote picture, a keyboard hook takes those keys and sends them to the other PC instead.
// "Keep shortcuts local" in the keyboard menu turns this off. Ctrl+Alt+Del stays on this PC.
sealed partial class Viewer
{
    delegate nint KeyHook(int code, nint message, nint data);
    [StructLayout(LayoutKind.Sequential)]
    struct HookKey { public uint Key, Scan, Flags, Time; public nuint Extra; }
    [DllImport("user32", EntryPoint = "SetWindowsHookExW")] static extern nint SetWindowsHookEx(int id, KeyHook hook, nint module, uint thread);
    [DllImport("user32")] static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32")] static extern nint CallNextHookEx(nint hook, int code, nint message, nint data);
    [DllImport("kernel32", EntryPoint = "GetModuleHandleW")] static extern nint GetModuleHandle(nint name);

    readonly HashSet<Keys> taken = [];
    KeyHook? systemHook;
    nint hookHandle;

    void SetupSystemKeys()
    {
        Shown += (_, _) => hookHandle = SetWindowsHookEx(13, systemHook = OnSystemKey, GetModuleHandle(0), 0);
        FormClosed += (_, _) => { if (hookHandle != 0) UnhookWindowsHookEx(hookHandle); hookHandle = 0; };
    }
    nint OnSystemKey(int code, nint message, nint data)
    {
        if (code >= 0)
        {
            var key = Marshal.PtrToStructure<HookKey>(data);
            bool down = (key.Flags & 0x80) == 0, injected = (key.Flags & 0x10) != 0;
            // Injected input is left alone so that two sessions on one PC cannot echo each other.
            if (!injected && (!down || Form.ActiveForm == this) &&
                TakeSystemKey((Keys)key.Key, down, (key.Flags & 0x20) != 0, ModifierKeys.HasFlag(Keys.Control))) return 1;
        }
        return CallNextHookEx(hookHandle, code, message, data);
    }
    internal bool TakeSystemKey(Keys key, bool down, bool alt, bool ctrl)
    {
        if (!down)
        {
            if (!taken.Remove(key)) return false;
            Send(3, (int)key); return true;
        }
        bool system = key is Keys.LWin or Keys.RWin || key == Keys.Tab && alt || key == Keys.Escape && (alt || ctrl);
        if (!system || !control || !keyboard || paused || privacy || mark != 0 || localShortcuts || !inside || MenuOpen) return false;
        taken.Add(key); Send(2, (int)key); return true;
    }
}
