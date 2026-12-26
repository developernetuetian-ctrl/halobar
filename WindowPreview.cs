using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace Halobar;

/// <summary>Live thumbnails of an app's open windows (DWM thumbnails), shown when the cursor rests on its dock icon.</summary>
internal sealed class WindowPreview : Window
{
    [StructLayout(LayoutKind.Sequential)] private struct DwmSize { public int cx, cy; }
    [StructLayout(LayoutKind.Sequential)]
    private struct DwmThumbProps
    {
        public uint Flags; public Native.RECT Dest; public Native.RECT Src; public byte Opacity;
        [MarshalAs(UnmanagedType.Bool)] public bool Visible; [MarshalAs(UnmanagedType.Bool)] public bool SourceClientOnly;
    }
    [DllImport("dwmapi.dll")] private static extern int DwmRegisterThumbnail(IntPtr dest, IntPtr src, out IntPtr thumb);
    [DllImport("dwmapi.dll")] private static extern int DwmUnregisterThumbnail(IntPtr thumb);
    [DllImport("dwmapi.dll")] private static extern int DwmUpdateThumbnailProperties(IntPtr thumb, ref DwmThumbProps props);
    [DllImport("dwmapi.dll")] private static extern int DwmQueryThumbnailSourceSize(IntPtr thumb, out DwmSize size);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    private const double PreviewW = 160, PreviewH = 96;
    private static WindowPreview? current;
    private static DispatcherTimer? closeTimer;

    private readonly FrameworkElement anchor;
    private readonly List<(IntPtr Source, Border Slot)> slots = new();
    private readonly List<IntPtr> thumbs = new();
    private double contentW, contentH;                                  // size of the content in DIPs

