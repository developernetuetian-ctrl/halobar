using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Halobar;

internal abstract class Widget
{
    protected static Settings S => AppState.S;
    protected static int Size => S.IconSize;

    public abstract FrameworkElement Build();
    public virtual void Tick() { }

    /// <summary>True for widgets that read the screen-time log; the dock only samples the foreground app while one of them is on the bar.</summary>
    public virtual bool UsesScreenTime => false;

    /// <summary>The tile the dock shows for this widget (set after Build).</summary>
    public FrameworkElement? Root;

    /// <summary>Parts of an executable path that identify the app behind this widget (e.g. "outlook"); the widget lights up when that app asks for attention.</summary>
    public virtual string[] AppKeys => Array.Empty<string>();

    /// <summary>The app behind this widget wants the user (its window is flashing), or stopped wanting them.</summary>
    public virtual void ShowAttention(bool on)
    {
        if (Root is Border b) AlertGlow.Set(b, on ? "#FFA23A" : null);
    }

    /// <summary>Called when the widget is taken off the bar (the dock is rebuilt): stop timers and background work.</summary>
    public virtual void Stop() { }

    /// <summary>System controls (volume, tray, desktop, bin, search) are small icon buttons pinned to the dock's right end.</summary>
    public virtual bool IsSystem => false;

    /// <summary>Date and clock always sit at the far right end of the dock.</summary>
    public virtual bool IsTime => false;
    public string Id = "";

    protected static Border MakeIcon(string glyph, string tip)
    {
        double d = Math.Max(26, Size * 0.56);
        var b = new Border
        {
            Width = d,
            Height = d,
            CornerRadius = new CornerRadius(d * 0.3),
            Background = Brushes.Transparent,
            Margin = new Thickness(1, 0, 1, 0),
            Cursor = Cursors.Hand,
            ToolTip = tip,
            VerticalAlignment = VerticalAlignment.Center,
            Child = Gfx.Glyph(glyph, d * 0.46, Theme.Fg),
        };
        b.MouseEnter += (_, _) => Gfx.FadeBg(b, Theme.Hover);
        b.MouseLeave += (_, _) => Gfx.FadeBg(b, Brushes.Transparent);
        return b;
    }

    /// <summary>Standard two-line tile: big value on top, small caption below.</summary>
    protected static Border MakeTile(out TextBlock main, out TextBlock sub, double minWidth = 64)
    {
        double h = Size;
        main = new TextBlock
        {
            FontSize = h * 0.36,
            FontWeight = FontWeights.SemiBold,
            Foreground = Theme.Fg,
            HorizontalAlignment = HorizontalAlignment.Center,
            FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI, Segoe UI Emoji"),
        };
        sub = new TextBlock
        {
            FontSize = Math.Max(9, h * 0.2),
            Foreground = Theme.FgDim,
            HorizontalAlignment = HorizontalAlignment.Center,
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI, Segoe UI Emoji"),
        };
        var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        sp.Children.Add(main); sp.Children.Add(sub);
        var tile = new Border
        {
            Height = h,
            MinWidth = minWidth,
            Padding = new Thickness(10, 0, 10, 0),
            Margin = new Thickness(3, 0, 3, 0),
            CornerRadius = new CornerRadius(h * 0.28),
            Background = Theme.TileBg,
            Child = sp,
            Cursor = Cursors.Hand,
        };
        var bg = Theme.TileBg;
        tile.MouseEnter += (_, _) => Gfx.FadeBg(tile, Theme.Hover);
        tile.MouseLeave += (_, _) => Gfx.FadeBg(tile, bg);
        return tile;
    }

    protected static string Pct(double v) => $"{Math.Round(v):0}%";
}

