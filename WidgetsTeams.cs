using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;

namespace Halobar;

/// <summary>Non-activating flyout that appears when the cursor rests on an element and goes away when it leaves.</summary>
internal sealed class HoverFlyout : Window
{
    private static HoverFlyout? current;
    private static DispatcherTimer? closeTimer;
    private readonly FrameworkElement anchor;
    private readonly bool interactive;
    private const double Shadow = 14;

    /// <param name="interactive">True: the flyout can be clicked, and stays while the cursor is on it. False: it is click-through and closes as soon as the cursor leaves the anchor.</param>
    public static void Attach(FrameworkElement anchor, Func<UIElement> build, bool interactive = false)
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (!anchor.IsMouseOver || PopupWindow.IsOpen) return;
            current?.Close();
            current = new HoverFlyout(anchor, build(), interactive);
            current.Show();
        };
        anchor.MouseEnter += (_, _) => timer.Start();
        anchor.MouseLeave += (_, _) =>
        {
            timer.Stop();
            if (interactive) ScheduleClose(); else current?.Close();
        };
        anchor.PreviewMouseLeftButtonDown += (_, _) => { timer.Stop(); if (!interactive) current?.Close(); };
    }

    /// <summary>Closes an interactive flyout shortly after the cursor has left both it and its anchor.</summary>
    private static void ScheduleClose()
    {
        closeTimer?.Stop();
        closeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        closeTimer.Tick += (_, _) =>
        {
            closeTimer?.Stop();
            if (current != null && !current.IsMouseOver && !current.anchor.IsMouseOver) current.Close();
        };
        closeTimer.Start();
    }

    private HoverFlyout(FrameworkElement anchor, UIElement content, bool interactive)
    {
        this.anchor = anchor; this.interactive = interactive;
        Resources.MergedDictionaries.Add((ResourceDictionary)System.Windows.Markup.XamlReader.Parse(UiStyles.Scroll));
        WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = null;
        ShowInTaskbar = false; Topmost = true; ResizeMode = ResizeMode.NoResize; ShowActivated = false; Focusable = false;
        SizeToContent = SizeToContent.WidthAndHeight; IsHitTestVisible = interactive;
        WindowStartupLocation = WindowStartupLocation.Manual; Left = -10000; Top = -10000;     // placed in Loaded, once its size is known
        Content = new Border
        {
            Margin = new Thickness(Shadow), Padding = new Thickness(14), CornerRadius = new CornerRadius(18),
            Background = Theme.PopupBg, BorderBrush = Theme.PillBorder, BorderThickness = new Thickness(1), Child = content,
            Effect = new DropShadowEffect { BlurRadius = 24, ShadowDepth = 4, Opacity = 0.45, Color = Colors.Black },
        };
        System.Windows.Documents.TextElement.SetForeground(this, Theme.Fg);
        Loaded += (_, _) => Place();
        SizeChanged += (_, _) => Place();                 // the list fills in after the calendar answers
        if (interactive) MouseLeave += (_, _) => ScheduleClose();
        Closed += (_, _) => { if (current == this) current = null; };
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var h = new WindowInteropHelper(this).Handle;
        int style = Native.GetWindowLong(h, Native.GWL_EXSTYLE) | 0x08000000 | Native.WS_EX_TOOLWINDOW;      // no-activate, no taskbar entry
        if (!interactive) style |= 0x20;                                                                       // click-through unless it has buttons
        Native.SetWindowLong(h, Native.GWL_EXSTYLE, style);
    }

    private void Place()
    {
        var dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
        var tl = anchor.PointToScreen(new Point(0, 0));
        double ax = tl.X / dpi, ay = tl.Y / dpi, aw = anchor.ActualWidth, ah = anchor.ActualHeight;
        var scr = System.Windows.Forms.Screen.PrimaryScreen!.Bounds;
        double sw = scr.Width / dpi, sh = scr.Height / dpi;
        double x = ax + aw / 2 - ActualWidth / 2;
        bool top = AppState.S.Position == "Top";
        double y = top ? ay + ah - Shadow + 8 : ay - ActualHeight + Shadow - 8;
        Left = Math.Max(4, Math.Min(x, sw - ActualWidth - 4));
        Top = Math.Max(4, Math.Min(y, sh - ActualHeight - 4));
    }
}

