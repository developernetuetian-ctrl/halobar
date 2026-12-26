using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;

namespace Halobar;

internal sealed class AppEntry
{
    public string Path = "", Match = "", Key = "";
    public bool Pinned;
    public List<IntPtr> Windows = new();
    public List<string> Titles = new();
}

internal sealed class AppButton : Border
{
    public AppEntry Entry = null!;
    public Grid Indicators = null!;
    public double TargetScale = 1, TargetLift, TargetGlow, Glow;
    public readonly ScaleTransform Scale = new(1, 1);
    public readonly TranslateTransform Lift = new();
    public readonly TranslateTransform Wave = new();      // the liquid-glass ripple
    public readonly RotateTransform Rot = new();
    public DropShadowEffect? GlowFx;
    public string? IndKey;                  // what the indicator dots currently show
}

/// <summary>The dock: a rounded pill (optionally an app bar that reserves screen space) with apps and widgets.</summary>
internal sealed class DockWindow : Window
{
    private static Settings S => AppState.S;

    private readonly Border pill = new();
    private readonly StackPanel row = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel appsPanel = new() { Orientation = Orientation.Horizontal };
    private readonly List<Widget> widgets = new();
    private readonly List<AppButton> appButtons = new();
    private readonly TranslateTransform slide = new();
    private readonly DispatcherTimer tick = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer hover = new() { Interval = TimeSpan.FromMilliseconds(150) };

    private IntPtr hwnd;
    private double dpi = 1;
    private bool registered, slidOut;
    private DateTime lastInside = DateTime.Now;
    private string signature = "";
    private uint abMsg;

