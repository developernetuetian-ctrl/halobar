using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Halobar;

/// <summary>Drawing and layout helpers shared by the rich widgets.</summary>
internal static class Gfx
{
    /// <summary>Small glyph for a menu item's icon slot.</summary>
    public static TextBlock MenuIcon(string glyph) => new() { Text = glyph, FontFamily = IconFont, FontSize = 14, HorizontalAlignment = HorizontalAlignment.Center };
    public static readonly FontFamily IconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");
    public static readonly FontFamily Display = new("Segoe UI Variable Display, Segoe UI, Segoe UI Emoji");
    public static readonly FontFamily Body = new("Segoe UI Variable Text, Segoe UI, Segoe UI Emoji");

    public static readonly Brush Track = Hex("#26FFFFFF");
    public static readonly Brush Blue = Hex("#4C8DFF"), Green = Hex("#34D399"), Amber = Hex("#FBBF24"), Red = Hex("#F25C54"),
        Purple = Hex("#9B7BFF"), Orange = Hex("#E8855F"), Pink = Hex("#F472B6"), Cyan = Hex("#22D3EE"), Dark = Hex("#101016");

    private static readonly string[] Palette = { "#60A5FA", "#34D399", "#FBBF24", "#F87171", "#A78BFA", "#F472B6", "#22D3EE", "#FB923C" };

    public static Brush Hex(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }

    public static Brush Gradient(string top, string bottom)
    {
        var g = new LinearGradientBrush((Color)ColorConverter.ConvertFromString(top), (Color)ColorConverter.ConvertFromString(bottom), 90);
        g.Freeze();
        return g;
    }

    /// <summary>Stable color for an app name.</summary>
    public static Brush ForApp(string name)
    {
        int h = 17;
        foreach (var ch in name.ToLowerInvariant()) h = unchecked(h * 31 + ch);
        return Hex(Palette[(h & 0x7fffffff) % Palette.Length]);
    }

    public static Surface WeatherIcon(int code, double size)
    {
        var s = new Surface { Width = size, Height = size };
        s.Paint = (dc, sz) => WeatherArt.Draw(dc, code, Math.Min(sz.Width, sz.Height));
        return s;
    }

    public static Brush Level(double v) => v < 0.6 ? Green : v < 0.85 ? Amber : Red;

    public static TextBlock Glyph(string g, double size, Brush fg) => new()
    {
        Text = g, FontFamily = IconFont, FontSize = size, Foreground = fg,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
    };

    public static TextBlock Txt(string s, double size, Brush fg, bool bold = false) => new()
    {
        Text = s, FontSize = size, Foreground = fg, FontFamily = bold ? Display : Body,
        FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, TextTrimming = TextTrimming.CharacterEllipsis,
    };

    /// <summary>Rounded app-style icon with a glyph.</summary>
    public static Border Badge(string glyph, double d, Brush bg, Brush? fg = null) => new()
    {
        Width = d, Height = d, CornerRadius = new CornerRadius(d * 0.3), Background = bg,
        Child = Glyph(glyph, d * 0.5, fg ?? Brushes.White),
    };

