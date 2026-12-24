using System;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Halobar;

/// <summary>Slim themed scrollbar for flyouts (notes, to-do list...).</summary>
internal static class UiStyles
{
    public const string Scroll = """
<ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
  <Style TargetType="ScrollBar">
    <Setter Property="Width" Value="10"/>
    <Setter Property="Background" Value="Transparent"/>
    <Setter Property="Template">
      <Setter.Value>
        <ControlTemplate TargetType="ScrollBar">
          <Grid Background="Transparent">
            <Track x:Name="PART_Track" IsDirectionReversed="True">
              <Track.DecreaseRepeatButton>
                <RepeatButton Command="ScrollBar.PageUpCommand" Focusable="False">
                  <RepeatButton.Template><ControlTemplate TargetType="RepeatButton"><Border Background="Transparent"/></ControlTemplate></RepeatButton.Template>
                </RepeatButton>
              </Track.DecreaseRepeatButton>
              <Track.IncreaseRepeatButton>
                <RepeatButton Command="ScrollBar.PageDownCommand" Focusable="False">
                  <RepeatButton.Template><ControlTemplate TargetType="RepeatButton"><Border Background="Transparent"/></ControlTemplate></RepeatButton.Template>
                </RepeatButton>
              </Track.IncreaseRepeatButton>
              <Track.Thumb>
                <Thumb>
                  <Thumb.Template>
                    <ControlTemplate TargetType="Thumb">
                      <Border x:Name="Bar" CornerRadius="2" Width="3" HorizontalAlignment="Center" Background="#44FFFFFF" Margin="0,3,0,3"/>
                      <ControlTemplate.Triggers>
                        <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Bar" Property="Background" Value="#99FFFFFF"/><Setter TargetName="Bar" Property="Width" Value="5"/></Trigger>
                        <Trigger Property="IsDragging" Value="True"><Setter TargetName="Bar" Property="Background" Value="#CCFFFFFF"/></Trigger>
                      </ControlTemplate.Triggers>
                    </ControlTemplate>
                  </Thumb.Template>
                </Thumb>
              </Track.Thumb>
            </Track>
          </Grid>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
</ResourceDictionary>
""";
}

/// <summary>Live voice feedback: level bars while sound is heard, state text, and the words being converted.</summary>
internal sealed class VoiceStatus : Border
{
    private readonly Surface bars = new() { Width = 62, Height = 20, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock state = Gfx.Txt("", 11.5, Theme.FgDim);
    private readonly TextBlock partial = Gfx.Txt("", 12, Theme.Fg);
    private readonly double[] levels = new double[16];
    private int head;
    private bool converting;

    public VoiceStatus(IVoice voice)
    {
        Visibility = Visibility.Collapsed;
        CornerRadius = new CornerRadius(10); Background = Theme.TileBg; Padding = new Thickness(10, 7, 10, 7); Margin = new Thickness(0, 0, 0, 10);
        state.TextWrapping = TextWrapping.Wrap; partial.TextWrapping = TextWrapping.Wrap; partial.FontStyle = FontStyles.Italic;
        partial.Visibility = Visibility.Collapsed;

        var top = new DockPanel();
        DockPanel.SetDock(bars, Dock.Left);
        bars.Margin = new Thickness(0, 0, 10, 0);
        top.Children.Add(bars); top.Children.Add(state);
        var stack = new StackPanel(); stack.Children.Add(top); stack.Children.Add(partial);
        Child = stack;

        bars.Paint = (dc, sz) =>
        {
            int n = levels.Length; double bw = sz.Width / n;
            for (int i = 0; i < n; i++)
            {
                double l = levels[(head + i) % n];
                double h = Math.Max(3, sz.Height * Math.Min(1, l * 1.6));
                var brush = l > 0.05 ? (converting ? Gfx.Amber : Theme.Accent) : Gfx.Track;
                dc.DrawRoundedRectangle(brush, null, new Rect(i * bw + 0.5, (sz.Height - h) / 2, bw - 2, h), 1.5, 1.5);
            }
        };

        voice.Level += l => { levels[head] = l; head = (head + 1) % levels.Length; bars.Redraw(); };
        voice.Status += s =>
        {
            if (!voice.Listening && (s.StartsWith("Added") || s.StartsWith("Inserted") || s.StartsWith("Nothing"))) HideAfter(TimeSpan.FromSeconds(5));
            state.Text = s; state.Foreground = s.StartsWith("No sound") || s.StartsWith("Couldn't") ? Gfx.Amber : Theme.FgDim;
            converting = s.StartsWith("Converting");
            if (converting)
                state.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(1, 0.45, TimeSpan.FromMilliseconds(520)) { AutoReverse = true, RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever });
            else { state.BeginAnimation(OpacityProperty, null); state.Opacity = 1; }
        };
        voice.Hypothesis += h => { partial.Text = h.Length > 0 ? "“" + h + "”" : ""; partial.Visibility = h.Length > 0 ? Visibility.Visible : Visibility.Collapsed; };
    }

    private System.Windows.Threading.DispatcherTimer? hideTimer;

