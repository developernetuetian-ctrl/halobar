using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Windows.Devices.Radios;
using Windows.Media.Control;

namespace Halobar;

// =============================================================================================
//  Time & focus
// =============================================================================================

/// <summary>Today's active time with an hourly mini chart; click for the per-app breakdown.</summary>
internal sealed class ScreenTimeWidget : Widget
{
    public override bool UsesScreenTime => true;
    private TextBlock val = null!;
    private Surface chart = null!;

    public override FrameworkElement Build()
    {
        double h = Size;
        var c = Gfx.Card(h);
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var badge = Gfx.Badge("", h * 0.62, Gfx.Gradient("#62A8FF", "#2D68F5"));
        badge.Margin = new Thickness(0, 0, 10, 0);
        row.Children.Add(badge);
        var col = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        col.Children.Add(Gfx.Txt("Screen Time", Math.Max(9, h * 0.21), Theme.FgDim));
        val = Gfx.Txt("0m", h * 0.4, Theme.Fg, true);
        col.Children.Add(val);
        row.Children.Add(col);

        chart = new Surface { Width = h * 1.25, Height = h * 0.55, Margin = new Thickness(14, 0, 0, 0) };
        chart.Paint = (dc, sz) =>
        {
            var d = ScreenTime.Today; int end = DateTime.Now.Hour; const int n = 12;
            double bw = sz.Width / n;
            for (int i = 0; i < n; i++)
            {
                int hour = end - (n - 1) + i;
                if (hour < 0) continue;
                int sec = d.Hours[hour];
                double bh = sec <= 0 ? 0 : Math.Max(3, sz.Height * Math.Min(1, sec / 3600.0));
                var brush = i == n - 1 ? Theme.Accent : Gfx.Blue;
                dc.DrawRoundedRectangle(Gfx.Track, null, new Rect(i * bw + 1, 0, bw - 2.5, sz.Height), 2, 2);
                if (bh > 0) dc.DrawRoundedRectangle(brush, null, new Rect(i * bw + 1, sz.Height - bh, bw - 2.5, bh), 2, 2);
            }
        };
        row.Children.Add(chart);
        c.Child = row;
        c.MouseLeftButtonUp += (_, _) => PopupWindow.ShowFor(c, BuildPanel());
        Tick();
        return c;
    }

    private int tk;
    public override void Tick()
    {
        val.Text = Gfx.Dur(ScreenTime.Today.Total());
        if (tk++ % 15 == 0) chart.Redraw();                  // the chart barely changes second to second
    }

    private static UIElement BuildPanel()
    {
        var d = ScreenTime.Today;
        var root = new StackPanel { Width = 300 };
        root.Children.Add(Gfx.Txt("Screen time today", 15, Theme.Fg, true));
        var total = Gfx.Txt(Gfx.Dur(d.Total()) + " active", 12, Theme.FgDim);
        total.Margin = new Thickness(0, 2, 0, 10);
        root.Children.Add(total);

        var apps = d.Apps.OrderByDescending(a => a.Value).Take(8).ToList();
        int max = Math.Max(1, apps.FirstOrDefault().Value);
        foreach (var (name, sec) in apps)
        {
            var g = new Grid { Margin = new Thickness(0, 5, 0, 5) };
            g.RowDefinitions.Add(new RowDefinition()); g.RowDefinitions.Add(new RowDefinition());
            var top = new DockPanel();
            var t = Gfx.Txt(Gfx.Dur(sec), 12, Theme.FgDim); DockPanel.SetDock(t, Dock.Right);
            top.Children.Add(t); top.Children.Add(Gfx.Txt(name, 13, Theme.Fg));
            g.Children.Add(top);
            var m = new Meter(5, Gfx.ForApp(name)) { Margin = new Thickness(0, 4, 0, 0) };
            m.Set((double)sec / max);
            Grid.SetRow(m, 1); g.Children.Add(m);
            root.Children.Add(g);
        }
        if (apps.Count == 0) root.Children.Add(Gfx.Txt("Nothing tracked yet. Keep Halobar running.", 12, Theme.FgDim));

        int week = Enumerable.Range(0, 7).Sum(i => ScreenTime.Get(DateTime.Today.AddDays(-i)).Total());
        var wk = Gfx.Txt($"Last 7 days: {Gfx.Dur(week)}", 12, Theme.FgDim);
        wk.Margin = new Thickness(0, 12, 0, 0);
        root.Children.Add(wk);
        return root;
    }
}

/// <summary>Colored blocks of which app was in front, across the day.</summary>
internal sealed class DayTimelineWidget : Widget
{
    public override bool UsesScreenTime => true;
    private TextBlock title = null!, summary = null!;
    private Surface chart = null!;

    public override FrameworkElement Build()
    {
        double h = Size;
        var c = Gfx.Card(h, 250);
        var g = new Grid { VerticalAlignment = VerticalAlignment.Center, Width = Math.Max(230, h * 5.2) };
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var head = new DockPanel();
        summary = Gfx.Txt("", Math.Max(9, h * 0.2), Theme.FgDim);
        DockPanel.SetDock(summary, Dock.Right);
        title = Gfx.Txt("", Math.Max(10, h * 0.24), Theme.Fg, true);
        head.Children.Add(summary); head.Children.Add(title);
        g.Children.Add(head);

        chart = new Surface { Height = h * 0.46, Margin = new Thickness(0, 5, 0, 0) };
        chart.Paint = Paint;
        Grid.SetRow(chart, 1); g.Children.Add(chart);
        c.Child = g;
        c.MouseLeftButtonUp += (_, _) => PopupWindow.ShowFor(c, Legend());
        Tick();
        return c;
    }

    private static (int lo, int hi) Range(ScreenTime.Day d)
    {
        int now = DateTime.Now.Hour * 60 + DateTime.Now.Minute;
        int first = d.Segs.Count > 0 ? d.Segs.Min(s => s.Start) : now;
        int lo = Math.Min(first, now) / 60 * 60;
        int hi = Math.Max(lo + 240, (now / 60 + 1) * 60);
        if (hi > 1440) { hi = 1440; lo = Math.Min(lo, 1440 - 240); }
        return (lo, hi);
    }

    private void Paint(DrawingContext dc, Size sz)
    {
        var d = ScreenTime.Today;
        var (lo, hi) = Range(d);
        double X(int m) => (m - lo) / (double)(hi - lo) * sz.Width;
        double bh = sz.Height * 0.62, y = sz.Height - bh;

        for (int m = lo; m <= hi; m += 60)                        // hour ticks
            dc.DrawRectangle(Gfx.Track, null, new Rect(Math.Min(X(m), sz.Width - 1), 0, 1, sz.Height));
        dc.DrawRoundedRectangle(Gfx.Track, null, new Rect(0, y, sz.Width, bh), 3, 3);
        foreach (var s in d.Segs)
        {
            double x1 = X(s.Start), x2 = Math.Max(x1 + 2.5, X(s.End));
            if (x1 > sz.Width) continue;
            dc.DrawRoundedRectangle(Gfx.ForApp(s.App), null, new Rect(x1, y, Math.Min(x2, sz.Width) - x1, bh), 2.5, 2.5);
        }
        double nx = X(DateTime.Now.Hour * 60 + DateTime.Now.Minute);
        dc.DrawEllipse(Theme.Fg, null, new Point(Math.Min(nx, sz.Width - 2), y - 2.5), 2.5, 2.5);
    }

    private int tk;
    public override void Tick()
    {
        var d = ScreenTime.Today;
        title.Text = DateTime.Now.ToString("ddd d MMM", CultureInfo.CurrentCulture);
        summary.Text = $"{Gfx.Dur(d.Total())} on the PC" + (d.Rounds > 0 ? $" · {d.Rounds} round{(d.Rounds == 1 ? "" : "s")}" : "");
        if (tk++ % 15 == 0) chart.Redraw();
    }

    private static UIElement Legend()
    {
        var root = new StackPanel { Width = 220 };
        root.Children.Add(Gfx.Txt("Today by app", 15, Theme.Fg, true));
        foreach (var (name, sec) in ScreenTime.Today.Apps.OrderByDescending(a => a.Value).Take(8))
        {
            var row = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
            var dot = new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(3), Background = Gfx.ForApp(name), Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            var t = Gfx.Txt(Gfx.Dur(sec), 12, Theme.FgDim); DockPanel.SetDock(t, Dock.Right);
            row.Children.Add(t); row.Children.Add(dot); row.Children.Add(Gfx.Txt(name, 13, Theme.Fg));
            root.Children.Add(row);
        }
        return root;
    }
}