internal static class WidgetCatalog
{
    public static readonly (string Id, string Title, Func<Widget> Make)[] All =
    {
        ("clock",      "Clock & Calendar",        () => new ClockWidget()),
        ("date",       "Date",                    () => new DateWidget()),
        ("claude",     "Claude usage",            () => new ClaudeUsageWidget()),
        ("screentime", "Screen Time",             () => new ScreenTimeWidget()),
        ("timeline",   "Day Timeline",            () => new DayTimelineWidget()),
        ("pomodoro",   "Focus (Pomodoro)",        () => new FocusWidget()),
        ("timer",      "Timer",                   () => new TimerWidget()),
        ("stopwatch",  "Stopwatch",               () => new StopwatchWidget()),
        ("notes",      "Notes",                   () => new MeetingNotesWidget()),
        ("todo",       "To-do list",              () => new TodoWidget()),
        ("mail",       "Unread email (Outlook)",  () => new MailWidget()),
        ("jira",       "Jira sprint tasks",       () => new JiraWidget()),
        ("github",     "GitHub pull requests",    () => new GitHubWidget()),
        ("attendance", "Attendance (FlowHCM)",    () => new AttendanceWidget()),
        ("media",      "Now playing",             () => new NowPlayingWidget()),
        ("toggles",    "Quick toggles",           () => new TogglesWidget()),
        ("dnd",        "Do not disturb",          () => new DndWidget()),
        ("brightness", "Brightness",              () => new BrightnessWidget()),
        ("storage",    "Storage",                 () => new StorageWidget()),
        ("weather",    "Weather",                 () => new WeatherWidget()),
        ("hourly",     "Hourly temperature",      () => new HourlyWidget()),
        ("cpu",        "CPU",                     () => new CpuWidget()),
        ("ram",        "Memory",                  () => new RamWidget()),
        ("net",        "Network speed",           () => new NetWidget()),
        ("battery",    "Battery",                 () => new BatteryWidget()),
        ("search",     "Quick search",            () => new SearchWidget()),
        ("volume",     "Volume",                  () => new VolumeWidget()),
        ("netstatus",  "Network (icon)",          () => new NetworkIconWidget()),
        ("notifications", "Notifications (icon)", () => new NotificationIconWidget()),
        ("tray",       "System tray (hidden icons)", () => new TrayWidget()),
        ("desktop",    "Show desktop",            () => new DesktopWidget()),
        ("bin",        "Recycle Bin",             () => new BinWidget()),
        ("day",        "Day progress",            () => new ProgressWidget(false)),
        ("year",       "Year progress",           () => new ProgressWidget(true)),
    };
    public static Widget? Create(string id)
    {
        var w = All.FirstOrDefault(x => x.Id == id).Make?.Invoke();
        if (w != null) w.Id = id;
        return w;
    }
}

// ---------------------------------------------------------------------------------------------
/// <summary>Month calendar flyout opened next to the Clock and Date widgets.</summary>
internal static class CalendarPopup
{
    public static void ShowFor(FrameworkElement anchor) => PopupWindow.ShowFor(anchor, Build(DateTime.Today.AddDays(1 - DateTime.Today.Day)));

    private static UIElement Build(DateTime month)
    {
        var root = new StackPanel { Width = 280 };
        var host = new Border();
        void Render(DateTime m)
        {
            var g = new Grid();
            for (int i = 0; i < 7; i++) g.ColumnDefinitions.Add(new ColumnDefinition());
            for (int i = 0; i < 8; i++) g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(i == 0 ? 26 : 34) });

            var fmi = CultureInfo.CurrentCulture.DateTimeFormat;
            int first = (int)fmi.FirstDayOfWeek;
            for (int c = 0; c < 7; c++)
            {
                var name = fmi.AbbreviatedDayNames[(first + c) % 7];
                var t = Gfx.Txt(name.Length > 2 ? name[..2] : name, 11, Theme.FgDim);
                t.HorizontalAlignment = HorizontalAlignment.Center; t.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(t, c); g.Children.Add(t);
            }