    private bool IsTop => S.Position == "Top";
    private double PillHeight => S.IconSize + 16;
    private const double Overhead = 40;   // headroom for magnified icons

    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hwnd);

    private readonly string? monitorName;                   // null: the main dock; otherwise the monitor this (secondary) dock lives on
    public string? MonitorName => monitorName;
    public bool IsSecondary => monitorName != null;

    /// <summary>The monitor's rectangle in physical pixels.</summary>
    private System.Drawing.Rectangle TargetBounds
    {
        get
        {
            if (monitorName != null)
            {
                var s = System.Windows.Forms.Screen.AllScreens.FirstOrDefault(x => x.DeviceName == monitorName);
                if (s != null) return s.Bounds;
            }
            return System.Windows.Forms.Screen.PrimaryScreen!.Bounds;
        }
    }

    public DockWindow(System.Windows.Forms.Screen? screen = null)
    {
        monitorName = screen?.DeviceName;
        WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = null;
        ShowInTaskbar = false; Topmost = true; ResizeMode = ResizeMode.NoResize; ShowActivated = false;
        Title = "Halobar";
        UseLayoutRounding = true; SnapsToDevicePixels = true;
        pill.UseLayoutRounding = false; pill.SnapsToDevicePixels = false;      // sub-pixel corners stay smooth instead of stair-stepping

        pill.RenderTransform = slide;
        liquidLayer.IsHitTestVisible = false;
        liquidLayer.Children.Add(sheen);
        pill.Child = new Grid { Children = { gloss, liquidLayer, row } };      // the liquid-glass light sits behind the icons and widgets
        pill.AllowDrop = true;
        pill.Drop += OnDrop;
        pill.MouseMove += (_, e) => { Magnify(e.GetPosition(pill)); LiquidTrack(e.GetPosition(liquidLayer)); };
        pill.MouseLeave += (_, _) => { Magnify(null); LiquidTrack(null); };
        pill.PreviewMouseLeftButtonDown += OnPillDown;
        pill.PreviewMouseMove += OnPillMove;
        pill.PreviewMouseLeftButtonUp += OnPillUp;
        holdTimer.Tick += (_, _) => OnHoldElapsed();
        Content = new Grid { Children = { pill } };

        tick.Tick += (_, _) => OnTick();
        hover.Tick += (_, _) => OnHover();
    }

    // ---- lifecycle ---------------------------------------------------------------------------
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        hwnd = new WindowInteropHelper(this).Handle;
        dpi = Math.Max(GetDpiForWindow(hwnd), 96u) / 96.0;
        Native.SetWindowLong(hwnd, Native.GWL_EXSTYLE, Native.GetWindowLong(hwnd, Native.GWL_EXSTYLE) | Native.WS_EX_TOOLWINDOW);
        abMsg = Native.RegisterWindowMessage("HalobarAppBar");
        HwndSource.FromHwnd(hwnd)?.AddHook(WndProc);
        ApplySettings();
        tick.Start();
        if (Native.GetForegroundWindow() is var fg0 && fg0 != IntPtr.Zero) { Native.GetWindowThreadProcessId(fg0, out uint p0); if (p0 != Environment.ProcessId) lastExternalFg = fg0; }
        if (!IsSecondary) Attention.Start(hwnd);                // event driven "app wants attention" (taskbar flash) signal, registered once
        Attention.Changed += OnAttention;
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(new Action(PlaceWindow), DispatcherPriority.Background);      // moved onto a monitor with another scale: WPF resizes the window itself first, so place it again right after

        // Explorer re-shows its (auto-hidden) taskbar whenever Start, Win+B, notifications etc. are used,
        // and apps like Chrome can push themselves above topmost windows on open/maximize.
        // Re-hiding the Windows taskbar and re-asserting HWND_TOPMOST keeps the dock on top of every app.
        guard.Tick += (_, _) => { guard.Stop(); RunGuard(); };
        refresh.Tick += (_, _) => { refresh.Stop(); if (Visibility == Visibility.Visible) { try { RefreshApps(); } catch (Exception ex) { Program.Log(ex); } } };
        clamp.Tick += (_, _) => { clamp.Stop(); try { ClampWindows(); } catch (Exception ex) { Program.Log(ex); } };
        InstallWindowHooks();
        RequestClamp(); RequestGuard();
    }

    // One-shot debouncers fed by window events (see InstallWindowHooks): they run once per burst, never on a fixed schedule.
    private readonly DispatcherTimer guard = new() { Interval = TimeSpan.FromMilliseconds(30) };       // taskbar hidden + dock above every app
    private readonly DispatcherTimer refresh = new() { Interval = TimeSpan.FromMilliseconds(150) };    // app list, running dots, window counts
    private void RequestGuard() { if (!guard.IsEnabled) guard.Start(); }
    private void RequestRefresh() { if (!refresh.IsEnabled) refresh.Start(); }

    /// <summary>Explorer re-shows its taskbar on Start / Win+B / notifications, and some apps lift themselves above topmost windows: undo both.</summary>
    private void RunGuard()
    {
        if (!IsSecondary && S.HideTaskbar && !Program.KeepTaskbar) { try { TaskbarHider.Hide(); } catch { } }
        try { EnsureTopmost(); } catch { }
    }
    private readonly DispatcherTimer clamp = new() { Interval = TimeSpan.FromMilliseconds(80) };      // one-shot debounce: runs once after a burst of window events
    private readonly List<IntPtr> winHooks = new();
    private Native.WinEventProc? winHookProc;                 // kept in a field so the GC cannot collect the callback
    private int stripPx;                                      // height of the screen strip the dock reserves, in physical pixels

    protected override void OnClosed(EventArgs e)
    {
        guard.Stop(); clamp.Stop(); refresh.Stop(); RemoveWindowHooks();
        tick.Stop(); hover.Stop();
        if (hwnd != IntPtr.Zero) HwndSource.FromHwnd(hwnd)?.RemoveHook(WndProc);
        Attention.Changed -= OnAttention; if (!IsSecondary) Attention.Stop();
        RemoveAppBar();
        base.OnClosed(e);
    }

    /// <summary>Re-reads settings: rebuilds the UI, repositions, and syncs taskbar visibility.</summary>
    public void ApplySettings()
    {
        Theme.Apply(S);
        Rebuild();
        if (!IsSecondary) { if (S.HideTaskbar && !Program.KeepTaskbar) TaskbarHider.Hide(); else TaskbarHider.Restore(); }
        PlaceWindow();
        slidOut = S.AutoHide;
        if (S.AutoHide) hover.Start(); else hover.Stop();                 // the cursor poll exists only for auto-hide
        // A finished animation keeps overriding the local value, so drop it before resetting the offset;
        // otherwise a stale offset from the previous edge leaves the dock half- or fully off screen.
        slide.BeginAnimation(TranslateTransform.YProperty, null);
        slide.Y = S.AutoHide ? HiddenOffset() : 0;
        lastInside = DateTime.Now;
    }

    // ---- positioning / app bar ---------------------------------------------------------------
    private void PlaceWindow()
    {
        var scr = TargetBounds;                                              // physical pixels
        if (hwnd != IntPtr.Zero) dpi = Math.Max(GetDpiForWindow(hwnd), 96u) / 96.0;
        double edge = S.Distance;
        double reservedDip = PillHeight + edge * 2;
        double heightDip = reservedDip + Overhead;

        pill.VerticalAlignment = IsTop ? VerticalAlignment.Top : VerticalAlignment.Bottom;
        pill.HorizontalAlignment = HorizontalAlignment.Center;
        pill.Margin = new Thickness(0, IsTop ? edge : 0, 0, IsTop ? 0 : edge);

        // Position and size in physical pixels: WPF's DIP Left/Top/Width convert with the DPI of the monitor the window started on, which is wrong
        // when the window belongs on another monitor with a different scale.
        // Two passes: the first move can put the window on a monitor with another scale (Windows resizes it by that factor right away),
        // so the second pass works from the scale it really has now.
        for (int pass = 0; pass < 2 && hwnd != IntPtr.Zero; pass++)
        {
            dpi = Math.Max(GetDpiForWindow(hwnd), 96u) / 96.0;
            int hPx = (int)Math.Ceiling(heightDip * dpi);
            int yPx = IsTop ? scr.Top : scr.Bottom - hPx;
            Native.SetWindowPos(hwnd, fsHidden ? new IntPtr(1) : Native.HWND_TOPMOST, scr.Left, yPx, scr.Width, hPx, Native.SWP_NOACTIVATE);
        }

        int reservedPx = (int)Math.Ceiling(reservedDip * dpi);
        stripPx = reservedPx;
        if (S.AutoHide) { RemoveAppBar(); EnsureTopmost(); return; }

        var abd = new Native.APPBARDATA
        {
            cbSize = Marshal.SizeOf<Native.APPBARDATA>(),
            hWnd = hwnd,
            uCallbackMessage = abMsg,
            uEdge = IsTop ? Native.ABE_TOP : Native.ABE_BOTTOM,
        };
        if (!registered) { Native.SHAppBarMessage(Native.ABM_NEW, ref abd); registered = true; }
        abd.rc = new Native.RECT { Left = scr.Left, Right = scr.Right, Top = scr.Top, Bottom = scr.Bottom };
        Native.SHAppBarMessage(Native.ABM_QUERYPOS, ref abd);
        // QUERYPOS shifts the rect away from the (hidden) Windows taskbar's own reservation, which leaves a
        // gap above the dock. We own this edge, so pin the rect to the true screen edge.
        abd.rc = new Native.RECT { Left = scr.Left, Right = scr.Right, Top = scr.Top, Bottom = scr.Bottom };
        if (IsTop) abd.rc.Bottom = abd.rc.Top + reservedPx; else abd.rc.Top = abd.rc.Bottom - reservedPx;
        Native.SHAppBarMessage(Native.ABM_SETPOS, ref abd);
        EnsureTopmost();
        RequestClamp();
    }

    private IntPtr WndProc(IntPtr h, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Native.WM_NCHITTEST && !editing)
        {
            long lp = lParam.ToInt64();
            int sx = (short)(lp & 0xFFFF), sy = (short)((lp >> 16) & 0xFFFF);
            var bar = BarRect();
            bar.Inflate(2, 2);
            if (!bar.Contains(sx, sy)) { handled = true; return Native.HTTRANSPARENT; }
        }
        if (abMsg != 0 && msg == (int)abMsg)
        {
            int code = wParam.ToInt32();
            if ((code == Native.ABN_FULLSCREENAPP && lParam == IntPtr.Zero) || code == Native.ABN_POSCHANGED)
                EnsureTopmost();
            // Explorer recomputes the work area when the taskbar is hidden/shown; claim our strip again so maximized apps stop above the dock.
            if (code == Native.ABN_POSCHANGED && registered) Dispatcher.BeginInvoke(new Action(PlaceWindow), DispatcherPriority.Background);
        }
        else if (msg == Native.WM_WINDOWPOSCHANGING && Visibility == Visibility.Visible)
        {
            var wp = Marshal.PtrToStructure<Native.WINDOWPOS>(lParam);
            if (!fsHidden && (wp.flags & Native.SWP_NOZORDER) == 0 && wp.hwndInsertAfter != Native.HWND_TOPMOST)
            {
                bool allowOwn = false;
                if (wp.hwndInsertAfter != IntPtr.Zero && wp.hwndInsertAfter != new IntPtr(1))   // not HWND_BOTTOM
                {
                    Native.GetWindowThreadProcessId(wp.hwndInsertAfter, out uint afterPid);
                    allowOwn = afterPid == (uint)Environment.ProcessId;
                }
                if (!allowOwn)
                {
                    wp.hwndInsertAfter = Native.HWND_TOPMOST;
                    Marshal.StructureToPtr(wp, lParam, false);
                }
            }
        }
        return IntPtr.Zero;
    }

    /// <summary>Keeps the dock above all external windows (Chrome, etc.) while preserving Halobar's own popups/menus above the dock.</summary>
    private void EnsureTopmost()
    {
        if (hwnd == IntPtr.Zero || Visibility != Visibility.Visible) return;
        if (!Native.GetWindowRect(hwnd, out var dockRect)) return;

        // A full screen app (YouTube / F11 / games / video players) owns the screen: drop the dock behind it instead of floating above.
        if (FullscreenAppActive())
        {
            fsHidden = true;
            Native.SetWindowPos(hwnd, new IntPtr(1), 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);   // HWND_BOTTOM
            return;
        }
        fsHidden = false;

        bool hasTopmostStyle = (Native.GetWindowLong(hwnd, Native.GWL_EXSTYLE) & Native.WS_EX_TOPMOST) != 0;
        bool needRaise = !hasTopmostStyle;
        List<IntPtr>? ownAbove = null;
        uint selfPid = (uint)Environment.ProcessId;

        IntPtr w = Native.GetWindow(hwnd, Native.GW_HWNDPREV);
        int steps = 0;
        while (w != IntPtr.Zero && steps++ < 512)
        {
            if (Native.IsWindowVisible(w))
            {
                Native.GetWindowThreadProcessId(w, out uint pid);
                if (pid == selfPid)
                {
                    ownAbove ??= new List<IntPtr>();
                    ownAbove.Add(w);
                }
                else if (IsVisibleExternalOverlap(w, dockRect))
                {
                    needRaise = true;
                }
            }
            w = Native.GetWindow(w, Native.GW_HWNDPREV);
        }

        if (!needRaise) return;

        Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, 0, 0, 0, 0,
            Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);

        if (ownAbove != null)
        {
            // ownAbove was collected bottom-to-top, so re-raising in order keeps their relative order above the dock.
            foreach (var own in ownAbove)
                Native.SetWindowPos(own, Native.HWND_TOPMOST, 0, 0, 0, 0,
                    Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
        }
    }

    private bool fsHidden;

    /// <summary>True when the foreground window of another process covers this dock's whole monitor (and is not the desktop/shell).</summary>
    private bool FullscreenAppActive()
    {
        var fg = Native.GetForegroundWindow();
        if (fg == IntPtr.Zero || fg == hwnd) return false;
        Native.GetWindowThreadProcessId(fg, out uint pid);
        if (pid == (uint)Environment.ProcessId) return false;
        if (!Native.IsWindowVisible(fg)) return false;
        var cls = new System.Text.StringBuilder(64); Native.GetClassName(fg, cls, 64);
        string c = cls.ToString();
        if (c is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return false;
        if (Native.DwmGetWindowAttribute(fg, 14, out int cloaked, 4) == 0 && cloaked != 0) return false;
        // A normally maximized window (Claude, Explorer, editors) keeps its resize frame; real fullscreen (F11, video, games) drops it.
        if (Native.IsZoomed(fg) && (Native.GetWindowLong(fg, Native.GWL_STYLE) & Native.WS_THICKFRAME) != 0) return false;
        if (!Native.GetWindowRect(fg, out var r)) return false;
        var scr = TargetBounds;
        return r.Left <= scr.Left && r.Top <= scr.Top && r.Right >= scr.Right && r.Bottom >= scr.Bottom;
    }

    private static bool IsVisibleExternalOverlap(IntPtr w, Native.RECT dockRect)
    {
        if (Native.DwmGetWindowAttribute(w, 14, out int cloaked, 4) == 0 && cloaked != 0) return false;
        if (!Native.GetWindowRect(w, out var r)) return false;
        if (r.Right <= r.Left || r.Bottom <= r.Top) return false;
        return r.Left < dockRect.Right && r.Right > dockRect.Left && r.Top < dockRect.Bottom && r.Bottom > dockRect.Top;
    }

    private void RemoveAppBar()
    {
        if (!registered) return;
        var abd = new Native.APPBARDATA { cbSize = Marshal.SizeOf<Native.APPBARDATA>(), hWnd = hwnd };
        Native.SHAppBarMessage(Native.ABM_REMOVE, ref abd);
        registered = false;
    }

    private double HiddenOffset() => (IsTop ? -1 : 1) * (PillHeight + S.Distance + 10);

    // ---- build -------------------------------------------------------------------------------
    private void Rebuild()
    {
        double h = S.IconSize;
        pill.Height = PillHeight;
        pill.Padding = new Thickness(10, 0, 10, 0);
        pill.CornerRadius = new CornerRadius(PillHeight * Theme.PillCornerScale);
        pill.ContextMenu = BuildDockMenu();
        var pillBg = Theme.PillBg.CloneCurrentValue(); pillBg.Opacity = Math.Clamp(S.BarOpacity, 20, 100) / 100.0;
        pill.Background = pillBg;
        pill.BorderBrush = Theme.PillBorder;
        pill.BorderThickness = new Thickness(Theme.PillBorderThickness);
        pill.Effect = new DropShadowEffect { BlurRadius = 30, ShadowDepth = 6, Direction = IsTop ? 270 : 90, Opacity = Theme.PillShadowOpacity, Color = Theme.PillShadowColor };
        StyleGlass();

        foreach (var old in widgets) { try { old.Stop(); } catch { } }          // widgets taken off the bar stop their timers
        row.Children.Clear(); appsPanel.Children.Clear(); widgets.Clear(); appButtons.Clear();
        signature = "";

        if (S.ShowStart) row.Children.Add(BuildStart(h));
        row.Children.Add(appsPanel);
        overflowBtn = BuildOverflowButton(h);
        row.Children.Add(overflowBtn);
        RefreshApps(true);

        // Layout, left to right: every widget sits where the user put it (S.Widgets order). A thin divider
        // appears wherever the kind of widget changes (tile -> small icon -> date/clock).
        var created = S.Widgets.Select(WidgetCatalog.Create).Where(w => w != null).Select(w => w!).Where(w => !IsSecondary || w.IsTime).ToList();      // other monitors: apps + clock and date

        slots.Clear();
        slotBase = row.Children.Count;
        foreach (var w in created)
        {
            widgets.Add(w);
            var view = w.Build();
            w.Root = view;
            var sep = Separator(h);
            var wrap = new StackPanel { Orientation = Orientation.Horizontal };
            wrap.Children.Add(sep); wrap.Children.Add(view);
            view.AddHandler(UIElement.MouseLeftButtonUpEvent, new MouseButtonEventHandler((_, ev) =>
            {
                if (ev.ChangedButton == MouseButton.Left && !editing) PlayClickAnimation(view);
            }), true);
            var slot = new Slot { W = w, Wrap = wrap, View = view, Sep = sep, Kind = KindOf(w) };
            wrap.RenderTransform = slot.Wave;
            slots.Add(slot);
            row.Children.Add(wrap);
        }
        RefreshSeparators();
    }

    // ---- press and hold / drag with left mouse button to reorder widgets or app icons -------------
    private sealed class Slot { public Widget W = null!; public StackPanel Wrap = null!; public FrameworkElement View = null!; public FrameworkElement Sep = null!; public int Kind; public readonly TranslateTransform Wave = new(); }
    private readonly List<Slot> slots = new();
    private int slotBase;
    private readonly DispatcherTimer holdTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private FrameworkElement? holdView;
    private AppButton? holdApp;
    private Transform? savedTransform;
    private Point holdStart;
    private bool editing;

    private static int KindOf(Widget w) => w.IsSystem ? 1 : w.IsTime ? 2 : 0;

    private void RefreshSeparators()
    {
        for (int i = 0; i < slots.Count; i++)
            slots[i].Sep.Visibility = i == 0 || slots[i].Kind != slots[i - 1].Kind ? Visibility.Visible : Visibility.Collapsed;
    }

    private FrameworkElement? WidgetUnder(object? source)
    {
        var d = source as DependencyObject;
        while (d != null)
        {
            if (d is FrameworkElement fe && slots.Any(x => x.Wrap == fe)) return fe;
            d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        }
        return null;
    }

    private AppButton? AppUnder(object? source)
    {
        var d = source as DependencyObject;
        while (d != null)
        {
            if (d is AppButton ab && appButtons.Contains(ab)) return ab;
            d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        }
        return null;
    }

    private void OnPillDown(object sender, MouseButtonEventArgs e)
    {
        if (editing || IsSecondary) return;                     // items are re-ordered on the main dock only
        holdApp = AppUnder(e.OriginalSource);
        holdView = holdApp ?? WidgetUnder(e.OriginalSource);
        if (holdView == null) return;
        holdStart = e.GetPosition(pill);
        holdTimer.Stop(); holdTimer.Start();
    }

    private void OnHoldElapsed()
    {
        holdTimer.Stop();
        if (holdView == null) return;
        if (Mouse.Captured != null && Mouse.Captured != pill) { holdView = null; holdApp = null; return; }
        editing = true;
        pill.CaptureMouse();
        savedTransform = holdView.RenderTransform;
        holdView.RenderTransformOrigin = new Point(0.5, 0.5);
        holdView.RenderTransform = new ScaleTransform(1.08, 1.08);
        holdView.Opacity = 0.92;
        holdView.Effect = new DropShadowEffect { Color = Theme.AccentColor, BlurRadius = 18, ShadowDepth = 0, Opacity = 0.9 };
        Panel.SetZIndex(holdView, 50);
        Cursor = Cursors.SizeWE;
    }

    private void OnPillMove(object sender, MouseEventArgs e)
    {
        if (holdView == null) return;
        if (Mouse.Captured != null && Mouse.Captured != pill) { holdTimer.Stop(); holdView = null; holdApp = null; return; }
        var p = e.GetPosition(pill);
        if (!editing)
        {
            if (e.LeftButton != MouseButtonState.Pressed) { holdTimer.Stop(); holdView = null; holdApp = null; return; }
            if (Math.Abs(p.X - holdStart.X) > 8 || Math.Abs(p.Y - holdStart.Y) > 8) OnHoldElapsed();
            else return;
        }

        if (holdApp != null)
        {
            bool pinned = holdApp.Entry.Pinned;
            var group = appButtons.Where(b => b.Entry.Pinned == pinned).ToList();
            double ax = e.GetPosition(appsPanel).X;
            int aIdx = 0;
            foreach (var b in group)
            {
                if (b == holdApp || !b.IsVisible) continue;
                if (b.TranslatePoint(new Point(b.ActualWidth / 2, 0), appsPanel).X < ax) aIdx++;
            }
            int aCur = group.IndexOf(holdApp);
            if (aCur < 0 || aIdx == aCur) return;
            group.RemoveAt(aCur); group.Insert(aIdx, holdApp);
            var rebuilt = pinned
                ? group.Concat(appButtons.Where(b => !b.Entry.Pinned)).ToList()
                : appButtons.Where(b => b.Entry.Pinned).Concat(group).ToList();
            appButtons.Clear(); appButtons.AddRange(rebuilt);
            int fullIdx = appButtons.IndexOf(holdApp);
            appsPanel.Children.Remove(holdApp);
            appsPanel.Children.Insert(fullIdx, holdApp);
            appsPanel.UpdateLayout();
            return;
        }

        // Insert where the cursor is, relative to the centres of the other widgets.
        double x = e.GetPosition(row).X;
        int idx = 0;
        foreach (var s in slots)
        {
            if (s.Wrap == holdView) continue;
            if (s.Wrap.TranslatePoint(new Point(s.Wrap.ActualWidth / 2, 0), row).X < x) idx++;
        }
        int cur = slots.FindIndex(t => t.Wrap == holdView);
        if (cur < 0 || idx == cur) return;
        var item = slots[cur];
        slots.RemoveAt(cur); slots.Insert(idx, item);
        foreach (var t in slots) row.Children.Remove(t.Wrap);
        for (int i = 0; i < slots.Count; i++) row.Children.Insert(slotBase + i, slots[i].Wrap);
        RefreshSeparators();
        row.UpdateLayout();
    }

    /// <summary>
    /// While an item is being moved the pill captures the mouse, so the tiles never hear that the cursor left them and keep their hover tint
    /// after the drop. Tell every tile (and its parts) the cursor is not over that it has been left.
    /// </summary>
    private void ClearStaleHover()
    {
        void Walk(DependencyObject d)
        {
            if (d is UIElement el)
            {
                var p = Mouse.GetPosition(el);
                bool inside = el is FrameworkElement fe && p.X >= 0 && p.Y >= 0 && p.X <= fe.ActualWidth && p.Y <= fe.ActualHeight;
                if (!inside) el.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = Mouse.MouseLeaveEvent, Source = el });
            }
            for (int i = 0, n = VisualTreeHelper.GetChildrenCount(d); i < n; i++) Walk(VisualTreeHelper.GetChild(d, i));
        }
        foreach (var b in appButtons) { try { Walk(b); } catch { } }
        foreach (var slot in slots) { try { Walk(slot.View); } catch { } }
    }

    private void OnPillUp(object sender, MouseButtonEventArgs e)
    {
        holdTimer.Stop();
        if (!editing) { holdView = null; holdApp = null; return; }

        editing = false;
        pill.ReleaseMouseCapture();
        ClearStaleHover();                                     // the capture swallowed the "mouse left" events: un-highlight tiles the cursor is not over
        Cursor = null;
        if (holdView != null)
        {
            holdView.RenderTransform = savedTransform; holdView.Opacity = 1; holdView.Effect = null; Panel.SetZIndex(holdView, 0);
        }

        if (holdApp != null)
        {
            if (holdApp.Entry.Pinned)
            {
                var pinned = appButtons.Where(b => b.Entry.Pinned).Select(b => b.Entry.Path).ToList();
                pinned.AddRange(S.Pinned.Where(p => !pinned.Contains(p, StringComparer.OrdinalIgnoreCase)));
                S.Pinned = pinned;
                S.Save();
            }
            else
            {
                runOrder.Clear();
                runOrder.AddRange(appButtons.Where(b => !b.Entry.Pinned).Select(b => b.Entry.Path));
            }
            signature = string.Join("|", appButtons.Select(b => b.Entry.Path));
        }
        else
        {
            var ids = slots.Select(t => t.W.Id).ToList();
            ids.AddRange(S.Widgets.Where(id => !ids.Contains(id)));          // keep anything that could not be created
            S.Widgets = ids;
            S.Save();
        }

        holdView = null;
        holdApp = null;
        savedTransform = null;
        e.Handled = true;      // the release must not count as a click on the icon or widget
    }

    private ContextMenu BuildDockMenu()
    {
        var m = new ContextMenu();
        MenuItem Add(string header, Action act, string glyph = "") { var mi = new MenuItem { Header = header, Icon = Gfx.MenuIcon(glyph) }; mi.Click += (_, _) => act(); m.Items.Add(mi); return mi; }
        Add("Settings…", SettingsWindow.ShowSingleton, "\uE713");
        Add("Task Manager", () => Launch("taskmgr.exe"), "\uE9D9");
        Add(S.HideTaskbar ? "Show Windows taskbar" : "Hide Windows taskbar", () => { S.HideTaskbar = !S.HideTaskbar; S.Save(); ApplySettings(); }, "\uE7C4");
        m.Items.Add(new Separator());
        Add("Quit Halobar (restores taskbar)", Program.Quit, "\uE7E8");
        return m;
    }

    private static FrameworkElement Separator(double h) => new System.Windows.Shapes.Rectangle
    {
        Width = 1,
        Height = h * 0.6,
        Fill = Theme.FgDim,
        Opacity = 0.35,
        Margin = new Thickness(6, 0, 6, 0),
        VerticalAlignment = VerticalAlignment.Center,
    };

    private FrameworkElement BuildStart(double h)
    {
        var ring = new System.Windows.Shapes.Ellipse { Width = h * 0.62, Height = h * 0.62, Stroke = Theme.Accent, StrokeThickness = h * 0.11 };
        var core = new System.Windows.Shapes.Ellipse { Width = h * 0.2, Height = h * 0.2, Fill = Theme.Fg };
        var b = new Border
        {
            Width = h,
            Height = h,
            Margin = new Thickness(2, 0, 2, 0),
            CornerRadius = new CornerRadius(h * 0.28),
            Background = Brushes.Transparent,
            Cursor = Cursors.Hand,
            ToolTip = "Start",
            Child = new Grid { Children = { ring, core } },
        };
        b.MouseEnter += (_, _) => Gfx.FadeBg(b, Theme.Hover);
        b.MouseLeave += (_, _) => Gfx.FadeBg(b, Brushes.Transparent);
        b.MouseLeftButtonUp += (_, _) => Native.Key(Native.VK_LWIN);
        return b;
    }

    // ---- apps --------------------------------------------------------------------------------
    private readonly List<string> runOrder = new();   // stable left-to-right order of unpinned running apps

    private void RefreshApps(bool force = false)
    {
        var wins = Native.GetAppWindows();
        var fg = Native.GetForegroundWindow();

        var pinned = S.Pinned.Select(p => new AppEntry { Path = p, Match = IconHelper.ResolveMatch(p), Key = IconHelper.NameKey(p), Pinned = true }).ToList();
        var extras = new Dictionary<string, AppEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var w in wins)
        {
            // 1) same exe path, 2) same exe file name (other install location / version folder),
            // 3) pinned item's name appears in the app's exe or Store-package name (new Outlook, Teams...).
            var e = pinned.FirstOrDefault(x => string.Equals(x.Match, w.ExePath, StringComparison.OrdinalIgnoreCase))
                 ?? pinned.FirstOrDefault(x => x.Match.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                        && string.Equals(System.IO.Path.GetFileName(x.Match), System.IO.Path.GetFileName(w.ExePath), StringComparison.OrdinalIgnoreCase))
                 ?? pinned.FirstOrDefault(x => x.Key.Length >= 4 && w.Info.Contains(x.Key));
            if (e == null && !extras.TryGetValue(w.ExePath, out e))
            {
                e = new AppEntry { Path = w.ExePath, Match = w.ExePath };
                extras[w.ExePath] = e;
            }
            e.Windows.Add(w.Handle); e.Titles.Add(w.Title);
        }

        // Running-but-unpinned apps keep the slot they first appeared in, regardless of z-order or focus.
        runOrder.RemoveAll(k => !extras.ContainsKey(k));
        foreach (var k in extras.Keys) if (!runOrder.Contains(k, StringComparer.OrdinalIgnoreCase)) runOrder.Add(k);
        var entries = pinned.Concat(runOrder.Select(k => extras[k])).Where(x => !HiddenByWidget(x)).ToList();

        var sig = string.Join("|", entries.Select(x => x.Path));
        if (force || sig != signature)
        {
            signature = sig;
            appsPanel.Children.Clear(); appButtons.Clear();
            foreach (var e in entries)
            {
                var b = BuildAppButton(e);
                appButtons.Add(b); appsPanel.Children.Add(b);
            }
            Dispatcher.BeginInvoke(UpdateOverflow, DispatcherPriority.Loaded);       // new buttons: re-check what fits
        }

        // Same apps, same order: only refresh the dots and badges in place (no rebuild, no flicker).
        for (int i = 0; i < entries.Count && i < appButtons.Count; i++)
        {
            appButtons[i].Entry = entries[i];
            SetIndicators(appButtons[i], fg);
        }
    }

    /// <summary>Outlook and Claude get no app icon while their widget is on the bar (the widget opens the app).</summary>
    private static bool HiddenByWidget(AppEntry e)
    {
        string s = (e.Path + "|" + e.Match + "|" + e.Key).ToLowerInvariant();
        bool On(string id) => S.Widgets.Contains(id);
        //if (On("mail") && (s.Contains("outlook") || System.IO.Path.GetFileNameWithoutExtension(e.Path).Equals("olk", StringComparison.OrdinalIgnoreCase))) return true;
        //if (On("claude") && (s.Contains("claude_pzs8") || System.IO.Path.GetFileNameWithoutExtension(e.Path).Equals("claude", StringComparison.OrdinalIgnoreCase))) return true;
        return false;
    }

    /// <summary>A window asked for attention (or stopped): light up its dock icon / widget. Runs only when the flashing set changes.</summary>
    private void OnAttention()
    {
        try
        {
            var fg = Native.GetForegroundWindow();
            foreach (var b in appButtons) SetIndicators(b, fg);
            var exes = Attention.Any ? Attention.FlashingExes() : new List<string>();
            foreach (var w in widgets)
            {
                var keys = w.AppKeys;
                if (keys.Length == 0) continue;
                w.ShowAttention(exes.Any(x => keys.Any(k => x.Contains(k))));
            }
        }
        catch (Exception ex) { Program.Log(ex); }
    }

    private void SetIndicators(AppButton b, IntPtr fg)
    {
        var e = b.Entry;
        bool active = e.Windows.Count > 0 && e.Windows.Contains(fg);
        bool attention = Attention.Any && e.Windows.Any(Attention.IsFlashing);
        string key = $"{e.Windows.Count}|{active}|{attention}|{IsTop}|{S.IconSize}";
        if (b.IndKey == key) return;                                        // nothing changed: do not rebuild the dots every second
        b.IndKey = key;
        b.Indicators.Children.Clear();
        if (e.Windows.Count == 0) return;
        if (attention)
        {
            // Like a flashing taskbar button: an orange tint that pulses (opacity only, capped at 10 fps, so it costs next to nothing).
            var glow = new Border
            {
                CornerRadius = new CornerRadius(S.IconSize * 0.28),
                Background = Gfx.Hex("#70FFA23A"),
                IsHitTestVisible = false,
                BorderBrush = Gfx.Hex("#FFFFA23A"),
                BorderThickness = new Thickness(1.5),
            };
            var pulse = new DoubleAnimation(0.25, 1, TimeSpan.FromMilliseconds(600)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever };
            Timeline.SetDesiredFrameRate(pulse, 10);
            glow.BeginAnimation(OpacityProperty, pulse);
            b.Indicators.Children.Add(glow);
        }
        b.Indicators.Children.Add(new System.Windows.Shapes.Ellipse
        {
            Width = active ? 14 : 5,
            Height = 4,
            Fill = active ? Theme.Accent : Theme.FgDim,
            VerticalAlignment = IsTop ? VerticalAlignment.Top : VerticalAlignment.Bottom,
            Margin = new Thickness(0, IsTop ? -7 : 0, 0, IsTop ? 0 : -7),
            HorizontalAlignment = HorizontalAlignment.Center,
        });
        if (e.Windows.Count > 1)
            b.Indicators.Children.Add(new Border
            {
                // accent-colored circle (fixed width = height) with a bold, centered instance count
                Width = 18,
                Height = 18,
                CornerRadius = new CornerRadius(9),
                Background = Theme.Accent,
                BorderBrush = Gfx.Hex("#33000000"),
                BorderThickness = new Thickness(1),
                SnapsToDevicePixels = true,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, -3, -3, 0),
                Child = new TextBlock
                {
                    Text = e.Windows.Count > 9 ? "9+" : e.Windows.Count.ToString(),
                    FontSize = e.Windows.Count > 9 ? 9 : 10.5,
                    FontWeight = FontWeights.ExtraBold,
                    Foreground = Gfx.Dark,
                    TextAlignment = TextAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            });
    }

    private AppButton BuildAppButton(AppEntry e)
    {
        double h = S.IconSize;
        var grid = new Grid();
        var src = IconHelper.Get(e.Path);
        FrameworkElement icon = src != null
            ? new Image { Source = src, Width = h * 0.86, Height = h * 0.86, VerticalAlignment = VerticalAlignment.Center }
            : new TextBlock { Text = "▣", FontSize = h * 0.6, Foreground = Theme.Fg, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        if (icon is Image) RenderOptions.SetBitmapScalingMode(icon, BitmapScalingMode.HighQuality);
        grid.Children.Add(icon);
        var indicators = new Grid();
        grid.Children.Add(indicators);

        var b = new AppButton
        {
            Entry = e,
            Indicators = indicators,
            Width = h + 4,
            Height = h,
            Margin = new Thickness(1, 0, 1, 0),
            CornerRadius = new CornerRadius(h * 0.28),
            Background = Brushes.Transparent,
            Cursor = Cursors.Hand,
            Child = grid,
            RenderTransformOrigin = new Point(0.5, IsTop ? 0 : 1),
            ToolTip = System.IO.Path.GetFileNameWithoutExtension(e.Path),
            ContextMenu = new ContextMenu(),
        };
        var group = new TransformGroup();
        group.Children.Add(b.Scale); group.Children.Add(b.Rot); group.Children.Add(b.Lift); group.Children.Add(b.Wave);
        b.RenderTransform = group;
        // Hover: live previews of the app's windows (replaces the old Chrome-tabs and Outlook-meetings cards on these icons).
        WindowPreview.Attach(b, () => b.Entry, () => PopupWindow.IsOpen || b.ContextMenu.IsOpen || editing);
        b.MouseEnter += (_, _) => ToolTipService.SetIsEnabled(b, b.Entry.Windows.Count == 0);      // name tooltip only when there is no preview to show
        b.MouseEnter += (_, _) => PlayEnterAnimation(b);
        b.MouseEnter += (_, _) => Gfx.FadeBg(b, Theme.Hover);
        b.MouseLeave += (_, _) => Gfx.FadeBg(b, Brushes.Transparent);
        b.MouseLeftButtonUp += (_, _) => { if (!editing) PlayClickAnimation((FrameworkElement)b.Child); Activate(b.Entry, b); };
        b.MouseDown += (_, ev) => { if (ev.ChangedButton == MouseButton.Middle) Launch(b.Entry.Path); };
        b.ContextMenuOpening += (_, _) => { try { RefreshApps(); } catch { } FillMenu(b.ContextMenu, b.Entry); };       // fresh window titles for the menu
        return b;
    }

    private void FillMenu(ContextMenu m, AppEntry e)
    {
        m.Items.Clear();
        string name = System.IO.Path.GetFileNameWithoutExtension(e.Path);
        var appIcon = IconHelper.Get(e.Path);

        MenuItem Item(string header, Action act, string? glyph = null, bool appGlyph = false)
        {
            var mi = new MenuItem { Header = header };
            if (appGlyph && appIcon != null) mi.Icon = new Image { Source = appIcon, Width = 16, Height = 16 };
            else if (glyph != null) mi.Icon = new TextBlock { Text = glyph, FontFamily = Gfx.IconFont, FontSize = 14, HorizontalAlignment = HorizontalAlignment.Center };
            mi.Click += (_, _) => act();
            m.Items.Add(mi); return mi;
        }
        void Heading(string text) => m.Items.Add(new MenuItem { Header = text, IsEnabled = false, FontWeight = FontWeights.SemiBold });

        // ---- Tasks (the things you can start) ----------------------------------------------------------
        Heading("Tasks");
        Item("New window", () => Launch(e.Path), appGlyph: true);
        string exe = name.ToLowerInvariant();
        var (jlTasks, jlRecent) = JumpList.Get(e.Windows, e.Path);     // the app's own taskbar jump list
        void Open(string lnk) { try { Process.Start(new ProcessStartInfo(lnk) { UseShellExecute = true }); } catch { } }
        string Clip(string t) => t.Length > 46 ? t[..45] + "…" : t;
        foreach (var t in jlTasks.Where(t => !t.Title.Equals("New window", StringComparison.OrdinalIgnoreCase)))
            Item(Clip(t.Title), () => Open(t.LinkPath), "\uE710");
        if (jlTasks.Count == 0)
        {
            if (exe == "chrome") Item("New Incognito window", () => LaunchWith(e.Path, "--incognito"), "");
            else if (exe == "msedge") Item("New InPrivate window", () => LaunchWith(e.Path, "-inprivate"), "");
            else if (exe == "firefox") Item("New private window", () => LaunchWith(e.Path, "-private-window"), "");
        }
        if (jlRecent.Count > 0)
        {
            m.Items.Add(new Separator());
            Heading("Recent");
            foreach (var r in jlRecent) Item(Clip(r.Title), () => Open(r.LinkPath), "\uE81C");
        }

        // ---- open windows of this app (click to switch) ------------------------------------------------
        if (e.Windows.Count > 0)
        {
            m.Items.Add(new Separator());
            Heading(e.Windows.Count > 1 ? "Open windows" : "Open window");
            for (int i = 0; i < e.Windows.Count && i < 8; i++)
            {
                var h = e.Windows[i];
                string title = e.Titles.Count > i && !string.IsNullOrWhiteSpace(e.Titles[i]) ? e.Titles[i] : name;
                if (title.Length > 46) title = title[..45] + "…";
                Item(title, () => Native.FocusWindow(h), appGlyph: true);
            }
        }

        // ---- dock and window actions ---------------------------------------------------------------------
        m.Items.Add(new Separator());
        if (e.Pinned)
        {
            Item("Unpin from dock", () => { S.Pinned.Remove(e.Path); S.Save(); RefreshApps(true); }, "");
            int i = S.Pinned.IndexOf(e.Path);
            if (i > 0) Item("Move left", () => Move(i, i - 1), "");
            if (i >= 0 && i < S.Pinned.Count - 1) Item("Move right", () => Move(i, i + 1), "");
        }
        else Item("Pin to dock", () => { S.Pinned.Add(e.Path); S.Save(); RefreshApps(true); }, "");

        if (e.Windows.Count > 0)
        {
            if (e.Path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                Item("End task", () => EndTask(e), "");
            Item(e.Windows.Count > 1 ? "Close all windows" : "Close window", () =>
            { foreach (var w in e.Windows) Native.PostMessage(w, Native.WM_CLOSE, IntPtr.Zero, IntPtr.Zero); }, "");
        }
    }

    private static void LaunchWith(string path, string args)
    {
        try { Process.Start(new ProcessStartInfo(path, args) { UseShellExecute = true }); } catch { }
    }

    /// <summary>Force-closes every process of the app (like Task Manager's End task).</summary>
    private static void EndTask(AppEntry e)
    {
        try
        {
            foreach (var p in Process.GetProcessesByName(System.IO.Path.GetFileNameWithoutExtension(e.Path)))
            {
                try { if (string.Equals(p.MainModule?.FileName, e.Match, StringComparison.OrdinalIgnoreCase) || e.Windows.Count > 0) p.Kill(true); } catch { }
            }
        }
        catch { }
    }

    private void Move(int from, int to)
    {
        var item = S.Pinned[from]; S.Pinned.RemoveAt(from); S.Pinned.Insert(to, item); S.Save(); RefreshApps(true);
    }

    private static void Launch(string path)
    {
        try { Process.Start(new ProcessStartInfo(IconHelper.ResolveAppsFolder(path)) { UseShellExecute = true }); } catch { }
    }

    // Pressing the dock activates Halobar's own window, so the app that was in front a moment ago is
    // remembered here (sampled every ~90 ms) and used to decide between "minimize" and "bring to front".
    private IntPtr lastExternalFg;

    private void TrackForeground()
    {
        var fg = Native.GetForegroundWindow();
        if (fg == IntPtr.Zero) return;
        Native.GetWindowThreadProcessId(fg, out uint pid);
        if (pid != Environment.ProcessId) lastExternalFg = fg;
    }

    private void Activate(AppEntry e, FrameworkElement? anchor = null)
    {
        // Several windows open: let the user pick one from the thumbnails instead of cycling blindly.
        if (anchor != null && e.Windows.Count > 1) { WindowPreview.ShowFor(anchor, e); return; }
        if (!ToggleOrFocus(e.Windows)) Launch(e.Path);
    }

    /// <summary>
    /// Minimizes the app if it is already in front, otherwise restores and raises it (cycling when it has several
    /// windows). Returns false when it has no windows, so the caller can launch it instead.
    /// </summary>
    public bool ToggleOrFocus(IReadOnlyList<IntPtr> windows)
    {
        if (windows.Count == 0) return false;

        var front = lastExternalFg;
        bool isFront = front != IntPtr.Zero && windows.Contains(front) && !Native.IsIconic(front);
        if (isFront)
        {
            // Already open and in front (normal or maximized): minimize it (all of its windows if it has several).
            foreach (var w in windows) if (!Native.IsIconic(w)) Native.ShowWindow(w, 6);
            lastExternalFg = IntPtr.Zero;
            return true;
        }

        // Not in front (behind other windows or minimized): restore and raise. Several windows: cycle.
        int idx = -1;
        for (int i = 0; i < windows.Count; i++) if (windows[i] == front) idx = i;
        var target = windows[(idx + 1) % windows.Count];
        if (!Native.FocusWindow(target) && !Native.IsElevated())
        {
            var ans = MessageBox.Show(
                "This app is running as Administrator, so Windows prevents Halobar from restoring it.\n\nRestart Halobar as Administrator?",
                "Halobar", MessageBoxButton.YesNo, MessageBoxImage.Information);
            if (ans == MessageBoxResult.Yes && Environment.ProcessPath is string exe)
            {
                try
                {
                    Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, Verb = "runas" });
                    Application.Current.Shutdown();
                }
                catch { }
            }
            return true;
        }
        lastExternalFg = target;
        return true;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] files) return;
        foreach (var f in files) if (!S.Pinned.Contains(f, StringComparer.OrdinalIgnoreCase)) S.Pinned.Add(f);
        S.Save(); RefreshApps(true);
    }

    // ---- hover animations --------------------------------------------------------------------
    // Settings → Animation: None, Zoom (icons grow toward the cursor), Lift (icons rise), Glow (icons light up),
    // Bounce and Wobble (a short one-shot animation when the cursor enters an icon). Continuous modes set targets
    // from the cursor and a per-frame exponential ease carries every icon there; icons never change position
    // in the layout, so nothing reflows.
    private bool animating;
    private TimeSpan lastFrame;

    private void Magnify(Point? p)
    {
        var mode = S.Animation;
        if (appButtons.Count == 0 || mode is not ("Zoom" or "Lift" or "Glow" or "Liquid")) return;
        double range = S.IconSize * 2.4;
        foreach (var b in appButtons)
        {
            double t = 0;
            if (p is Point pt && b.IsVisible)
            {
                var c = b.TranslatePoint(new Point(b.ActualWidth / 2, 0), pill);
                double x = 1 - Math.Abs(pt.X - c.X) / range;
                if (x > 0) t = x * x * (3 - 2 * x);                    // smoothstep falloff
            }
            switch (mode)
            {
                case "Zoom": b.TargetScale = 1 + 0.32 * t; b.TargetLift = (IsTop ? 1 : -1) * 0.06 * S.IconSize * t; b.TargetGlow = 0; break;
                case "Liquid": b.TargetScale = 1 + 0.12 * t; b.TargetLift = (IsTop ? 1 : -1) * 0.03 * S.IconSize * t; b.TargetGlow = 0; break;
                case "Lift": b.TargetScale = 1 + 0.08 * t; b.TargetLift = (IsTop ? 1 : -1) * 0.2 * S.IconSize * t; b.TargetGlow = 0; break;
                default: b.TargetScale = 1 + 0.07 * t; b.TargetLift = 0; b.TargetGlow = t; break;     // Glow
            }
        }
        if (!animating) { animating = true; lastFrame = TimeSpan.Zero; CompositionTarget.Rendering += OnFrame; }
    }

    // ---- liquid glass hover ------------------------------------------------------------------
    // Animation "Liquid": the bar behaves like a pane of clear water. While the cursor is over it, a gentle ripple
    // travels outward from the cursor and lifts and lowers every icon and widget a few pixels as it passes (stronger
    // while the cursor moves, calmer at rest), a soft light follows the cursor across the glass, and a faint highlight
    // runs along the top edge. Nothing is drawn behind the items; leaving the bar lets the water settle.
    private readonly Canvas liquidLayer = new();
    private readonly Border sheen = new();                    // soft light under the cursor
    private readonly Border gloss = new();                    // highlight along the top edge
    private double lqCx, lqTarget, lqPrevCx, lqStrength, lqSpeed, lqTime;
    private bool lqHover, lqRunning;
    private TimeSpan lqLast;

    private void StyleGlass()
    {
        double h = PillHeight;
        sheen.Width = Math.Max(160, S.IconSize * 5); sheen.Height = h; sheen.CornerRadius = new CornerRadius(h / 2);
        sheen.Background = new RadialGradientBrush
        {
            GradientStops = { new GradientStop(Color.FromArgb(0x3A, 255, 255, 255), 0), new GradientStop(Color.FromArgb(0x12, 255, 255, 255), 0.55), new GradientStop(Color.FromArgb(0, 255, 255, 255), 1) },
        };
        sheen.IsHitTestVisible = false; sheen.Opacity = 0; sheen.Visibility = Visibility.Collapsed;
        gloss.CornerRadius = new CornerRadius(Math.Max(0, pill.CornerRadius.TopLeft - 1));
        gloss.Margin = new Thickness(1);
        gloss.Background = new LinearGradientBrush(new GradientStopCollection
        {
            new GradientStop(Color.FromArgb(0x30, 255, 255, 255), 0), new GradientStop(Color.FromArgb(0x0C, 255, 255, 255), 0.35), new GradientStop(Color.FromArgb(0, 255, 255, 255), 0.6),
        }, new Point(0.5, IsTop ? 1 : 0), new Point(0.5, IsTop ? 0 : 1));
        gloss.IsHitTestVisible = false; gloss.Opacity = 0; gloss.Visibility = Visibility.Collapsed;
    }

    private void LiquidTrack(Point? p)
    {
        if (S.Animation != "Liquid" || editing || p == null) { if (lqHover) { lqHover = false; StartLiquid(); } return; }
        lqTarget = p.Value.X;
        if (!lqHover && lqStrength < 0.03) { lqCx = lqPrevCx = lqTarget; }
        lqHover = true;
        StartLiquid();
    }

    private void StartLiquid()
    {
        if (lqRunning) return;
        lqRunning = true; lqLast = TimeSpan.Zero;
        sheen.Visibility = Visibility.Visible; gloss.Visibility = Visibility.Visible;
        CompositionTarget.Rendering += OnLiquidFrame;
    }

    private void OnLiquidFrame(object? sender, EventArgs e)
    {
        var now = ((RenderingEventArgs)e).RenderingTime;
        double dt = lqLast == TimeSpan.Zero ? 0.016 : Math.Clamp((now - lqLast).TotalSeconds, 0.001, 0.05);
        lqLast = now; lqTime += dt;

        lqCx += (lqTarget - lqCx) * (1 - Math.Exp(-dt * 16));
        lqSpeed += (Math.Abs(lqCx - lqPrevCx) / dt - lqSpeed) * (1 - Math.Exp(-dt * 7));
        lqPrevCx = lqCx;
        lqStrength += ((lqHover ? 1 : 0) - lqStrength) * (1 - Math.Exp(-dt * (lqHover ? 9 : 4.5)));

        double icon = S.IconSize;
        double amp = icon * 0.085 * lqStrength * (0.45 + 0.55 * Math.Clamp(lqSpeed / 700, 0, 1));      // a few pixels: livelier while the cursor moves
        double k = 2 * Math.PI / (icon * 3.4), omega = 2 * Math.PI * 1.5, sigma = icon * 2.7, dir = IsTop ? 1 : -1;
        double Wave(double x) { double d = Math.Abs(x - lqCx); return dir * amp * Math.Exp(-(d * d) / (sigma * sigma)) * Math.Sin(k * d - omega * lqTime); }

        foreach (var b in appButtons)
        {
            if (!b.IsVisible || b.ActualWidth < 1) { b.Wave.Y = 0; continue; }
            try { b.Wave.Y = Wave(b.TranslatePoint(new Point(b.ActualWidth / 2, 0), liquidLayer).X); } catch { b.Wave.Y = 0; }
        }
        foreach (var s in slots)
        {
            if (!s.Wrap.IsVisible || s.Wrap.ActualWidth < 1) { s.Wave.Y = 0; continue; }
            try { s.Wave.Y = Wave(s.Wrap.TranslatePoint(new Point(s.Wrap.ActualWidth / 2, 0), liquidLayer).X) * 0.8; } catch { s.Wave.Y = 0; }
        }

        Canvas.SetLeft(sheen, lqCx - sheen.Width / 2);
        sheen.Opacity = lqStrength; gloss.Opacity = lqStrength;

        if (!lqHover && lqStrength < 0.01)
        {
            foreach (var b in appButtons) b.Wave.Y = 0;
            foreach (var s in slots) s.Wave.Y = 0;
            sheen.Visibility = Visibility.Collapsed; gloss.Visibility = Visibility.Collapsed; lqStrength = 0;
            CompositionTarget.Rendering -= OnLiquidFrame; lqRunning = false;
        }
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        var now = ((RenderingEventArgs)e).RenderingTime;
        double dt = lastFrame == TimeSpan.Zero ? 0.016 : Math.Clamp((now - lastFrame).TotalSeconds, 0.001, 0.05);
        lastFrame = now;
        double k = 1 - Math.Exp(-dt * 16);
        bool moving = false;
        foreach (var b in appButtons)
        {
            double cur = b.Scale.ScaleX, diff = b.TargetScale - cur;
            if (Math.Abs(diff) > 0.002) { cur += diff * k; moving = true; } else cur = b.TargetScale;
            b.Scale.ScaleX = b.Scale.ScaleY = cur;

            if (b.TargetLift != 0 || Math.Abs(b.Lift.Y) > 0.01)
            {
                double ly = b.Lift.Y, ld = b.TargetLift - ly;
                if (Math.Abs(ld) > 0.05) { ly += ld * k; moving = true; } else ly = b.TargetLift;
                b.Lift.Y = ly;
            }

            if (b.TargetGlow > 0 || b.Glow > 0.01)
            {
                double gd = b.TargetGlow - b.Glow;
                if (Math.Abs(gd) > 0.01) { b.Glow += gd * k; moving = true; } else b.Glow = b.TargetGlow;
                if (b.Glow > 0.02)
                {
                    b.GlowFx ??= new DropShadowEffect { Color = Theme.AccentColor, ShadowDepth = 0 };
                    b.GlowFx.BlurRadius = 6 + 18 * b.Glow; b.GlowFx.Opacity = 0.95 * b.Glow;
                    if (b.Effect != b.GlowFx) b.Effect = b.GlowFx;
                }
                else if (b.Effect != null) b.Effect = null;
            }
            Panel.SetZIndex(b, (int)(cur * 100));
        }
        if (!moving) { CompositionTarget.Rendering -= OnFrame; animating = false; }
    }

    private void PlayEnterAnimation(AppButton b)
    {
        if (editing) return;
        double dir = IsTop ? 1 : -1;
        switch (S.Animation)
        {
            case "Bounce":
                {
                    var a = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromMilliseconds(560), FillBehavior = FillBehavior.Stop };
                    a.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromPercent(0)));
                    a.KeyFrames.Add(new EasingDoubleKeyFrame(dir * 0.3 * S.IconSize, KeyTime.FromPercent(0.28), new QuadraticEase { EasingMode = EasingMode.EaseOut }));
                    a.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromPercent(0.55), new QuadraticEase { EasingMode = EasingMode.EaseIn }));
                    a.KeyFrames.Add(new EasingDoubleKeyFrame(dir * 0.12 * S.IconSize, KeyTime.FromPercent(0.75), new QuadraticEase { EasingMode = EasingMode.EaseOut }));
                    a.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromPercent(1), new QuadraticEase { EasingMode = EasingMode.EaseIn }));
                    b.Lift.BeginAnimation(TranslateTransform.YProperty, a);
                    break;
                }
            case "Wobble":
                {
                    var a = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromMilliseconds(520), FillBehavior = FillBehavior.Stop };
                    double[] angles = { 0, -12, 10, -7, 4, 0 };
                    for (int i = 0; i < angles.Length; i++)
                        a.KeyFrames.Add(new EasingDoubleKeyFrame(angles[i], KeyTime.FromPercent(i / (double)(angles.Length - 1)), new SineEase { EasingMode = EasingMode.EaseInOut }));
                    b.Rot.CenterX = (S.IconSize + 4) / 2.0; b.Rot.CenterY = IsTop ? 0 : S.IconSize;
                    b.Rot.BeginAnimation(RotateTransform.AngleProperty, a);
                    break;
                }
        }
    }

    private void PlayClickAnimation(FrameworkElement target)
    {
        if (target == null) return;
        target.RenderTransformOrigin = new Point(0.5, 0.5);
        ScaleTransform scale;
        TranslateTransform lift;
        if (target.Tag is ValueTuple<ScaleTransform, TranslateTransform> pair)
        {
            scale = pair.Item1;
            lift = pair.Item2;
        }
        else
        {
            scale = new ScaleTransform(1, 1);
            lift = new TranslateTransform(0, 0);
            var group = new TransformGroup();
            if (target.RenderTransform is Transform existing && existing != Transform.Identity) group.Children.Add(existing);
            group.Children.Add(scale);
            group.Children.Add(lift);
            target.RenderTransform = group;
            target.Tag = (scale, lift);
        }

        double dir = IsTop ? 1 : -1;
        var dur = TimeSpan.FromMilliseconds(280);
        var sAnim = new DoubleAnimationUsingKeyFrames { Duration = dur, FillBehavior = FillBehavior.Stop };
        sAnim.KeyFrames.Add(new EasingDoubleKeyFrame(1.00, KeyTime.FromPercent(0.0)));
        sAnim.KeyFrames.Add(new EasingDoubleKeyFrame(0.92, KeyTime.FromPercent(0.3), new CubicEase { EasingMode = EasingMode.EaseOut }));
        sAnim.KeyFrames.Add(new EasingDoubleKeyFrame(1.00, KeyTime.FromPercent(1.0),  new CubicEase { EasingMode = EasingMode.EaseOut }));
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, sAnim);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, sAnim);

        var yAnim = new DoubleAnimationUsingKeyFrames { Duration = dur, FillBehavior = FillBehavior.Stop };
        yAnim.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromPercent(0.0)));
        yAnim.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromPercent(1.0)));
        lift.BeginAnimation(TranslateTransform.YProperty, yAnim);
    }

    // ---- apps that do not fit: a small arrow lists them ------------------------------------------------
    private Border overflowBtn = new();

    private Border BuildOverflowButton(double h)
    {
        var b = new Border
        {
            Width = h * 0.42,
            Height = h,
            Margin = new Thickness(1, 0, 3, 0),
            CornerRadius = new CornerRadius(h * 0.28),
            Background = Brushes.Transparent,
            Cursor = Cursors.Hand,
            Visibility = Visibility.Collapsed,
            Child = Gfx.Glyph("", h * 0.3, Theme.Fg),            // chevron
        };
        b.MouseEnter += (_, _) => Gfx.FadeBg(b, Theme.Hover);
        b.MouseLeave += (_, _) => Gfx.FadeBg(b, Brushes.Transparent);
        b.MouseLeftButtonUp += (_, _) => ShowHiddenApps();
        return b;
    }

    /// <summary>Hides the apps that would run off the screen and shows the arrow when any were hidden.</summary>
    private void UpdateOverflow()
    {
        if (appButtons.Count == 0 || !IsLoaded) return;
        double h = S.IconSize, slot = h + 6;                                    // one app icon: width + margins
        double allowed = Width - 24;                                            // the window is as wide as the screen
        double chrome = pill.Padding.Left + pill.Padding.Right + 2;
        // Width of everything except the app icons and the arrow. Measured with unlimited room, because WPF
        // caps a panel's DesiredSize at the space it was offered, which would hide the real overflow.
        double fixedWidth = 0;
        foreach (UIElement c in row.Children)
        {
            if (c == appsPanel || c == overflowBtn || c.Visibility == Visibility.Collapsed) continue;
            c.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            fixedWidth += c.DesiredSize.Width;
        }
        if (fixedWidth <= 0) return;                                                         // not measured yet

        double arrowW = h * 0.42 + 4;
        double space = allowed - chrome - fixedWidth;
        int fit = (int)Math.Floor(space / slot);
        if (fit < appButtons.Count) fit = Math.Max(0, (int)Math.Floor((space - arrowW) / slot));   // leave room for the arrow
        else fit = appButtons.Count;
        bool overflow = fit < appButtons.Count;
        for (int i = 0; i < appButtons.Count; i++)
        {
            var want = i < fit ? Visibility.Visible : Visibility.Collapsed;
            if (appButtons[i].Visibility != want) appButtons[i].Visibility = want;
        }
        var arrowWant = overflow ? Visibility.Visible : Visibility.Collapsed;
        if (overflowBtn.Visibility != arrowWant) overflowBtn.Visibility = arrowWant;
        overflowBtn.ToolTip = overflow ? $"{appButtons.Count - fit} more app{(appButtons.Count - fit == 1 ? "" : "s")}" : null;
    }

    private void ShowHiddenApps()
    {
        var hidden = appButtons.Where(b => b.Visibility != Visibility.Visible).Select(b => b.Entry).ToList();
        if (hidden.Count == 0) return;

        var root = new StackPanel { Width = 330 };
        root.Children.Add(Gfx.Txt("More apps", 15, Theme.Fg, true));
        var grid = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        root.Children.Add(new ScrollViewer { MaxHeight = 320, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = grid });
        foreach (var e in hidden)
        {
            var src = IconHelper.Get(e.Path);
            FrameworkElement icon = src != null
                ? new Image { Source = src, Width = 34, Height = 34, HorizontalAlignment = HorizontalAlignment.Center }
                : new TextBlock { Text = "▣", FontSize = 26, Foreground = Theme.Fg, HorizontalAlignment = HorizontalAlignment.Center };
            if (icon is Image) RenderOptions.SetBitmapScalingMode(icon, BitmapScalingMode.HighQuality);
            var label = Gfx.Txt(System.IO.Path.GetFileNameWithoutExtension(e.Path), 10, Theme.FgDim);
            label.TextAlignment = TextAlignment.Center; label.HorizontalAlignment = HorizontalAlignment.Center; label.Margin = new Thickness(0, 4, 0, 0);
            var sp = new StackPanel(); sp.Children.Add(icon); sp.Children.Add(label);
            if (e.Windows.Count > 0)                                           // running: small dot
                sp.Children.Add(new System.Windows.Shapes.Ellipse { Width = 5, Height = 5, Fill = Theme.Accent, Margin = new Thickness(0, 2, 0, 0) });
            var tile = new Border { Width = 70, Height = 74, CornerRadius = new CornerRadius(12), Background = Brushes.Transparent, Padding = new Thickness(4, 8, 4, 4), Cursor = Cursors.Hand, Child = sp, ToolTip = e.Path };
            tile.MouseEnter += (_, _) => Gfx.FadeBg(tile, Theme.Hover);
            tile.MouseLeave += (_, _) => Gfx.FadeBg(tile, Brushes.Transparent);
            var entry = e;
            tile.MouseLeftButtonUp += (_, _) => { Window.GetWindow(tile)?.Close(); Activate(entry); };
            grid.Children.Add(tile);
        }
        PopupWindow.ShowFor(overflowBtn, root);
    }

    // ---- timers ------------------------------------------------------------------------------
    private int tickCount;

    private void OnTick()
    {
        if (widgets.Any(w => w.UsesScreenTime)) { try { ScreenTime.Tick(); } catch (Exception ex) { Program.Log(ex); } }     // only sampled while a widget shows it
        if (Visibility == Visibility.Visible)                              // dock hidden (full-screen app): nothing to display, so nothing to read
        {
            if (!IsSecondary) { try { WindowSnapshots.Capture(lastExternalFg); } catch { } }        // last picture of the window in front, for previews after it is minimized (rate-limited inside)
            foreach (var w in widgets) { try { w.Tick(); } catch (Exception ex) { Program.Log(ex); } }
            try { if (tickCount % 10 == 0) RefreshApps(); } catch (Exception ex) { Program.Log(ex); }          // events drive this; every 10 s is only a safety net
            try { if (tickCount++ % 3 == 0) UpdateOverflow(); } catch (Exception ex) { Program.Log(ex); }     // measuring every child each second is wasteful; widths change slowly
        }
        if (Visibility != Visibility.Visible) Visibility = Visibility.Visible;
        RunGuard();                                                         // 1 s safety net behind the event-driven guard
    }

    /// <summary>The dock bar's rectangle in screen pixels.</summary>
    public Rect BarRect()
    {
        var tl = pill.PointToScreen(new Point(0, 0));
        double dpiScale = dpi;
        return new Rect(tl.X, tl.Y, pill.ActualWidth * dpiScale, pill.ActualHeight * dpiScale);
    }

    private void OnHover()
    {
        try { TrackForeground(); HoverCore(); } catch (Exception ex) { Program.Log(ex); }
    }

    private void HoverCore()
    {
        if (!S.AutoHide || Visibility != Visibility.Visible) return;
        Native.GetCursorPos(out var pt);
        var scr = TargetBounds;
        bool atEdge = pt.X >= scr.Left && pt.X < scr.Right && (IsTop ? pt.Y <= scr.Top : pt.Y >= scr.Bottom - 1);

        if (slidOut) { if (atEdge) Slide(false); return; }

        var tl = pill.PointToScreen(new Point(0, 0));
        var zone = new Rect(tl.X - 14, tl.Y - 14, pill.ActualWidth * dpi + 28, pill.ActualHeight * dpi + 28);
        if (zone.Contains(pt.X, pt.Y) || atEdge || PopupWindow.IsOpen) lastInside = DateTime.Now;
        else if ((DateTime.Now - lastInside).TotalMilliseconds > 500) Slide(true);
    }

    // ---- keep every other app's window clear of the dock's strip -----------------------------------
    // Event driven: Windows tells us when a window is shown, moved, resized, restored or focused; nothing runs while idle.
    private const uint EVENT_SYSTEM_FOREGROUND = 0x0003, EVENT_SYSTEM_MOVESIZEEND = 0x000B, EVENT_SYSTEM_MINIMIZESTART = 0x0016, EVENT_SYSTEM_MINIMIZEEND = 0x0017,
                       EVENT_OBJECT_DESTROY = 0x8001, EVENT_OBJECT_SHOW = 0x8002, EVENT_OBJECT_HIDE = 0x8003, EVENT_OBJECT_LOCATIONCHANGE = 0x800B, EVENT_OBJECT_NAMECHANGE = 0x800C,
                       WINEVENT_OUTOFCONTEXT = 0, WINEVENT_SKIPOWNPROCESS = 2;

    private void InstallWindowHooks()
    {
        winHookProc = (_, evt, h, idObject, idChild, _, _) =>
        {
            if (h == IntPtr.Zero || idObject != 0 || idChild != 0) return;          // only whole windows (not the cursor, carets or controls)
            switch (evt)
            {
                case EVENT_SYSTEM_FOREGROUND:
                    Native.GetWindowThreadProcessId(h, out uint fpid);
                    if (fpid != Environment.ProcessId) lastExternalFg = h;           // what "minimize or raise?" compares against
                    RequestGuard(); RequestClamp(); RequestRefresh();
                    break;
                case EVENT_OBJECT_LOCATIONCHANGE: RequestClamp(); RequestGuard(); break;
                case EVENT_OBJECT_SHOW: RequestGuard(); RequestClamp(); RequestRefresh(); break;       // includes Explorer showing its taskbar again
                case EVENT_SYSTEM_MINIMIZEEND: RequestGuard(); RequestClamp(); RequestRefresh(); break;
                case EVENT_SYSTEM_MOVESIZEEND: RequestClamp(); RequestGuard(); break;
                default: RequestRefresh(); break;                                   // hide, destroy, minimize, title change
            }
        };
        foreach (var e in new[] { EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_MOVESIZEEND, EVENT_SYSTEM_MINIMIZESTART, EVENT_SYSTEM_MINIMIZEEND,
                                  EVENT_OBJECT_DESTROY, EVENT_OBJECT_SHOW, EVENT_OBJECT_HIDE, EVENT_OBJECT_LOCATIONCHANGE, EVENT_OBJECT_NAMECHANGE })
        {
            var hook = Native.SetWinEventHook(e, e, IntPtr.Zero, winHookProc, 0, 0, WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
            if (hook != IntPtr.Zero) winHooks.Add(hook);
        }
    }

    private void RemoveWindowHooks()
    {
        foreach (var hook in winHooks) Native.UnhookWinEvent(hook);
        winHooks.Clear();
    }

    private void RequestClamp()
    {
        if (!clamp.IsEnabled) clamp.Start();
    }

    private void ClampWindows()
    {
        if (hwnd == IntPtr.Zero || Visibility != Visibility.Visible || S.AutoHide || !registered || stripPx <= 0 || editing) return;
        if ((Native.GetAsyncKeyState(0x01) & 0x8000) != 0) return;           // never fight a window while the user drags or resizes it
        var scr = TargetBounds;
        int areaTop = IsTop ? scr.Top + stripPx : scr.Top, areaBottom = IsTop ? scr.Bottom : scr.Bottom - stripPx;
        uint self = (uint)Environment.ProcessId;
        var fixes = new List<(IntPtr h, Native.RECT win, Native.RECT vis, bool zoomed)>();
        Native.EnumWindows((h, _) =>
        {
            try
            {
                if (!Native.IsWindowVisible(h) || Native.IsIconic(h)) return true;
                int ex = Native.GetWindowLong(h, Native.GWL_EXSTYLE);
                if ((ex & (Native.WS_EX_TOOLWINDOW | Native.WS_EX_TOPMOST)) != 0 && (ex & Native.WS_EX_APPWINDOW) == 0) return true;
                if (Native.GetWindow(h, 4) != IntPtr.Zero) return true;         // owned popups and dialogs
                if (Native.GetWindowTextLength(h) == 0) return true;
                if (Native.DwmGetWindowAttribute(h, 14, out int cloaked, 4) == 0 && cloaked != 0) return true;
                Native.GetWindowThreadProcessId(h, out uint pid);
                if (pid == self) return true;
                var cls = new System.Text.StringBuilder(64); Native.GetClassName(h, cls, 64);
                if (cls.ToString() is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return true;
                if (!Native.GetWindowRect(h, out var win)) return true;
                if (Native.DwmGetWindowAttribute(h, 9, out Native.RECT vis, 16) != 0) vis = win;
                int cx = (vis.Left + vis.Right) / 2, cy = (vis.Top + vis.Bottom) / 2;
                if (cx < scr.Left || cx >= scr.Right || cy < scr.Top || cy >= scr.Bottom) return true;     // lives on another monitor
                int vh = vis.Bottom - vis.Top;
                if (vh < 120) return true;
                bool zoomed = Native.IsZoomed(h);
                bool framed = (Native.GetWindowLong(h, Native.GWL_STYLE) & Native.WS_THICKFRAME) != 0;
                // True full screen (F11, video, game) drops the resize frame; a framed window that merely fills the screen is not full screen and must stay above the dock.
                if (!framed && vis.Left <= scr.Left && vis.Top <= scr.Top && vis.Right >= scr.Right && vis.Bottom >= scr.Bottom) return true;
                bool overlaps = IsTop ? vis.Top < areaTop : vis.Bottom > areaBottom;
                if (overlaps) fixes.Add((h, win, vis, zoomed));
            }
            catch { }
            return true;
        }, IntPtr.Zero);

        foreach (var (h, win, vis, zoomed) in fixes)
        {
            int l, t, r, b;
            if (zoomed || (vis.Left <= scr.Left && vis.Right >= scr.Right)) { l = scr.Left; r = scr.Right; t = areaTop; b = areaBottom; }
            else
            {
                int areaH = areaBottom - areaTop, newH = Math.Min(vis.Bottom - vis.Top, areaH);
                l = vis.Left; r = vis.Right;
                t = Math.Clamp(vis.Top, areaTop, areaBottom - newH); b = t + newH;
            }
            int x = l - (vis.Left - win.Left), y = t - (vis.Top - win.Top);
            int w = (r - l) + ((win.Right - win.Left) - (vis.Right - vis.Left)), hh = (b - t) + ((win.Bottom - win.Top) - (vis.Bottom - vis.Top));
            if (Math.Abs(x - win.Left) < 2 && Math.Abs(y - win.Top) < 2 && Math.Abs(w - (win.Right - win.Left)) < 2 && Math.Abs(hh - (win.Bottom - win.Top)) < 2) continue;
            Native.SetWindowPos(h, IntPtr.Zero, x, y, w, hh, Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
        }
    }

    private void Slide(bool hide)
    {
        slidOut = hide;
        slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(hide ? HiddenOffset() : 0, TimeSpan.FromMilliseconds(180))
        { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        lastInside = DateTime.Now;
    }
}