/// <summary>Pomodoro-style focus control: round counter, skip and play/pause buttons.</summary>
internal sealed class FocusWidget : Widget
{
    public override void Stop() => timer.Stop();
    private enum Phase { Focus, Short, Long }
    private Phase phase = Phase.Focus;
    private int round = 1;
    private bool running;
    private TimeSpan left = TimeSpan.FromMinutes(25);
    private DateTime endsAt;
    private Border card = null!, play = null!;
    private TextBlock label = null!, time = null!;
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(250) };

    private static TimeSpan Len(Phase p) => TimeSpan.FromMinutes(p == Phase.Focus ? 25 : p == Phase.Short ? 5 : 15);

    public override FrameworkElement Build()
    {
        double h = Size;
        card = Gfx.Card(h, 170);
        card.BorderThickness = new Thickness(1.6);
        card.BorderBrush = Brushes.Transparent;
        card.Cursor = Cursors.Arrow;

        var g = new Grid { VerticalAlignment = VerticalAlignment.Center };
        for (int i = 0; i < 3; i++) g.ColumnDefinitions.Add(new ColumnDefinition { Width = i == 0 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
        var col = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0) };
        label = Gfx.Txt("Focus 1/4", Math.Max(9, h * 0.21), Gfx.Red, true);
        time = Gfx.Txt("25:00", h * 0.42, Theme.Fg, true);
        col.Children.Add(label); col.Children.Add(time);
        g.Children.Add(col);

        var skip = Gfx.RoundButton("", h * 0.5, Theme.Hover, Theme.Fg, Skip, "Skip");
        skip.Margin = new Thickness(0, 0, 8, 0);
        Grid.SetColumn(skip, 1); g.Children.Add(skip);
        play = Gfx.RoundButton("", h * 0.6, Gfx.Red, Brushes.White, Toggle, "Start / pause");
        Grid.SetColumn(play, 2); g.Children.Add(play);
        card.Child = g;

        timer.Tick += (_, _) => Update();
        Update();
        return card;
    }

    private void Toggle()
    {
        if (running) { left = endsAt - DateTime.Now; running = false; timer.Stop(); }
        else { endsAt = DateTime.Now + left; running = true; timer.Start(); }
        Update();
    }

    private void Skip()
    {
        running = false; timer.Stop();
        Advance(false);
        Update();
    }

    private void Advance(bool completed)
    {
        if (phase == Phase.Focus)
        {
            if (completed) ScreenTime.AddRound();
            phase = round % 4 == 0 ? Phase.Long : Phase.Short;
        }
        else
        {
            round = phase == Phase.Long ? 1 : round + 1;
            phase = Phase.Focus;
        }
        left = Len(phase);
    }

    private void Update()
    {
        if (running)
        {
            left = endsAt - DateTime.Now;
            if (left <= TimeSpan.Zero)
            {
                System.Media.SystemSounds.Asterisk.Play();
                running = false; timer.Stop();
                Advance(true);
            }
        }
        var shown = left < TimeSpan.Zero ? TimeSpan.Zero : left;
        time.Text = $"{(int)shown.TotalMinutes:00}:{shown.Seconds:00}";
        bool focus = phase == Phase.Focus;
        var accent = focus ? Gfx.Red : Gfx.Green;
        label.Text = phase == Phase.Focus ? $"Focus {round}/4" : phase == Phase.Short ? "Short break" : "Long break";
        label.Foreground = accent;
        ((TextBlock)play.Child).Text = running ? "" : "";
        play.Background = accent;
        card.BorderBrush = running ? accent : Brushes.Transparent;
    }

    public override void Tick() { if (!running) Update(); }
}

/// <summary>Countdown timer with a progress ring. Click to start/pause, right-click for presets.</summary>
internal sealed class TimerWidget : Widget
{
    public override void Stop() => timer.Stop();
    private TimeSpan total = TimeSpan.FromMinutes(10), left = TimeSpan.FromMinutes(10);
    private bool running; private DateTime endsAt;
    private Ring ring = null!; private TextBlock time = null!, label = null!;
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(250) };

    public override FrameworkElement Build()
    {
        double h = Size;
        var c = Gfx.Card(h, 130);
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var holder = new Grid { Width = h * 0.72, Height = h * 0.72, Margin = new Thickness(0, 0, 10, 0) };
        ring = new Ring(h * 0.72, 4, Gfx.Amber);
        holder.Children.Add(ring);
        holder.Children.Add(Gfx.Glyph("", h * 0.28, Theme.Fg));
        row.Children.Add(holder);
        var col = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        label = Gfx.Txt("Timer", Math.Max(9, h * 0.21), Theme.FgDim);
        time = Gfx.Txt("10:00", h * 0.4, Theme.Fg, true);
        col.Children.Add(label); col.Children.Add(time);
        row.Children.Add(col);
        c.Child = row;

        c.MouseLeftButtonUp += (_, _) => Toggle();
        var menu = new ContextMenu();
        foreach (var m in new[] { 1, 5, 10, 15, 25, 45, 60 })
        {
            var mi = new MenuItem { Header = $"{m} minutes", Icon = Gfx.MenuIcon("\uE916") };
            int mins = m; mi.Click += (_, _) => Set(TimeSpan.FromMinutes(mins));
            menu.Items.Add(mi);
        }
        menu.Items.Add(new Separator());
        var reset = new MenuItem { Header = "Reset", Icon = Gfx.MenuIcon("\uE777") }; reset.Click += (_, _) => Set(total); menu.Items.Add(reset);
        c.ContextMenu = menu;
        c.ToolTip = "Click: start / pause  ·  Right-click: set duration";

        timer.Tick += (_, _) => Update();
        Update();
        return c;
    }

    private void Set(TimeSpan t) { total = left = t; running = false; timer.Stop(); Update(); }

    private void Toggle()
    {
        if (running) { left = endsAt - DateTime.Now; running = false; timer.Stop(); }
        else { if (left <= TimeSpan.Zero) left = total; endsAt = DateTime.Now + left; running = true; timer.Start(); }
        Update();
    }

    private void Update()
    {
        if (running)
        {
            left = endsAt - DateTime.Now;
            if (left <= TimeSpan.Zero) { System.Media.SystemSounds.Exclamation.Play(); left = total; running = false; timer.Stop(); }
        }
        var s = left < TimeSpan.Zero ? TimeSpan.Zero : left;
        time.Text = s.TotalHours >= 1 ? $"{(int)s.TotalHours}:{s.Minutes:00}:{s.Seconds:00}" : $"{(int)s.TotalMinutes:00}:{s.Seconds:00}";
        ring.Set(total.TotalSeconds <= 0 ? 0 : s.TotalSeconds / total.TotalSeconds);
        label.Text = running ? "Running" : "Timer";
    }
}

internal sealed class StopwatchWidget : Widget
{
    public override void Stop() => timer.Stop();
    private bool running; private TimeSpan acc; private DateTime startedAt;
    private TextBlock time = null!; private Border play = null!;
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(100) };

    public override FrameworkElement Build()
    {
        double h = Size;
        var c = Gfx.Card(h, 170);
        c.Cursor = Cursors.Arrow;
        var g = new Grid { VerticalAlignment = VerticalAlignment.Center };
        for (int i = 0; i < 3; i++) g.ColumnDefinitions.Add(new ColumnDefinition { Width = i == 0 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
        var col = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0) };
        col.Children.Add(Gfx.Txt("Stopwatch", Math.Max(9, h * 0.21), Theme.FgDim));
        time = Gfx.Txt("00:00.0", h * 0.4, Theme.Fg, true);
        col.Children.Add(time);
        g.Children.Add(col);
        var reset = Gfx.RoundButton("", h * 0.5, Theme.Hover, Theme.Fg, () => { acc = TimeSpan.Zero; running = false; timer.Stop(); Update(); }, "Reset");
        reset.Margin = new Thickness(0, 0, 8, 0);
        Grid.SetColumn(reset, 1); g.Children.Add(reset);
        play = Gfx.RoundButton("", h * 0.6, Gfx.Cyan, Gfx.Dark, Toggle, "Start / stop");
        Grid.SetColumn(play, 2); g.Children.Add(play);
        c.Child = g;
        timer.Tick += (_, _) => Update();
        Update();
        return c;
    }

    private void Toggle()
    {
        if (running) { acc += DateTime.Now - startedAt; running = false; timer.Stop(); }
        else { startedAt = DateTime.Now; running = true; timer.Start(); }
        Update();
    }

    private void Update()
    {
        var t = running ? acc + (DateTime.Now - startedAt) : acc;
        time.Text = t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes:00}:{t.Seconds:00}.{t.Milliseconds / 100}";
        ((TextBlock)play.Child).Text = running ? "" : "";
    }
}

/// <summary>Sticky meeting notes: first line is the title, the rest is the preview.</summary>
internal sealed class MeetingNotesWidget : Widget
{
    private TextBlock title = null!, countText = null!; private Border countPill = null!; private Border card = null!;

    /// <summary>Makes sure there is at least one note (moves a legacy single note into the list) and returns the shown one.</summary>
    public static NoteItem Current()
    {
        var s = AppState.S;
        if (s.NoteList.Count == 0) s.NoteList.Add(new NoteItem { Text = s.Notes ?? "" });
        s.SelectedNote = Math.Clamp(s.SelectedNote, 0, s.NoteList.Count - 1);
        return s.NoteList[s.SelectedNote];
    }