/// <summary>Hover card with the next meetings from the Outlook calendar and how long until each starts.</summary>
internal static class OutlookMeetings
{
    public static void Attach(FrameworkElement anchor) => HoverFlyout.Attach(anchor, () => Build(false));

    /// <summary>The same card for a click popup: unread emails are clickable and open in Outlook.</summary>
    public static UIElement BuildInteractive() => Build(true);

    public static bool IsOutlook(string pathOrName)
    {
        var s = pathOrName.ToLowerInvariant();
        return s.Contains("outlook") || System.IO.Path.GetFileNameWithoutExtension(s) == "olk";
    }

    private static string Remaining(TimeSpan t)
    {
        if (t.TotalMinutes < 1) return "less than a minute";
        if (t.TotalHours < 1) return $"{(int)Math.Ceiling(t.TotalMinutes)} min";
        int h = (int)t.TotalHours, m = t.Minutes;
        return m == 0 ? $"{h}h" : $"{h}h {m:00}m";
    }

    private static string Ago(DateTime t)
    {
        var d = DateTime.Now - t;
        if (d.TotalMinutes < 1) return "now";
        if (d.TotalHours < 1) return $"{(int)d.TotalMinutes}m";
        if (d.TotalDays < 1) return $"{(int)d.TotalHours}h";
        return $"{(int)d.TotalDays}d";
    }

    private static string Initials(string name)
    {
        var parts = name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return "?";
        return parts.Length == 1 ? parts[0][..1].ToUpperInvariant() : (parts[0][..1] + parts[^1][..1]).ToUpperInvariant();
    }

    private static UIElement SectionHeader(string glyph, Brush badgeBrush, string title, string? chip = null)
    {
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        if (chip != null)
        {
            var c = new Border { CornerRadius = new CornerRadius(10), Background = Theme.TileBg, Padding = new Thickness(9, 3, 9, 3), VerticalAlignment = VerticalAlignment.Center, Child = Gfx.Txt(chip, 11, Theme.FgDim) };
            DockPanel.SetDock(c, Dock.Right);
            head.Children.Add(c);
        }
        var badge = Gfx.Badge(glyph, 24, badgeBrush); badge.Margin = new Thickness(0, 0, 8, 0);
        head.Children.Add(badge);
        head.Children.Add(Gfx.Txt(title, 14.5, Theme.Fg, true).With(t => t.VerticalAlignment = VerticalAlignment.Center));
        return head;
    }

