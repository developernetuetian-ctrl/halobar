using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace Halobar;

/// <summary>Hides the Windows taskbar while Halobar runs and always puts it back.</summary>
internal static class TaskbarHider
{
    private static bool hidden;
    private static int originalState = Native.ABS_ALWAYSONTOP;

    private static List<IntPtr> cachedWins = new(); private static DateTime cachedAt = DateTime.MinValue;

    /// <summary>The taskbar windows, looked up again only every couple of seconds (the 50 ms guard calls Hide constantly).</summary>
    private static List<IntPtr> TrayWindowsCached()
    {
        if (DateTime.Now - cachedAt > TimeSpan.FromSeconds(3) || cachedWins.Count == 0 || cachedWins.Any(h => !Native.IsWindow(h)))
        { cachedWins = TrayWindows(); cachedAt = DateTime.Now; }
        return cachedWins;
    }

    private static List<IntPtr> TrayWindows()
    {
        var list = new List<IntPtr>();
        var main = Native.FindWindow("Shell_TrayWnd", null);
        if (main != IntPtr.Zero) list.Add(main);
        IntPtr h = IntPtr.Zero;
        while ((h = Native.FindWindowEx(IntPtr.Zero, h, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero) list.Add(h);
        return list;
    }

    private static Native.APPBARDATA Data(IntPtr hwnd) =>
        new() { cbSize = Marshal.SizeOf<Native.APPBARDATA>(), hWnd = hwnd };

    public static void Hide()
    {
        var wins = TrayWindowsCached();
        if (wins.Count == 0) return;
        if (!hidden)
        {
            var d = Data(wins[0]);
            originalState = (int)(uint)Native.SHAppBarMessage(Native.ABM_GETSTATE, ref d);
            d.lParam = (IntPtr)(originalState | Native.ABS_AUTOHIDE);     // frees the reserved work area
            Native.SHAppBarMessage(Native.ABM_SETSTATE, ref d);
            hidden = true;
        }
        foreach (var w in wins) if (Native.IsWindowVisible(w)) Native.ShowWindow(w, 0);   // SW_HIDE
    }

    /// <summary>Show the taskbar again. force=true is used by --restore-taskbar after a crash.</summary>
    public static void Restore(bool force = false)
    {
        if (!hidden && !force) return;
        var wins = TrayWindows();
        if (wins.Count > 0)
        {
            var d = Data(wins[0]);
            d.lParam = (IntPtr)(force ? Native.ABS_ALWAYSONTOP : originalState);
            Native.SHAppBarMessage(Native.ABM_SETSTATE, ref d);
        }
        foreach (var w in wins) Native.ShowWindow(w, 5);                   // SW_SHOW
        hidden = false;
    }
}

/// <summary>Loads crisp shell icons (exe, lnk, folder, file) through IShellItemImageFactory.</summary>
internal static class IconHelper
{
    [StructLayout(LayoutKind.Sequential)] private struct SIZE { public int cx, cy; }

    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig] int GetImage(SIZE size, int flags, out IntPtr phbm);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemFromParsingName(string path, IntPtr pbc, ref Guid riid, out IShellItemImageFactory ppv);

    private static readonly Dictionary<string, ImageSource?> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static ImageSource? Get(string path)
    {
        if (Cache.TryGetValue(path, out var hit)) return hit;
        ImageSource? img = null;
        try { img = Load(path); } catch { }
        Cache[path] = img;
        return img;
    }

    private static ImageSource? Load(string path)
    {
        var target = ResolveAppsFolder(path);
        var iid = typeof(IShellItemImageFactory).GUID;
        if (SHCreateItemFromParsingName(target, IntPtr.Zero, ref iid, out var factory) != 0)
        {
            if (target == path || SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out factory) != 0) return null;
        }
        if (factory.GetImage(new SIZE { cx = 128, cy = 128 }, 0x4 /* ICONONLY */, out var hbm) != 0 || hbm == IntPtr.Zero) return null;
        try
        {
            var src = Imaging.CreateBitmapSourceFromHBitmap(hbm, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            src.Freeze();
            return src;
        }
        finally { Native.DeleteObject(hbm); }
    }

    /// <summary>Resolves a WindowsApps exe path (even from an older auto-updated version) to its stable shell:AppsFolder AUMID so the official Microsoft/MSIX icon and launch target are used.</summary>
    public static string ResolveAppsFolder(string path)
    {
        if (string.IsNullOrEmpty(path) || path.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)) return path;
        const string marker = "\\WindowsApps\\";
        int idx = path.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return path;
        try
        {
            string appsRoot = path[..(idx + marker.Length - 1)];
            string rest = path[(idx + marker.Length)..];
            int slash = rest.IndexOf('\\');
            if (slash <= 0) return path;
            string pkgFolder = rest[..slash];
            string exeName = System.IO.Path.GetFileName(path);
            int u1 = pkgFolder.IndexOf('_');
            int u2 = pkgFolder.LastIndexOf("__", StringComparison.Ordinal);
            if (u1 <= 0 || u2 <= u1) return path;
            string pkgName = pkgFolder[..u1];
            string pubId = pkgFolder[(u2 + 2)..];

            foreach (var dir in System.IO.Directory.EnumerateDirectories(appsRoot, $"{pkgName}_*__{pubId}").OrderByDescending(d => d, StringComparer.OrdinalIgnoreCase))
            {
                string manifest = System.IO.Path.Combine(dir, "AppxManifest.xml");
                if (!System.IO.File.Exists(manifest)) continue;
                var doc = System.Xml.Linq.XDocument.Load(manifest);
                var apps = doc.Descendants().Where(e => e.Name.LocalName == "Application").ToList();
                var match = apps.FirstOrDefault(a => string.Equals((string?)a.Attribute("Executable"), exeName, StringComparison.OrdinalIgnoreCase))
                         ?? apps.FirstOrDefault();
                string? appId = (string?)match?.Attribute("Id");
                if (!string.IsNullOrEmpty(appId)) return $"shell:AppsFolder\\{pkgName}_{pubId}!{appId}";
            }
        }
        catch { }
        return path;
    }

