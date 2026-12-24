using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace Halobar;

/// <summary>Small themed flyout that opens beside a dock tile and closes when it loses focus.</summary>
internal sealed class PopupWindow : Window
{
    private static PopupWindow? current;
    public static bool IsOpen => current != null;
    /// <summary>While above zero (a dictation is running) the popup stays open when another window takes focus.</summary>
    public static int Pin;

    private readonly FrameworkElement anchor;
    private const double Shadow = 14;

    public static void ShowFor(FrameworkElement anchor, UIElement content)
    {
        current?.Close();
        var w = new PopupWindow(anchor, content);
        current = w;
        w.Show();
        w.Activate();
    }

    private PopupWindow(FrameworkElement anchor, UIElement content)
    {
        this.anchor = anchor;
        Resources.MergedDictionaries.Add((ResourceDictionary)System.Windows.Markup.XamlReader.Parse(UiStyles.Scroll));
        WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = null;
        ShowInTaskbar = false; Topmost = true; ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        Content = new Border
        {
            Margin = new Thickness(Shadow),
            Padding = new Thickness(14),
            CornerRadius = new CornerRadius(18),
            Background = Theme.PopupBg,
            BorderBrush = Theme.PillBorder,
            BorderThickness = new Thickness(1),
            Child = content,
            Effect = new DropShadowEffect { BlurRadius = 24, ShadowDepth = 4, Opacity = 0.45, Color = Colors.Black },
        };
        System.Windows.Documents.TextElement.SetForeground(this, Theme.Fg);
        Loaded += (_, _) => Place();
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(new Action(Place), System.Windows.Threading.DispatcherPriority.Background);      // it moved onto a monitor with another scale: place it again after WPF's own resize
        SizeChanged += (_, _) => Place();                  // content that fills in later (calendar, mail) changes the height
        Deactivated += (_, _) => { if (Pin == 0) { try { Close(); } catch { } } };
        PreviewKeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) { e.Handled = true; Close(); } };
        Closed += (_, _) => { if (current == this) current = null; };
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hwnd);

    /// <summary>Puts the popup next to its anchor, on the anchor's monitor, in physical pixels (monitors can have different scales).</summary>
    private void Place()
    {
        var h = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        if (h == IntPtr.Zero || ActualWidth <= 0) return;
        for (int pass = 0; pass < 2; pass++)                       // the first move can change the window's scale (another monitor), so place it twice
        {
            double d = Math.Max(GetDpiForWindow(h), 96u) / 96.0;
            double ad = VisualTreeHelper.GetDpi(anchor).DpiScaleX;
            var tl = anchor.PointToScreen(new Point(0, 0));
            double aw = anchor.ActualWidth * ad, ah = anchor.ActualHeight * ad;
            var scr = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point((int)(tl.X + aw / 2), (int)(tl.Y + ah / 2))).Bounds;

            double w = ActualWidth * d, ht = ActualHeight * d, shadow = Shadow * d, gap = 8 * d, margin = 4 * d;
            bool top = AppState.S.Position == "Top";
            double x = tl.X + aw / 2 - w / 2;
            double y = top ? tl.Y + ah - shadow + gap : tl.Y - ht + shadow - gap;
            x = Math.Max(scr.Left + margin, Math.Min(x, scr.Right - w - margin));
            y = Math.Max(scr.Top + margin, Math.Min(y, scr.Bottom - ht - margin));
            Native.SetWindowPos(h, IntPtr.Zero, (int)Math.Round(x), (int)Math.Round(y), 0, 0, 0x0001 | 0x0004 | 0x0010);      // no size, no z-order, no activation
        }
    }
}

/// <summary>Little helpers for building popup content in code.</summary>
internal static class UI
{
    public static TextBlock Label(string text, double size = 13, bool dim = false, FontWeight? weight = null) => new()
    {
        Text = text, FontSize = size, Foreground = dim ? Theme.FgDim : Theme.Fg,
        FontWeight = weight ?? FontWeights.Normal, TextWrapping = TextWrapping.Wrap,
    };

    public static TextBox Input(double width, string placeholder = "")
    {
        var tb = new TextBox
        {
            Width = width, Padding = new Thickness(10, 7, 10, 7), FontSize = 13,
            Background = Theme.TileBg, Foreground = Theme.Fg, CaretBrush = Theme.Fg,
            BorderBrush = Theme.PillBorder, BorderThickness = new Thickness(1), ToolTip = placeholder,
        };
        return tb;
    }

    public static Button Pill(string text, RoutedEventHandler onClick)
    {
        var b = new Button
        {
            Content = text, Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(0, 0, 6, 0),
            Background = Theme.Accent, Foreground = Brushes.Black, BorderThickness = new Thickness(0), Cursor = System.Windows.Input.Cursors.Hand,
        };
        b.Click += onClick;
        return b;
    }
}