    private static UIElement Build(bool interactive)
    {
        var root = new StackPanel { Width = 360 };
        var body = new StackPanel();
        root.Children.Add(body);
        body.Children.Add(Gfx.Txt("Checking Outlook…", 12, Theme.FgDim));
        var line = Gfx.Hex("#1FFFFFFF");
        Brush Tint(Brush b, byte a) { var c = b is SolidColorBrush s ? s.Color : Colors.Gray; return new SolidColorBrush(Color.FromArgb(a, c.R, c.G, c.B)); }
        Brush teams = Gfx.Hex("#7B83EB");

        CalendarProbe.Result? data = null;
        MailProbe.UnreadResult? mail = null;
        Action fetch = () => { };

        TextBlock Label(string text) { var t = Gfx.Txt(text, 11.5, Theme.FgDim, true); t.FontFamily = Gfx.Display; return t; }
        Border Pill(string text, Brush tone) => new()
        {
            CornerRadius = new CornerRadius(11), Padding = new Thickness(10, 3, 10, 3), VerticalAlignment = VerticalAlignment.Center, BorderThickness = new Thickness(1),
            Background = Tint(tone, 0x22), BorderBrush = Tint(tone, 0x66), Child = Gfx.Txt(text, 11.5, tone, true),
        };
        UIElement Section(string title, Border? pill)
        {
            var d = new DockPanel { Margin = new Thickness(0, 14, 0, 9) };
            if (pill != null) { DockPanel.SetDock(pill, Dock.Right); d.Children.Add(pill); }
            d.Children.Add(Label(title));
            return d;
        }

        void Render()
        {
            body.Children.Clear();
            if (data == null || mail == null) { body.Children.Add(Gfx.Txt("Checking Outlook…", 12, Theme.FgDim)); return; }

            // ---- header: badge, title, summary, refresh ----
            var head = new DockPanel();
            if (interactive)
            {
                var refresh = Gfx.RoundButton("\uE72C", 36, Theme.TileBg, Theme.Fg, () => fetch(), "Refresh");
                refresh.CornerRadius = new CornerRadius(11); refresh.BorderBrush = line; refresh.BorderThickness = new Thickness(1);
                DockPanel.SetDock(refresh, Dock.Right); head.Children.Add(refresh);
            }
            var badge = new Border
            {
                Width = 38, Height = 38, CornerRadius = new CornerRadius(11), Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center,
                Background = Tint(Theme.Accent, 0x22), BorderBrush = Tint(Theme.Accent, 0x55), BorderThickness = new Thickness(1), Child = Gfx.Glyph("\uE715", 15, Theme.Accent),
            };
            DockPanel.SetDock(badge, Dock.Left); head.Children.Add(badge);
            var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            titles.Children.Add(Gfx.Txt("Outlook", 17, Theme.Fg, true));
            if (!data.Available && !mail.Available) titles.Children.Add(Gfx.Txt("Not running", 12, Theme.FgDim));
            else
            {
                int nm = data.Meetings.Count;
                titles.Children.Add(Gfx.Txt($"{(mail.Available ? mail.Total : 0)} unread · {nm} meeting{(nm == 1 ? "" : "s")} today", 12, Theme.FgDim).With(t => t.Margin = new Thickness(0, 2, 0, 0)));
            }
            head.Children.Add(titles);
            body.Children.Add(head);
            body.Children.Add(new Border { Height = 1, Background = line, Margin = new Thickness(0, 14, 0, 0) });

            if (!data.Available && !mail.Available)
            {
                body.Children.Add(Gfx.Txt("Open classic Outlook so Halobar can read your meetings and unread emails.", 12, Theme.FgDim).With(t => { t.TextWrapping = TextWrapping.Wrap; t.Margin = new Thickness(0, 14, 0, 0); }));
                return;
            }

            // ---- unread emails first ----
            body.Children.Add(Section("UNREAD EMAILS", mail.Available ? new Border { CornerRadius = new CornerRadius(11), Padding = new Thickness(10, 3, 10, 3), VerticalAlignment = VerticalAlignment.Center, Background = Theme.TileBg, BorderBrush = line, BorderThickness = new Thickness(1), Child = Gfx.Txt($"{mail.Total} unread", 11.5, Theme.Fg, true) } : null));
            if (!mail.Available) body.Children.Add(Gfx.Txt("Inbox not available.", 12, Theme.FgDim));
            else if (mail.Items.Count == 0) body.Children.Add(Gfx.Txt("No unread emails. You're all caught up.", 12.5, Theme.FgDim).With(t => t.Margin = new Thickness(2, 0, 0, 4)));
            foreach (var m in mail.Items)
            {
                string sender = string.IsNullOrWhiteSpace(m.Sender) ? "Unknown sender" : m.Sender;
                var tone = Gfx.ForApp(sender);
                var avatar = new Grid { Width = 38, Height = 38, VerticalAlignment = VerticalAlignment.Top };
                avatar.Children.Add(new Border
                {
                    CornerRadius = new CornerRadius(19), Background = Tint(tone, 0x38), BorderBrush = Tint(tone, 0x70), BorderThickness = new Thickness(1),
                    Child = Gfx.Txt(Initials(sender), 12, tone, true).With(t => { t.HorizontalAlignment = HorizontalAlignment.Center; t.VerticalAlignment = VerticalAlignment.Center; }),
                });
                avatar.Children.Add(new System.Windows.Shapes.Ellipse { Width = 11, Height = 11, Fill = Theme.Accent, Stroke = Theme.PopupBg, StrokeThickness = 2, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, -3, -3, 0) });
                var top = new DockPanel();
                var when = Gfx.Txt(Ago(m.Received), 12, Theme.FgDim); DockPanel.SetDock(when, Dock.Right); when.Margin = new Thickness(10, 0, 0, 0);
                top.Children.Add(when); top.Children.Add(Gfx.Txt(sender, 13.5, Theme.Fg, true));
                var col = new StackPanel { Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                col.Children.Add(top);
                col.Children.Add(Gfx.Txt(string.IsNullOrWhiteSpace(m.Subject) ? "(no subject)" : m.Subject, 12, Theme.FgDim).With(t => t.Margin = new Thickness(0, 4, 0, 0)));
                var g = new Grid();
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                Grid.SetColumn(col, 1); g.Children.Add(avatar); g.Children.Add(col);
                var rowCard = new Border { CornerRadius = new CornerRadius(14), Background = Theme.TileBg, BorderBrush = line, BorderThickness = new Thickness(1), Padding = new Thickness(14, 12, 14, 12), Margin = new Thickness(0, 0, 0, 8), Child = g };
                if (interactive && !string.IsNullOrEmpty(m.EntryId))
                {
                    string id = m.EntryId;
                    rowCard.Cursor = Cursors.Hand; rowCard.ToolTip = "Open this email in Outlook";
                    rowCard.MouseEnter += (_, _) => rowCard.Background = Theme.Hover;
                    rowCard.MouseLeave += (_, _) => rowCard.Background = Theme.TileBg;
                    rowCard.MouseLeftButtonUp += (_, _) => { MailProbe.OpenItem(id); Window.GetWindow(rowCard)?.Close(); };
                }
                body.Children.Add(rowCard);
            }
            if (mail.Available && mail.Total > mail.Items.Count)
                body.Children.Add(Gfx.Txt($"+ {mail.Total - mail.Items.Count} more unread", 11.5, Theme.FgDim).With(t => t.Margin = new Thickness(2, 0, 0, 0)));

            // ---- upcoming meetings below ----
            var now = DateTime.Now;
            string MeetingChip(CalendarProbe.Meeting m) { bool on = m.Start <= now && m.End > now; var l = on ? m.End - now : m.Start - now; return on ? $"Now · {Remaining(l)} left" : $"in {Remaining(l)}"; }
            Brush ChipTone(CalendarProbe.Meeting m) { bool on = m.Start <= now && m.End > now; var l = on ? m.End - now : m.Start - now; return on ? Gfx.Green : l.TotalMinutes <= 15 ? Gfx.Amber : Theme.Accent; }
            var first = data.Meetings.FirstOrDefault();
            body.Children.Add(Section(data.Meetings.Count > 1 ? "UPCOMING MEETINGS" : "UPCOMING MEETING", first == null ? null : Pill(MeetingChip(first), ChipTone(first))));
            if (data.Meetings.Count == 0)
                body.Children.Add(Gfx.Txt("No more meetings today.", 12.5, Theme.FgDim).With(t => t.Margin = new Thickness(2, 0, 0, 8)));
            foreach (var m in data.Meetings)
            {
                bool ongoing = m.Start <= now && m.End > now;
                var tone = ChipTone(m);
                string day = m.Start.Date == now.Date ? "" : m.Start.Date == now.Date.AddDays(1) ? "Tomorrow " : m.Start.ToString("ddd ", CultureInfo.CurrentCulture);
                string time = $"{day}{m.Start.ToString("t", CultureInfo.CurrentCulture).ToLowerInvariant()} – {m.End.ToString("t", CultureInfo.CurrentCulture).ToLowerInvariant()}";

                var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                info.Children.Add(Gfx.Txt(m.Subject, 14.5, Theme.Fg, true));
                var sub = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
                sub.Children.Add(Gfx.Txt(time, 12, Theme.FgDim));
                bool hasJoin = !string.IsNullOrEmpty(m.JoinUrl);
                if (hasJoin) { sub.Children.Add(Gfx.Txt("·", 12, Theme.FgDim).With(t => t.Margin = new Thickness(8, 0, 8, 0))); sub.Children.Add(Gfx.Txt("Teams", 12, teams, true)); }
                else if (!string.IsNullOrWhiteSpace(m.Location)) { sub.Children.Add(Gfx.Txt("·", 12, Theme.FgDim).With(t => t.Margin = new Thickness(8, 0, 8, 0))); sub.Children.Add(Gfx.Txt(m.Location, 12, Theme.FgDim)); }
                info.Children.Add(sub);

                var rowGrid = new Grid();
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                rowGrid.Children.Add(info);
                if (hasJoin && interactive)
                {
                    var joinContent = new StackPanel { Orientation = Orientation.Horizontal };
                    joinContent.Children.Add(Gfx.Glyph("\uE714", 13, Brushes.White).With(g => g.Margin = new Thickness(0, 0, 8, 0)));
                    joinContent.Children.Add(Gfx.Txt("Join", 13, Brushes.White, true));
                    var join = new Border { CornerRadius = new CornerRadius(10), Background = Gfx.Hex("#6B6FF0"), Padding = new Thickness(15, 8, 16, 8), Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand, Child = joinContent, ToolTip = "Join the Teams meeting" };
                    join.MouseEnter += (_, _) => join.Opacity = 0.88;
                    join.MouseLeave += (_, _) => join.Opacity = 1;
                    string url = m.JoinUrl;
                    join.MouseLeftButtonUp += (_, e) => { e.Handled = true; try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { } Window.GetWindow(join)?.Close(); };
                    Grid.SetColumn(join, 1); rowGrid.Children.Add(join);
                }
                bool next = m == first;
                var meetCard = new Border
                {
                    CornerRadius = new CornerRadius(14), Padding = new Thickness(16, 13, 14, 13), Margin = new Thickness(0, 0, 0, 8), Child = rowGrid, BorderThickness = new Thickness(1),
                    Background = next ? Tint(tone, 0x12) : Theme.TileBg, BorderBrush = next ? Tint(tone, 0x55) : line,
                };
                if (interactive && !string.IsNullOrEmpty(m.EntryId))
                {
                    string id = m.EntryId; var rest = meetCard.Background;
                    meetCard.Cursor = Cursors.Hand; meetCard.ToolTip = "Open this meeting in Outlook";
                    meetCard.MouseEnter += (_, _) => meetCard.Background = Theme.Hover;
                    meetCard.MouseLeave += (_, _) => meetCard.Background = rest;
                    meetCard.MouseLeftButtonUp += (_, _) => { MailProbe.OpenItem(id); Window.GetWindow(meetCard)?.Close(); };
                }
                body.Children.Add(meetCard);
            }

            if (interactive)
            {
                var c = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
                c.Children.Add(Gfx.Txt("Open Outlook", 13.5, Theme.Accent, true));
                c.Children.Add(Gfx.Glyph("\uE8A7", 12, Theme.Accent).With(g => g.Margin = new Thickness(9, 0, 0, 0)));
                var open = new Border { CornerRadius = new CornerRadius(13), Background = Theme.TileBg, BorderBrush = line, BorderThickness = new Thickness(1), Padding = new Thickness(14, 13, 14, 13), Margin = new Thickness(0, 6, 0, 0), Cursor = Cursors.Hand, Child = c };
                open.MouseEnter += (_, _) => open.Background = Theme.Hover;
                open.MouseLeave += (_, _) => open.Background = Theme.TileBg;
                open.MouseLeftButtonUp += (_, _) => { MailWidget.OpenOutlook(); Window.GetWindow(open)?.Close(); };
                body.Children.Add(open);
            }
        }

        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };        // keeps "in 4h" and the relative times current
        timer.Tick += (_, _) => Render();
        root.Loaded += (_, _) => timer.Start();
        root.Unloaded += (_, _) => timer.Stop();

        fetch = () =>
        {
            var th = new Thread(() =>
            {
                var r = CalendarProbe.Read();
                var m = MailProbe.UnreadList(5);
                if (Environment.GetEnvironmentVariable("HALOBAR_FAKE_OUTLOOK") == "1")      // self-test only
                {
                    var t0 = DateTime.Now;
                    r = new CalendarProbe.Result(true, new() { new(t0.AddMinutes(25), t0.AddMinutes(55), "Sprint planning", "Microsoft Teams Meeting", "", "https://teams.microsoft.com/l/meetup-join/test"), new(t0.AddHours(3), t0.AddHours(4), "Design review", "") });
                    m = new MailProbe.UnreadResult(true, 7, new()
                    {
                        new("Sara Khan", "Release notes for v2.4 need your review", t0.AddMinutes(-6)),
                        new("Ahmed Raza", "RE: Build failing on staging", t0.AddMinutes(-42)),
                        new("HR Team", "Reminder: submit your timesheet by Friday", t0.AddHours(-3)),
                    });
                }
                Gfx.UiPost(() => { data = r; mail = m; Render(); });
            }) { IsBackground = true };
            th.SetApartmentState(ApartmentState.STA);
            th.Start();
        };
        fetch();
        return root;
    }
}