            int offset = ((int)m.DayOfWeek - first + 7) % 7;
            int days = DateTime.DaysInMonth(m.Year, m.Month);
            for (int d = 1; d <= days; d++)
            {
                int cell = offset + d - 1, col = cell % 7, row = 1 + cell / 7;
                bool today = m.Year == DateTime.Today.Year && m.Month == DateTime.Today.Month && d == DateTime.Today.Day;
                var label = Gfx.Txt(d.ToString(), 13, today ? Gfx.Dark : Theme.Fg, today);
                label.HorizontalAlignment = HorizontalAlignment.Center; label.VerticalAlignment = VerticalAlignment.Center;
                var b = new Border
                {
                    Width = 32,
                    Height = 32,
                    CornerRadius = new CornerRadius(16),
                    Background = today ? Theme.Accent : Brushes.Transparent,
                    Child = label,
                };
                if (!today) { b.MouseEnter += (_, _) => b.Background = Theme.Hover; b.MouseLeave += (_, _) => b.Background = Brushes.Transparent; }
                Grid.SetColumn(b, col); Grid.SetRow(b, row); g.Children.Add(b);
            }

            var head = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            Border Nav(string glyph, int delta)
            {
                var n = Gfx.RoundButton(glyph, 28, Theme.TileBg, Theme.Fg, () => Render(m.AddMonths(delta)));
                return n;
            }
            var next = Nav("", 1); DockPanel.SetDock(next, Dock.Right);
            var prev = Nav("", -1); DockPanel.SetDock(prev, Dock.Right);
            var title = Gfx.Txt(m.ToString("MMMM yyyy", CultureInfo.CurrentCulture), 15, Theme.Fg, true);
            title.VerticalAlignment = VerticalAlignment.Center;
            head.Children.Add(next); head.Children.Add(prev); head.Children.Add(title);

            var panel = new StackPanel(); panel.Children.Add(head); panel.Children.Add(g);
            host.Child = panel;
        }
        Render(month);
        root.Children.Add(host);
        return root;
    }
}

internal sealed class ClockWidget : Widget
{
    public override bool IsTime => true;
    private TextBlock m = null!, s = null!;
    public override FrameworkElement Build()
    {
        var t = MakeTile(out m, out s, 78);
        t.MouseLeftButtonUp += (_, _) => CalendarPopup.ShowFor(t);
        Tick();
        return t;
    }
    public override void Tick()
    {
        var n = DateTime.Now;
        m.Text = n.ToString(S.Clock24 ? "HH:mm" : "h:mm tt", CultureInfo.CurrentCulture);
        s.Text = n.ToString("ddd d MMM", CultureInfo.CurrentCulture);
    }
}

internal sealed class DateWidget : Widget
{
    public override bool IsTime => true;
    private TextBlock m = null!, s = null!;
    public override FrameworkElement Build()
    {
        var t = MakeTile(out m, out s, 56);
        t.MouseLeftButtonUp += (_, _) => CalendarPopup.ShowFor(t);
        Tick();
        return t;
    }
    public override void Tick()
    {
        var n = DateTime.Now;
        m.Text = n.Day.ToString();
        s.Text = n.ToString("MMMM", CultureInfo.CurrentCulture);
    }
}

internal sealed class CpuWidget : Widget
{
    private TextBlock m = null!, s = null!;
    private long pi, pk, pu; private bool primed;
    public override FrameworkElement Build() { var t = MakeTile(out m, out s, 62); s.Text = "CPU"; Tick(); return t; }
    public override void Tick()
    {
        if (!Native.GetSystemTimes(out long idle, out long kernel, out long user)) return;
        if (primed)
        {
            long di = idle - pi, dk = kernel - pk, du = user - pu;
            long total = dk + du;                       // kernel time already includes idle
            m.Text = total > 0 ? Pct(100.0 * (total - di) / total) : "0%";
        }
        else m.Text = "…";
        pi = idle; pk = kernel; pu = user; primed = true;
    }
}

internal sealed class RamWidget : Widget
{
    private TextBlock m = null!, s = null!;
    public override FrameworkElement Build() { var t = MakeTile(out m, out s, 62); s.Text = "RAM"; Tick(); return t; }
    public override void Tick()
    {
        var st = new Native.MEMORYSTATUSEX { dwLength = (uint)System.Runtime.InteropServices.Marshal.SizeOf<Native.MEMORYSTATUSEX>() };
        if (!Native.GlobalMemoryStatusEx(ref st)) return;
        m.Text = Pct(st.dwMemoryLoad);
        s.Text = $"{(st.ullTotalPhys - st.ullAvailPhys) / 1073741824.0:0.0} GB";
    }
}