    private static string TitleOf(NoteItem n)
    {
        var first = (n.Text ?? "").Replace("\r", "").Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0);
        return first ?? "Untitled note";
    }

    public override FrameworkElement Build()
    {
        double h = Size;
        var c = Gfx.Card(h);
        card = c;
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var paper = new Surface { Width = h * 0.66, Height = h * 0.66, Margin = new Thickness(0, 0, 10, 0) };
        paper.Paint = (dc, sz) =>
        {
            var body = new Rect(0, 0, sz.Width, sz.Height);
            dc.DrawRoundedRectangle(Gfx.Hex("#F6F3EA"), null, body, 7, 7);
            dc.PushClip(new RectangleGeometry(body, 7, 7));
            dc.DrawRectangle(Gfx.Hex("#FFC93C"), null, new Rect(0, 0, sz.Width, sz.Height * 0.26));
            dc.Pop();
            var line = Gfx.Hex("#C9C5B8");
            for (int i = 0; i < 3; i++)
                dc.DrawRoundedRectangle(line, null, new Rect(sz.Width * 0.18, sz.Height * (0.44 + i * 0.17), sz.Width * (i == 2 ? 0.38 : 0.64), 2), 1, 1);
        };
        row.Children.Add(paper);
        title = Gfx.Txt("Notes", Math.Max(11, h * 0.29), Theme.Fg, true); title.MaxWidth = h * 2.4; title.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(title);
        countText = Gfx.Txt("1", Math.Max(9.5, h * 0.24), Theme.Fg, true); countText.HorizontalAlignment = HorizontalAlignment.Center; countText.VerticalAlignment = VerticalAlignment.Center;
        countPill = new Border
        {
            MinWidth = h * 0.42, Height = h * 0.42, CornerRadius = new CornerRadius(h * 0.21), Padding = new Thickness(h * 0.1, 0, h * 0.1, 0), Margin = new Thickness(9, 0, 0, 0),
            Background = Theme.Hover, VerticalAlignment = VerticalAlignment.Center, Child = countText,
        };
        row.Children.Add(countPill);
        c.Child = row;
        c.MouseLeftButtonUp += (_, _) => OpenEditor(c);
        Tick();
        return c;
    }

    private string? shownText; private int shownCount = -1;
    public override void Tick()
    {
        var note = Current();
        int count = AppState.S.NoteList.Count;
        if (count != shownCount)
        {
            shownCount = count; countText.Text = count.ToString();
            card.ToolTip = count == 1 ? "1 note" : $"{count} notes";
        }
        if (shownText == note.Text) return;                   // unchanged: skip re-parsing every second
        shownText = note.Text;
        var first = (note.Text ?? "").Replace("\r", "").Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0);
        title.Text = first ?? "Notes";
    }

    private void OpenEditor(FrameworkElement anchor)
    {
        var root = new StackPanel { Width = 400 };
        var line = Gfx.Hex("#1FFFFFFF");
        static Brush Tint(Brush b, byte a) { var c = b is SolidColorBrush sb ? sb.Color : Colors.Gray; return new SolidColorBrush(Color.FromArgb(a, c.R, c.G, c.B)); }
        RichTextBox rtb = null!;
        var chips = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };

        IVoice voice = Voice.Create(() => rtb, false, () => { Window.GetWindow(rtb)?.Activate(); rtb.Focus(); Keyboard.Focus(rtb); rtb.CaretPosition = rtb.Document.ContentEnd; });
        var voiceStatus = new VoiceStatus(voice) { Margin = new Thickness(0, 10, 0, 0) };
        var saved = Gfx.Txt("Saved", 11.5, Theme.FgDim);
        var mic = TodoWidget.MicButton(voice, text =>
        {
            var cur = new TextRange(rtb.Document.ContentStart, rtb.Document.ContentEnd).Text.TrimEnd('\r', '\n');
            rtb.CaretPosition = rtb.Document.ContentEnd;
            rtb.CaretPosition.InsertTextInRun((cur.Length == 0 || cur.EndsWith("\n") ? "" : " ") + text);
            rtb.ScrollToEnd();
        }, voiceStatus, 36);
        mic.CornerRadius = new CornerRadius(10); mic.BorderBrush = line; mic.BorderThickness = new Thickness(1);
        var addRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        addRow.Children.Add(Gfx.Glyph("\uE710", 12, Gfx.Dark).With(g => { g.Margin = new Thickness(0, 0, 7, 0); g.VerticalAlignment = VerticalAlignment.Center; }));
        addRow.Children.Add(Gfx.Txt("New", 13.5, Gfx.Dark, true).With(t => t.VerticalAlignment = VerticalAlignment.Center));
        var add = new Border
        {
            Height = 36, Padding = new Thickness(14, 0, 16, 0), CornerRadius = new CornerRadius(10),
            Background = Theme.Accent, Cursor = Cursors.Hand, ToolTip = "New note", VerticalAlignment = VerticalAlignment.Center, Child = addRow,
        };
        add.MouseEnter += (_, _) => add.Opacity = 0.88;
        add.MouseLeave += (_, _) => add.Opacity = 1;
        add.MouseLeftButtonUp += (_, _) => NewNote();
        var del = Gfx.RoundButton("\uE74D", 36, Theme.TileBg, Theme.Fg, () => DeleteNote(), "Delete this note");
        del.CornerRadius = new CornerRadius(10); del.BorderBrush = line; del.BorderThickness = new Thickness(1);
        mic.Margin = new Thickness(8, 0, 0, 0); add.Margin = new Thickness(8, 0, 0, 0); del.Margin = new Thickness(8, 0, 0, 0);
        var header = new DockPanel();
        foreach (var b in new FrameworkElement[] { del, add, mic }) { DockPanel.SetDock(b, Dock.Right); header.Children.Add(b); }
        var noteBadge = new Border
        {
            Width = 40, Height = 40, CornerRadius = new CornerRadius(12), Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center,
            Background = Tint(Gfx.Amber, 0x22), BorderBrush = Tint(Gfx.Amber, 0x66), BorderThickness = new Thickness(1), Child = Gfx.Glyph("\uE8A5", 16, Gfx.Amber),
        };
        DockPanel.SetDock(noteBadge, Dock.Left); header.Children.Add(noteBadge);
        var titleCol = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var nameRow = new StackPanel { Orientation = Orientation.Horizontal };
        nameRow.Children.Add(Gfx.Txt("Notes", 17, Theme.Fg, true));
        nameRow.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(10), Padding = new Thickness(8, 2, 9, 2), Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
            Background = Tint(Theme.Accent, 0x22), BorderBrush = Tint(Theme.Accent, 0x66), BorderThickness = new Thickness(1),
            Child = new StackPanel { Orientation = Orientation.Horizontal, Children =
            {
                new System.Windows.Shapes.Ellipse { Width = 6, Height = 6, Fill = Theme.Accent, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center },
                Gfx.Txt("Pinned to bar", 11, Theme.Accent, true),
            } },
        });
        titleCol.Children.Add(nameRow);
        titleCol.Children.Add(Gfx.Txt("Selected note is shown on your taskbar", 12, Theme.FgDim).With(t => t.Margin = new Thickness(0, 2, 0, 0)));
        header.Children.Add(titleCol);
        root.Children.Add(header);
        root.Children.Add(chips);
        root.Children.Add(voiceStatus);
        root.Children.Add(new Border { Height = 1, Background = line, Margin = new Thickness(0, 6, 0, 14) });
        root.Unloaded += (_, _) => voice.Stop();

        var toolbar = new WrapPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        Border FmtBtn(UIElement child, string tip, Action click)
        {
            var b = new Border
            {
                MinWidth = 28, Height = 28, Padding = new Thickness(6, 0, 6, 0), Margin = new Thickness(0, 0, 4, 0),
                CornerRadius = new CornerRadius(7), Background = Brushes.Transparent, Cursor = Cursors.Hand, ToolTip = tip, Child = child,
            };
            b.MouseEnter += (_, _) => b.Background = Theme.Hover;
            b.MouseLeave += (_, _) => b.Background = Brushes.Transparent;
            b.MouseLeftButtonDown += (_, e) => { e.Handled = true; click(); rtb.Focus(); };
            return b;
        }
        TextBlock FmtTxt(string text, FontWeight? fw = null, FontStyle? fs = null, TextDecorationCollection? td = null) => new()
        {
            Text = text, FontSize = 12.5, Foreground = Theme.Fg,
            FontWeight = fw ?? FontWeights.Normal, FontStyle = fs ?? FontStyles.Normal,
            TextDecorations = td ?? new TextDecorationCollection(),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };

        void ToggleStrike()
        {
            var cur = rtb.Selection.GetPropertyValue(Inline.TextDecorationsProperty);
            bool on = cur is TextDecorationCollection col && col.Any(d => d.Location == TextDecorationLocation.Strikethrough);
            rtb.Selection.ApplyPropertyValue(Inline.TextDecorationsProperty, on ? new TextDecorationCollection() : TextDecorations.Strikethrough);
        }

        toolbar.Children.Add(FmtBtn(FmtTxt("B", FontWeights.Bold), "Bold (Ctrl+B)", () => EditingCommands.ToggleBold.Execute(null, rtb)));
        toolbar.Children.Add(FmtBtn(FmtTxt("I", fs: FontStyles.Italic), "Italic (Ctrl+I)", () => EditingCommands.ToggleItalic.Execute(null, rtb)));
        toolbar.Children.Add(FmtBtn(FmtTxt("S", td: TextDecorations.Strikethrough), "Strikethrough", ToggleStrike));
        // WPF's default list indent is wide; tighten it so text starts right after the marker.
        void FixLists(BlockCollection blocks)
        {
            foreach (var b in blocks)
                if (b is List l)
                {
                    var m = new Thickness(0, 2, 0, 4); var p = new Thickness(18, 0, 0, 0);
                    if (l.Margin != m) l.Margin = m;                         // checks keep this from re-triggering TextChanged forever
                    if (l.Padding != p) l.Padding = p;
                    if (l.MarkerOffset != 2) l.MarkerOffset = 2;
                    foreach (var li in l.ListItems)
                    {
                        if (li.Margin != new Thickness(0)) li.Margin = new Thickness(0);
                        if (li.Padding != new Thickness(0)) li.Padding = new Thickness(0);
                        FixLists(li.Blocks);
                    }
                }
        }
        void ToggleList(RoutedUICommand cmd) { cmd.Execute(null, rtb); FixLists(rtb.Document.Blocks); }
        toolbar.Children.Add(FmtBtn(FmtTxt("•", FontWeights.Bold), "Bulleted list", () => ToggleList(EditingCommands.ToggleBullets)));
        toolbar.Children.Add(FmtBtn(FmtTxt("1.", FontWeights.SemiBold), "Numbered list", () => ToggleList(EditingCommands.ToggleNumbering)));
        toolbar.Children.Add(new Border { Width = 1, Height = 16, Background = Theme.FgDim, Opacity = 0.3, Margin = new Thickness(4, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center });

        var textColors = new[] { ("Default", ""), ("Coral", "#FF7A6B"), ("Amber", "#FFB84D"), ("Mint", "#4ADE9A"), ("Sky", "#38BDF8"), ("Violet", "#A78BFA"), ("Rose", "#F472B6"), ("Gray", "#9CA3AF") };
        foreach (var (cname, hex) in textColors)
        {
            Brush swatch = string.IsNullOrEmpty(hex) ? Theme.Fg : Gfx.Hex(hex);
            var dot = new Border
            {
                Width = 18, Height = 18, CornerRadius = new CornerRadius(9), Margin = new Thickness(0, 0, 7, 0),
                Background = swatch, BorderBrush = Theme.PillBorder, BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand, ToolTip = $"Text color: {cname}", VerticalAlignment = VerticalAlignment.Center,
            };
            dot.MouseLeftButtonDown += (_, e) =>
            {
                e.Handled = true;
                rtb.Selection.ApplyPropertyValue(TextElement.ForegroundProperty, string.IsNullOrEmpty(hex) ? DependencyProperty.UnsetValue : swatch);
                rtb.Focus();
            };
            toolbar.Children.Add(dot);
        }
        root.Children.Add(new Border { Background = Theme.TileBg, BorderBrush = line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(10, 6, 10, 6), Margin = new Thickness(0, 0, 0, 12), Child = toolbar });

        rtb = new RichTextBox
        {
            Height = 300, AcceptsReturn = true,
            Background = Brushes.Transparent, Foreground = Theme.Fg, CaretBrush = Theme.Fg, BorderThickness = new Thickness(0),
            Padding = new Thickness(10), VerticalScrollBarVisibility = ScrollBarVisibility.Auto, FontSize = 14,
        };
        rtb.Resources.Add(typeof(Paragraph), new Style(typeof(Paragraph)) { Setters = { new Setter(Block.MarginProperty, new Thickness(0, 0, 0, 4)) } });
        rtb.Resources.Add(typeof(List), new Style(typeof(List)) { Setters = { new Setter(Block.MarginProperty, new Thickness(0, 2, 0, 4)) } });

        bool loading = false;
        void SaveDoc()
        {
            var n = Current();
            var tr = new TextRange(rtb.Document.ContentStart, rtb.Document.ContentEnd);
            n.Text = tr.Text.TrimEnd('\r', '\n');
            using var ms = new MemoryStream();
            tr.Save(ms, DataFormats.Xaml);
            n.Xaml = Encoding.UTF8.GetString(ms.ToArray());
        }
        void UpdateSaved()
        {
            int items = (Current().Text ?? "").Replace("\r", "").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).Skip(1).Count();      // everything under the title line
            saved.Text = items == 1 ? "Saved · 1 item" : $"Saved · {items} items";
        }
        rtb.TextChanged += (_, _) => { if (loading) return; SaveDoc(); S.Save(); Tick(); RenderChips(); UpdateSaved(); };
        root.Children.Add(new Border { Background = Theme.TileBg, BorderBrush = line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14), Padding = new Thickness(8), Child = rtb });
        var foot = new DockPanel { Margin = new Thickness(2, 12, 2, 0) };
        DockPanel.SetDock(saved, Dock.Right);
        foot.Children.Add(saved); foot.Children.Add(Gfx.Txt("Synced with taskbar ticker", 11.5, Theme.FgDim));
        root.Children.Add(foot);

        void LoadCurrent()
        {
            loading = true;
            var doc = new FlowDocument { PagePadding = new Thickness(0) };
            var n = Current();
            bool loaded = false;
            if (!string.IsNullOrEmpty(n.Xaml))
            {
                try
                {
                    using var ms = new MemoryStream(Encoding.UTF8.GetBytes(n.Xaml));
                    new TextRange(doc.ContentStart, doc.ContentEnd).Load(ms, DataFormats.Xaml);
                    loaded = true;
                }
                catch { }
            }
            if (!loaded && !string.IsNullOrEmpty(n.Text))
                doc.Blocks.Add(new Paragraph(new Run(n.Text)));
            FixLists(doc.Blocks);
            rtb.Document = doc;
            loading = false;
            rtb.Focus(); rtb.CaretPosition = rtb.Document.ContentEnd;
            UpdateSaved();
        }

        void RenderChips()
        {
            chips.Children.Clear();
            for (int i = 0; i < S.NoteList.Count; i++)
            {
                int idx = i; bool sel = i == S.SelectedNote;
                string t = TitleOf(S.NoteList[i]); if (t.Length > 18) t = t[..17] + "…";
                var chip = new Border
                {
                    CornerRadius = new CornerRadius(15), Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(0, 0, 8, 8), Cursor = Cursors.Hand,
                    Background = sel ? Theme.Accent : Theme.TileBg, BorderBrush = sel ? Brushes.Transparent : line, BorderThickness = new Thickness(1),
                    Child = Gfx.Txt(t, 12.5, sel ? Gfx.Dark : Theme.Fg, sel),
                    ToolTip = TitleOf(S.NoteList[i]),
                };
                chip.MouseLeftButtonUp += (_, _) => { S.SelectedNote = idx; S.Save(); Tick(); RenderChips(); LoadCurrent(); };      // choose which note the bar shows
                chips.Children.Add(chip);
            }
        }

        void NewNote()
        {
            S.NoteList.Add(new NoteItem()); S.SelectedNote = S.NoteList.Count - 1; S.Save(); Tick(); RenderChips(); LoadCurrent();
        }

        void DeleteNote()
        {
            if (S.NoteList.Count > 1) { S.NoteList.RemoveAt(S.SelectedNote); S.SelectedNote = Math.Clamp(S.SelectedNote, 0, S.NoteList.Count - 1); }
            else { S.NoteList[0].Text = ""; S.NoteList[0].Xaml = ""; }     // the last note is cleared instead of removed
            S.Save(); Tick(); RenderChips(); LoadCurrent();
        }

        RenderChips(); LoadCurrent();
        PopupWindow.ShowFor(anchor, root);
    }
}