    /// <summary>Fades a border's background to another solid brush instead of snapping, so hover feels soft.</summary>
    public static void FadeBg(Border b, Brush to, int ms = 140)
    {
        if (to is not SolidColorBrush tb) { b.Background = to; return; }
        var cur = b.Background as SolidColorBrush;
        Color from = cur != null && cur.Color.A > 0 ? cur.Color : Color.FromArgb(0, tb.Color.R, tb.Color.G, tb.Color.B);
        Color tc = tb.Color.A == 0 ? Color.FromArgb(0, from.R, from.G, from.B) : tb.Color;
        var nb = new SolidColorBrush(from);
        b.Background = nb;
        var a = new System.Windows.Media.Animation.ColorAnimation(tc, TimeSpan.FromMilliseconds(ms))
        { EasingFunction = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut } };
        a.Completed += (_, _) => { if (ReferenceEquals(b.Background, nb)) { nb.BeginAnimation(SolidColorBrush.ColorProperty, null); b.Background = to; } };
        nb.BeginAnimation(SolidColorBrush.ColorProperty, a);
    }

    public static Border Card(double h, double minW = 0)
    {
        var bg = Theme.TileBg;
        var b = new Border
        {
            Height = h, MinWidth = minW, CornerRadius = new CornerRadius(h * 0.28), Background = bg,
            Margin = new Thickness(3, 0, 3, 0), Padding = new Thickness(h * 0.2, 0, h * 0.26, 0), Cursor = Cursors.Hand,
            SnapsToDevicePixels = true,
        };
        b.MouseEnter += (_, _) => FadeBg(b, Theme.Hover);
        b.MouseLeave += (_, _) => FadeBg(b, (b.Tag as AlertState)?.Tint ?? bg);
        return b;
    }

    /// <summary>Round glyph button (play, skip, toggles...).</summary>
    public static Border RoundButton(string glyph, double d, Brush bg, Brush fg, Action click, string? tip = null)
    {
        var b = new Border
        {
            Width = d, Height = d, CornerRadius = new CornerRadius(d / 2), Background = bg, Cursor = Cursors.Hand,
            Child = Glyph(glyph, d * 0.46, fg), ToolTip = tip, VerticalAlignment = VerticalAlignment.Center,
        };
        b.MouseLeftButtonUp += (_, e) => { e.Handled = true; click(); };
        b.MouseEnter += (_, _) => b.Opacity = 0.85;
        b.MouseLeave += (_, _) => b.Opacity = 1;
        return b;
    }

    public static string Dur(int seconds)
    {
        if (seconds < 60) return seconds <= 0 ? "0m" : "<1m";
        int m = seconds / 60;
        return m >= 60 ? $"{m / 60}h {m % 60:00}m" : $"{m}m";
    }

    public static void UiPost(Action a)
    {
        var d = Application.Current?.Dispatcher;
        d?.BeginInvoke(a);
    }
}

internal static class WeatherArt
{
    private static readonly Brush Sun = Gfx.Hex("#FFC93C"), Cloud = Gfx.Hex("#DCE3F0"), CloudDark = Gfx.Hex("#9AA6BC"), Rain = Gfx.Hex("#5CA8FF"),
        Snow = Gfx.Hex("#FFFFFF"), Bolt = Gfx.Hex("#FFD84D");

    public static void Draw(DrawingContext dc, int code, double s)
    {
        bool clear = code == 0, partly = code is 1 or 2, overcast = code == 3, fog = code is 45 or 48,
             rain = code is (>= 51 and <= 67) or (>= 80 and <= 82), snow = code is (>= 71 and <= 77) or 85 or 86, storm = code >= 95;
        if (clear) { DrawSun(dc, s * 0.5, s * 0.5, s * 0.26, s); return; }
        if (partly) { DrawSun(dc, s * 0.36, s * 0.34, s * 0.2, s); DrawCloud(dc, s * 0.18, s * 0.34, s * 0.8, s * 0.56, Cloud); return; }
        DrawCloud(dc, s * 0.04, s * 0.12, s * 0.92, s * 0.6, overcast || fog || rain || storm ? (rain || storm ? CloudDark : Cloud) : Cloud);
        var pen = new Pen(Rain, Math.Max(1.2, s * 0.07)) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        if (fog)
        {
            var fp = new Pen(CloudDark, Math.Max(1.2, s * 0.07)) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            dc.DrawLine(fp, new Point(s * 0.2, s * 0.82), new Point(s * 0.8, s * 0.82));
            dc.DrawLine(fp, new Point(s * 0.3, s * 0.94), new Point(s * 0.7, s * 0.94));
        }
        else if (rain)
            for (int i = 0; i < 3; i++) dc.DrawLine(pen, new Point(s * (0.3 + i * 0.2) + s * 0.04, s * 0.78), new Point(s * (0.3 + i * 0.2) - s * 0.03, s * 0.96));
        else if (snow)
            for (int i = 0; i < 3; i++) dc.DrawEllipse(Snow, null, new Point(s * (0.3 + i * 0.2), s * (i == 1 ? 0.93 : 0.82)), s * 0.05, s * 0.05);
        else if (storm)
        {
            var g = new StreamGeometry();
            using (var c = g.Open())
            {
                c.BeginFigure(new Point(s * 0.55, s * 0.66), true, true);
                c.LineTo(new Point(s * 0.38, s * 0.9), true, false); c.LineTo(new Point(s * 0.5, s * 0.9), true, false);
                c.LineTo(new Point(s * 0.42, s * 1.05), true, false); c.LineTo(new Point(s * 0.66, s * 0.8), true, false);
                c.LineTo(new Point(s * 0.54, s * 0.8), true, false);
            }
            g.Freeze();
            dc.DrawGeometry(Bolt, null, g);
        }
    }