internal sealed class NetWidget : Widget
{
    private TextBlock m = null!, s = null!;
    private long prevRx, prevTx; private DateTime prevAt; private bool primed;
    public override FrameworkElement Build() { var t = MakeTile(out m, out s, 78); Tick(); return t; }

    private static string Rate(double bps)
    {
        if (bps < 1024) return $"{bps:0}B";
        if (bps < 1048576) return $"{bps / 1024:0}K";
        return $"{bps / 1048576:0.0}M";
    }

    private NetworkInterface[] active = Array.Empty<NetworkInterface>(); private int refreshIn;

    public override void Tick()
    {
        long rx = 0, tx = 0;
        try
        {
            // Enumerating the adapters is the expensive part, so do it every 30 s; reading the counters of the known ones is cheap.
            if (refreshIn-- <= 0)
            {
                active = NetworkInterface.GetAllNetworkInterfaces()
                    .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)).ToArray();
                refreshIn = 30;
            }
            foreach (var n in active)
            {
                var st = n.GetIPv4Statistics();
                rx += st.BytesReceived; tx += st.BytesSent;
            }
        }
        catch { refreshIn = 0; return; }
        var now = DateTime.UtcNow;
        if (primed)
        {
            double dt = Math.Max(0.2, (now - prevAt).TotalSeconds);
            m.Text = "↓" + Rate(Math.Max(0, rx - prevRx) / dt);
            s.Text = "↑" + Rate(Math.Max(0, tx - prevTx) / dt);
        }
        else { m.Text = "↓…"; s.Text = "↑…"; }
        prevRx = rx; prevTx = tx; prevAt = now; primed = true;
    }
}

internal sealed class BatteryWidget : Widget
{
    private TextBlock m = null!, s = null!;
    private int n;
    public override FrameworkElement Build() { var t = MakeTile(out m, out s, 62); Tick(); return t; }
    public override void Tick()
    {
        if (n++ % 5 != 0) return;                            // the battery level changes slowly
        var p = System.Windows.Forms.SystemInformation.PowerStatus;
        if (p.BatteryChargeStatus.HasFlag(System.Windows.Forms.BatteryChargeStatus.NoSystemBattery))
        { m.Text = "🔌"; s.Text = "AC power"; return; }
        double pct = Math.Clamp(p.BatteryLifePercent, 0, 1) * 100;
        bool charging = p.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Online;
        m.Text = Pct(pct);
        s.Text = charging ? "⚡ Charging" : "Battery";
    }
}

internal sealed class SearchWidget : Widget
{
    public override bool IsSystem => true;
    public override FrameworkElement Build()
    {
        var t = MakeIcon("", "Search");
        t.MouseLeftButtonUp += (_, _) =>
        {
            var box = UI.Input(300, "Type a URL, a path, or a web search");
            var hint = UI.Label("Enter opens a path or URL, otherwise searches the web.", 11, true);
            hint.Margin = new Thickness(0, 6, 0, 0);
            var sp = new StackPanel(); sp.Children.Add(box); sp.Children.Add(hint);
            box.KeyDown += (_, e) =>
            {
                if (e.Key != Key.Enter || string.IsNullOrWhiteSpace(box.Text)) return;
                var q = box.Text.Trim();
                string target = File.Exists(q) || Directory.Exists(q) || q.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                    ? q : "https://google.com/?q=" + Uri.EscapeDataString(q);
                try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); } catch { }
                Window.GetWindow(box)?.Close();
            };
            box.Loaded += (_, _) => box.Focus();
            PopupWindow.ShowFor(t, sp);
        };
        return t;
    }
}

/// <summary>Small network status icon (Wi-Fi / Ethernet / offline); click opens Windows quick settings.</summary>
internal sealed class NetworkIconWidget : Widget
{
    private Border icon = null!;
    public override bool IsSystem => true;

