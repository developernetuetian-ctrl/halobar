using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Halobar;

/// <summary>The main dock plus, when "Show taskbar on: Every monitor" is chosen, a lighter dock (start button, apps, clock and date) on each other monitor.</summary>
internal static class DockManager
{
    private static readonly List<DockWindow> secondary = new();
    private static DispatcherTimer? debounce;

    public static void Start()
    {
        Sync();
        SystemEvents.DisplaySettingsChanged += (_, _) => Application.Current?.Dispatcher.BeginInvoke(new Action(OnDisplayChanged));
    }

    /// <summary>Monitors were plugged in or out, or their layout or resolution changed: wait for it to settle, then place every dock again.</summary>
    private static void OnDisplayChanged()
    {
        debounce?.Stop();
        debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };
        debounce.Tick += (_, _) => { debounce!.Stop(); ApplyAll(); };
        debounce.Start();
    }

    /// <summary>Settings changed: refresh the main dock, add or remove the other monitors' docks, and refresh those too.</summary>
    public static void ApplyAll()
    {
        AppState.Dock?.ApplySettings();
        Sync();
        foreach (var d in secondary.ToList()) d.ApplySettings();
    }

    public static void Sync()
    {
        var want = AppState.S.AllMonitors ? System.Windows.Forms.Screen.AllScreens.Where(s => !s.Primary).ToList() : new List<System.Windows.Forms.Screen>();
        foreach (var d in secondary.Where(d => !want.Any(s => s.DeviceName == d.MonitorName)).ToList()) { secondary.Remove(d); d.Close(); }
        foreach (var s in want)
            if (!secondary.Any(d => d.MonitorName == s.DeviceName)) { var d = new DockWindow(s); secondary.Add(d); d.Show(); }
    }

    public static void CloseSecondary()
    {
        foreach (var d in secondary.ToList()) d.Close();
        secondary.Clear();
    }
}