    /// <summary>Shows previews after a short rest on <paramref name="anchor"/>; <paramref name="entry"/> supplies the app's current windows.</summary>
    public static void Attach(FrameworkElement anchor, Func<AppEntry> entry, Func<bool> blocked)
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (!anchor.IsMouseOver || blocked()) return;
            ShowFor(anchor, entry());
        };
        anchor.MouseEnter += (_, _) => { closeTimer?.Stop(); timer.Start(); };
        anchor.MouseLeave += (_, _) => { timer.Stop(); ScheduleClose(); };
        anchor.PreviewMouseLeftButtonDown += (_, _) => { timer.Stop(); current?.Close(); };
    }

    /// <summary>Opens the thumbnail picker for <paramref name="e"/> right now (used when a click on an app with several windows should let the user choose).</summary>
    public static void ShowFor(FrameworkElement anchor, AppEntry e)
    {
        if (e.Windows.Count == 0) return;
        closeTimer?.Stop();
        current?.Close();
        // Halobar is system-DPI aware, so a window created normally is bitmap-scaled and shifted on a multi-monitor, mixed-DPI
        // setup (the preview showed up in the wrong place, or not at all). Create this one per-monitor-v2 aware instead.
        var old = SetThreadDpiAwarenessContext(new IntPtr(-4));
        try { current = new WindowPreview(anchor, e); current.Show(); }
        finally { if (old != IntPtr.Zero) SetThreadDpiAwarenessContext(old); }
    }

    private static void ScheduleClose()
    {
        closeTimer?.Stop();
        closeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        closeTimer.Tick += (_, _) =>
        {
            closeTimer?.Stop();
            if (current != null && !current.IsMouseOver && !current.anchor.IsMouseOver) current.Close();
        };
        closeTimer.Start();
    }

    private WindowPreview(FrameworkElement anchor, AppEntry entry)
    {
        this.anchor = anchor;
        WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize; ShowInTaskbar = false; Topmost = true; ShowActivated = false;
        AllowsTransparency = false;          // DWM thumbnails cannot draw into a layered window
        WindowStartupLocation = WindowStartupLocation.Manual;
        Background = Theme.PopupBg is SolidColorBrush b ? new SolidColorBrush(Color.FromRgb(b.Color.R, b.Color.G, b.Color.B)) : Brushes.Black;
        System.Windows.Documents.TextElement.SetForeground(this, Theme.Fg);

        var panel = new WrapPanel { MaxWidth = 4 * (PreviewW + 14) + 8, Margin = new Thickness(5) };
        string appName = System.IO.Path.GetFileNameWithoutExtension(entry.Path);
        var icon = IconHelper.Get(entry.Path);
        for (int i = 0; i < entry.Windows.Count && i < 8; i++)
        {
            IntPtr h = entry.Windows[i];
            string title = entry.Titles.Count > i && !string.IsNullOrWhiteSpace(entry.Titles[i]) ? entry.Titles[i] : appName;
            panel.Children.Add(BuildCard(h, title, icon));
        }
        var frame = new Border { BorderBrush = Theme.PillBorder, BorderThickness = new Thickness(1), Child = panel };
        Content = frame;

        // Put the window at its final spot before it is shown. A window first shown off screen and moved afterwards
        // can stay unpainted, which is why the preview used to exist but never appeared.
        frame.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        contentW = frame.DesiredSize.Width; contentH = frame.DesiredSize.Height;
        SizeToContent = SizeToContent.Manual; Width = contentW; Height = contentH;                  // fixed size: auto-sizing fought the placement on a mixed-DPI setup
        Place(contentW, contentH);

        Loaded += (_, _) =>
        {
            PlacePx();
            var h = new WindowInteropHelper(this).Handle;
            Native.SetWindowPos(h, new IntPtr(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010 | 0x0040);          // topmost, no move/size/activate, show
            // WPF may still resize and move the window while it settles on a monitor's DPI, so place it again a few times.
            var settle = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) }; int n = 0;
            settle.Tick += (_, _) => { PlacePx(); if (++n == 1) RegisterThumbnails(); if (n >= 5) settle.Stop(); };
            settle.Start();
            Closed += (_, _) => settle.Stop();                      // after the first frame is on screen
        };
        SizeChanged += (_, _) => PlacePx();
        MouseLeave += (_, _) => ScheduleClose();
        Closed += (_, _) =>
        {
            foreach (var t in thumbs) DwmUnregisterThumbnail(t);
            thumbs.Clear();
            if (current == this) current = null;
        };
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var h = new WindowInteropHelper(this).Handle;
        Native.SetWindowLong(h, Native.GWL_EXSTYLE, Native.GetWindowLong(h, Native.GWL_EXSTYLE) | 0x08000000 | Native.WS_EX_TOOLWINDOW);   // no-activate
        int round = 2;                                                                                                              // rounded corners (Windows 11)
        DwmSetWindowAttribute(h, 33, ref round, sizeof(int));
    }

    private FrameworkElement BuildCard(IntPtr hwnd, string title, ImageSource? icon)
    {
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 5) };
        var close = new Border
        {
            Width = 20, Height = 20, CornerRadius = new CornerRadius(5), Background = Brushes.Transparent, Cursor = Cursors.Hand, ToolTip = "Close window",
            Child = Gfx.Glyph("", 10, Theme.FgDim),
        };
        close.MouseEnter += (_, _) => { close.Background = Gfx.Red; ((TextBlock)close.Child).Foreground = Brushes.White; };
        close.MouseLeave += (_, _) => { close.Background = Brushes.Transparent; ((TextBlock)close.Child).Foreground = Theme.FgDim; };
        close.MouseLeftButtonUp += (_, e) => { e.Handled = true; Native.PostMessage(hwnd, Native.WM_CLOSE, IntPtr.Zero, IntPtr.Zero); Close(); };
        DockPanel.SetDock(close, Dock.Right);
        head.Children.Add(close);
        if (icon != null) head.Children.Add(new Image { Source = icon, Width = 14, Height = 14, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center });
        string t = title.Length > 20 ? title[..19] + "…" : title;
        head.Children.Add(Gfx.Txt(t, 11, Theme.Fg).With(x => { x.VerticalAlignment = VerticalAlignment.Center; x.ToolTip = title; }));

        var slot = new Border { Width = PreviewW, Height = PreviewH, Background = Gfx.Hex("#14000000"), CornerRadius = new CornerRadius(6) };
        if (Native.IsIconic(hwnd))                                                  // Windows draws no live picture of a minimized window
        {
            var last = WindowSnapshots.Get(hwnd);                                   // so show the last one Halobar took while it was open
            if (last != null)
            {
                slot.Child = new Image { Source = last, Stretch = Stretch.Uniform, Margin = new Thickness(2), Opacity = 0.92 };
                RenderOptions.SetBitmapScalingMode(slot.Child, BitmapScalingMode.HighQuality);
            }
            else slot.Child = icon != null ? new Image { Source = icon, Width = 36, Height = 36, Opacity = 0.7 } : Gfx.Txt("Minimized", 11, Theme.FgDim);
        }
        else slots.Add((hwnd, slot));

        var body = new StackPanel(); body.Children.Add(head); body.Children.Add(slot);
        var card = new Border { Width = PreviewW + 16, Padding = new Thickness(8), Margin = new Thickness(2), CornerRadius = new CornerRadius(9), Background = Brushes.Transparent, Cursor = Cursors.Hand, Child = body };
        card.MouseEnter += (_, _) => card.Background = Theme.TileBg;
        card.MouseLeave += (_, _) => card.Background = Brushes.Transparent;
        card.MouseLeftButtonUp += (_, _) =>
        {
            Native.FocusWindow(hwnd);
            Close();
        };
        return card;
    }

    private void RegisterThumbnails()
    {
        var host = new WindowInteropHelper(this).Handle;
        double dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
        foreach (var (source, slot) in slots)
        {
            if (DwmRegisterThumbnail(host, source, out var thumb) != 0) continue;
            thumbs.Add(thumb);

            double w = slot.ActualWidth, h = slot.ActualHeight;
            if (DwmQueryThumbnailSourceSize(thumb, out var sz) == 0 && sz.cx > 0 && sz.cy > 0)
            {
                double scale = Math.Min(w / sz.cx, h / sz.cy) * dpi;               // fit the whole window inside the slot, keeping its shape
                scale = Math.Min(scale, 1.0 * dpi);
                double dw = sz.cx * scale / dpi, dh = sz.cy * scale / dpi;
                var tl = slot.TransformToAncestor(this).Transform(new Point((w - dw) / 2, (h - dh) / 2));
                var props = new DwmThumbProps
                {
                    Flags = 1 | 4 | 8, Opacity = 255, Visible = true,
                    Dest = new Native.RECT { Left = (int)Math.Round(tl.X * dpi), Top = (int)Math.Round(tl.Y * dpi), Right = (int)Math.Round((tl.X + dw) * dpi), Bottom = (int)Math.Round((tl.Y + dh) * dpi) },
                };
                DwmUpdateThumbnailProperties(thumb, ref props);
            }
        }
    }

    /// <summary>Positions the window in physical pixels. WPF's DIP Left/Top is converted with the DPI of whatever monitor the window
    /// started on, which on a mixed-DPI multi-monitor setup drew the preview far from where it was placed.</summary>
    private void PlacePx()
    {
        var h = new WindowInteropHelper(this).Handle;
        if (h == IntPtr.Zero || contentW <= 0) return;
        for (int pass = 0; pass < 2; pass++)                                                  // the second pass uses the DPI of the monitor it landed on
        {
            double d = Math.Max(GetDpiForWindow(h), 96u) / 96.0;                                // the DPI Windows really uses for this window
            double w = contentW * d, ht = contentH * d, gap = 4 * d;
            var centre = anchor.PointToScreen(new Point(anchor.ActualWidth / 2, 0));
            var dock = Window.GetWindow(anchor) as DockWindow ?? AppState.Dock;
            var bar = dock?.BarRect() ?? Rect.Empty;
            var scr = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point((int)centre.X, (int)centre.Y)).Bounds;
            bool top = AppState.S.Position == "Top";
            double x = centre.X - w / 2;
            double y = bar.IsEmpty ? (top ? scr.Top + 80 * d : scr.Bottom - ht - 80 * d)
                                   : (top ? bar.Bottom + gap : bar.Top - ht - gap);
            x = Math.Max(scr.Left + gap, Math.Min(x, scr.Right - w - gap));
            y = Math.Max(scr.Top + gap, Math.Min(y, scr.Bottom - ht - gap));
            Native.SetWindowPos(h, IntPtr.Zero, (int)Math.Round(x), (int)Math.Round(y), (int)Math.Round(w), (int)Math.Round(ht), 0x0004 | 0x0010);   // no z-order, no activate
        }
    }

    private void Place(double width, double height)
    {
        var dpi = VisualTreeHelper.GetDpi(anchor).DpiScaleX;
        var centre = anchor.PointToScreen(new Point(anchor.ActualWidth / 2, 0));                 // the icon's centre (zooming keeps it)
        var dock = Window.GetWindow(anchor) as DockWindow ?? AppState.Dock;
        var bar = dock?.BarRect() ?? Rect.Empty;                                               // the dock bar in screen pixels
        var scr = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point((int)centre.X, (int)centre.Y)).Bounds;
        double sw = scr.Width / dpi, sh = scr.Height / dpi;
        double x = centre.X / dpi - width / 2;
        bool top = AppState.S.Position == "Top";
        double y = bar.IsEmpty
            ? (top ? 80 : sh - height - 80)
            : (top ? bar.Bottom / dpi + 4 : bar.Top / dpi - height - 4);
        Left = Math.Max(4, Math.Min(x, sw - width - 4));
        Top = Math.Max(4, Math.Min(y, sh - height - 4));
    }
}