    public override FrameworkElement Build()
    {
        icon = MakeIcon("", "Network");
        icon.MouseLeftButtonUp += (_, _) => Native.Chord(Native.VK_LWIN, 0x41);      // Win+A: quick settings (Wi-Fi, network)
        Tick();
        return icon;
    }

    private int n;
    public override void Tick()
    {
        if (n++ % 10 != 0) return;                           // adapters + IP properties are costly to query; 10 s is plenty for a status icon
        string glyph = "", tip = "Not connected";
        try
        {
            var up = System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up
                         && n.NetworkInterfaceType is not (System.Net.NetworkInformation.NetworkInterfaceType.Loopback or System.Net.NetworkInformation.NetworkInterfaceType.Tunnel)
                         && n.GetIPProperties().GatewayAddresses.Count > 0).ToList();
            var wifi = up.FirstOrDefault(n => n.NetworkInterfaceType == System.Net.NetworkInformation.NetworkInterfaceType.Wireless80211);
            var eth = up.FirstOrDefault(n => n.NetworkInterfaceType != System.Net.NetworkInformation.NetworkInterfaceType.Wireless80211);
            if (eth != null) { glyph = ""; tip = "Ethernet connected"; }
            else if (wifi != null) { glyph = ""; tip = "Wi-Fi connected"; }
        }
        catch { }
        ((TextBlock)icon.Child).Text = glyph;
        icon.ToolTip = tip + "  ·  click for network settings";
    }
}

/// <summary>Small notification-centre icon; click opens the Windows notification list.</summary>
internal sealed class NotificationIconWidget : Widget
{
    public override bool IsSystem => true;
    public override FrameworkElement Build()
    {
        var b = MakeIcon("", "Notifications");
        b.MouseLeftButtonUp += (_, _) => Native.Chord(Native.VK_LWIN, 0x4E);         // Win+N: notification centre
        return b;
    }
}

internal sealed class VolumeWidget : Widget
{
    public override bool IsSystem => true;
    public override FrameworkElement Build()
    {
        var t = MakeIcon("", "Volume");
        t.MouseLeftButtonUp += (_, _) => VolumePopup.ShowFor(t);
        t.MouseWheel += (_, e) =>
        {
            int steps = Math.Max(1, Math.Abs(e.Delta) / 120);
            for (int i = 0; i < steps; i++) Native.Key(e.Delta > 0 ? Native.VK_VOL_UP : Native.VK_VOL_DOWN);
        };
        t.ToolTip = "Click: volume  ·  Scroll: volume";
        return t;
    }
}

internal static class VolumePopup
{
    private const double W = 240, BarH = 8, ThumbD = 16;