// =============================================================================================
//  Claude, mail, hourly weather
// =============================================================================================

/// <summary>Claude Code spend in dollars: today on the tile, with this week and the total in the popup.</summary>
internal sealed class ClaudeUsageWidget : Widget
{
    public override string[] AppKeys => new[] { "claude" };
    private StatTile tile = null!;
    private ClaudeUsage.Result? last; private int n; private bool busy;
    private Border card = null!;
    private DateTime? scannedAt;

    private static string Usd(double v) => v >= 1000 ? $"${v:N0}" : v >= 100 ? $"${v:0}" : $"${v:0.00}";

    public override FrameworkElement Build()
    {
        tile = new StatTile(Size, Gfx.Orange);
        card = tile.Card;
        tile.Title.Text = "Claude"; tile.Title.Foreground = Gfx.Orange; tile.Value.Text = "–";

        card.Cursor = Cursors.Hand;
        card.MouseLeftButtonUp += (_, _) => PopupWindow.ShowFor(card, Details());           // click: today / this week / total
        Tick();
        return card;
    }

    /// <summary>Bring the Claude desktop app to the front (restoring it if minimized), or launch it.</summary>
    private static void OpenClaude()
    {
        var wins = Native.GetAppWindows().Where(w => w.Info.StartsWith("claude|") || w.Info.Contains("claude_pzs8")).Select(w => w.Handle).ToList();
        if (wins.Count > 0)
        {
            var t = wins[0];
            if (Native.IsIconic(t)) Native.ShowWindow(t, 9);
            Native.SetForegroundWindow(t);
            return;
        }
        try { Process.Start(new ProcessStartInfo(@"shell:AppsFolder\Claude_pzs8sxrjxfjjc!Claude") { UseShellExecute = true }); } catch { }
    }

    public override void Tick()
    {
        if (n++ == 0) ScanNow();             // once at start-up; after that only when the refresh button is pressed
    }

    /// <summary>Re-reads the Claude Code session logs in the background, then updates the tile and calls <paramref name="done"/>.</summary>
    private void ScanNow(Action? done = null)
    {
        if (busy) return;
        busy = true;
        Task.Run(() =>
        {
            ClaudeUsage.Result r;
            try { r = ClaudeUsage.Scan(); } catch { r = new ClaudeUsage.Result(false, 0, 0, 0, 0, 0, DateTime.Today, DateTime.Today); }
            Gfx.UiPost(() => { last = r; scannedAt = DateTime.Now; busy = false; Refresh(); done?.Invoke(); });
        });
    }

    private void Refresh()
    {
        double spent = last is { Found: true } r2 ? r2.Month : S.ClaudeMonthlySpent;
        var b = S.ClaudeMonthlyLimit > 0 ? ClaudeUsage.Budget(S.ClaudeMonthlyLimit, spent) : null;
        if (last is not { Found: true } r)
        {
            tile.Value.Text = b != null ? Usd(b.PerDay) : "–";
            tile.Caption.Text = b != null ? "/day left" : "no logs";
            tile.Bar.Set(0);
            card.ToolTip = b != null
                ? $"Remaining {Usd(b.Remaining)} · {Usd(b.PerDay)}/day · {Usd(b.PerWeek)}/wk  (click for details)"
                : "No Claude Code session logs found yet.";
            return;
        }
        tile.Value.Text = Usd(r.Today);
        if (b != null && b.PerDay > 0)
        {
            double f = r.Today / b.PerDay;                                              // today's spend against today's share of the remaining credits
            tile.Bar.Set(f, f >= 1 ? Gfx.Red : f >= 0.85 ? Gfx.Amber : Gfx.Orange);
            tile.Caption.Text = $"{f * 100:0}% of daily pace";
        }
        else { tile.Bar.Set(0); tile.Caption.Text = "today"; }
        card.ToolTip = $"Today {Usd(r.Today)} · this week {Usd(r.Week)} · this month {Usd(r.Month)}"
            + (b != null ? $" · {Usd(b.PerDay)}/day · {Usd(b.PerWeek)}/wk left" : "")
            + "  (click for details)";
    }

