using System.Globalization;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;

namespace Halobar;

internal sealed class SettingsWindow : Window
{
    private static SettingsWindow? instance;
    private static Settings S => AppState.S;

    // palette
    private static readonly Brush WinBg = Theme.Solid("#15151B"), CardBg = Theme.Solid("#1F1F28"), Well = Theme.Solid("#14141A"),
        Text = Theme.Solid("#F2F2F7"), Dim = Theme.Solid("#8E8E9C"), Line = Theme.Solid("#2A2A35");

    private readonly StackPanel page = new() { Margin = new Thickness(26, 22, 26, 26) };
    private StackPanel card = null!;
    private bool loading = true;
    private readonly DispatcherTimer debounce = new() { Interval = TimeSpan.FromMilliseconds(220) };
    private Action? pending;

    public static void ShowSingleton()
    {
        if (instance != null) { instance.Activate(); return; }
        instance = new SettingsWindow();
        instance.Show();
    }

    private SettingsWindow()
    {
        Title = "Halobar Settings"; Width = 540; Height = 760; MinWidth = 460; MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = WinBg; Foreground = Text;
        Icon = AppIcon.Wpf();
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        Resources.MergedDictionaries.Add((ResourceDictionary)XamlReader.Parse(Styles));
        Resources["AccentBrush"] = Theme.Accent;
        WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.CanResizeWithGrip;
        System.Windows.Shell.WindowChrome.SetWindowChrome(this, new System.Windows.Shell.WindowChrome { CaptionHeight = 0, ResizeBorderThickness = new Thickness(6), GlassFrameThickness = new Thickness(0), UseAeroCaptionButtons = false });
        var scroller = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = page };
        var shell = new Grid();
        shell.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        shell.RowDefinitions.Add(new RowDefinition());
        shell.Children.Add(TitleBar());
        Grid.SetRow(scroller, 1); shell.Children.Add(scroller);
        Content = new Border { BorderBrush = Theme.Solid("#33FFFFFF"), BorderThickness = new Thickness(1), Child = shell };
        ContentRendered += (_, _) => scroller.ScrollToTop();