    /// <summary>Hides the panel after a while (used after Stop, once the result has been shown).</summary>
    public void HideAfter(TimeSpan span)
    {
        hideTimer?.Stop();
        hideTimer = new System.Windows.Threading.DispatcherTimer { Interval = span };
        hideTimer.Tick += (_, _) => { hideTimer?.Stop(); Visibility = Visibility.Collapsed; };
        hideTimer.Start();
    }

    public void SetListening(bool on)
    {
        hideTimer?.Stop();
        Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        if (!on) { state.BeginAnimation(OpacityProperty, null); return; }
        Array.Clear(levels); converting = false;
        state.Text = "Starting microphone…"; state.Foreground = Theme.FgDim; partial.Visibility = Visibility.Collapsed;
        bars.Redraw();
    }

    public void ShowError(string message)
    {
        Visibility = Visibility.Visible;
        state.Text = message; state.Foreground = Gfx.Red; converting = false;
        Array.Clear(levels); bars.Redraw();
    }
}

/// <summary>To-do list: progress ring on the tile, icon-based rows in the flyout.</summary>
internal sealed class TodoWidget : Widget
{
    /// <summary>Round microphone button: click to start or stop listening; each recognized phrase goes to onText.</summary>
    public static Border MicButton(IVoice voice, Action<string> onText, VoiceStatus status, double d = 32)
    {
        Border btn = null!;
        void Paint(bool on, bool keepStatus = false)
        {
            btn.Background = on ? Gfx.Red : Theme.TileBg;
            ((TextBlock)btn.Child).Foreground = on ? Brushes.White : Theme.Fg;
            btn.ToolTip = on ? "Listening… click to stop" : "Dictate with your voice";
            if (keepStatus) status.HideAfter(TimeSpan.FromSeconds(14));      // keep "Transcribing…" and the result visible
            else status.SetListening(on);
        }
        // The button itself swells with the voice level, so you can see the microphone is hearing you.
        var swell = new ScaleTransform(1, 1);
        voice.Level += l => { if (voice.Listening) { double s = 1 + 0.35 * l; swell.ScaleX = swell.ScaleY = s; } };
        btn = Gfx.RoundButton("", d, Theme.TileBg, Theme.Fg, () =>
        {
            if (voice.Listening) { voice.Stop(); swell.ScaleX = swell.ScaleY = 1; Paint(false, keepStatus: voice.Busy); return; }
            Paint(true);
            bool ok = voice.Start(t => { if (!string.IsNullOrWhiteSpace(t)) onText(t.Trim()); }, err => Gfx.UiPost(() => { Paint(false); status.ShowError("Voice input unavailable: " + err); }));
            if (!ok) Paint(false);
        }, "Dictate with your voice");
        btn.RenderTransformOrigin = new Point(0.5, 0.5);
        btn.RenderTransform = swell;
        return btn;
    }

    private TextBlock big = null!, sub = null!;
    private Ring ring = null!;
    private Border tile = null!;

    public override FrameworkElement Build()
    {
        double h = Size;
        var c = Gfx.Card(h, 96);
        tile = c;
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var holder = new Grid { Width = h * 0.7, Height = h * 0.7, Margin = new Thickness(0, 0, 9, 0) };
        ring = new Ring(h * 0.7, 4, Gfx.Green);
        holder.Children.Add(ring);
        holder.Children.Add(Gfx.Glyph("", h * 0.3, Theme.Fg));
        row.Children.Add(holder);
        var col = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        big = Gfx.Txt("0", h * 0.4, Theme.Fg, true);
        sub = Gfx.Txt("to-do", Math.Max(9, h * 0.2), Theme.FgDim);
        col.Children.Add(big); col.Children.Add(sub);
        row.Children.Add(col);
        c.Child = row;
        c.MouseLeftButtonUp += (_, _) => PopupWindow.ShowFor(c, BuildPanel());
        Tick();
        return c;
    }

    public override void Tick()
    {
        int total = S.Todos.Count, done = S.Todos.Count(x => x.Done);
        big.Text = (total - done).ToString();
        sub.Text = total == 0 ? "to-do" : done > 0 ? $"left · {done} done" : "left";
        ring.Set(total == 0 ? 0 : (double)done / total);

        // Due times: red once a task is overdue, amber in the last 15 minutes before it is due. Plain in-memory check, no I/O.
        var next = S.Todos.Where(t => !t.Done && t.Due != null).OrderBy(t => t.Due).FirstOrDefault();
        var now = DateTime.Now;
        if (next?.Due is DateTime due && due <= now) { AlertGlow.Set(tile, "#F25C54"); tile.ToolTip = $"Overdue: {next.Text}"; }
        else if (next?.Due is DateTime soon && (soon - now).TotalMinutes <= 15) { AlertGlow.Set(tile, "#FBBF24"); tile.ToolTip = $"Due {DueText(soon)}: {next.Text}"; }
        else { AlertGlow.Set(tile, null); tile.ToolTip = next?.Due is DateTime nd ? $"Next due {DueText(nd)}: {next.Text}" : null; }
    }

    /// <summary>"Today 3:00 PM", "Tomorrow 9:00 AM" or "Tue 5 Dec, 3:00 PM".</summary>
    internal static string DueText(DateTime d)
    {
        string time = d.ToString("t", CultureInfo.CurrentCulture);
        if (d.Date == DateTime.Today) return "today " + time;
        if (d.Date == DateTime.Today.AddDays(1)) return "tomorrow " + time;
        return d.ToString("ddd d MMM", CultureInfo.CurrentCulture) + ", " + time;
    }