    /// <summary>The popup: remaining credits with pace, today / this week against their budgets, per-day and per-week pace, a refresh button and a button that opens the Claude desktop app.</summary>
    private UIElement Details()
    {
        var root = new StackPanel { Width = 340 };
        var inv = CultureInfo.GetCultureInfo("en-US");
        Brush orange = Gfx.Hex("#E5805F"), orangeBar = Gfx.Gradient("#EE9A78", "#CF6A44"), line = Gfx.Hex("#1FFFFFFF");

        // ---- header: badge, title + last checked, refresh ----
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        var refresh = new Border
        {
            Width = 36, Height = 36, CornerRadius = new CornerRadius(10), Background = Theme.TileBg, BorderBrush = line, BorderThickness = new Thickness(1), Cursor = Cursors.Hand,
            ToolTip = "Re-read the Claude Code logs now", Child = Gfx.Txt("\u27F3", 17, Theme.Fg).With(t => { t.HorizontalAlignment = HorizontalAlignment.Center; t.VerticalAlignment = VerticalAlignment.Center; }),
        };
        refresh.MouseEnter += (_, _) => refresh.Background = Theme.Hover;
        refresh.MouseLeave += (_, _) => refresh.Background = Theme.TileBg;
        refresh.MouseLeftButtonUp += (_, _) =>
        {
            refresh.Opacity = 0.4; refresh.IsHitTestVisible = false;
            ScanNow(() => PopupWindow.ShowFor(card, Details()));           // reopen with the fresh numbers
        };
        DockPanel.SetDock(refresh, Dock.Right);
        head.Children.Add(refresh);
        head.Children.Add(new Border
        {
            Width = 40, Height = 40, CornerRadius = new CornerRadius(11), Background = Gfx.Hex("#33E5805F"), Margin = new Thickness(0, 0, 11, 0),
            Child = Gfx.Txt("\u2726", 18, orange).With(t => { t.HorizontalAlignment = HorizontalAlignment.Center; t.VerticalAlignment = VerticalAlignment.Center; }),
        });
        var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        titles.Children.Add(Gfx.Txt("Claude usage", 15, Theme.Fg, true));
        if (scannedAt is DateTime at) titles.Children.Add(Gfx.Txt($"Last checked {at:h:mm tt}", 11.5, Theme.FgDim));
        head.Children.Add(titles);
        root.Children.Add(head);

        Border Card(UIElement child, Thickness? pad = null, Thickness? margin = null) => new()
        {
            CornerRadius = new CornerRadius(14), Background = Theme.TileBg, BorderBrush = line, BorderThickness = new Thickness(1),
            Padding = pad ?? new Thickness(16, 14, 16, 14), Margin = margin ?? new Thickness(0, 0, 0, 10), Child = child,
        };
        UIElement Bar(double frac, Brush fill, double height = 6)
        {
            frac = double.IsNaN(frac) ? 0 : Math.Clamp(frac, 0, 1);
            var g = new Grid { Height = height, Margin = new Thickness(0, 8, 0, 8) };
            g.Children.Add(new Border { Background = Gfx.Track, CornerRadius = new CornerRadius(height / 2) });
            var fg = new Grid();
            fg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(frac, GridUnitType.Star) });
            fg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1 - frac, GridUnitType.Star) });
            fg.Children.Add(new Border { Background = fill, CornerRadius = new CornerRadius(height / 2) });
            g.Children.Add(fg);
            return g;
        }
        DockPanel Split(UIElement left, UIElement right)
        {
            var d = new DockPanel();
            DockPanel.SetDock(right, Dock.Right); d.Children.Add(right); d.Children.Add(left);
            return d;
        }
        TextBlock Dim(string s, double size = 11.5) => Gfx.Txt(s, size, Theme.FgDim);

        if (last is not { Found: true } r)
        {
            root.Children.Add(Card(Dim("No Claude Code session logs found yet.", 12.5)));
        }
        else
        {
            double spent = r.Month;
            var b = S.ClaudeMonthlyLimit > 0 ? ClaudeUsage.Budget(S.ClaudeMonthlyLimit, spent) : null;

            // ---- remaining credits ----
            if (b != null)
            {
                double limit = S.ClaudeMonthlyLimit, usedFrac = limit > 0 ? spent / limit : 0;
                var now = DateTime.Now; int dim = DateTime.DaysInMonth(now.Year, now.Month);
                double expected = ((now.Day - 1) + now.TimeOfDay.TotalDays) / dim;       // share of the month gone by
                bool onPace = usedFrac <= expected + 0.05;
                Brush pc = onPace ? Gfx.Green : Gfx.Amber;

                var top = Split(Dim("REMAINING CREDITS", 11.5).With(t => { t.FontWeight = FontWeights.SemiBold; t.VerticalAlignment = VerticalAlignment.Center; }),
                    new Border
                    {
                        CornerRadius = new CornerRadius(13), Padding = new Thickness(11, 4, 12, 4), BorderThickness = new Thickness(1),
                        Background = onPace ? Gfx.Hex("#2234D399") : Gfx.Hex("#22FBBF24"), BorderBrush = onPace ? Gfx.Hex("#5534D399") : Gfx.Hex("#55FBBF24"),
                        Child = new StackPanel { Orientation = Orientation.Horizontal, Children =
                        {
                            new System.Windows.Shapes.Ellipse { Width = 7, Height = 7, Fill = pc, Margin = new Thickness(0, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center },
                            Gfx.Txt(onPace ? "On pace" : "Over pace", 12, pc, true),
                        } },
                    });
                var amount = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 8) };
                amount.Children.Add(Gfx.Txt(Usd(b.Remaining), 32, Theme.Fg, true).With(t => t.VerticalAlignment = VerticalAlignment.Bottom));
                amount.Children.Add(Dim($"of {Usd(limit)}", 13).With(t => { t.VerticalAlignment = VerticalAlignment.Bottom; t.Margin = new Thickness(8, 0, 0, 6); }));

                var used = new StackPanel { Orientation = Orientation.Horizontal };
                used.Children.Add(Gfx.Txt($"{Usd(spent)} used", 13, Theme.Fg, true));
                used.Children.Add(Dim($" ({usedFrac * 100:0.0}%)", 13));
                string daysLabel = b.WorkingDaysLeft == 1 ? "working day" : "working days";

                var card1 = new StackPanel();
                card1.Children.Add(top); card1.Children.Add(amount);
                card1.Children.Add(Split(used, Gfx.Txt($"{b.WorkingDaysLeft} {daysLabel} left", 13, Theme.Fg)));
                card1.Children.Add(Bar(usedFrac, orangeBar, 8));
                card1.Children.Add(Split(Dim($"Since {r.MonthStart.ToString("MMM d", inv)} · {r.Messages:N0} messages"), Dim("Renews 1st")));
                root.Children.Add(Card(card1));
            }

            // ---- today / this week ----
            UIElement Period(string label, string date, double usd, double? budget, Brush colour, string caption)
            {
                var p = new StackPanel();
                p.Children.Add(Split(Gfx.Txt(label, 13.5, Theme.Fg, true), Dim(date, 11.5)));
                var big = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
                big.Children.Add(Gfx.Txt(Usd(usd), 22, Theme.Fg, true));
                if (budget != null) big.Children.Add(Dim($"/ {Usd(budget.Value)}", 13).With(t => { t.VerticalAlignment = VerticalAlignment.Bottom; t.Margin = new Thickness(8, 0, 0, 3); }));
                p.Children.Add(big);
                if (budget != null) p.Children.Add(Bar(budget.Value > 0 ? usd / budget.Value : 0, colour, 5));
                p.Children.Add(Dim(caption));
                return Card(p, new Thickness(14, 12, 14, 12), new Thickness(0));
            }
            var cols = new Grid { Margin = new Thickness(0, 0, 0, 10) };
            cols.ColumnDefinitions.Add(new ColumnDefinition()); cols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) }); cols.ColumnDefinitions.Add(new ColumnDefinition());
            var today = Period("Today", DateTime.Today.ToString("ddd d MMM", inv), r.Today, b?.PerDay, Gfx.Green,
                b != null && b.PerDay > 0 ? $"{r.Today / b.PerDay * 100:0}% of daily pace" : "spent today");
            var week = Period("This week", r.WeekStart.ToString("ddd d MMM", inv), r.Week, b?.PerWeek, Gfx.Blue,
                b != null ? $"{Usd(b.ThisWeek)} left · {b.ThisWeekWorkingDays}d" : $"since {r.WeekStart.ToString("ddd d MMM", inv)}");
            Grid.SetColumn(today, 0); Grid.SetColumn(week, 2);
            cols.Children.Add(today); cols.Children.Add(week);
            root.Children.Add(cols);

            // ---- per working day / per week ----
            if (b != null)
            {
                int fullWeekDays = Math.Min(5, b.WorkingDaysLeft);
                UIElement Pace(string label, double usd, string detail)
                {
                    var p = new StackPanel();
                    p.Children.Add(Split(Dim(label, 12.5), Gfx.Txt(Usd(usd), 15, Theme.Fg, true)));
                    p.Children.Add(Dim(detail, 11).With(t => t.Margin = new Thickness(0, 3, 0, 0)));
                    return p;
                }
                var pace = new Grid();
                pace.ColumnDefinitions.Add(new ColumnDefinition()); pace.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1) }); pace.ColumnDefinitions.Add(new ColumnDefinition());
                var a = Pace("Per working day", b.PerDay, b.WorkingDaysLeft > 0 ? $"Today & each ({Usd(b.Remaining)} ÷ {b.WorkingDaysLeft})" : "No working days left");
                a.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 14, 0));
                var c2 = Pace($"Per {Math.Max(fullWeekDays, 1)}-day week", b.PerWeek, "Remaining weekly pace");
                c2.SetValue(FrameworkElement.MarginProperty, new Thickness(14, 0, 0, 0));
                Grid.SetColumn(a, 0); Grid.SetColumn(c2, 2);
                var sep = new Border { Background = line, Margin = new Thickness(0, 2, 0, 2) }; Grid.SetColumn(sep, 1);
                pace.Children.Add(a); pace.Children.Add(sep); pace.Children.Add(c2);
                root.Children.Add(Card(pace, new Thickness(14, 12, 14, 12)));
            }

            // ---- collapsible note ----
            string noteText = "Only this month's logs are counted (your subscription renews on the 1st). Worked out from the token counts in your local Claude Code logs at Anthropic's published API prices, each message counted once. It is what this usage costs at API rates, not your subscription bill; web-search fees are not included."
                + (r.Unpriced > 0 ? $"\n\n{r.Unpriced:N0} messages from models without a known price are not included." : "");
            var note = Dim(noteText, 11); note.TextWrapping = TextWrapping.Wrap; note.TextTrimming = TextTrimming.None; note.Margin = new Thickness(0, 10, 0, 0); note.Visibility = Visibility.Collapsed;
            var chevron = Dim("\u2304", 14);
            var noteRow = Split(new StackPanel { Orientation = Orientation.Horizontal, Children = { Dim("\u24D8", 13).With(t => t.Margin = new Thickness(0, 0, 9, 0)), Dim("Estimated at API rates from local logs", 12) } }, chevron);
            var noteBody = new StackPanel(); noteBody.Children.Add(noteRow); noteBody.Children.Add(note);
            var noteCard = Card(noteBody, new Thickness(14, 11, 14, 11)); noteCard.Cursor = Cursors.Hand;
            noteCard.MouseLeftButtonUp += (_, _) => { bool open = note.Visibility != Visibility.Visible; note.Visibility = open ? Visibility.Visible : Visibility.Collapsed; chevron.Text = open ? "\u2303" : "\u2304"; };
            root.Children.Add(noteCard);
        }

        var content = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        content.Children.Add(Gfx.Txt("\u2726", 15, Brushes.Black).With(x => x.Margin = new Thickness(0, 0, 8, 0)));
        content.Children.Add(Gfx.Txt("Open Claude", 14, Brushes.Black, true));
        var btn = new Border { CornerRadius = new CornerRadius(12), Background = Gfx.Hex("#E5805F"), Padding = new Thickness(14, 12, 14, 12), Cursor = Cursors.Hand, Child = content };
        btn.MouseEnter += (_, _) => btn.Opacity = 0.9;
        btn.MouseLeave += (_, _) => btn.Opacity = 1;
        btn.MouseLeftButtonUp += (_, _) => { OpenClaude(); Window.GetWindow(btn)?.Close(); };
        root.Children.Add(btn);
        return root;
    }
}