    public static void ShowFor(FrameworkElement anchor)
    {
        NAudio.CoreAudioApi.MMDeviceEnumerator? enumerator = null;
        NAudio.CoreAudioApi.MMDevice? device = null;
        try
        {
            enumerator = new NAudio.CoreAudioApi.MMDeviceEnumerator();
            device = enumerator.GetDefaultAudioEndpoint(NAudio.CoreAudioApi.DataFlow.Render, NAudio.CoreAudioApi.Role.Multimedia);
        }
        catch
        {
            device?.Dispose();
            enumerator?.Dispose();
            return;
        }

        var ep = device.AudioEndpointVolume;
        var root = new StackPanel { Width = W };

        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        var pct = Gfx.Txt("", 15, Theme.Fg, true);
        pct.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(pct, Dock.Right);
        head.Children.Add(pct);

        var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var icon = Gfx.Glyph("", 15, Theme.Fg);
        icon.Margin = new Thickness(0, 0, 8, 0);
        left.Children.Add(icon);
        left.Children.Add(Gfx.Txt("Volume", 14, Theme.Fg, true));
        head.Children.Add(left);
        root.Children.Add(head);

        var bar = new Canvas { Width = W, Height = 24, Background = Brushes.Transparent, Cursor = Cursors.Hand };
        var track = new Border { Width = W, Height = BarH, CornerRadius = new CornerRadius(BarH / 2), Background = Gfx.Track };
        Canvas.SetTop(track, (24 - BarH) / 2);
        var fill = new Border { Height = BarH, CornerRadius = new CornerRadius(BarH / 2), Background = Theme.Accent };
        Canvas.SetTop(fill, (24 - BarH) / 2);
        var thumb = new Border
        {
            Width = ThumbD, Height = ThumbD, CornerRadius = new CornerRadius(ThumbD / 2),
            Background = Brushes.White, BorderBrush = Theme.Accent, BorderThickness = new Thickness(2.5),
        };
        Canvas.SetTop(thumb, (24 - ThumbD) / 2);
        bar.Children.Add(track);
        bar.Children.Add(fill);
        bar.Children.Add(thumb);
        root.Children.Add(bar);

        void Render(double level, bool muted)
        {
            level = Math.Clamp(level, 0, 1);
            double fw = level * W;
            fill.Width = fw;
            fill.Background = muted ? Theme.FgDim : Theme.Accent;
            thumb.BorderBrush = muted ? Theme.FgDim : Theme.Accent;
            Canvas.SetLeft(thumb, Math.Clamp(fw - ThumbD / 2, 0, W - ThumbD));
            icon.Text = muted || level == 0 ? "" : "";
            pct.Text = muted ? "Muted" : $"{Math.Round(level * 100):0}%";
        }

        void SetFromX(double x)
        {
            float v = (float)Math.Clamp(x / W, 0, 1);
            try
            {
                if (ep.Mute && v > 0) ep.Mute = false;
                ep.MasterVolumeLevelScalar = v;
                Render(v, ep.Mute);
            }
            catch { }
        }

        bar.MouseLeftButtonDown += (_, e) => { bar.CaptureMouse(); SetFromX(e.GetPosition(bar).X); };
        bar.MouseMove += (_, e) => { if (bar.IsMouseCaptured) SetFromX(e.GetPosition(bar).X); };
        bar.MouseLeftButtonUp += (_, _) => { if (bar.IsMouseCaptured) bar.ReleaseMouseCapture(); };
        root.MouseWheel += (_, e) =>
        {
            try
            {
                float v = Math.Clamp(ep.MasterVolumeLevelScalar + (e.Delta > 0 ? 0.02f : -0.02f), 0f, 1f);
                if (ep.Mute && v > 0) ep.Mute = false;
                ep.MasterVolumeLevelScalar = v;
                Render(v, ep.Mute);
            }
            catch { }
        };

        void OnNotify(NAudio.CoreAudioApi.AudioVolumeNotificationData data) =>
            root.Dispatcher.BeginInvoke(() => { if (!bar.IsMouseCaptured) Render(data.MasterVolume, data.Muted); });

        ep.OnVolumeNotification += OnNotify;
        root.Unloaded += (_, _) =>
        {
            try { ep.OnVolumeNotification -= OnNotify; } catch { }
            device.Dispose();
            enumerator.Dispose();
        };

        try { Render(ep.MasterVolumeLevelScalar, ep.Mute); } catch { }
        PopupWindow.ShowFor(anchor, root);
    }
}

/// <summary>Opens the Windows "hidden icons" overflow (Win+B, Enter) since the real tray sits in the hidden taskbar.</summary>
internal sealed class TrayWidget : Widget
{
    public override bool IsSystem => true;
    public override FrameworkElement Build()
    {
        var t = MakeIcon("", "Show hidden tray icons");
        LastTile = t;
        t.MouseLeftButtonUp += (_, _) => Open(t);
        return t;
    }

    public static FrameworkElement? LastTile;

    public static void Open(FrameworkElement t)
    {
        Native.Chord(Native.VK_LWIN, 0x42);   // Win+B focuses the notification area
        var d = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        d.Tick += (_, _) => { d.Stop(); Native.Key(0x0D); PullFlyoutNextTo(t); };   // Enter opens the overflow flyout
        d.Start();
    }