    /// <summary>Reads "5 Dec 3pm", "2026-12-05 15:30", "tomorrow 14:30" or just "3pm" (which means the next 3 PM).</summary>
    private static bool TryParseDue(string text, out DateTime due)
    {
        text = text.Trim();
        due = default;
        bool tomorrow = false;
        if (text.StartsWith("tomorrow", StringComparison.OrdinalIgnoreCase)) { tomorrow = true; text = text[8..].Trim(); }
        else if (text.StartsWith("today", StringComparison.OrdinalIgnoreCase)) text = text[5..].Trim();
        bool timeOnly = text.Length > 0 && !text.Any(ch => ch is '/' or '-' or '.') && !CultureInfo.CurrentCulture.DateTimeFormat.MonthNames.Any(mn => mn.Length >= 3 && text.Contains(mn[..3], StringComparison.OrdinalIgnoreCase));
        if (text.Length == 0) { if (!tomorrow) return false; text = "9:00"; }
        if (!DateTime.TryParse(text, CultureInfo.CurrentCulture, DateTimeStyles.AllowWhiteSpaces, out var d)) return false;
        if (tomorrow) d = DateTime.Today.AddDays(1) + d.TimeOfDay;
        else if (timeOnly && d <= DateTime.Now) d = d.AddDays(1);                  // "3pm" typed after 3 PM means tomorrow
        due = new DateTime(d.Year, d.Month, d.Day, d.Hour, d.Minute, 0);
        return true;
    }