/// <summary>Unread inbox count with an envelope icon (classic Outlook must be running).</summary>
internal sealed class MailWidget : Widget
{
    private TextBlock big = null!, sub = null!; private Border card = null!;
    private int n; private bool busy;

    public override FrameworkElement Build()
    {
        double h = Size;
        card = Gfx.Card(h);
        card.Padding = new Thickness(h * 0.16, 0, h * 0.22, 0);
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var badge = Gfx.Badge("\uE715", h * 0.62, Gfx.Gradient("#4CC2FF", "#1E7BE8"));
        badge.Margin = new Thickness(0, 0, 8, 0);
        row.Children.Add(badge);
        big = Gfx.Txt("–", h * 0.4, Theme.Fg, true);
        big.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(big);
        card.Child = row;
        card.ToolTip = "Unread email";
        card.MouseLeftButtonUp += (_, _) =>
        {
            if (!OutlookRunning()) { LaunchClassicOutlook(); return; }               // not open: start it (once), nothing to show yet
            Acknowledge(); PopupWindow.ShowFor(card, OutlookMeetings.BuildInteractive());   // open: unread emails + meetings
        };
        Tick();
        return card;
    }

    private static DateTime launchedAt = DateTime.MinValue;

    /// <summary>Is classic Outlook (OUTLOOK.EXE) running? Only asked on a click, never polled.</summary>
    public static bool OutlookRunning()
    {
        if (Environment.GetEnvironmentVariable("HALOBAR_FAKE_OUTLOOK") == "1") return true;      // self-test only
        try
        {
            var ps = Process.GetProcessesByName("OUTLOOK");
            bool any = ps.Length > 0;
            foreach (var p in ps) p.Dispose();
            return any;
        }
        catch { return false; }
    }

    /// <summary>Starts classic Outlook unless it is running or was started a moment ago (Outlook takes a while to show up, so repeated clicks must not launch more).</summary>
    public static void LaunchClassicOutlook()
    {
        if ((DateTime.Now - launchedAt).TotalSeconds < 60 || OutlookRunning()) return;
        launchedAt = DateTime.Now;
        try { Process.Start(new ProcessStartInfo("outlook.exe") { UseShellExecute = true }); }
        catch { launchedAt = DateTime.MinValue; }
    }

    /// <summary>Bring a running Outlook to the front (minimize it if already in front); start classic Outlook only when none is open.</summary>
    public static void OpenOutlook()
    {
        var windows = Native.GetAppWindows()
            .Where(w => w.Info.Contains("outlook") || w.Info == "olk" || w.Info.StartsWith("olk|"))
            .Select(w => w.Handle).ToList();
        if (AppState.Dock?.ToggleOrFocus(windows) == true) return;
        LaunchClassicOutlook();
    }

    // ---- alerts: new email, or a meeting about to start ------------------------------------------------
    private int lastUnread = -1;
    private bool mailAlert, flashAlert;

    public override string[] AppKeys => new[] { "outlook", @"\olk.exe" };

    /// <summary>Outlook flashed its taskbar button (new mail or a reminder): glow now and read the unread count at the next tick instead of waiting.</summary>
    public override void ShowAttention(bool on)
    {
        flashAlert = on;
        if (on) { n = 0; mailAlert = true; }
        Evaluate();
    }
    private CalendarProbe.Meeting? nextMeeting;
    private DateTime? ackedMeeting;

    private void Acknowledge()
    {
        mailAlert = false; flashAlert = false;
        if (nextMeeting != null) ackedMeeting = nextMeeting.Start;
        AlertGlow.Set(card, null);
    }

    /// <summary>Amber glow in the 15 minutes before a meeting, blue glow after new mail arrives; cleared when you click the tile.</summary>
    private void Evaluate()
    {
        var m = nextMeeting;
        double mins = m == null ? double.MaxValue : (m.Start - DateTime.Now).TotalMinutes;
        bool soon = m != null && mins > 0 && mins <= 15 && ackedMeeting != m.Start;
        if (Environment.GetEnvironmentVariable("HALOBAR_FAKE_ALERT") == "1") { AlertGlow.Set(card, "#FBBF24"); return; }      // self-test only

        if (soon) { AlertGlow.Set(card, "#FBBF24"); card.ToolTip = $"“{m!.Subject}” starts in {Math.Max(1, (int)Math.Ceiling(mins))} min"; }
        else if (flashAlert) { AlertGlow.Set(card, "#FFA23A"); card.ToolTip = "Outlook needs your attention"; }
        else if (mailAlert) { AlertGlow.Set(card, "#4CC2FF"); card.ToolTip = "New email"; }
        else AlertGlow.Set(card, null);
    }

    public override void Tick()
    {
        Evaluate();
        if (n++ % 120 != 0 || busy) return;          // Outlook is polled over COM: every 2 minutes is enough
        busy = true;
        var th = new Thread(() =>
        {
            var r = MailProbe.Read();
            var cal = CalendarProbe.Read();
            Gfx.UiPost(() =>
            {
                if (r.Available)
                {
                    big.Text = r.Unread.ToString();
                    card.ToolTip = r.Today > 0 ? $"{r.Unread} unread · +{r.Today} today" : $"{r.Unread} unread";
                    if (lastUnread >= 0 && r.Unread > lastUnread) mailAlert = true;          // a new email arrived
                    if (r.Unread == 0) mailAlert = false;
                    lastUnread = r.Unread;
                }
                else { big.Text = "–"; card.ToolTip = "Outlook not running (reads the unread count from classic Outlook while it is open)"; }
                nextMeeting = cal.Available ? cal.Meetings.Where(x => x.Start > DateTime.Now).OrderBy(x => x.Start).FirstOrDefault() : null;
                Evaluate();
                busy = false;
            });
        }) { IsBackground = true };
        th.SetApartmentState(ApartmentState.STA);
        th.Start();
    }
}

/// <summary>Current conditions with a drawn weather icon (Open-Meteo, no key).</summary>
internal sealed class WeatherWidget : Widget
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };
    private Border iconHost = null!; private TextBlock range = null!, city = null!;
    private DateTime lastFetch = DateTime.MinValue; private string lastCity = ""; private bool busy;

    public override FrameworkElement Build()
    {
        double h = Size;
        var c = Gfx.Card(h, 110);
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        iconHost = new Border { Width = h * 0.7, Height = h * 0.7, Margin = new Thickness(0, 0, 8, 0), Child = Gfx.Txt("…", h * 0.3, Theme.FgDim) };
        row.Children.Add(iconHost);
        var col = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        range = Gfx.Txt("–", h * 0.3, Theme.Fg, true);
        city = Gfx.Txt(S.WeatherCity, Math.Max(9, h * 0.2), Theme.FgDim);
        col.Children.Add(range); col.Children.Add(city);
        row.Children.Add(col);
        c.Child = row;
        c.MouseLeftButtonUp += (_, _) => { WeatherPopup.ShowFor(c); if (!busy) _ = Refresh(); };   // click: next 24 hours with chance of rain, and fetch fresh conditions
        c.ToolTip = "Click to open the forecast and refresh";
        if (!busy) _ = Refresh();                       // one load when the widget appears; no background polling
        return c;
    }


    private async Task Refresh()
    {
        busy = true;
        var cityName = S.WeatherCity; bool celsius = S.Celsius;
        double lo = 0, hi = 0; int code = -1; string name = cityName; bool ok = false;
        try
        {
            var geo = await Http.GetStringAsync($"https://geocoding-api.open-meteo.com/v1/search?name={Uri.EscapeDataString(cityName)}&count=1").ConfigureAwait(false);
            using var g = JsonDocument.Parse(geo);
            var r = g.RootElement.GetProperty("results")[0];
            double lat = r.GetProperty("latitude").GetDouble(), lon = r.GetProperty("longitude").GetDouble();
            name = r.GetProperty("name").GetString() ?? cityName;
            var url = string.Create(CultureInfo.InvariantCulture,
                $"https://api.open-meteo.com/v1/forecast?latitude={lat}&longitude={lon}&daily=weather_code,temperature_2m_max,temperature_2m_min&forecast_days=1&timezone=auto&temperature_unit={(celsius ? "celsius" : "fahrenheit")}");
            using var w = JsonDocument.Parse(await Http.GetStringAsync(url).ConfigureAwait(false));
            var daily = w.RootElement.GetProperty("daily");
            code = daily.GetProperty("weather_code")[0].GetInt32();
            hi = daily.GetProperty("temperature_2m_max")[0].GetDouble(); lo = daily.GetProperty("temperature_2m_min")[0].GetDouble(); ok = true;   // today's forecast code, the same one the popup shows
        }
        catch { }
        await iconHost.Dispatcher.InvokeAsync(() =>
        {
            if (ok) { iconHost.Child = Gfx.WeatherIcon(code, Size * 0.7); range.Text = $"↓{lo:0}°  ↑{hi:0}°"; city.Text = name; }
            else { iconHost.Child = Gfx.Txt("⚠", Size * 0.3, Theme.FgDim); range.Text = "–"; city.Text = "Weather offline"; }
            lastCity = cityName; lastFetch = DateTime.Now; busy = false;
        });
    }
}