    private static void DrawSun(DrawingContext dc, double cx, double cy, double r, double s)
    {
        var pen = new Pen(Sun, Math.Max(1.2, s * 0.07)) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        for (int i = 0; i < 8; i++)
        {
            double a = i * Math.PI / 4, c = Math.Cos(a), n = Math.Sin(a);
            dc.DrawLine(pen, new Point(cx + c * r * 1.35, cy + n * r * 1.35), new Point(cx + c * r * 1.75, cy + n * r * 1.75));
        }
        dc.DrawEllipse(Sun, null, new Point(cx, cy), r, r);
    }

    private static void DrawCloud(DrawingContext dc, double x, double y, double w, double h, Brush b)
    {
        dc.DrawRoundedRectangle(b, null, new Rect(x, y + h * 0.42, w, h * 0.58), h * 0.29, h * 0.29);
        dc.DrawEllipse(b, null, new Point(x + w * 0.32, y + h * 0.5), h * 0.3, h * 0.3);
        dc.DrawEllipse(b, null, new Point(x + w * 0.6, y + h * 0.4), h * 0.38, h * 0.38);
    }
}

/// <summary>Element that paints itself with a callback (charts, timelines, album art frames).</summary>
internal sealed class Surface : FrameworkElement
{
    public Action<DrawingContext, Size>? Paint;
    public void Redraw() => InvalidateVisual();
    protected override void OnRender(DrawingContext dc)
    {
        if (ActualWidth > 0 && ActualHeight > 0) Paint?.Invoke(dc, new Size(ActualWidth, ActualHeight));
    }
}

/// <summary>Slim rounded progress bar.</summary>
internal sealed class Meter : FrameworkElement
{
    private double value;
    private Brush fill;
    public Meter(double height, Brush fill) { Height = height; this.fill = fill; MinWidth = 36; }
    public void Set(double v, Brush? f = null)
    {
        value = Math.Clamp(v, 0, 1);
        if (f != null) fill = f;
        InvalidateVisual();
    }
    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0) return;
        dc.DrawRoundedRectangle(Gfx.Track, null, new Rect(0, 0, w, h), h / 2, h / 2);
        if (value > 0.002) dc.DrawRoundedRectangle(fill, null, new Rect(0, 0, Math.Max(h, w * value), h), h / 2, h / 2);
    }
}

/// <summary>
/// The bar tile layout shared by the sprint, attendance and Claude widgets: a title and a value on the first line, a thin progress
/// bar under them and a short caption on the right. Colour carries the state (the value and the bar change with it) and the card
/// keeps the usual hover and alert behaviour of <see cref="Gfx.Card"/>.
/// </summary>
internal sealed class StatTile
{
    public readonly Border Card;
    public readonly TextBlock Title, Value, Caption;
    public readonly Meter Bar;

