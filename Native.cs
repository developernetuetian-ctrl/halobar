using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace Halobar;

/// <summary>Thin Win32 surface used by the dock.</summary>
internal static class Native
{
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] public struct SIZE { public int cx, cy; }

    [StructLayout(LayoutKind.Sequential)]
    public struct APPBARDATA
    {
        public int cbSize; public IntPtr hWnd; public uint uCallbackMessage; public uint uEdge; public RECT rc; public IntPtr lParam;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MEMORYSTATUSEX
    {
        public uint dwLength, dwMemoryLoad;
        public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct SHQUERYRBINFO { public int cbSize; public long i64Size; public long i64NumItems; }

    public delegate bool EnumProc(IntPtr h, IntPtr l);

    public const uint ABM_NEW = 0, ABM_REMOVE = 1, ABM_QUERYPOS = 2, ABM_SETPOS = 3, ABM_GETSTATE = 4, ABM_SETSTATE = 10;
    public const uint ABE_TOP = 1, ABE_BOTTOM = 3;
    public const int ABS_AUTOHIDE = 1, ABS_ALWAYSONTOP = 2;
    public const int GWL_EXSTYLE = -20;
    public const int GWL_STYLE = -16;
    public const int WS_THICKFRAME = 0x00040000;
    public const int WS_EX_TOPMOST = 0x00000008, WS_EX_TOOLWINDOW = 0x80, WS_EX_APPWINDOW = 0x40000, WS_EX_NOACTIVATE = 0x08000000;
    public const uint WM_CLOSE = 0x10, WM_WINDOWPOSCHANGING = 0x0046, WM_NCHITTEST = 0x0084;
    public static readonly IntPtr HTTRANSPARENT = new(-1);
    public const int ABN_POSCHANGED = 0x0000001, ABN_FULLSCREENAPP = 0x0000002;
    public static readonly IntPtr HWND_TOPMOST = new(-1);
    public const uint SWP_NOSIZE = 0x0001, SWP_NOMOVE = 0x0002, SWP_NOZORDER = 0x0004, SWP_NOACTIVATE = 0x0010, SWP_SHOWWINDOW = 0x0040;
    public const uint GW_HWNDPREV = 3;

    [StructLayout(LayoutKind.Sequential)]
    public struct WINDOWPOS { public IntPtr hwnd, hwndInsertAfter; public int x, y, cx, cy; public uint flags; }

    [DllImport("shell32.dll")] public static extern UIntPtr SHAppBarMessage(uint msg, ref APPBARDATA d);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(string? cls, string? name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string? cls, string? name);
    [DllImport("user32.dll", SetLastError = true)] public static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] public static extern bool ShowWindowAsync(IntPtr h, int cmd);
    [DllImport("user32.dll")] public static extern void SwitchToThisWindow(IntPtr h, bool fAltTab);
    [DllImport("user32.dll")] public static extern bool BringWindowToTop(IntPtr h);
    [DllImport("user32.dll")] public static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);
    [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc cb, IntPtr l);
    [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr parent, EnumProc cb, IntPtr l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, StringBuilder sb, int max);
    [DllImport("user32.dll")] public static extern int GetWindowTextLength(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr h, StringBuilder sb, int max);
    [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr h, int i);
    [DllImport("user32.dll")] public static extern int SetWindowLong(IntPtr h, int i, int v);
    [DllImport("user32.dll")] public static extern IntPtr GetWindow(IntPtr h, uint cmd);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] public static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
    [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern uint RegisterWindowMessage(string s);
    [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int val, int size);
    [DllImport("shell32.dll")] public static extern int SHQueryUserNotificationState(out int state);
    [DllImport("kernel32.dll")] public static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
    [DllImport("kernel32.dll")] public static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX m);
    [DllImport("kernel32.dll")] public static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] public static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder sb, ref int size);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] public static extern int SHEmptyRecycleBin(IntPtr hwnd, string? root, uint flags);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] public static extern int SHQueryRecycleBin(string? root, ref SHQUERYRBINFO info);
    [DllImport("gdi32.dll")] public static extern bool DeleteObject(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr SendMessageTimeout(IntPtr h, uint msg, IntPtr w, string l, uint flags, uint timeout, out IntPtr result);
    [DllImport("user32.dll")] public static extern bool AllowSetForegroundWindow(int processId);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool IsZoomed(IntPtr h);
    public delegate void WinEventProc(IntPtr hook, uint evt, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);
    [DllImport("user32.dll")] public static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, WinEventProc proc, uint pid, uint thread, uint flags);
    [DllImport("user32.dll")] public static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int vk);
    [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr h, int attr, out RECT val, int size);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);

    // ---- virtual keys -------------------------------------------------------------------------
    public static void Key(byte vk) { keybd_event(vk, 0, 0, UIntPtr.Zero); keybd_event(vk, 0, 2, UIntPtr.Zero); }
    public static void Chord(byte mod, byte vk)
    {
        keybd_event(mod, 0, 0, UIntPtr.Zero); keybd_event(vk, 0, 0, UIntPtr.Zero);
        keybd_event(vk, 0, 2, UIntPtr.Zero); keybd_event(mod, 0, 2, UIntPtr.Zero);
    }
    public const byte VK_LWIN = 0x5B, VK_D = 0x44, VK_MUTE = 0xAD, VK_VOL_DOWN = 0xAE, VK_VOL_UP = 0xAF;

    /// <summary>Restores a minimized window and brings it to the foreground, working around foreground-lock and custom-chrome quirks. Returns false if blocked by UIPI (elevated window).</summary>
    public static bool FocusWindow(IntPtr h)
    {
        if (h == IntPtr.Zero || !IsWindow(h)) return true;
        AllowSetForegroundWindow(-1);
        if (IsIconic(h))
        {
            SwitchToThisWindow(h, true);
            if (IsIconic(h))
            {
                bool ok = ShowWindow(h, 9);
                int err = Marshal.GetLastWin32Error();
                if (!ok && err == 5 && IsIconic(h)) return false;       // ERROR_ACCESS_DENIED: target is elevated (Administrator)
            }
            if (IsIconic(h)) ShowWindowAsync(h, 9);
            if (IsIconic(h)) return false;
        }
        uint fgThread = GetWindowThreadProcessId(GetForegroundWindow(), out _);
        uint curThread = GetCurrentThreadId();
        bool attached = fgThread != 0 && fgThread != curThread && AttachThreadInput(curThread, fgThread, true);
        try
        {
            BringWindowToTop(h);
            if (!SetForegroundWindow(h)) SwitchToThisWindow(h, true);
        }
        finally
        {
            if (attached) AttachThreadInput(curThread, fgThread, false);
        }
        return true;
    }

    public static bool IsElevated()
    {
        try
        {
            using var id = System.Security.Principal.WindowsIdentity.GetCurrent();
            return new System.Security.Principal.WindowsPrincipal(id).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
        }
        catch { return false; }
    }

    // ---- window enumeration ------------------------------------------------------------------
    public sealed record AppWindow(IntPtr Handle, string Title, string ExePath, string Info);

    // ---- AppUserModelID of a window (identifies Store apps even when minimized) -------------------
    [StructLayout(LayoutKind.Sequential)] private struct PROPERTYKEY { public Guid fmtid; public uint pid; }
    [StructLayout(LayoutKind.Explicit, Size = 24)] private struct PROPVARIANT { [FieldOffset(0)] public ushort vt; [FieldOffset(8)] public IntPtr p; }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PROPERTYKEY key);
        [PreserveSig] int GetValue(ref PROPERTYKEY key, out PROPVARIANT value);
        [PreserveSig] int SetValue(ref PROPERTYKEY key, ref PROPVARIANT value);
        [PreserveSig] int Commit();
    }

    [DllImport("shell32.dll")] private static extern int SHGetPropertyStoreForWindow(IntPtr hwnd, ref Guid riid, out IPropertyStore store);
    [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PROPVARIANT pv);

    public static string AumidOf(IntPtr hwnd)
    {
        try
        {
            var iid = typeof(IPropertyStore).GUID;
            if (SHGetPropertyStoreForWindow(hwnd, ref iid, out var store) != 0 || store == null) return "";
            var key = new PROPERTYKEY { fmtid = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), pid = 5 };
            if (store.GetValue(ref key, out var pv) != 0) return "";
            string s = pv.vt == 31 && pv.p != IntPtr.Zero ? Marshal.PtrToStringUni(pv.p) ?? "" : "";
            PropVariantClear(ref pv);
            Marshal.ReleaseComObject(store);
            return s;
        }
        catch { return ""; }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetPackageFullName(IntPtr hProcess, ref int len, StringBuilder name);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetApplicationUserModelId(IntPtr hProcess, ref uint len, StringBuilder aumid);

    private static string ProcessAumid(uint pid)
    {
        var h = OpenProcess(0x1000, false, pid);
        if (h == IntPtr.Zero) return "";
        try
        {
            uint len = 256; var sb = new StringBuilder((int)len);
            return GetApplicationUserModelId(h, ref len, sb) == 0 ? sb.ToString() : "";
        }
        finally { CloseHandle(h); }
    }

    private static readonly Dictionary<uint, string> InfoCache = new();

    /// <summary>Lower-case "exe name | package name" used for fuzzy matching Store apps such as new Outlook.</summary>
    public static string InfoOf(uint pid, string exe)
    {
        if (InfoCache.TryGetValue(pid, out var hit)) return hit;
        var info = System.IO.Path.GetFileNameWithoutExtension(exe).ToLowerInvariant();
        var h = OpenProcess(0x1000, false, pid);
        if (h != IntPtr.Zero)
        {
            int len = 256; var sb = new StringBuilder(len);
            if (GetPackageFullName(h, ref len, sb) == 0) info += "|" + sb.ToString().ToLowerInvariant();
            CloseHandle(h);
        }
        if (InfoCache.Count > 512) InfoCache.Clear();
        InfoCache[pid] = info;
        return info;
    }

    private static readonly Dictionary<uint, string> ExeCache = new();

    public static string ExeOf(uint pid)
    {
        if (ExeCache.TryGetValue(pid, out var cached)) return cached;
        string result = "";
        var h = OpenProcess(0x1000, false, pid);
        if (h != IntPtr.Zero)
        {
            var sb = new StringBuilder(1024); int len = sb.Capacity;
            if (QueryFullProcessImageName(h, 0, sb, ref len)) result = sb.ToString();
            CloseHandle(h);
        }
        if (ExeCache.Count > 512) ExeCache.Clear();
        ExeCache[pid] = result;
        return result;
    }

    public static List<AppWindow> GetAppWindows()
    {
        var list = new List<AppWindow>();
        uint self = (uint)Environment.ProcessId;
        EnumWindows((h, _) =>
        {
            try { return Visit(h); } catch { return true; }   // an exception must never cross the native callback

            bool Visit(IntPtr h)
            {
            if (!IsWindowVisible(h)) return true;
            int ex = GetWindowLong(h, GWL_EXSTYLE);
            bool appWin = (ex & WS_EX_APPWINDOW) != 0;
            if ((ex & WS_EX_TOOLWINDOW) != 0 && !appWin) return true;
            if (GetWindow(h, 4) != IntPtr.Zero && !appWin) return true;          // owned window
            // Windows hides ghost frames with "cloaking", but it also cloaks MINIMIZED Store apps (new Outlook,
            // Mail, Calculator). Keep minimized ones, otherwise the dock forgets them and launches another copy.
            if (DwmGetWindowAttribute(h, 14, out int cloaked, 4) == 0 && cloaked != 0 && !IsIconic(h)) return true;
            if (!IsIconic(h) && GetWindowRect(h, out var rect) && (rect.Right - rect.Left <= 0 || rect.Bottom - rect.Top <= 0)) return true;
            int len = GetWindowTextLength(h);
            if (len == 0) return true;
            var cls = new StringBuilder(128); GetClassName(h, cls, 128);
            var c = cls.ToString();
            if (c is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return true;
            GetWindowThreadProcessId(h, out uint pid);
            if (pid == self) return true;
            var exe = ExeOf(pid);
            if (exe.Length == 0) return true;
            // Store apps (Calculator, Mail, ...) live inside an ApplicationFrameHost window; the real app owns a child window.
            string aumid = "";
            if (exe.EndsWith("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase))
            {
                aumid = AumidOf(h);
                uint hostPid = pid;
                EnumChildWindows(h, (c, __) =>
                {
                    GetWindowThreadProcessId(c, out uint cp);
                    if (cp == hostPid || cp == 0) return true;
                    var e2 = ExeOf(cp);
                    if (e2.Length == 0) return true;
                    exe = e2; pid = cp;
                    return false;
                }, IntPtr.Zero);
            }
            var t = new StringBuilder(len + 1); GetWindowText(h, t, t.Capacity);
            var info = InfoOf(pid, exe);
            if (aumid.Length == 0 && exe.Contains("\\WindowsApps\\", StringComparison.OrdinalIgnoreCase))
                aumid = ProcessAumid(pid);
            if (aumid.Length > 0)
            {
                // Store / MSIX app: identify it by its AppUserModelID (stable across updates, launchable, official package icon).
                info += "|" + aumid.ToLowerInvariant();
                exe = "shell:AppsFolder\\" + aumid;
            }
            list.Add(new AppWindow(h, t.ToString(), exe, info));
            return true;
            }
        }, IntPtr.Zero);
        return list;
    }
}