    private UIElement BuildPanel()
    {
        var root = new StackPanel { Width = 322 };
        var line = Gfx.Hex("#1FFFFFFF");
        static Brush Tint(Brush b, byte a) { var c = b is SolidColorBrush sb ? sb.Color : Colors.Gray; return new SolidColorBrush(Color.FromArgb(a, c.R, c.G, c.B)); }
        StackPanel list = null!; TextBlock clear = null!;
        var filterTabs = new System.Collections.Generic.Dictionary<string, (Border box, TextBlock lbl)>();

        // due-time & filter state
        TodoItem? dueTarget = null; DateTime? pendingDue = null;
        TodoItem? editing = null;                         // the task whose text is being edited (double-click)
        string filter = "All";                            // All | Active | Done
        var dueLabel = Gfx.Txt("No due time", 11.5, Theme.FgDim); dueLabel.VerticalAlignment = VerticalAlignment.Center;
        var chips = new WrapPanel { Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed };
        var custom = new DockPanel { Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed };
        var customErr = Gfx.Txt("Couldn't read that date and time.", 11, Gfx.Red); customErr.Visibility = Visibility.Collapsed; customErr.Margin = new Thickness(2, 4, 0, 0);

        // ---- Header: icon badge, title, completion pill, progress ----
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var badge = new Border
        {
            Width = 32, Height = 32, CornerRadius = new CornerRadius(10), VerticalAlignment = VerticalAlignment.Center,
            Background = Tint(Theme.Accent, 0x22), BorderBrush = Tint(Theme.Accent, 0x55), BorderThickness = new Thickness(1),
            Child = Gfx.Glyph("\uE73A", 14, Theme.Accent),
        };
        var titleCol = new StackPanel { Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        var subText = Gfx.Txt("Stay organized", 11, Theme.FgDim);
        titleCol.Children.Add(Gfx.Txt("To-do", 15, Theme.Fg, true));
        titleCol.Children.Add(subText);

        var chip = new Border { CornerRadius = new CornerRadius(13), BorderThickness = new Thickness(1), Padding = new Thickness(9, 3, 10, 3), VerticalAlignment = VerticalAlignment.Center };
        var chipDot = new System.Windows.Shapes.Ellipse { Width = 7, Height = 7, Margin = new Thickness(0, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center };
        var chipText = Gfx.Txt("", 11, Theme.FgDim, true);
        chip.Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { chipDot, chipText } };
        DockPanel.SetDock(chip, Dock.Right);
        DockPanel.SetDock(badge, Dock.Left);
        head.Children.Add(chip);
        head.Children.Add(badge);
        head.Children.Add(titleCol);
        root.Children.Add(head);

        var progress = new Meter(6, Gfx.Green) { Margin = new Thickness(0, 0, 0, 10) };
        root.Children.Add(progress);
        root.Children.Add(new Border { Height = 1, Background = line, Margin = new Thickness(0, 0, 0, 10) });

        // ---- Composer card: big input with a microphone, a divider, then due time and Add ----
        var input = UI.Input(252, "Add a new task… (Enter)");
        input.Width = double.NaN; input.FontSize = 13.5;
        input.Background = Brushes.Transparent;
        input.BorderThickness = new Thickness(0);
        input.Padding = new Thickness(2, 4, 6, 4);
        input.VerticalContentAlignment = VerticalAlignment.Center;
        var placeholder = Gfx.Txt("Add a task…", 13.5, Theme.FgDim); placeholder.IsHitTestVisible = false; placeholder.VerticalAlignment = VerticalAlignment.Center; placeholder.Margin = new Thickness(7, 0, 0, 0);
        input.TextChanged += (_, _) => placeholder.Visibility = input.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var inputBox = new Grid(); inputBox.Children.Add(input); inputBox.Children.Add(placeholder);
        IVoice voice = Voice.Create(() => input, true, () => { Window.GetWindow(input)?.Activate(); input.Focus(); Keyboard.Focus(input); });
        var voiceStatus = new VoiceStatus(voice);
        var mic = MicButton(voice, text =>
        {
            S.Todos.Add(new TodoItem { Text = char.ToUpper(text[0]) + text[1..] });
            S.Save(); Tick(); Render();
        }, voiceStatus, 28);
        mic.CornerRadius = new CornerRadius(8); mic.Margin = new Thickness(6, 0, 0, 0);
        root.Unloaded += (_, _) => voice.Stop();

        var inputRow = new DockPanel();
        DockPanel.SetDock(mic, Dock.Right);
        inputRow.Children.Add(mic); inputRow.Children.Add(inputBox);

        var dueToggle = new Border
        {
            CornerRadius = new CornerRadius(8), Background = Theme.Hover, BorderBrush = line, BorderThickness = new Thickness(1), Padding = new Thickness(9, 4, 10, 4), Margin = new Thickness(0, 0, 6, 0),
            Cursor = Cursors.Hand,
            Child = new StackPanel { Orientation = Orientation.Horizontal, Children =
            {
                Gfx.Glyph("\uE916", 11, Theme.Accent).With(g => g.Margin = new Thickness(0, 0, 6, 0)),
                Gfx.Txt("Set due time", 11.5, Theme.Accent, true),
            } },
        };
        var addBtn = new Border { CornerRadius = new CornerRadius(8), Background = Theme.Accent, Padding = new Thickness(13, 4, 13, 4), Cursor = Cursors.Hand, Child = Gfx.Txt("Add", 11.5, Gfx.Dark, true) };
        addBtn.MouseEnter += (_, _) => addBtn.Opacity = 0.9;
        addBtn.MouseLeave += (_, _) => addBtn.Opacity = 1;
        addBtn.MouseLeftButtonUp += (_, _) => Add();
        var dueButtons = new StackPanel { Orientation = Orientation.Horizontal };
        dueButtons.Children.Add(dueToggle); dueButtons.Children.Add(addBtn);
        DockPanel.SetDock(dueButtons, Dock.Right);
        dueLabel.FontSize = 11.5;
        var dueRow = new DockPanel { Margin = new Thickness(2, 0, 0, 0) };
        dueRow.Children.Add(dueButtons); dueRow.Children.Add(dueLabel);

        var composerStack = new StackPanel();
        composerStack.Children.Add(inputRow);
        composerStack.Children.Add(new Border { Height = 1, Background = line, Margin = new Thickness(0, 6, 0, 8) });
        composerStack.Children.Add(dueRow);

        var composerCard = new Border
        {
            CornerRadius = new CornerRadius(14), Background = Theme.TileBg,
            BorderBrush = line, BorderThickness = new Thickness(1),
            Padding = new Thickness(11, 8, 11, 8), Margin = new Thickness(0, 0, 0, 8),
            Child = composerStack,
        };
        root.Children.Add(composerCard);
        root.Children.Add(voiceStatus);

        var customBox = UI.Input(236, "e.g. 5 Dec 3pm or tomorrow 14:30");
        var customOk = Gfx.RoundButton("\uE73E", 28, Theme.Accent, Gfx.Dark, () => ApplyCustom(), "Set due time");
        customOk.Margin = new Thickness(8, 0, 0, 0);
        DockPanel.SetDock(customOk, Dock.Right);
        custom.Children.Add(customOk); custom.Children.Add(customBox);

        void UpdateDueLabel()
        {
            if (dueTarget != null) dueLabel.Text = "Due for: " + (dueTarget.Text.Length > 26 ? dueTarget.Text[..25] + "…" : dueTarget.Text);
            else dueLabel.Text = pendingDue is DateTime d ? "Due " + DueText(d) : "No due time";
        }
        void ApplyDue(DateTime? due)
        {
            if (dueTarget != null) { dueTarget.Due = due; S.Save(); dueTarget = null; Tick(); }
            else pendingDue = due;
            chips.Visibility = Visibility.Collapsed; custom.Visibility = Visibility.Collapsed; customErr.Visibility = Visibility.Collapsed;
            customBox.Clear(); UpdateDueLabel(); Render(); input.Focus();
        }
        void ApplyCustom()
        {
            if (TryParseDue(customBox.Text, out var d)) ApplyDue(d);
            else customErr.Visibility = Visibility.Visible;
        }
        customBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; ApplyCustom(); } };
        Border Chip(string text, Action act)
        {
            var b = new Border { CornerRadius = new CornerRadius(10), Background = Theme.TileBg, BorderBrush = Theme.PillBorder, BorderThickness = new Thickness(1), Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 6, 6), Cursor = Cursors.Hand, Child = Gfx.Txt(text, 11.5, Theme.Fg) };
            b.MouseEnter += (_, _) => b.Background = Theme.Hover;
            b.MouseLeave += (_, _) => b.Background = Theme.TileBg;
            b.MouseLeftButtonUp += (_, _) => act();
            return b;
        }
        static DateTime Minute(DateTime d) => new(d.Year, d.Month, d.Day, d.Hour, d.Minute, 0);
        chips.Children.Add(Chip("No due time", () => ApplyDue(null)));
        chips.Children.Add(Chip("In 1 hour", () => ApplyDue(Minute(DateTime.Now.AddHours(1)))));
        chips.Children.Add(Chip("In 3 hours", () => ApplyDue(Minute(DateTime.Now.AddHours(3)))));
        chips.Children.Add(Chip("Today 5 PM", () => ApplyDue(DateTime.Today.AddHours(17))));
        chips.Children.Add(Chip("Tomorrow 9 AM", () => ApplyDue(DateTime.Today.AddDays(1).AddHours(9))));
        chips.Children.Add(Chip("Custom…", () => { custom.Visibility = Visibility.Visible; customBox.Focus(); }));
        dueToggle.MouseLeftButtonUp += (_, _) =>
        {
            bool show = chips.Visibility != Visibility.Visible;
            chips.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (!show) { custom.Visibility = Visibility.Collapsed; customErr.Visibility = Visibility.Collapsed; }
        };
        root.Children.Add(chips); root.Children.Add(custom); root.Children.Add(customErr);

        // ---- Segmented filter bar ----
        var filterBar = new Border
        {
            CornerRadius = new CornerRadius(10), Background = Theme.TileBg, BorderBrush = line, BorderThickness = new Thickness(1),
            Padding = new Thickness(2), Margin = new Thickness(0, 0, 0, 8),
        };
        var filterGrid = new Grid();
        for (int i = 0; i < 3; i++) filterGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        filterBar.Child = filterGrid;
        foreach (var (name, col) in new[] { ("All", 0), ("Active", 1), ("Done", 2) })
        {
            var lbl = Gfx.Txt(name, 11.5, Theme.FgDim, true);
            lbl.HorizontalAlignment = HorizontalAlignment.Center;
            var tab = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(0, 5, 0, 5), Cursor = Cursors.Hand, Child = lbl };
            Grid.SetColumn(tab, col);
            string key = name;
            tab.MouseLeftButtonUp += (_, _) => { filter = key; Render(); };
            filterGrid.Children.Add(tab);
            filterTabs[key] = (tab, lbl);
        }
        root.Children.Add(filterBar);

        list = new StackPanel();
        var scroller = new ScrollViewer { MaxHeight = 220, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = list };
        root.Children.Add(scroller);

        // ---- Footer ----
        var footer = new DockPanel { Margin = new Thickness(2, 6, 2, 0) };
        clear = Gfx.Txt("Clear completed", 11.5, Theme.Accent, true);
        clear.Cursor = Cursors.Hand; clear.VerticalAlignment = VerticalAlignment.Center;
        clear.MouseLeftButtonUp += (_, _) => { S.Todos.RemoveAll(t => t.Done); S.Save(); Tick(); Render(); };
        DockPanel.SetDock(clear, Dock.Right);
        var hint = Gfx.Txt("Double-click a task to edit", 10.5, Theme.FgDim); hint.VerticalAlignment = VerticalAlignment.Center;
        footer.Children.Add(clear); footer.Children.Add(hint);
        root.Children.Add(footer);

        void Add()
        {
            if (string.IsNullOrWhiteSpace(input.Text)) return;
            var txt = input.Text.Trim();
            S.Todos.Add(new TodoItem { Text = char.ToUpper(txt[0]) + txt[1..], Due = pendingDue });
            input.Clear(); pendingDue = null; UpdateDueLabel(); S.Save(); Tick(); Render(); input.Focus();
        }
        input.KeyDown += (_, e) => { if (e.Key == Key.Enter) Add(); };

        void Render()
        {
            int total = S.Todos.Count, done = S.Todos.Count(x => x.Done), active = total - done;
            double pct = total == 0 ? 0 : (double)done / total;
            bool allDone = done == total && total > 0;
            chipText.Text = total == 0 ? "Empty" : allDone ? "All done" : $"{active} left · {Math.Round(pct * 100)}%";
            chipText.Foreground = allDone ? Gfx.Green : Theme.Fg;
            chipDot.Fill = allDone ? Gfx.Green : total == 0 ? Theme.FgDim : Theme.Accent;
            chip.Background = allDone ? Tint(Gfx.Green, 0x26) : Theme.TileBg; chip.BorderBrush = allDone ? Tint(Gfx.Green, 0x66) : line;
            subText.Text = total == 0 ? "Plan your day" : $"{done} of {total} completed";
            progress.Set(pct);
            clear.Visibility = done > 0 ? Visibility.Visible : Visibility.Collapsed;

            filterTabs["All"].lbl.Text = $"All ({total})";
            filterTabs["Active"].lbl.Text = $"Active ({active})";
            filterTabs["Done"].lbl.Text = $"Done ({done})";
            foreach (var kv in filterTabs)
            {
                bool sel = kv.Key == filter;
                kv.Value.box.Background = sel ? Theme.Hover : Brushes.Transparent;
                kv.Value.lbl.Foreground = sel ? Theme.Fg : Theme.FgDim;
            }

            list.Children.Clear();
            var items = S.Todos
                .Where(t => filter == "All" || (filter == "Active" ? !t.Done : t.Done))
                .OrderBy(t => t.Done).ThenBy(t => t.Due ?? DateTime.MaxValue).ToList();

            foreach (var item in items)
            {
                bool overdue = item.Due is DateTime d0 && !item.Done && d0 <= DateTime.Now;
                bool soon = item.Due is DateTime d1 && !item.Done && !overdue && (d1 - DateTime.Now).TotalMinutes <= 15;
                Brush accentStrip = item.Done ? Brushes.Transparent : overdue ? Gfx.Red : soon ? Gfx.Amber : Brushes.Transparent;

                var strip = new Border { Width = 3, CornerRadius = new CornerRadius(2), Background = accentStrip, Margin = new Thickness(0, 2, accentStrip == Brushes.Transparent ? 0 : 10, 2) };

                var check = new Border
                {
                    Width = 20, Height = 20, CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(2),
                    BorderBrush = item.Done ? Gfx.Green : overdue ? Gfx.Red : Theme.FgDim,
                    Background = item.Done ? Tint(Gfx.Green, 0x22) : Brushes.Transparent,
                    Child = item.Done ? Gfx.Glyph("\uE73E", 9, Gfx.Green) : null,
                    VerticalAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand,
                };
                var text = Gfx.Txt(item.Text, 12.5, item.Done ? Theme.FgDim : Theme.Fg, true);
                text.TextWrapping = TextWrapping.Wrap; text.TextTrimming = TextTrimming.None; text.VerticalAlignment = VerticalAlignment.Center;
                text.Margin = new Thickness(0); text.Cursor = Cursors.Hand;
                if (item.Done) text.TextDecorations = TextDecorations.Strikethrough;
                var textCol = new StackPanel { Margin = new Thickness(10, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
                if (item == editing)
                {
                    var box = UI.Input(210, "Task");
                    box.Text = item.Text; box.Margin = new Thickness(0);
                    bool finished = false;
                    void Finish(bool save)
                    {
                        if (finished) return;
                        finished = true;
                        if (save && !string.IsNullOrWhiteSpace(box.Text)) item.Text = box.Text.Trim();
                        editing = null; S.Save(); Tick(); Render();
                    }
                    box.PreviewKeyDown += (_, e) =>
                    {
                        if (e.Key == Key.Enter) { e.Handled = true; Finish(true); }
                        else if (e.Key == Key.Escape) { e.Handled = true; Finish(false); }
                    };
                    box.LostKeyboardFocus += (_, _) => Finish(true);
                    box.Loaded += (_, _) => { box.Focus(); Keyboard.Focus(box); box.SelectAll(); };
                    textCol.Children.Add(box);
                }
                else textCol.Children.Add(text);

                if (item.Due is DateTime due)
                {
                    Brush dueFg = item.Done ? Theme.FgDim : overdue ? Gfx.Red : soon ? Gfx.Amber : Theme.FgDim;
                    textCol.Children.Add(Gfx.Txt((overdue ? "Overdue · " : "Due ") + DueText(due), 10.5, dueFg, overdue || soon).With(t => t.Margin = new Thickness(0, 2, 0, 0)));
                }

                Border ActionIcon(string glyph, string tip, Brush fg, Action onClick)
                {
                    var btn = new Border
                    {
                        Width = 24, Height = 24, CornerRadius = new CornerRadius(12), Background = Brushes.Transparent,
                        Cursor = Cursors.Hand, ToolTip = tip, Opacity = 0, VerticalAlignment = VerticalAlignment.Center,
                        Child = Gfx.Glyph(glyph, 11.5, fg).With(g => { g.HorizontalAlignment = HorizontalAlignment.Center; g.VerticalAlignment = VerticalAlignment.Center; }),
                    };
                    btn.MouseEnter += (_, _) => btn.Background = Theme.TileBg;
                    btn.MouseLeave += (_, _) => btn.Background = Brushes.Transparent;
                    btn.MouseLeftButtonUp += (_, e) => { e.Handled = true; onClick(); };
                    return btn;
                }
                var clock = ActionIcon("\uE916", "Set due date and time", Theme.FgDim, () => { dueTarget = item; UpdateDueLabel(); chips.Visibility = Visibility.Visible; });
                clock.Margin = new Thickness(0, 0, 2, 0);
                var del = ActionIcon("\uE711", "Delete", Gfx.Red, () => { S.Todos.Remove(item); S.Save(); Tick(); Render(); });

                var rowGrid = new Grid();
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                Grid.SetColumn(strip, 0); Grid.SetColumn(check, 1); Grid.SetColumn(textCol, 2); Grid.SetColumn(clock, 3); Grid.SetColumn(del, 4);
                rowGrid.Children.Add(strip); rowGrid.Children.Add(check); rowGrid.Children.Add(textCol); rowGrid.Children.Add(clock); rowGrid.Children.Add(del);

                var card = new Border
                {
                    CornerRadius = new CornerRadius(11), Background = Theme.TileBg,
                    BorderBrush = line, BorderThickness = new Thickness(1),
                    Padding = new Thickness(11, 8, 9, 8), Margin = new Thickness(0, 0, 0, 5), Child = rowGrid,
                };
                card.MouseEnter += (_, _) => { card.Background = Theme.Hover; del.Opacity = 1; clock.Opacity = 1; };
                card.MouseLeave += (_, _) => { card.Background = Theme.TileBg; del.Opacity = 0; clock.Opacity = 0; };
                void Toggle() { item.Done = !item.Done; S.Save(); Tick(); Render(); }
                check.MouseLeftButtonUp += (_, _) => Toggle();
                var clickTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(Math.Clamp(System.Windows.Forms.SystemInformation.DoubleClickTime, 200, 400)) };
                clickTimer.Tick += (_, _) => { clickTimer.Stop(); Toggle(); };
                text.MouseLeftButtonDown += (_, e) =>
                {
                    e.Handled = true;
                    if (e.ClickCount == 1) { clickTimer.Stop(); clickTimer.Start(); }
                    else if (e.ClickCount == 2) { clickTimer.Stop(); editing = item; Render(); }
                };
                text.ToolTip = "Click to toggle · Double-click to edit";
                list.Children.Add(card);
            }
            if (items.Count == 0)
            {
                var empty = new StackPanel { Margin = new Thickness(0, 18, 0, 10) };
                var emptyBadge = new Border
                {
                    Width = 44, Height = 44, CornerRadius = new CornerRadius(22), Background = Theme.TileBg,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Child = Gfx.Glyph("\uE73E", 20, Theme.Accent).With(g => { g.HorizontalAlignment = HorizontalAlignment.Center; g.VerticalAlignment = VerticalAlignment.Center; }),
                };
                string emptyMsg = total == 0 ? "All clear. Add your first task above." : filter == "Active" ? "No active tasks left." : "No completed tasks yet.";
                var msg = Gfx.Txt(emptyMsg, 12.5, Theme.FgDim); msg.HorizontalAlignment = HorizontalAlignment.Center; msg.Margin = new Thickness(0, 8, 0, 0);
                empty.Children.Add(emptyBadge); empty.Children.Add(msg);
                list.Children.Add(empty);
            }
        }

        Render();
        input.Loaded += (_, _) => input.Focus();
        return root;
    }
}