    /// <summary>Path used to match running windows: shortcut target for .lnk, otherwise the path itself.</summary>
    /// <summary>Normalized display name of a pinned item ("Outlook (new).lnk" becomes "outlook").</summary>
    public static string NameKey(string path)
    {
        var n = System.IO.Path.GetFileNameWithoutExtension(path).ToLowerInvariant();
        int i = n.IndexOf('('); if (i > 0) n = n[..i];
        n = n.Replace("- shortcut", "").Trim();
        if (n.StartsWith("microsoft ")) n = n["microsoft ".Length..];
        return n.Trim();
    }

    private static readonly Dictionary<string, string> MatchCache = new(StringComparer.OrdinalIgnoreCase);

    public static string ResolveMatch(string path)
    {
        if (!path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) return path;
        if (MatchCache.TryGetValue(path, out var hit)) return hit;
        string result = path;
        try
        {
            dynamic sh = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
            string target = sh.CreateShortcut(path).TargetPath;
            if (!string.IsNullOrEmpty(target)) result = target;
        }
        catch { }
        MatchCache[path] = result;
        return result;
    }
}

/// <summary>The icon embedded in Halobar.exe (see halobar.ico), for the tray and windows.</summary>
internal static class AppIcon
{
    private static System.Drawing.Icon? icon;

    public static System.Drawing.Icon? Get()
    {
        if (icon != null) return icon;
        try { icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!); } catch { }
        return icon;
    }

    public static ImageSource? Wpf()
    {
        var i = Get();
        if (i == null) return null;
        var src = Imaging.CreateBitmapSourceFromHIcon(i.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
        src.Freeze();
        return src;
    }
}

internal static class AutoStart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static bool IsEnabled
    {
        get { using var k = Registry.CurrentUser.OpenSubKey(RunKey); return k?.GetValue("Halobar") != null; }
    }

    public static void Set(bool on)
    {
        using var k = Registry.CurrentUser.OpenSubKey(RunKey, true);
        if (k == null) return;
        if (on) k.SetValue("Halobar", $"\"{Environment.ProcessPath}\"");
        else k.DeleteValue("Halobar", false);
    }
}