    public StatTile(double h, Brush barBrush, double minWidth = 0, bool caption = true)
    {
        Card = Gfx.Card(h, minWidth > 0 ? minWidth : h * 3.2);
        Card.Padding = new Thickness(h * 0.27, 0, h * 0.27, 0);
        double tf = Math.Clamp(h * 0.3, 10.5, 15), cf = Math.Clamp(h * 0.23, 8.5, 12);
        Title = Gfx.Txt("", tf, Theme.Fg, true); Title.MaxWidth = h * 3.2; Title.VerticalAlignment = VerticalAlignment.Center;
        Value = Gfx.Txt("", tf, Theme.Fg, true); Value.Margin = new Thickness(14, 0, 0, 0); Value.VerticalAlignment = VerticalAlignment.Center;
        Caption = Gfx.Txt("", cf, Theme.FgDim); Caption.HorizontalAlignment = HorizontalAlignment.Right;
        Bar = new Meter(Math.Max(3, h * 0.09), barBrush) { Margin = new Thickness(0, h * 0.08, 0, h * 0.06) };
        var top = new DockPanel();
        DockPanel.SetDock(Value, Dock.Right);
        top.Children.Add(Value); top.Children.Add(Title);
        var col = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        col.Children.Add(top); col.Children.Add(Bar);
        if (caption) col.Children.Add(Caption);
        Card.Child = col;
    }
}

/// <summary>Circular progress ring.</summary>
internal sealed class Ring : FrameworkElement
{
    private double value;
    private Brush fill;
    private readonly double thickness;
    public Ring(double size, double thickness, Brush fill) { Width = Height = size; this.thickness = thickness; this.fill = fill; }
    public void Set(double v, Brush? f = null)
    {
        value = Math.Clamp(v, 0, 1);
        if (f != null) fill = f;
        InvalidateVisual();
    }
    protected override void OnRender(DrawingContext dc)
    {
        double r = Math.Min(ActualWidth, ActualHeight) / 2 - thickness / 2;
        if (r <= 0) return;
        var c = new Point(ActualWidth / 2, ActualHeight / 2);
        dc.DrawEllipse(null, new Pen(Gfx.Track, thickness), c, r, r);
        if (value < 0.002) return;
        var pen = new Pen(fill, thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        if (value >= 0.999) { dc.DrawEllipse(null, pen, c, r, r); return; }
        double a = 2 * Math.PI * value;
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(new Point(c.X, c.Y - r), false, false);
            ctx.ArcTo(new Point(c.X + r * Math.Sin(a), c.Y - r * Math.Cos(a)), new Size(r, r), 0, value > 0.5, SweepDirection.Clockwise, true, false);
        }
        g.Freeze();
        dc.DrawGeometry(null, pen, g);
    }
}


/// <summary>Remembers that a tile is highlighted so hovering and un-hovering keep the tint.</summary>
internal sealed class AlertState { public string Hex = ""; public Brush Tint = Brushes.Transparent; }

/// <summary>Highlights a widget tile (tint + pulsing glow) to say "something new needs you"; call with null to clear it.</summary>
internal static class AlertGlow
{
    public static void Set(Border card, string? hex)
    {
        if (hex == null)
        {
            if (card.Tag is not AlertState) return;
            card.Tag = null;
            card.Background = Theme.TileBg;
            card.Effect = null;
            return;
        }
        if (card.Tag is AlertState s && s.Hex == hex) return;                // already showing this alert

        var c = (Color)ColorConverter.ConvertFromString(hex);
        var tint = new SolidColorBrush(Color.FromArgb(0x5A, c.R, c.G, c.B)); tint.Freeze();
        card.Tag = new AlertState { Hex = hex, Tint = tint };
        card.Background = tint;
        var fx = new System.Windows.Media.Effects.DropShadowEffect { Color = c, BlurRadius = 18, ShadowDepth = 0, Opacity = 0.9 };
        card.Effect = fx;
        var pulse = new System.Windows.Media.Animation.DoubleAnimation(0.2, 1, TimeSpan.FromMilliseconds(750))
            { AutoReverse = true, RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever };
        System.Windows.Media.Animation.Timeline.SetDesiredFrameRate(pulse, 12);          // a blurred shadow is re-rendered every frame: 12 fps is enough for a pulse
        fx.BeginAnimation(System.Windows.Media.Effects.DropShadowEffect.OpacityProperty, pulse);
    }
}