/// <summary>Today's sunrise and sunset for the weather city (Open-Meteo, cached per day).</summary>
internal static class SunInfo
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };
    private static string city = ""; private static DateTime day;
    private static bool busy;
    public static DateTime? Rise, Set;

    public static void Ensure(Action done)
    {
        var want = AppState.S.WeatherCity;
        if (city == want && day == DateTime.Today && Rise != null) { done(); return; }
        if (busy) return;
        busy = true;
        Task.Run(async () =>
        {
            DateTime? rise = null, set = null;
            try
            {
                var geo = await Http.GetStringAsync($"https://geocoding-api.open-meteo.com/v1/search?name={Uri.EscapeDataString(want)}&count=1").ConfigureAwait(false);
                using var g = JsonDocument.Parse(geo);
                var r = g.RootElement.GetProperty("results")[0];
                double lat = r.GetProperty("latitude").GetDouble(), lon = r.GetProperty("longitude").GetDouble();
                var url = string.Create(CultureInfo.InvariantCulture,
                    $"https://api.open-meteo.com/v1/forecast?latitude={lat}&longitude={lon}&daily=sunrise,sunset&timezone=auto&forecast_days=1");
                using var w = JsonDocument.Parse(await Http.GetStringAsync(url).ConfigureAwait(false));
                var daily = w.RootElement.GetProperty("daily");
                rise = DateTime.Parse(daily.GetProperty("sunrise")[0].GetString()!, CultureInfo.InvariantCulture);
                set = DateTime.Parse(daily.GetProperty("sunset")[0].GetString()!, CultureInfo.InvariantCulture);
            }
            catch { }
            Gfx.UiPost(() =>
            {
                if (rise != null && set != null) { Rise = rise; Set = set; city = want; day = DateTime.Today; }
                busy = false;
                done();
            });
        });
    }
}