/// <summary>Next hours of temperature from Open-Meteo.</summary>
internal sealed class HourlyWidget : Widget
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };
    private readonly List<(TextBlock time, Border icon, TextBlock temp)> cols = new();
    private string lastCity = ""; private DateTime lastFetch = DateTime.MinValue; private bool busy;

    private static string Icon(int code) => code switch
    {
        0 => "☀️", 1 or 2 => "🌤", 3 => "☁️", 45 or 48 => "🌫", >= 51 and <= 57 => "🌦", >= 61 and <= 67 => "🌧",
        >= 71 and <= 77 => "❄️", >= 80 and <= 82 => "🌧", 85 or 86 => "🌨", >= 95 => "⛈", _ => "🌡",
    };

    public override FrameworkElement Build()
    {
        double h = Size;
        var c = Gfx.Card(h, 200);
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        for (int i = 0; i < 6; i++)
        {
            var col = new StackPanel { Width = Math.Max(34, h * 0.86), Margin = new Thickness(0, 0, 2, 0) };
            var t = Gfx.Txt("", Math.Max(8.5, h * 0.19), Theme.FgDim); t.HorizontalAlignment = HorizontalAlignment.Center;
            var ic = new Border { Height = h * 0.34, Width = h * 0.34, HorizontalAlignment = HorizontalAlignment.Center };
            var tp = Gfx.Txt("", Math.Max(10, h * 0.25), i == 0 ? Theme.Accent : Theme.Fg, true); tp.HorizontalAlignment = HorizontalAlignment.Center;
            col.Children.Add(t); col.Children.Add(ic); col.Children.Add(tp);
            row.Children.Add(col);
            cols.Add((t, ic, tp));
        }
        c.Child = row;
        c.ToolTip = $"Hourly forecast · {S.WeatherCity} · click to refresh";
        c.MouseLeftButtonUp += (_, _) => { if (!busy) _ = Refresh(); };
        if (!busy) _ = Refresh();                       // one load when the widget appears; no background polling
        return c;
    }


    private async Task Refresh()
    {
        busy = true;
        var city = S.WeatherCity; bool celsius = S.Celsius;
        List<(string, int, string)>? result = null;
        try
        {
            var geo = await Http.GetStringAsync($"https://geocoding-api.open-meteo.com/v1/search?name={Uri.EscapeDataString(city)}&count=1").ConfigureAwait(false);
            using var g = JsonDocument.Parse(geo);
            var r = g.RootElement.GetProperty("results")[0];
            double lat = r.GetProperty("latitude").GetDouble(), lon = r.GetProperty("longitude").GetDouble();
            var url = string.Create(CultureInfo.InvariantCulture,
                $"https://api.open-meteo.com/v1/forecast?latitude={lat}&longitude={lon}&hourly=temperature_2m,weather_code&forecast_days=2&timezone=auto&temperature_unit={(celsius ? "celsius" : "fahrenheit")}");
            using var w = JsonDocument.Parse(await Http.GetStringAsync(url).ConfigureAwait(false));
            var hourly = w.RootElement.GetProperty("hourly");
            var times = hourly.GetProperty("time"); var temps = hourly.GetProperty("temperature_2m"); var codes = hourly.GetProperty("weather_code");
            int start = 0; var nowLocal = DateTime.Now.AddMinutes(-30);
            for (int i = 0; i < times.GetArrayLength(); i++)
                if (DateTime.Parse(times[i].GetString()!, CultureInfo.InvariantCulture) >= nowLocal) { start = i; break; }
            result = new();
            for (int i = start; i < Math.Min(start + 6, times.GetArrayLength()); i++)
            {
                var t = DateTime.Parse(times[i].GetString()!, CultureInfo.InvariantCulture);
                result.Add((i == start ? "Now" : t.ToString(S.Clock24 ? "HH" : "h tt", CultureInfo.CurrentCulture), codes[i].GetInt32(), $"{temps[i].GetDouble():0}°"));
            }
        }
        catch { }
        await cols[0].time.Dispatcher.InvokeAsync(() =>
        {
            for (int i = 0; i < cols.Count; i++)
            {
                if (result != null && i < result.Count) { cols[i].time.Text = result[i].Item1; cols[i].icon.Child = Gfx.WeatherIcon(result[i].Item2, Size * 0.34); cols[i].temp.Text = result[i].Item3; }
                else if (result == null && i == 0) { cols[i].icon.Child = Gfx.Txt("⚠", Size * 0.3, Theme.Fg); }
            }
            lastCity = city; lastFetch = DateTime.Now; busy = false;
        });
    }
}

// =============================================================================================
//  System: DND, brightness, storage, media, quick toggles
// =============================================================================================

internal sealed class DndWidget : Widget
{
    private Border badge = null!; private TextBlock sub = null!;

    public override FrameworkElement Build()
    {
        double h = Size;
        var c = Gfx.Card(h, 70);
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        badge = Gfx.Badge("", h * 0.62, Theme.TileBg);
        badge.Margin = new Thickness(0, 0, 9, 0);
        row.Children.Add(badge);
        var col = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        col.Children.Add(Gfx.Txt("Do not", Math.Max(9, h * 0.21), Theme.Fg, true));
        sub = Gfx.Txt("Disturb", Math.Max(9, h * 0.21), Theme.FgDim);
        col.Children.Add(sub);
        row.Children.Add(col);
        c.Child = row;
        c.MouseLeftButtonUp += (_, _) => { try { SysToggle.DndOn = !SysToggle.DndOn; } catch { } Tick(); };
        c.ToolTip = "Mutes notification banners";
        Tick();
        return c;
    }

    private int tk;
    public override void Tick()
    {
        if (tk++ % 5 != 0) return;                           // registry read; no need every second
        bool on = false;
        try { on = SysToggle.DndOn; } catch { }
        badge.Background = on ? Gfx.Gradient("#A78BFA", "#6D4AE8") : Theme.Hover;
        sub.Text = on ? "On" : "Off";
        sub.Foreground = on ? Gfx.Purple : Theme.FgDim;
    }
}

internal sealed class BrightnessWidget : Widget
{
    private Meter meter = null!; private TextBlock pct = null!;
    private int? value; private int n; private bool dragging; private DateTime lastSet = DateTime.MinValue;

    public override FrameworkElement Build()
    {
        double h = Size;
        var c = Gfx.Card(h, 170);
        c.Cursor = Cursors.Arrow;
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var badge = Gfx.Badge("", h * 0.62, Gfx.Gradient("#FFC85A", "#F29A1F"), Gfx.Dark);
        badge.Margin = new Thickness(0, 0, 10, 0);
        row.Children.Add(badge);

        var col = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Width = Math.Max(100, h * 2.1) };
        var head = new DockPanel();
        pct = Gfx.Txt("–", Math.Max(9, h * 0.21), Theme.Fg, true); DockPanel.SetDock(pct, Dock.Right);
        head.Children.Add(pct); head.Children.Add(Gfx.Txt("Brightness", Math.Max(9, h * 0.21), Theme.FgDim));
        col.Children.Add(head);
        meter = new Meter(Math.Max(6, h * 0.14), Gfx.Amber);
        var hit = new Grid { Background = Brushes.Transparent, Cursor = Cursors.Hand, Margin = new Thickness(0, 4, 0, 0), Height = h * 0.34 };
        meter.VerticalAlignment = VerticalAlignment.Center;
        hit.Children.Add(meter);
        hit.MouseLeftButtonDown += (_, e) => { dragging = true; hit.CaptureMouse(); SetFrom(hit, e); };
        hit.MouseMove += (_, e) => { if (dragging) SetFrom(hit, e); };
        hit.MouseLeftButtonUp += (_, _) => { dragging = false; hit.ReleaseMouseCapture(); };
        col.Children.Add(hit);
        row.Children.Add(col);
        c.Child = row;
        c.MouseWheel += (_, e) => { if (value is int v) Apply(v + (e.Delta > 0 ? 5 : -5)); };
        Tick();
        return c;
    }

    private void SetFrom(FrameworkElement hit, MouseEventArgs e)
    {
        if (value == null) return;
        Apply((int)Math.Round(Math.Clamp(e.GetPosition(hit).X / hit.ActualWidth, 0, 1) * 100));
    }

    private void Apply(int v)
    {
        v = Math.Clamp(v, 0, 100); value = v; Show();
        if ((DateTime.Now - lastSet).TotalMilliseconds < 80) return;
        lastSet = DateTime.Now;
        Task.Run(() => SysToggle.SetBrightness(v));
    }

    private void Show()
    {
        if (value is int v) { meter.Set(v / 100.0); pct.Text = $"{v}%"; }
        else { meter.Set(0); pct.Text = "n/a"; }
    }

    public override void Tick()
    {
        if (dragging) return;
        if (n++ % 60 == 0)                                   // a WMI query: once a minute (and right after you change it)
            Task.Run(() => { var b = SysToggle.GetBrightness(); Gfx.UiPost(() => { if (!dragging) { value = b; Show(); } }); });
    }
}

