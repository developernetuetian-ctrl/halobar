using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace Halobar;

/// <summary>
/// "This app wants you": the same signal the Windows taskbar uses to flash a button. Apps call FlashWindowEx (Outlook on new mail,
/// Teams on a message, a chat app on a ping...) and Windows tells every window that registered as a shell hook. This is purely
/// event driven: no polling, no file or registry reads, no queries. Halobar only does work when an app actually raises the flag.
/// </summary>
internal static class Attention
{
    [DllImport("user32.dll")] private static extern bool RegisterShellHookWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool DeregisterShellHookWindow(IntPtr hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterWindowMessage(string s);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);

    private const int HSHELL_WINDOWDESTROYED = 2, HSHELL_REDRAW = 6, HSHELL_WINDOWACTIVATED = 4, HSHELL_HIGHBIT = 0x8000;
    private const int HSHELL_FLASH = HSHELL_REDRAW | HSHELL_HIGHBIT, HSHELL_RUDEAPPACTIVATED = HSHELL_WINDOWACTIVATED | HSHELL_HIGHBIT;

    private static readonly HashSet<IntPtr> flashing = new();
    private static uint shellMsg;
    private static IntPtr host;

    /// <summary>Raised (on the UI thread) when the set of flashing windows changes.</summary>
    public static event Action? Changed;

    public static bool IsFlashing(IntPtr hwnd) => flashing.Contains(hwnd);
    public static bool Any => flashing.Count > 0;

    /// <summary>Executable paths (lower case) of the windows that are flashing now; resolved only when the set changes.</summary>
    public static List<string> FlashingExes() =>
        flashing.Select(h => { GetWindowThreadProcessId(h, out uint pid); return pid == 0 ? "" : Native.ExeOf(pid).ToLowerInvariant(); })
                .Where(p => p.Length > 0).Distinct().ToList();

    public static void Start(IntPtr hostWindow)
    {
        host = hostWindow;
        shellMsg = RegisterWindowMessage("SHELLHOOK");
        if (!RegisterShellHookWindow(host)) return;
        HwndSource.FromHwnd(host)?.AddHook(Hook);
    }

    public static void Stop()
    {
        if (host != IntPtr.Zero) { DeregisterShellHookWindow(host); host = IntPtr.Zero; }
        flashing.Clear();
    }

    private static IntPtr Hook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (shellMsg == 0 || msg != shellMsg) return IntPtr.Zero;
        int code = wParam.ToInt32();
        bool changed = false;
        switch (code)
        {
            case HSHELL_FLASH:                                          // the window asked for attention (it repeats on every blink; Add ignores repeats)
                GetWindowThreadProcessId(lParam, out uint pid);
                if (pid != Environment.ProcessId && lParam != Native.GetForegroundWindow()) changed = flashing.Add(lParam);
                break;
            // A blink alternates FLASH and plain REDRAW, so REDRAW does not mean "stopped". Like the taskbar, stay lit until the window is used.
            case HSHELL_WINDOWACTIVATED:                                // the user switched to it
            case HSHELL_RUDEAPPACTIVATED:
            case HSHELL_WINDOWDESTROYED:
                if (flashing.Count > 0) changed = flashing.Remove(lParam);
                if (changed == false && (code == HSHELL_WINDOWACTIVATED || code == HSHELL_RUDEAPPACTIVATED) && flashing.Count > 0)
                    changed = flashing.RemoveWhere(h => !Native.IsWindow(h)) > 0;
                break;
        }
        if (changed) Changed?.Invoke();
        return IntPtr.Zero;
    }
}