/// <summary>Flyout for the Day progress widget: a day bar with sunrise and sunset markers.</summary>
internal static class DayPopup
{
    private const double W = 300;

    public static void ShowFor(FrameworkElement anchor)
    {
        var root = new StackPanel { Width = W };
        var head = new DockPanel();
        var pct = Gfx.Txt("", 24, Theme.Fg, true); DockPanel.SetDock(pct, Dock.Right);
        head.Children.Add(pct);
        var titles = new StackPanel();
        titles.Children.Add(Gfx.Txt("Day progress", 16, Theme.Fg, true));
        titles.Children.Add(Gfx.Txt(DateTime.Now.ToString("dddd, d MMMM", CultureInfo.CurrentCulture), 12, Theme.FgDim));
        head.Children.Add(titles);
        root.Children.Add(head);

        var canvas = new Canvas { Width = W, Height = 96, Margin = new Thickness(0, 14, 0, 0) };
        root.Children.Add(canvas);
        var summary = Gfx.Txt("", 12, Theme.FgDim); summary.Margin = new Thickness(0, 6, 0, 0);
        root.Children.Add(summary);

        void Render()
        {
            canvas.Children.Clear();
            var now = DateTime.Now;
            double frac = now.TimeOfDay.TotalDays;
            bool known = SunInfo.Rise != null && SunInfo.Set != null;
            var rise = SunInfo.Rise ?? DateTime.Today.AddHours(6.5);
            var set = SunInfo.Set ?? DateTime.Today.AddHours(17.5);
            double xr = rise.TimeOfDay.TotalDays * W, xs = set.TimeOfDay.TotalDays * W, xn = frac * W;
            const double barY = 44, barH = 12;

            canvas.Children.Add(Rect(0, barY, W, barH, Gfx.Track, 6));
            canvas.Children.Add(Rect(xr, barY, Math.Max(0, xs - xr), barH, Gfx.Hex("#55FFC93C"), 6));          // daylight
            canvas.Children.Add(Rect(0, barY, Math.Max(barH, xn), barH, Theme.Accent, 6));                      // elapsed
            var dot = new Border { Width = 18, Height = 18, CornerRadius = new CornerRadius(9), Background = Brushes.White, BorderBrush = Theme.Accent, BorderThickness = new Thickness(3) };
            Canvas.SetLeft(dot, Math.Clamp(xn - 9, 0, W - 18)); Canvas.SetTop(dot, barY - 3);
            canvas.Children.Add(dot);

            canvas.Children.Add(SunMarker(xr, true, rise, known));
            canvas.Children.Add(SunMarker(xs, false, set, known));
            canvas.Children.Add(EdgeLabel("12 AM", 0, HorizontalAlignment.Left));
            canvas.Children.Add(EdgeLabel("12 AM", W, HorizontalAlignment.Right));

            pct.Text = $"{frac * 100:0}%";
            string s;
            if (now < rise) s = $"Sun rises in {Fmt(rise - now)}";
            else if (now < set) s = $"{Fmt(set - now)} of daylight left";
            else s = $"Sun has set · {Fmt(now.Date.AddDays(1).AddHours(rise.TimeOfDay.TotalHours) - now)} until sunrise";
            summary.Text = known ? s : "Sunrise and sunset are estimates (offline).";
        }

        Render();
        SunInfo.Ensure(Render);
        PopupWindow.ShowFor(anchor, root);
    }

