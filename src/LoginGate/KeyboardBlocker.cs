using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace DesignerLockdown.LoginGate;

/// <summary>
/// While the lock is showing, swallows the keyboard shortcuts a user could use to escape it: the Windows
/// key (Win+Tab / Win+Ctrl+D new virtual desktop / Win+D / Start), Alt+Tab, Alt+F4, Alt+Esc and Ctrl+Esc.
/// A low-level keyboard hook (WH_KEYBOARD_LL) sees these before the shell does. (Ctrl+Alt+Del is the OS
/// secure-attention sequence and cannot be hooked - but it only shows the secure screen, it doesn't unlock.)
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class KeyboardBlocker : IDisposable
{
    private const int WH_KEYBOARD_LL = 13;
    private const int WM_KEYDOWN = 0x0100, WM_SYSKEYDOWN = 0x0104;
    private const int VK_LWIN = 0x5B, VK_RWIN = 0x5C, VK_TAB = 0x09, VK_ESCAPE = 0x1B, VK_F4 = 0x73;
    private const int VK_CONTROL = 0x11, VK_MENU = 0x12, VK_SHIFT = 0x10;
    private const int VK_T = 0x54, VK_H = 0x48, VK_O = 0x4F;   // the T+H+O emergency kill-switch chord

    private readonly LowLevelKeyboardProc _proc;   // kept alive so the GC can't collect the delegate
    private IntPtr _hook = IntPtr.Zero;
    private bool _chordFired;

    /// <summary>Raised when the T + H + O keys are held together — the owner's emergency escape hatch.</summary>
    public event Action? EmergencyChord;

    public KeyboardBlocker() => _proc = HookCallback;

    public void Install()
    {
        if (_hook != IntPtr.Zero) return;
        try
        {
            using ProcessModule mod = Process.GetCurrentProcess().MainModule!;
            _hook = SetWindowsHookEx(WH_KEYBOARD_LL, _proc, GetModuleHandle(mod.ModuleName), 0);
        }
        catch { /* best effort */ }
    }

    private static bool Down(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            // Emergency kill-switch: T + H + O held together. Fires once per press; re-arms when released.
            bool chord = Down(VK_T) && Down(VK_H) && Down(VK_O);
            if (chord && !_chordFired) { _chordFired = true; try { EmergencyChord?.Invoke(); } catch { } }
            else if (!chord) _chordFired = false;
        }

        if (nCode >= 0 && (wParam == WM_KEYDOWN || wParam == WM_SYSKEYDOWN))
        {
            int vk = Marshal.ReadInt32(lParam);
            bool alt = (GetAsyncKeyState(VK_MENU) & 0x8000) != 0;
            bool ctrl = (GetAsyncKeyState(VK_CONTROL) & 0x8000) != 0;

            bool shift = (GetAsyncKeyState(VK_SHIFT) & 0x8000) != 0;

            bool block =
                vk == VK_LWIN || vk == VK_RWIN ||                          // any Win-key combo (Task View, new desktop, Start)
                (alt && (vk == VK_TAB || vk == VK_F4 || vk == VK_ESCAPE)) || // Alt+Tab / Alt+F4 / Alt+Esc
                (ctrl && vk == VK_ESCAPE) ||                               // Ctrl+Esc (Start)
                (ctrl && shift && vk == VK_ESCAPE);                        // Ctrl+Shift+Esc (Task Manager)

            if (block) return (IntPtr)1;   // swallow the key
        }
        return CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    public void Dispose()
    {
        if (_hook != IntPtr.Zero) { UnhookWindowsHookEx(_hook); _hook = IntPtr.Zero; }
    }

    private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool UnhookWindowsHookEx(IntPtr hhk);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vKey);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string name);
}