        debounce.Tick += (_, _) => { debounce.Stop(); var a = pending; pending = null; a?.Invoke(); };
        Closed += (_, _) => { instance = null; debounce.Stop(); };
        Build();
        loading = false;
    }

    /// <summary>Slim custom title bar: drag to move, double-click to maximize, minimize and close buttons.</summary>
    private UIElement TitleBar()
    {
        var bar = new Grid { Height = 40, Background = Theme.Solid("#101015") };
        bar.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount == 2) WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
            else DragMove();
        };
        var left = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
        left.Children.Add(new Grid { Width = 16, Height = 16, Margin = new Thickness(0, 0, 10, 0), Children = {
            new System.Windows.Shapes.Ellipse { Stroke = Theme.Accent, StrokeThickness = 2.4, Margin = new Thickness(1) },
            new System.Windows.Shapes.Ellipse { Fill = Brushes.White, Width = 4.5, Height = 4.5 } } });
        left.Children.Add(new TextBlock { Text = "Settings", FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = Dim, VerticalAlignment = VerticalAlignment.Center });
        bar.Children.Add(left);
        Border Btn(string glyph, Action act, bool danger)
        {
            var b = new Border { Width = 46, Background = Brushes.Transparent, Cursor = Cursors.Hand, Child = Gfx.Glyph(glyph, 10, Text).With(t => { t.HorizontalAlignment = HorizontalAlignment.Center; t.VerticalAlignment = VerticalAlignment.Center; }) };
            b.MouseEnter += (_, _) => b.Background = danger ? Theme.Solid("#E5484D") : Theme.Solid("#22FFFFFF");
            b.MouseLeave += (_, _) => b.Background = Brushes.Transparent;
            b.MouseLeftButtonDown += (_, e) => e.Handled = true;
            b.MouseLeftButtonUp += (_, _) => act();
            return b;
        }
        var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        btns.Children.Add(Btn("\uE921", () => WindowState = WindowState.Minimized, false));
        btns.Children.Add(Btn("\uE8BB", Close, true));
        bar.Children.Add(btns);
        return bar;
    }

    private void Apply()
    {
        if (loading) return;
        S.Save();
        DockManager.ApplyAll();
        Resources["AccentBrush"] = Theme.Accent;
    }

    // ---- building blocks ---------------------------------------------------------------------
    private void Section(string title, string? hint = null)
    {
        page.Children.Add(new TextBlock
        { Text = title.ToUpperInvariant(), FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = Dim, Margin = new Thickness(4, 22, 0, 8) });
        card = new StackPanel();
        page.Children.Add(new Border { Background = CardBg, CornerRadius = new CornerRadius(14), Padding = new Thickness(18, 8, 18, 8), Child = card, BorderBrush = Line, BorderThickness = new Thickness(1) });
        if (hint != null) page.Children.Add(new TextBlock { Text = hint, FontSize = 11, Foreground = Dim, Margin = new Thickness(4, 6, 0, 0), TextWrapping = TextWrapping.Wrap });
    }

    private void AddRow(UIElement e, bool last = false)
    {
        var host = new Border { Padding = new Thickness(0, 11, 0, 11), Child = e };
        if (!last) host.BorderBrush = Line;
        host.BorderThickness = new Thickness(0, 0, 0, last ? 0 : 1);
        card.Children.Add(host);
    }

    private static Grid LabelRow(string label, UIElement control, string? sub = null)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        sp.Children.Add(new TextBlock { Text = label, FontSize = 13.5, Foreground = Text });
        if (sub != null) sp.Children.Add(new TextBlock { Text = sub, FontSize = 11, Foreground = Dim, Margin = new Thickness(0, 2, 0, 0) });
        g.Children.Add(sp);
        Grid.SetColumn((FrameworkElement)control, 1);
        g.Children.Add(control);
        return g;
    }

    private void Toggle(string label, bool value, Action<bool> set, string? sub = null, bool last = false)
    {
        var c = new CheckBox { IsChecked = value, VerticalAlignment = VerticalAlignment.Center };
        c.Click += (_, _) => { set(c.IsChecked == true); Apply(); };
        AddRow(LabelRow(label, c, sub), last);
    }

    private void Segmented(string label, string[] options, string value, Action<string> set, bool last = false, bool compact = false)
    {
        var strip = new StackPanel { Orientation = Orientation.Horizontal };
        var box = new Border { Background = Well, CornerRadius = new CornerRadius(10), Padding = new Thickness(3), Child = strip };
        string current = value;
        void Render()
        {
            strip.Children.Clear();
            foreach (var o in options)
            {
                bool sel = o == current;
                var t = new TextBlock
                {
                    Text = o, FontSize = 12.5, FontWeight = sel ? FontWeights.SemiBold : FontWeights.Normal,
                    Foreground = sel ? Theme.Solid("#101016") : Text, VerticalAlignment = VerticalAlignment.Center,
                };
                var b = new Border
                {
                    Child = t, Padding = compact ? new Thickness(9, 6, 9, 6) : new Thickness(13, 6, 13, 6), CornerRadius = new CornerRadius(8), Cursor = Cursors.Hand,
                    Background = sel ? Theme.Accent : Brushes.Transparent,
                };
                b.MouseLeftButtonUp += (_, _) => { if (current == o) return; current = o; set(o); Apply(); Render(); };
                strip.Children.Add(b);
            }
        }
        Render();
        AddRow(LabelRow(label, box), last);
    }

    private void SliderRow(string label, double min, double max, double value, Func<double, string> fmt, Action<double> set, bool last = false)
    {
        var val = new TextBlock { Text = fmt(value), Width = 46, TextAlignment = TextAlignment.Right, Foreground = Dim, VerticalAlignment = VerticalAlignment.Center, FontSize = 12 };
        var s = new Slider { Minimum = min, Maximum = max, Value = value, Width = 170, IsSnapToTickEnabled = true, TickFrequency = 1 };
        s.ValueChanged += (_, _) =>
        {
            val.Text = fmt(s.Value);
            if (loading) return;
            pending = () => { set(s.Value); Apply(); };
            debounce.Stop(); debounce.Start();
        };
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        sp.Children.Add(s); sp.Children.Add(val);
        AddRow(LabelRow(label, sp), last);
    }

    private UIElement StylePicker()
    {
        var wrap = new WrapPanel { MaxWidth = 370 };
        void Render()
        {
            wrap.Children.Clear();
            foreach (var st in Theme.Styles)
            {
                bool sel = string.Equals(S.Style, st.Name, StringComparison.OrdinalIgnoreCase);
                var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                row.Children.Add(new Border
                {
                    Width = 14, Height = 14, CornerRadius = new CornerRadius(7), Margin = new Thickness(0, 0, 6, 0),
                    Background = Theme.Grad(st.TopHex, st.BottomHex),
                    BorderBrush = sel ? Theme.Solid("#101016") : Theme.Solid("#44FFFFFF"), BorderThickness = new Thickness(1),
                });
                row.Children.Add(new TextBlock
                {
                    Text = st.Name, FontSize = 12.5, FontWeight = sel ? FontWeights.SemiBold : FontWeights.Normal,
                    Foreground = sel ? Theme.Solid("#101016") : Text, VerticalAlignment = VerticalAlignment.Center,
                });
                var pill = new Border
                {
                    Padding = new Thickness(9, 5, 11, 5), Margin = new Thickness(0, 0, 6, 6), CornerRadius = new CornerRadius(8),
                    Cursor = Cursors.Hand, Child = row,
                };
                if (sel) pill.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
                else pill.Background = Well;
                pill.MouseLeftButtonUp += (_, _) => { S.Style = st.Name; Apply(); Render(); };
                wrap.Children.Add(pill);
            }
        }
        Render();
        return wrap;
    }

    // ---- content -----------------------------------------------------------------------------
    private void Build()
    {
        var head = new StackPanel { Orientation = Orientation.Horizontal };
        head.Children.Add(new Grid
        {
            Width = 52, Height = 52, Margin = new Thickness(0, 0, 16, 0),
            Children =
            {
                new System.Windows.Shapes.Ellipse { Stroke = Theme.Accent, StrokeThickness = 6, Margin = new Thickness(3) },
                new System.Windows.Shapes.Ellipse { Fill = Brushes.White, Width = 14, Height = 14 },
            },
        });
        var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        titles.Children.Add(new TextBlock { Text = "Halobar", FontSize = 28, FontWeight = FontWeights.Bold });
        titles.Children.Add(new TextBlock { Text = "A smart dock with live widgets for Windows", Foreground = Dim, FontSize = 12.5, Margin = new Thickness(0, 2, 0, 0) });
        head.Children.Add(titles);
        var glow = new LinearGradientBrush(Color.FromArgb(0x55, Theme.AccentColor.R, Theme.AccentColor.G, Theme.AccentColor.B), Color.FromRgb(0x1F, 0x1F, 0x28), new Point(0, 0), new Point(1, 1));
        var hero = new Border { Background = glow, CornerRadius = new CornerRadius(18), Padding = new Thickness(22, 20, 22, 20), BorderBrush = Theme.Solid("#33FFFFFF"), BorderThickness = new Thickness(1), Child = head };
        page.Children.Add(hero);

        Section("Dock");
        Segmented("Position", new[] { "Bottom", "Top" }, S.Position, v => S.Position = v);
        Segmented("Show taskbar on", new[] { "Main monitor", "Every monitor" }, S.AllMonitors ? "Every monitor" : "Main monitor", v => S.AllMonitors = v == "Every monitor");
        SliderRow("Icon size", 32, 64, S.IconSize, v => $"{v:0} px", v => S.IconSize = (int)v);
        SliderRow("Bar opacity", 20, 100, S.BarOpacity, v => $"{v:0}%", v => S.BarOpacity = (int)v);
        SliderRow("Popup opacity", 20, 100, S.PopupAlpha, v => $"{v:0}%", v => S.PopupAlpha = (int)v);
        SliderRow("Edge distance", 0, 24, S.Distance, v => $"{v:0} px", v => S.Distance = v);
        Toggle("Hide the Windows taskbar", S.HideTaskbar, v => S.HideTaskbar = v, "Halobar replaces it; it returns when you quit");
        Toggle("Auto-hide", S.AutoHide, v => S.AutoHide = v, "Slides away and returns at the screen edge");
        Segmented("Icon animation", new[] { "None", "Zoom", "Lift", "Bounce", "Wobble", "Glow", "Liquid" }, S.Animation, v => { S.Animation = v; S.Magnify = v != "None"; }, last: true, compact: true);

        Section("Appearance");
        AddRow(LabelRow("Style", StylePicker(), "Look & feel of the taskbar"));
        AddRow(LabelRow("Accent color", Swatches()));
        Toggle("Transparent Start menu", SysToggle.TransparencyEffects, v => SysToggle.TransparencyEffects = v, "Toggles Windows transparency effects (Acrylic/Mica on Start menu & OS UI)", last: true);

        Section("Widgets", "Switch widgets on or off and use the arrows to change their order on the dock.");
        Toggle("24-hour clock", S.Clock24, v => S.Clock24 = v);
        Toggle("Temperature in °C", S.Celsius, v => S.Celsius = v);
        Segmented("Claude plan", new[] { "Pro", "Max 5x", "Max 20x" }, S.ClaudePlan, v => S.ClaudePlan = v);
        var city = new TextBox { Text = S.WeatherCity, Width = 180 };
        void CommitCity() { var t = city.Text.Trim(); if (t.Length > 0 && t != S.WeatherCity) { S.WeatherCity = t; Apply(); } }
        city.LostFocus += (_, _) => CommitCity();
        city.KeyDown += (_, e) => { if (e.Key == Key.Enter) CommitCity(); };
        AddRow(LabelRow("Weather city", city), true);

        page.Children.Add(new TextBlock { Text = "ON THE DOCK", FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = Dim, Margin = new Thickness(4, 22, 0, 8) });
        card = new StackPanel();
        page.Children.Add(new Border { Background = CardBg, CornerRadius = new CornerRadius(14), Padding = new Thickness(18, 8, 12, 8), Child = card, BorderBrush = Line, BorderThickness = new Thickness(1) });
        RenderWidgetList();

        Section("Claude spend limit", "Shown in the Claude hover card. Anthropic does not let other apps read your spend, so copy the amounts from the Claude billing page (e.g. “You've used $142.10 of your $200.00 monthly limit. It resets on Dec 1.”) and update the spent amount from time to time.");
        TextBox MoneyBox(double value, Action<double> set)
        {
            var tb = new TextBox { Text = value.ToString("0.00", CultureInfo.InvariantCulture), Width = 110 };
            tb.LostFocus += (_, _) =>
            {
                var text = tb.Text.Replace("$", "").Replace(",", "").Trim();
                if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v >= 0) { set(v); Apply(); }
                tb.Text = (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var shown) ? shown : value).ToString("0.00", CultureInfo.InvariantCulture);
            };
            return tb;
        }
        AddRow(LabelRow("Monthly limit ($)", MoneyBox(S.ClaudeMonthlyLimit, v => S.ClaudeMonthlyLimit = v), "0 hides the spend section"));
        AddRow(LabelRow("Spent so far ($)", MoneyBox(S.ClaudeMonthlySpent, v => { S.ClaudeMonthlySpent = v; S.ClaudeSpentUpdated = DateTime.Now; }), "Update this from the billing page"));
        var resetDay = new TextBox { Text = S.ClaudeResetDay.ToString(), Width = 60 };
        resetDay.LostFocus += (_, _) => { if (int.TryParse(resetDay.Text, out var v) && v is >= 1 and <= 28) { S.ClaudeResetDay = v; Apply(); } resetDay.Text = S.ClaudeResetDay.ToString(); };
        AddRow(LabelRow("Resets on day", resetDay, "Day of the month, 1 to 28"));
        var resetHour = new TextBox { Text = S.ClaudeResetHour.ToString(), Width = 60 };
        resetHour.LostFocus += (_, _) => { if (int.TryParse(resetHour.Text, out var v) && v is >= 0 and <= 23) { S.ClaudeResetHour = v; Apply(); } resetHour.Text = S.ClaudeResetHour.ToString(); };
        AddRow(LabelRow("Resets at hour", resetHour, "0 to 23, your local time"), true);

        Section("Jira", "Shows your tasks in the current sprint. Create an API token at id.atlassian.com → Security → API tokens. The token is stored encrypted for your Windows account and is only sent to your Jira site.");
        TextBox JiraBox(string value, Action<string> set, double width = 240)
        {
            var tb = new TextBox { Text = value, Width = width };
            tb.LostFocus += (_, _) => { if (tb.Text.Trim() != value.Trim()) { value = tb.Text; set(tb.Text.Trim()); Apply(); } };
            return tb;
        }
        AddRow(LabelRow("Jira site", JiraBox(S.JiraSite, v => S.JiraSite = v), "e.g. https://yourteam.atlassian.net"));
        AddRow(LabelRow("Email", JiraBox(S.JiraEmail, v => S.JiraEmail = v), "The email of your Atlassian account"));
        var tokenBox = new PasswordBox { Width = 240 };
        if (!string.IsNullOrEmpty(S.JiraTokenEnc)) tokenBox.Password = "••••••••••••";
        tokenBox.LostFocus += (_, _) => { if (tokenBox.Password != "••••••••••••") { S.JiraToken = tokenBox.Password.Trim(); Apply(); } };
        AddRow(LabelRow("API token", tokenBox));
        var jiraState = new TextBlock { FontSize = 11, Foreground = Dim, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
        var jiraTestText = new TextBlock { Text = "Test connection", FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = Theme.Solid("#101016") };
        var jiraTest = new Border { Background = Theme.Accent, CornerRadius = new CornerRadius(9), Padding = new Thickness(14, 7, 14, 7), Cursor = Cursors.Hand, HorizontalAlignment = HorizontalAlignment.Left, Child = jiraTestText };
        jiraTest.MouseLeftButtonUp += async (_, _) =>
        {
            if (tokenBox.Password != "••••••••••••" && tokenBox.Password.Length > 0) S.JiraToken = tokenBox.Password.Trim();
            S.Save();
            jiraState.Text = "Checking…"; jiraState.Foreground = Dim;
            var (ok, text) = await JiraClient.TestAsync();
            jiraState.Text = text; jiraState.Foreground = ok ? Gfx.Green : Gfx.Amber;
        };
        var jiraRow = new StackPanel();
        jiraRow.Children.Add(jiraTest); jiraRow.Children.Add(jiraState);
        AddRow(jiraRow, true);

        Section("GitHub", "Pull requests for the repositories you list, created in the last N days. Create a token at github.com → Settings → Developer settings → Personal access tokens (read access to pull requests; private repositories need it, public ones work without). The token is stored encrypted for your Windows account and is only sent to api.github.com.");
        AddRow(LabelRow("Repositories", JiraBox(S.GitHubRepos, v => S.GitHubRepos = v, 280), "owner/repo, separated by commas"));
        var ghDays = new TextBox { Text = S.GitHubDays.ToString(), Width = 60 };
        ghDays.LostFocus += (_, _) => { if (int.TryParse(ghDays.Text, out var v) && v is >= 1 and <= 90) { S.GitHubDays = v; Apply(); } ghDays.Text = S.GitHubDays.ToString(); };
        AddRow(LabelRow("Show the last (days)", ghDays, "1 to 90, default 14"));
        AddRow(LabelRow("Your GitHub username", JiraBox(S.GitHubUser, v => S.GitHubUser = v, 200), "Optional. Taken from the token when left empty"));
        var ghToken = new PasswordBox { Width = 240 };
        if (!string.IsNullOrEmpty(S.GitHubTokenEnc)) ghToken.Password = "••••••••••••";
        ghToken.LostFocus += (_, _) => { if (ghToken.Password != "••••••••••••") { S.GitHubToken = ghToken.Password.Trim(); Apply(); } };
        AddRow(LabelRow("Access token", ghToken));
        var ghState = new TextBlock { FontSize = 11, Foreground = Dim, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
        var ghTestText = new TextBlock { Text = "Test connection", FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = Theme.Solid("#101016") };
        var ghTest = new Border { Background = Theme.Accent, CornerRadius = new CornerRadius(9), Padding = new Thickness(14, 7, 14, 7), Cursor = Cursors.Hand, HorizontalAlignment = HorizontalAlignment.Left, Child = ghTestText };
        ghTest.MouseLeftButtonUp += async (_, _) =>
        {
            if (ghToken.Password != "••••••••••••" && ghToken.Password.Length > 0) S.GitHubToken = ghToken.Password.Trim();
            S.Save();
            ghState.Text = "Checking…"; ghState.Foreground = Dim;
            var (ok, text) = await GitHubClient.TestAsync();
            ghState.Text = text; ghState.Foreground = ok ? Gfx.Green : Gfx.Amber;
            Apply();                                   // rebuild the bar so the GitHub widget fetches with these settings now
        };
        var ghRow = new StackPanel();
        ghRow.Children.Add(ghTest); ghRow.Children.Add(ghState);
        AddRow(ghRow, true);

        Section("Attendance", "The attendance widget opens this web portal in a window. Sign in once and Halobar remembers the session.");
        AddRow(LabelRow("Portal address", JiraBox(S.AttendanceUrl, v => S.AttendanceUrl = v, 280)));
        AddRow(LabelRow("Username", JiraBox(S.AttendanceUser, v => S.AttendanceUser = v, 240), "Saved sign-in, used only on the portal address above"));
        var attPass = new PasswordBox { Width = 240 };
        if (!string.IsNullOrEmpty(S.AttendancePassEnc)) attPass.Password = "••••••••••••";
        attPass.LostFocus += (_, _) => { if (attPass.Password != "••••••••••••") { S.AttendancePass = attPass.Password; Apply(); } };
        AddRow(LabelRow("Password", attPass, "Stored encrypted for your Windows account"));
        Toggle("Sign in automatically", S.AttendanceAutoLogin, v => S.AttendanceAutoLogin = v, "Fills the form and presses Sign in when the portal asks you to log in", last: true);

        Section("Voice input", "Used to dictate to-dos and meeting notes. Wispr Flow gives much better recognition: Halobar focuses the box and holds Wispr Flow's shortcut while you speak. The microphone below only drives the level animation (and the Windows engine).");
        Segmented("Dictation engine", new[] { "Wispr Flow", "Windows" }, S.VoiceEngine, v => S.VoiceEngine = v);
        AddRow(LabelRow("Wispr Flow shortcut", JiraBox(S.WisprHotkey, v => S.WisprHotkey = v, 160), "Its push-to-talk keys, e.g. Ctrl+Win"));
        Toggle("Press the shortcut for me", S.WisprSendHotkey, v => S.WisprSendHotkey = v, "Off: you hold the shortcut yourself while speaking");
        var devLabel = new TextBlock { FontSize = 12.5, Foreground = Text, MaxWidth = 220, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        void ShowDevice() => devLabel.Text = string.IsNullOrEmpty(S.MicDevice) ? "System default" : S.MicDevice;
        ShowDevice();
        var chevron = new TextBlock { Text = "", FontFamily = Gfx.IconFont, FontSize = 10, Foreground = Dim, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        var picker = new Border
        {
            Background = Well, CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 8, 12, 8), Cursor = Cursors.Hand,
            Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { devLabel, chevron } },
        };
        picker.MouseLeftButtonUp += (_, _) =>
        {
            var menu = new ContextMenu { PlacementTarget = picker, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
            void Add(string title, string value)
            {
                var item = new MenuItem { Header = title, IsCheckable = true, IsChecked = S.MicDevice == value };
                item.Click += (_, _) => { S.MicDevice = value; ShowDevice(); Apply(); };
                menu.Items.Add(item);
            }
            Add("System default", "");
            foreach (var name in MicDevices.Names()) Add(name, name);
            menu.IsOpen = true;
        };
        AddRow(LabelRow("Microphone", picker, "Which input device dictation listens to"));

        var level = new Meter(8, Gfx.Green) { Width = 150, VerticalAlignment = VerticalAlignment.Center };
        var testText = new TextBlock { Text = "Test", FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = Theme.Solid("#101016") };
        var testBtn = new Border { Background = Theme.Accent, CornerRadius = new CornerRadius(9), Padding = new Thickness(14, 7, 14, 7), Cursor = Cursors.Hand, Margin = new Thickness(10, 0, 0, 0), Child = testText };
        var testState = new TextBlock { FontSize = 11, Foreground = Dim, Margin = new Thickness(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap };
        var meter = new MicMeter();
        var testTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(7) };
        double peak = 0;
        void StopTest()
        {
            testTimer.Stop(); meter.Stop(); level.Set(0); testText.Text = "Test";
            testState.Text = peak > 0.04 ? "Your microphone is working." : "No sound detected. Check the Windows microphone privacy setting or choose another device.";
            testState.Foreground = peak > 0.04 ? Gfx.Green : Gfx.Amber;
        }
        meter.Level += l => { peak = Math.Max(peak, l); level.Set(l * 1.4); };
        testTimer.Tick += (_, _) => StopTest();
        testBtn.MouseLeftButtonUp += (_, _) =>
        {
            if (meter.Running) { StopTest(); return; }
            peak = 0; testState.Text = "Speak now…"; testState.Foreground = Dim;
            if (!meter.Start()) { testState.Text = "Could not open the microphone."; testState.Foreground = Gfx.Red; return; }
            testText.Text = "Stop"; testTimer.Start();
        };
        Closed += (_, _) => { meter.Stop(); testTimer.Stop(); };
        var testRight = new StackPanel { Orientation = Orientation.Horizontal, Children = { level, testBtn } };
        var testRow = new StackPanel();
        testRow.Children.Add(LabelRow("Test microphone", testRight));
        testRow.Children.Add(testState);
        AddRow(testRow, true);

        Section("System");
        Toggle("Launch Halobar at startup", AutoStart.IsEnabled, v => AutoStart.Set(v), last: false);

        var actions = new StackPanel { Orientation = Orientation.Horizontal };
        var restore = new Button { Content = "Restore taskbar & quit Halobar", Style = (Style)Resources["DangerButton"] };
        restore.Click += (_, _) => Program.Quit();
        actions.Children.Add(restore);
        AddRow(actions, true);
    }

    private FrameworkElement Swatches()
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        void Render()
        {
            sp.Children.Clear();
            foreach (var (name, hex) in Theme.Accents)
            {
                bool sel = hex.Equals(S.Accent, StringComparison.OrdinalIgnoreCase);
                var dot = new System.Windows.Shapes.Ellipse
                {
                    Width = 22, Height = 22, Fill = Theme.Solid(hex),
                    Stroke = sel ? Brushes.White : Brushes.Transparent, StrokeThickness = 2,
                };
                var ring = new Border { Padding = new Thickness(2), Margin = new Thickness(3, 0, 0, 0), Cursor = Cursors.Hand, Child = dot, ToolTip = name, Background = Brushes.Transparent };
                ring.MouseLeftButtonUp += (_, _) => { S.Accent = hex; Apply(); Render(); };
                sp.Children.Add(ring);
            }
        }
        Render();
        return sp;
    }

    private void RenderWidgetList()
    {
        card.Children.Clear();
        S.Widgets.RemoveAll(id => !WidgetCatalog.All.Any(w => w.Id == id));
        var ids = S.Widgets.Concat(WidgetCatalog.All.Select(w => w.Id).Where(id => !S.Widgets.Contains(id))).ToList();
        for (int n = 0; n < ids.Count; n++)
        {
            var id = ids[n];
            bool on = S.Widgets.Contains(id);
            var title = WidgetCatalog.All.First(w => w.Id == id).Title;

            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            g.Children.Add(new TextBlock { Text = title, FontSize = 13.5, Foreground = on ? Text : Dim, VerticalAlignment = VerticalAlignment.Center });

            var up = IconBtn("▲", on && S.Widgets.IndexOf(id) > 0, () => Shift(id, -1));
            var down = IconBtn("▼", on && S.Widgets.IndexOf(id) < S.Widgets.Count - 1, () => Shift(id, 1));
            Grid.SetColumn(up, 1); Grid.SetColumn(down, 2);
            var sw = new CheckBox { IsChecked = on, Margin = new Thickness(12, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
            sw.Click += (_, _) =>
            {
                if (sw.IsChecked == true) S.Widgets.Add(id); else S.Widgets.Remove(id);
                Apply(); RenderWidgetList();
            };
            Grid.SetColumn(sw, 3);
            g.Children.Add(up); g.Children.Add(down); g.Children.Add(sw);
            AddRow(g, n == ids.Count - 1);
        }
    }

    private Button IconBtn(string glyph, bool enabled, Action act)
    {
        var b = new Button { Content = glyph, Style = (Style)Resources["IconButton"], IsEnabled = enabled };
        b.Click += (_, _) => act();
        return b;
    }

    private void Shift(string id, int dir)
    {
        int i = S.Widgets.IndexOf(id), j = i + dir;
        if (i < 0 || j < 0 || j >= S.Widgets.Count) return;
        (S.Widgets[i], S.Widgets[j]) = (S.Widgets[j], S.Widgets[i]);
        Apply(); RenderWidgetList();
    }

    // ---- control templates -------------------------------------------------------------------
    private const string Styles = """
<ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">

  <!-- switch -->
  <Style TargetType="CheckBox">
    <Setter Property="Cursor" Value="Hand"/>
    <Setter Property="Template">
      <Setter.Value>
        <ControlTemplate TargetType="CheckBox">
          <Border x:Name="Track" Width="42" Height="24" CornerRadius="12" Background="#3A3A46" Padding="3">
            <Ellipse x:Name="Knob" Width="18" Height="18" Fill="White" HorizontalAlignment="Left"/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property="IsChecked" Value="True">
              <Setter TargetName="Track" Property="Background" Value="{DynamicResource AccentBrush}"/>
              <Setter TargetName="Knob" Property="HorizontalAlignment" Value="Right"/>
            </Trigger>
            <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Track" Property="Opacity" Value="0.88"/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <!-- slider -->
  <Style TargetType="Slider">
    <Setter Property="Template">
      <Setter.Value>
        <ControlTemplate TargetType="Slider">
          <Grid Height="26" Background="Transparent">
            <Border Height="4" CornerRadius="2" Background="#3A3A46" VerticalAlignment="Center"/>
            <Track x:Name="PART_Track">
              <Track.DecreaseRepeatButton>
                <RepeatButton Command="Slider.DecreaseLarge" Focusable="False">
                  <RepeatButton.Template><ControlTemplate TargetType="RepeatButton">
                    <Border Height="4" CornerRadius="2" Background="{DynamicResource AccentBrush}" VerticalAlignment="Center"/>
                  </ControlTemplate></RepeatButton.Template>
                </RepeatButton>
              </Track.DecreaseRepeatButton>
              <Track.IncreaseRepeatButton>
                <RepeatButton Command="Slider.IncreaseLarge" Focusable="False">
                  <RepeatButton.Template><ControlTemplate TargetType="RepeatButton"><Border Background="Transparent" Height="20"/></ControlTemplate></RepeatButton.Template>
                </RepeatButton>
              </Track.IncreaseRepeatButton>
              <Track.Thumb>
                <Thumb Width="18" Height="18" Cursor="Hand">
                  <Thumb.Template><ControlTemplate TargetType="Thumb"><Ellipse Fill="White" Stroke="#40000000" StrokeThickness="1"/></ControlTemplate></Thumb.Template>
                </Thumb>
              </Track.Thumb>
            </Track>
          </Grid>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <!-- text box -->
  <Style TargetType="TextBox">
    <Setter Property="Foreground" Value="#F2F2F7"/>
    <Setter Property="CaretBrush" Value="#F2F2F7"/>
    <Setter Property="Template">
      <Setter.Value>
        <ControlTemplate TargetType="TextBox">
          <Border x:Name="Bd" Background="#14141A" BorderBrush="#2F2F3B" BorderThickness="1" CornerRadius="9" Padding="10,7">
            <ScrollViewer x:Name="PART_ContentHost"/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property="IsKeyboardFocused" Value="True"><Setter TargetName="Bd" Property="BorderBrush" Value="{DynamicResource AccentBrush}"/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <!-- small icon button -->
  <Style x:Key="IconButton" TargetType="Button">
    <Setter Property="Foreground" Value="#B4B4C2"/>
    <Setter Property="FontSize" Value="9"/>
    <Setter Property="Cursor" Value="Hand"/>
    <Setter Property="Template">
      <Setter.Value>
        <ControlTemplate TargetType="Button">
          <Border x:Name="Bd" Width="28" Height="26" CornerRadius="7" Background="Transparent" Margin="1,0">
            <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center"/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Bd" Property="Background" Value="#2E2E3A"/></Trigger>
            <Trigger Property="IsEnabled" Value="False"><Setter Property="Opacity" Value="0.25"/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <!-- danger button -->
  <Style x:Key="DangerButton" TargetType="Button">
    <Setter Property="Foreground" Value="#FF8A80"/>
    <Setter Property="FontSize" Value="13"/>
    <Setter Property="Cursor" Value="Hand"/>
    <Setter Property="Template">
      <Setter.Value>
        <ControlTemplate TargetType="Button">
          <Border x:Name="Bd" CornerRadius="9" Background="#2A1E22" BorderBrush="#5A2E33" BorderThickness="1" Padding="14,8">
            <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center"/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Bd" Property="Background" Value="#3A2428"/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <!-- slim scrollbar -->
  <Style TargetType="ScrollBar">
    <Setter Property="Width" Value="10"/>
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
                  <Thumb.Template><ControlTemplate TargetType="Thumb"><Border CornerRadius="4" Background="#44444F" Margin="2,0"/></ControlTemplate></Thumb.Template>
                </Thumb>
              </Track.Thumb>
            </Track>
          </Grid>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
  <!-- password box (Jira API token) -->
  <Style TargetType="PasswordBox">
    <Setter Property="Foreground" Value="#F2F2F7"/>
    <Setter Property="CaretBrush" Value="#F2F2F7"/>
    <Setter Property="Template">
      <Setter.Value>
        <ControlTemplate TargetType="PasswordBox">
          <Border x:Name="Bd" Background="#14141A" BorderBrush="#2F2F3B" BorderThickness="1" CornerRadius="9" Padding="10,7">
            <ScrollViewer x:Name="PART_ContentHost"/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property="IsKeyboardFocused" Value="True"><Setter TargetName="Bd" Property="BorderBrush" Value="{DynamicResource AccentBrush}"/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
</ResourceDictionary>
""";
}