    private static string Fmt(TimeSpan t) => t.TotalHours >= 1 ? $"{(int)t.TotalHours}h {t.Minutes:00}m" : $"{Math.Max(1, t.Minutes)}m";

    private static Border Rect(double x, double y, double w, double h, Brush fill, double r)
    {
        var b = new Border { Width = w, Height = h, CornerRadius = new CornerRadius(r), Background = fill };
        Canvas.SetLeft(b, x); Canvas.SetTop(b, y);
        return b;
    }

    private static TextBlock EdgeLabel(string text, double x, HorizontalAlignment side)
    {
        var t = Gfx.Txt(text, 10, Theme.FgDim);
        t.Width = 60; t.TextAlignment = side == HorizontalAlignment.Left ? TextAlignment.Left : TextAlignment.Right;
        Canvas.SetLeft(t, side == HorizontalAlignment.Left ? x : x - 60); Canvas.SetTop(t, 78);
        return t;
    }

    /// <summary>Sun icon above the bar with its time below, centred on x.</summary>
    private static FrameworkElement SunMarker(double x, bool rising, DateTime time, bool known)
    {
        var box = new StackPanel { Width = 64 };
        var icon = new Surface { Width = 30, Height = 26, HorizontalAlignment = HorizontalAlignment.Center };
        icon.Paint = (dc, sz) => DrawSun(dc, sz, rising);
        box.Children.Add(icon);
        var label = Gfx.Txt((known ? "" : "~") + time.ToString("t", CultureInfo.CurrentCulture), 11, Theme.Fg, true);
        label.HorizontalAlignment = HorizontalAlignment.Center;
        label.Margin = new Thickness(0, 35, 0, 0);
        box.Children.Add(label);
        Canvas.SetLeft(box, Math.Clamp(x - 32, 0, W - 64)); Canvas.SetTop(box, 0);
        return box;
    }