/// <summary>One ring per drive; click opens it in Explorer.</summary>
internal sealed class StorageWidget : Widget
{
    private StackPanel row = null!; private int n;

    public override FrameworkElement Build()
    {
        double h = Size;
        var c = Gfx.Card(h, 100);
        c.Cursor = Cursors.Arrow;
        row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        c.Child = row;
        Rebuild();
        return c;
    }

    public override void Tick() { if (++n % 30 == 0) Rebuild(); }

    private void Rebuild()
    {
        double h = Size, d = h * 0.7;
        row.Children.Clear();
        foreach (var drive in DriveInfo.GetDrives().Where(x => x.DriveType == DriveType.Fixed && x.IsReady).Take(4))
        {
            double used = 1 - (double)drive.TotalFreeSpace / drive.TotalSize;
            var g = new Grid { Width = d, Height = d, Margin = new Thickness(0, 0, 8, 0), Cursor = Cursors.Hand, Background = Brushes.Transparent };
            var ring = new Ring(d, 4, Gfx.Level(used)); ring.Set(used);
            g.Children.Add(ring);
            g.Children.Add(Gfx.Txt(drive.Name.Substring(0, 1), d * 0.4, Theme.Fg, true).With(t => { t.HorizontalAlignment = HorizontalAlignment.Center; t.VerticalAlignment = VerticalAlignment.Center; }));
            g.ToolTip = $"{drive.Name}  {FormatSize(drive.TotalFreeSpace)} free of {FormatSize(drive.TotalSize)}  ({used * 100:0}% used)";
            var path = drive.Name;
            g.MouseLeftButtonUp += (_, _) => { try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); } catch { } };
            row.Children.Add(g);
        }
    }

    private static string FormatSize(long b) => b >= 1L << 40 ? $"{b / (double)(1L << 40):0.0} TB" : $"{b / (double)(1L << 30):0} GB";
}

internal static class UiExt
{
    public static T With<T>(this T t, Action<T> a) { a(t); return t; }
}

/// <summary>Now playing with album art and transport controls (any app that talks to Windows media controls).</summary>
internal sealed class NowPlayingWidget : Widget
{
    private GlobalSystemMediaTransportControlsSessionManager? mgr;
    private Border art = null!; private Image artImg = null!; private TextBlock title = null!, artist = null!;
    private Border play = null!;
    private string lastKey = ""; private bool busy;

    public override FrameworkElement Build()
    {
        double h = Size;
        var c = Gfx.Card(h, 250);
        c.Cursor = Cursors.Arrow;
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

        artImg = new Image { Stretch = Stretch.UniformToFill };
        art = new Border
        {
            Width = h * 0.74, Height = h * 0.74, CornerRadius = new CornerRadius(h * 0.18), Margin = new Thickness(0, 0, 10, 0),
            Background = Gfx.Gradient("#F36E8B", "#8B5CF6"), ClipToBounds = true,
            Child = Gfx.Glyph("", h * 0.36, Brushes.White),
        };
        row.Children.Add(art);

        var col = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Width = Math.Max(100, h * 2.1), Margin = new Thickness(0, 0, 8, 0) };
        title = Gfx.Txt("Nothing playing", Math.Max(10.5, h * 0.26), Theme.Fg, true);
        artist = Gfx.Txt("Start music in any app", Math.Max(9, h * 0.2), Theme.FgDim);
        col.Children.Add(title); col.Children.Add(artist);
        row.Children.Add(col);

        double d = h * 0.46;
        var prev = Gfx.RoundButton("", d, Brushes.Transparent, Theme.Fg, () => Command(s => s.TrySkipPreviousAsync()), "Previous");
        play = Gfx.RoundButton("", h * 0.56, Theme.Fg, Gfx.Dark, () => Command(s => s.TryTogglePlayPauseAsync()), "Play / pause");
        var next = Gfx.RoundButton("", d, Brushes.Transparent, Theme.Fg, () => Command(s => s.TrySkipNextAsync()), "Next");
        row.Children.Add(prev); row.Children.Add(play); row.Children.Add(next);
        c.Child = row;
        Tick();
        return c;
    }

    private async void Command(Func<GlobalSystemMediaTransportControlsSession, Windows.Foundation.IAsyncOperation<bool>> act)
    {
        try { var s = mgr?.GetCurrentSession(); if (s != null) await act(s); } catch { }
    }

    private int tk;
    public override void Tick()
    {
        if (busy || tk++ % 2 != 0) return;
        busy = true;
        _ = Poll();
    }

    private async Task Poll()
    {
        string t = "Nothing playing", a = "Start music in any app"; bool playing = false; BitmapImage? img = null; string key = "";
        try
        {
            mgr ??= await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            var s = mgr.GetCurrentSession();
            if (s != null)
            {
                var p = await s.TryGetMediaPropertiesAsync();
                t = string.IsNullOrWhiteSpace(p.Title) ? "Unknown" : p.Title;
                playing = s.GetPlaybackInfo().PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                a = string.IsNullOrWhiteSpace(p.Artist) ? (playing ? "Now playing" : "Paused") : p.Artist;
                key = t + "|" + a;
                if (key != lastKey && p.Thumbnail != null)
                {
                    using var st = await p.Thumbnail.OpenReadAsync();
                    var ms = new MemoryStream();
                    await st.AsStreamForRead().CopyToAsync(ms);
                    ms.Position = 0;
                    var bi = new BitmapImage();
                    bi.BeginInit(); bi.CacheOption = BitmapCacheOption.OnLoad; bi.StreamSource = ms; bi.EndInit(); bi.Freeze();
                    img = bi;
                }
            }
        }
        catch { }
        Gfx.UiPost(() =>
        {
            title.Text = t; artist.Text = a;
            ((TextBlock)play.Child).Text = playing ? "" : "";
            if (key != lastKey)
            {
                lastKey = key;
                if (img != null) { artImg.Source = img; art.Child = artImg; }
                else if (key.Length == 0 || art.Child == artImg) art.Child = Gfx.Glyph("", Size * 0.36, Brushes.White);
            }
            busy = false;
        });
    }
}

/// <summary>Wi-Fi, Bluetooth, airplane mode, DND and dark mode as round buttons.</summary>
internal sealed class TogglesWidget : Widget
{
    private sealed class Btn { public Border Box = null!; public TextBlock Glyph = null!; public Func<bool> State = () => false; }
    private readonly List<Btn> buttons = new();
    private IReadOnlyList<Radio>? radios;
    private readonly HashSet<RadioKind> offByAirplane = new();

    public override FrameworkElement Build()
    {
        double h = Size, d = h * 0.74;
        var c = Gfx.Card(h);
        c.Cursor = Cursors.Arrow; c.Padding = new Thickness(h * 0.16, 0, h * 0.1, 0);
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

        void Add(string glyph, string tip, Func<bool> state, Action click)
        {
            var b = Gfx.RoundButton(glyph, d, Theme.TileBg, Theme.Fg, click, tip);
            b.Margin = new Thickness(0, 0, 6, 0);
            buttons.Add(new Btn { Box = b, Glyph = (TextBlock)b.Child, State = state });
            row.Children.Add(b);
        }
        Add("", "Wi-Fi", () => IsOn(RadioKind.WiFi), () => Flip(RadioKind.WiFi));
        Add("", "Bluetooth", () => IsOn(RadioKind.Bluetooth), () => Flip(RadioKind.Bluetooth));
        Add("", "Airplane mode", () => radios != null && radios.Count > 0 && !radios.Any(r => r.State == RadioState.On), Airplane);
        Add("", "Do not disturb", () => { try { return SysToggle.DndOn; } catch { return false; } }, () => { try { SysToggle.DndOn = !SysToggle.DndOn; } catch { } Tick(); });
        Add("", "Dark mode", () => { try { return SysToggle.DarkMode; } catch { return false; } }, () => { try { SysToggle.DarkMode = !SysToggle.DarkMode; } catch { } Tick(); });
        c.Child = row;
        _ = LoadRadios();
        Tick();
        return c;
    }

    private async Task LoadRadios()
    {
        try
        {
            if (await Radio.RequestAccessAsync() != RadioAccessStatus.Allowed) return;
            radios = await Radio.GetRadiosAsync();
            Gfx.UiPost(Tick);
        }
        catch { }
    }

    private bool IsOn(RadioKind k) => radios?.Any(r => r.Kind == k && r.State == RadioState.On) == true;

    private async void Flip(RadioKind k)
    {
        try
        {
            if (radios == null) { await LoadRadios(); return; }
            bool on = IsOn(k);
            foreach (var r in radios.Where(r => r.Kind == k)) await r.SetStateAsync(on ? RadioState.Off : RadioState.On);
        }
        catch { }
        Tick();
    }

    private async void Airplane()
    {
        try
        {
            if (radios == null) { await LoadRadios(); return; }
            if (radios.Any(r => r.State == RadioState.On))
            {
                offByAirplane.Clear();
                foreach (var r in radios.Where(r => r.State == RadioState.On)) { offByAirplane.Add(r.Kind); await r.SetStateAsync(RadioState.Off); }
            }
            else
            {
                foreach (var r in radios.Where(r => offByAirplane.Count == 0 || offByAirplane.Contains(r.Kind))) await r.SetStateAsync(RadioState.On);
                offByAirplane.Clear();
            }
        }
        catch { }
        Tick();
    }

    private int tk;
    public override void Tick()
    {
        if (tk++ % 3 != 0) return;
        foreach (var b in buttons)
        {
            bool on = false;
            try { on = b.State(); } catch { }
            b.Box.Background = on ? Theme.Accent : Theme.TileBg;
            b.Glyph.Foreground = on ? Gfx.Dark : Theme.Fg;
        }
    }
}



