    /// <summary>Windows opens the flyout at the hidden taskbar's chevron (far right); move it beside our tile.</summary>
    private static void PullFlyoutNextTo(FrameworkElement tile)
    {
        int tries = 0;
        var poll = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(60) };
        poll.Tick += (_, _) =>
        {
            if (++tries > 30) { poll.Stop(); return; }
            var h = Native.FindWindow("TopLevelWindowForOverflowXamlIsland", null);
            if (h == IntPtr.Zero) h = Native.FindWindow("NotifyIconOverflowWindow", null);
            if (h == IntPtr.Zero || !Native.IsWindowVisible(h) || !Native.GetWindowRect(h, out var r)) return;
            poll.Stop();

            int w = r.Right - r.Left, ht = r.Bottom - r.Top;
            if (w <= 0 || ht <= 0) return;
            double dpi = System.Windows.Media.VisualTreeHelper.GetDpi(tile).DpiScaleX;
            var tl = tile.PointToScreen(new Point(0, 0));
            var scr = System.Windows.Forms.Screen.PrimaryScreen!.Bounds;
            int tw = (int)(tile.ActualWidth * dpi), th = (int)(tile.ActualHeight * dpi), gap = (int)(14 * dpi);
            int x = (int)(tl.X + tw / 2.0 - w / 2.0);
            int y = S.Position == "Top" ? (int)tl.Y + th + gap : (int)tl.Y - ht - gap;
            x = Math.Max(scr.Left + 4, Math.Min(x, scr.Right - w - 4));
            y = Math.Max(scr.Top + 4, Math.Min(y, scr.Bottom - ht - 4));
            Native.SetWindowPos(h, new IntPtr(-1), x, y, 0, 0, 0x0001 | 0x0010);   // NOSIZE | NOACTIVATE, topmost
        };
        poll.Start();
    }
}

internal sealed class DesktopWidget : Widget
{
    public override bool IsSystem => true;
    public override FrameworkElement Build()
    {
        var t = MakeIcon("", "Show desktop");
        t.MouseLeftButtonUp += (_, _) => Native.Chord(Native.VK_LWIN, Native.VK_D);
        return t;
    }
}

internal sealed class BinWidget : Widget
{
    private Border t = null!; private int n;
    public override bool IsSystem => true;
    public override FrameworkElement Build()
    {
        t = MakeIcon("", "Recycle Bin");
        t.MouseLeftButtonUp += (_, _) =>
        { try { Process.Start(new ProcessStartInfo("explorer.exe", "shell:RecycleBinFolder") { UseShellExecute = true }); } catch { } };
        var menu = new ContextMenu();
        var empty = new MenuItem { Header = "Empty Recycle Bin", Icon = Gfx.MenuIcon("\uE74D") };
        empty.Click += (_, _) => { Native.SHEmptyRecycleBin(IntPtr.Zero, null, 0); n = 0; Tick(); };
        menu.Items.Add(empty);
        t.ContextMenu = menu;
        Tick();
        return t;
    }
    public override void Tick()
    {
        if (n++ % 10 != 0) return;
        var info = new Native.SHQUERYRBINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<Native.SHQUERYRBINFO>() };
        t.ToolTip = Native.SHQueryRecycleBin(null, ref info) == 0 ? $"Recycle Bin · {info.i64NumItems} items" : "Recycle Bin";
    }
}

internal sealed class ProgressWidget : Widget
{
    private readonly bool year; private TextBlock m = null!, s = null!;
    public ProgressWidget(bool year) => this.year = year;
    public override FrameworkElement Build()
    {
        var t = MakeTile(out m, out s, 62); s.Text = year ? "Year" : "Day";
        if (!year) t.MouseLeftButtonUp += (_, _) => DayPopup.ShowFor(t);
        Tick();
        return t;
    }
    private int tk;
    public override void Tick()
    {
        if (tk++ % 15 != 0) return;                          // a percentage of the day / year moves very slowly
        var n = DateTime.Now;
        double v = year ? 100.0 * (n.DayOfYear - 1 + n.TimeOfDay.TotalDays) / (DateTime.IsLeapYear(n.Year) ? 366 : 365)
                        : 100.0 * n.TimeOfDay.TotalDays;
        m.Text = Pct(v);
    }
}