    private static void DrawSun(DrawingContext dc, Size sz, bool rising)
    {
        var amber = Gfx.Hex("#FFC93C"); var pen = new Pen(amber, 1.8) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        double cx = sz.Width / 2, hy = sz.Height - 5, r = 7;
        dc.PushClip(new RectangleGeometry(new Rect(0, 0, sz.Width, hy)));
        dc.DrawEllipse(amber, null, new Point(cx, hy), r, r);
        dc.Pop();
        dc.DrawLine(new Pen(Theme.FgDim, 1.6) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, new Point(cx - 12, hy), new Point(cx + 12, hy));
        for (int i = 0; i < 5; i++)
        {
            double a = Math.PI + i * Math.PI / 4;
            dc.DrawLine(pen, new Point(cx + Math.Cos(a) * (r + 3), hy + Math.Sin(a) * (r + 3)), new Point(cx + Math.Cos(a) * (r + 6), hy + Math.Sin(a) * (r + 6)));
        }
        // arrow: up for sunrise, down for sunset (small chevron beside the sun)
        double ay = hy - 6, dir = rising ? -1 : 1;
        dc.DrawLine(pen, new Point(cx + 13, ay + 3 * dir * -1), new Point(cx + 13, ay + 3 * dir));
        dc.DrawLine(pen, new Point(cx + 10.5, ay + 0.5 * dir), new Point(cx + 13, ay + 3 * dir));
        dc.DrawLine(pen, new Point(cx + 15.5, ay + 0.5 * dir), new Point(cx + 13, ay + 3 * dir));
    }
}














