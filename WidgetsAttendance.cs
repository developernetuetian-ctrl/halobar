using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Halobar;

/// <summary>The attendance portal (FlowHCM) in its own window. You sign in once; the session is kept for next time.</summary>
internal sealed class AttendanceWindow : Window
{
    private static AttendanceWindow? instance;
    public static bool IsOpen => instance != null;
    private readonly WebView2 web = new();
    private readonly TextBlock note = Gfx.Txt("", 13, Gfx.Amber);
    private System.Windows.Threading.DispatcherTimer? scrapeTimer;

    public static string Url
    {
        get
        {
            var u = (AppState.S.AttendanceUrl ?? "").Trim();
            if (u.Length == 0) u = "https://logiciel.flowhcm.com/";
            if (!u.StartsWith("http", StringComparison.OrdinalIgnoreCase) && !u.StartsWith("file:", StringComparison.OrdinalIgnoreCase)) u = "https://" + u;
            return u;
        }
    }

    // ---- saved sign-in -----------------------------------------------------------------------------
    private int fillAttempts;
    private System.Windows.Threading.DispatcherTimer? fillTimer;

    internal const string FillScript = @"(function(u,p,submit){
      const vis=e=>e&&e.offsetParent!==null;
      const pw=[...document.querySelectorAll('input[type=password]')].find(vis); if(!pw) return 'nologin';
      const form=pw.closest('form')||document;
      const inputs=[...form.querySelectorAll('input')].filter(i=>vis(i)&&!['password','hidden','checkbox','radio','submit','button'].includes(i.type));
      const user=inputs.find(i=>/user|email|login|name/i.test((i.name||'')+(i.id||'')+(i.placeholder||'')+(i.autocomplete||'')))||inputs[0];
      const set=(el,v)=>{const d=Object.getOwnPropertyDescriptor(HTMLInputElement.prototype,'value');d.set.call(el,v);el.dispatchEvent(new Event('input',{bubbles:true}));el.dispatchEvent(new Event('change',{bubbles:true}));};
      if(user) set(user,u); set(pw,p);
      const cb=[...form.querySelectorAll('input[type=checkbox]')].find(c=>/remember|keep|stay/i.test((c.name||'')+(c.id||'')+((c.parentElement&&c.parentElement.innerText)||'')));
      if(cb&&!cb.checked) cb.click();
      if(submit){const btn=form.querySelector('button[type=submit],input[type=submit]')||[...form.querySelectorAll('button')].find(b=>/sign|log/i.test(b.innerText)); if(btn) setTimeout(()=>btn.click(),400);}
      return 'filled';})";

    /// <summary>Fills the portal's sign-in form with the credentials saved in Settings (only on the portal's own address).</summary>
    private void StartAutoFill()
    {
        var s = AppState.S;
        if (string.IsNullOrEmpty(s.AttendanceUser) || string.IsNullOrEmpty(s.AttendancePass) || fillAttempts >= 2) return;
        if (web.CoreWebView2 == null || !Uri.TryCreate(web.Source?.ToString(), UriKind.Absolute, out var here) || !Uri.TryCreate(Url, UriKind.Absolute, out var home)) return;
        if (!string.Equals(here.Host, home.Host, StringComparison.OrdinalIgnoreCase) || here.Scheme != home.Scheme) return;   // never fill another site

        fillTimer?.Stop();
        int tries = 0;
        fillTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
        fillTimer.Tick += async (_, _) =>
        {
            if (++tries > 8 || fillAttempts >= 2) { fillTimer?.Stop(); return; }
            try
            {
                string call = $"{FillScript}({System.Text.Json.JsonSerializer.Serialize(s.AttendanceUser)},{System.Text.Json.JsonSerializer.Serialize(s.AttendancePass)},{(s.AttendanceAutoLogin ? "true" : "false")})";
                var result = await web.CoreWebView2.ExecuteScriptAsync(call);
                if (result.Contains("filled")) { fillAttempts++; fillTimer?.Stop(); }
            }
            catch { fillTimer?.Stop(); }
        };
        fillTimer.Start();
    }

    /// <summary>The script call that fills the sign-in form with the saved credentials.</summary>
    internal static string FillCall(bool submit)
    {
        var s = AppState.S;
        return $"{FillScript}({System.Text.Json.JsonSerializer.Serialize(s.AttendanceUser)},{System.Text.Json.JsonSerializer.Serialize(s.AttendancePass)},{(submit ? "true" : "false")})";
    }

    public static void ShowSingleton()
    {
        if (instance != null) { instance.Activate(); if (instance.WindowState == WindowState.Minimized) instance.WindowState = WindowState.Normal; return; }
        instance = new AttendanceWindow();
        instance.Show();
        instance.Topmost = true; instance.Topmost = false; instance.Activate();   // come to the front
    }

    private AttendanceWindow()
    {
        Title = "Attendance"; Width = 1120; Height = 780; MinWidth = 700; MinHeight = 500;
        WindowStartupLocation = WindowStartupLocation.Manual;
        var wa = SystemParameters.WorkArea;                                   // always on the main screen
        Left = wa.Left + Math.Max(0, (wa.Width - Width) / 2); Top = wa.Top + Math.Max(0, (wa.Height - Height) / 2);
        Background = Theme.Solid("#15151B");
        Icon = AppIcon.Wpf();

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var bar = new DockPanel { Margin = new Thickness(10, 8, 10, 8) };
        var back = Gfx.RoundButton("", 30, Theme.TileBg, Theme.Fg, () => { if (web.CanGoBack) web.GoBack(); }, "Back");
        var reload = Gfx.RoundButton("", 30, Theme.TileBg, Theme.Fg, () => web.Reload(), "Reload");
        var home = Gfx.RoundButton("", 30, Theme.TileBg, Theme.Fg, () => web.Source = new Uri(Url), "Attendance home");
        var browser = Gfx.Txt("Open in browser", 12, Theme.Accent, true);
        browser.Cursor = Cursors.Hand; browser.VerticalAlignment = VerticalAlignment.Center; browser.Margin = new Thickness(12, 0, 0, 0);
        browser.MouseLeftButtonUp += (_, _) => { try { Process.Start(new ProcessStartInfo((web.Source ?? new Uri(Url)).ToString()) { UseShellExecute = true }); } catch { } };
        var sync = Gfx.RoundButton("\uE895", 30, Theme.TileBg, Theme.Fg, () => _ = ReadPageAsync(), "Sync sign-in time from this page");
        foreach (var b in new FrameworkElement[] { back, reload, home, sync }) { b.Margin = new Thickness(0, 0, 6, 0); }
        DockPanel.SetDock(back, Dock.Left); DockPanel.SetDock(reload, Dock.Left); DockPanel.SetDock(home, Dock.Left); DockPanel.SetDock(sync, Dock.Left); DockPanel.SetDock(browser, Dock.Right);
        bar.Children.Add(back); bar.Children.Add(reload); bar.Children.Add(home); bar.Children.Add(sync); bar.Children.Add(browser);
        note.Margin = new Thickness(8, 0, 0, 0); note.VerticalAlignment = VerticalAlignment.Center;
        bar.Children.Add(note);
        root.Children.Add(bar);

        // Keep the login session between runs: the portal's cookies live in Halobar's own browser profile.
        web.CreationProperties = new CoreWebView2CreationProperties { UserDataFolder = Path.Combine(Settings.Dir, "webview") };
        Grid.SetRow(web, 1);
        root.Children.Add(web);
        Content = root;

        web.CoreWebView2InitializationCompleted += (_, e) =>
        {
            if (!e.IsSuccess)
            {
                note.Text = "The Microsoft Edge WebView2 runtime is needed to show the portal here. Use \"Open in browser\" instead.";
                return;
            }
            // Pop-ups and "open in new tab" links stay inside this window (sign-in flows rely on this).
            web.CoreWebView2.NewWindowRequested += (_, a) => { a.Handled = true; web.CoreWebView2.Navigate(a.Uri); };
            web.CoreWebView2.DocumentTitleChanged += (_, _) => Title = string.IsNullOrWhiteSpace(web.CoreWebView2.DocumentTitle) ? "Attendance" : web.CoreWebView2.DocumentTitle;
            web.CoreWebView2.NavigationCompleted += (_, _) => { StartAutoFill(); _ = ReadPageAsync(); };
            web.CoreWebView2.SourceChanged += (_, _) => { StartAutoFill(); _ = ReadPageAsync(); };       // single-page apps swap the login form without a reload
        };

        // No polling: the page is read when it loads or navigates, when this window gains or loses focus, and when Sync is pressed.
        Activated += (_, _) => _ = ReadPageAsync();
        Deactivated += (_, _) => _ = ReadPageAsync();

        try { web.Source = new Uri(Url); } catch { note.Text = "The attendance address in Settings is not valid."; }
        Closed += (_, _) =>
        {
            fillTimer?.Stop();
            scrapeTimer?.Stop();
            instance = null;
            try { web.Dispose(); } catch { }
        };
    }

    private async System.Threading.Tasks.Task ReadPageAsync()
    {
        try
        {
            if (web.CoreWebView2 == null) return;
            string json = await web.CoreWebView2.ExecuteScriptAsync("document.body ? document.body.innerText : ''");
            string? text = System.Text.Json.JsonSerializer.Deserialize<string>(json);
            if (!string.IsNullOrEmpty(text)) AttendanceProbe.UpdateFromPageText(text);
        }
        catch { }
    }
}

/// <summary>
/// Parses today's sign-in and sign-out times from the AttendanceWindow WebView2 page text when the user opens it,
/// and retains the values in Settings without keeping any background WebView2 host in memory.
/// </summary>
internal static class AttendanceProbe
{
    public static event Action? Updated;

    /// <summary>False until the portal has been read at least once this run.</summary>
    public static bool Checked { get; private set; }

    public static DateTime? SignedInAt
    {
        get
        {
            var t = AppState.S.AttendanceSignedIn;
            return t is DateTime d && d.Date == DateTime.Today ? d : null;
        }
    }

    private static readonly System.Text.RegularExpressions.Regex SignedIn =
        new(@"signed\s*in[^0-9]{0,30}?(\d{1,2}:\d{2}(?::\d{2})?\s*[AaPp]\.?[Mm]\.?)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    private static readonly System.Text.RegularExpressions.Regex SignedOutRx =
        new(@"signed\s*out[^0-9]{0,30}?(\d{1,2}:\d{2}(?::\d{2})?\s*[AaPp]\.?[Mm]\.?)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    public static DateTime? SignedOutAt
    {
        get { var t = AppState.S.AttendanceSignedOut; return t is DateTime d && d.Date == DateTime.Today ? d : null; }
    }

    public static void UpdateFromPageText(string text)
    {
        try
        {
            var m = SignedIn.Match(text);
            if (m.Success && DateTime.TryParse(m.Groups[1].Value.Replace(".", ""), CultureInfo.InvariantCulture, DateTimeStyles.None, out var t))
            {
                var at = DateTime.Today.Add(t.TimeOfDay);
                bool changed = AppState.S.AttendanceSignedIn != at;
                if (changed) AppState.S.AttendanceSignedIn = at;

                DateTime? outAt = null;
                var mo = SignedOutRx.Match(text);
                if (mo.Success && DateTime.TryParse(mo.Groups[1].Value.Replace(".", ""), CultureInfo.InvariantCulture, DateTimeStyles.None, out var to))
                    outAt = DateTime.Today.Add(to.TimeOfDay);
                if (AppState.S.AttendanceSignedOut != outAt) { AppState.S.AttendanceSignedOut = outAt; changed = true; }
                if (changed) AppState.S.Save();
                Checked = true;
                Updated?.Invoke();
                return;
            }
            if (text.IndexOf("ATTENDANCE", StringComparison.OrdinalIgnoreCase) >= 0 && text.Length > 400)
            {
                if (AppState.S.AttendanceSignedIn != null || AppState.S.AttendanceSignedOut != null)
                {
                    AppState.S.AttendanceSignedIn = null; AppState.S.AttendanceSignedOut = null; AppState.S.Save();
                }
                Checked = true;
                Updated?.Invoke();
            }
        }
        catch (Exception ex) { Program.Log(ex); }
    }
}

/// <summary>Attendance: time since you signed in (read from the portal), and a click away from the portal.</summary>
internal sealed class AttendanceWidget : Widget
{
    public override bool UsesScreenTime => false;
    private StatTile tile = null!; private Border card = null!;
    private Action? onUpdated;

    public override FrameworkElement Build()
    {
        tile = new StatTile(Size, Gfx.Green);
        card = tile.Card;
        tile.Title.Text = "Attendance";

        card.MouseLeftButtonUp += (_, _) => PopupWindow.ShowFor(card, BuildPopup());      // the portal window opens only from the button
        var menu = new ContextMenu();
        var open = new MenuItem { Header = "Open in browser", Icon = Gfx.MenuIcon("\uE774") };
        open.Click += (_, _) => { try { Process.Start(new ProcessStartInfo(AttendanceWindow.Url) { UseShellExecute = true }); } catch { } };
        var portal = new MenuItem { Header = "Open attendance portal", Icon = Gfx.MenuIcon("\uE8A7") };
        portal.Click += (_, _) => AttendanceWindow.ShowSingleton();
        menu.Items.Add(portal); menu.Items.Add(open);
        card.ContextMenu = menu;

        onUpdated = RefreshDisplay;
        AttendanceProbe.Updated += onUpdated;
        RefreshDisplay();
        return card;
    }

    public override void Stop()
    {
        if (onUpdated != null) { AttendanceProbe.Updated -= onUpdated; onUpdated = null; }
        base.Stop();
    }

    private static UIElement BuildPopup()
    {
        var root = new StackPanel { Width = 336 };

        // ---- Header with emerald gradient badge and live status pill ----
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        var badge = new Border
        {
            Width = 34, Height = 34, CornerRadius = new CornerRadius(11),
            Background = Gfx.Gradient("#34D3A0", "#0E9F7A"),
            Child = Gfx.Glyph("\uE823", 16, Brushes.White).With(g => { g.HorizontalAlignment = HorizontalAlignment.Center; g.VerticalAlignment = VerticalAlignment.Center; }),
        };
        var titleCol = new StackPanel { Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        var subTitle = Gfx.Txt(DateTime.Today.ToString("dddd, d MMM", CultureInfo.CurrentCulture), 11, Theme.FgDim);
        titleCol.Children.Add(Gfx.Txt("Attendance", 16, Theme.Fg, true));
        titleCol.Children.Add(subTitle);

        var statusPill = new Border { CornerRadius = new CornerRadius(11), Background = Theme.TileBg, BorderBrush = Theme.PillBorder, BorderThickness = new Thickness(1), Padding = new Thickness(10, 4, 10, 4), VerticalAlignment = VerticalAlignment.Center };
        var statusText = Gfx.Txt("", 11, Theme.FgDim, true); statusPill.Child = statusText;
        DockPanel.SetDock(statusPill, Dock.Right);
        DockPanel.SetDock(badge, Dock.Left);
        head.Children.Add(statusPill);
        head.Children.Add(badge);
        head.Children.Add(titleCol);
        root.Children.Add(head);

        // ---- Hero elapsed / shift progress card ----
        var heroVal = Gfx.Txt("–", 26, Theme.Fg, true);
        var heroSub = Gfx.Txt("", 11.5, Theme.FgDim); heroSub.Margin = new Thickness(0, 2, 0, 0);
        var progress = new Meter(7, Gfx.Green) { Margin = new Thickness(0, 10, 0, 6) };
        var goalRow = new DockPanel();
        var goalLeft = Gfx.Txt("9h shift progress", 10.5, Theme.FgDim);
        var goalRight = Gfx.Txt("", 10.5, Theme.FgDim, true); DockPanel.SetDock(goalRight, Dock.Right);
        goalRow.Children.Add(goalRight); goalRow.Children.Add(goalLeft);

        var heroStack = new StackPanel();
        heroStack.Children.Add(heroVal);
        heroStack.Children.Add(heroSub);
        heroStack.Children.Add(progress);
        heroStack.Children.Add(goalRow);

        var heroCard = new Border
        {
            CornerRadius = new CornerRadius(14), Background = Theme.TileBg,
            BorderBrush = Theme.PillBorder, BorderThickness = new Thickness(1),
            Padding = new Thickness(14, 12, 14, 12), Margin = new Thickness(0, 0, 0, 10),
            Child = heroStack,
        };
        root.Children.Add(heroCard);

        // ---- 3-column summary tiles: Login | Est. Time-Out (+9h) | Out / Remaining ----
        var tilesGrid = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        for (int i = 0; i < 3; i++) tilesGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        (Border card, TextBlock val, TextBlock lbl) StatTile(string title, int col, Thickness margin)
        {
            var lbl = Gfx.Txt(title, 10, Theme.FgDim);
            var val = Gfx.Txt("–", 13, Theme.Fg, true).With(t => t.Margin = new Thickness(0, 3, 0, 0));
            var sp = new StackPanel(); sp.Children.Add(lbl); sp.Children.Add(val);
            var b = new Border
            {
                CornerRadius = new CornerRadius(11), Background = Theme.TileBg,
                BorderBrush = Theme.PillBorder, BorderThickness = new Thickness(1),
                Padding = new Thickness(10, 8, 10, 8), Margin = margin, Child = sp,
            };
            Grid.SetColumn(b, col);
            tilesGrid.Children.Add(b);
            return (b, val, lbl);
        }

        var tIn = StatTile("Login time", 0, new Thickness(0, 0, 4, 0));
        var tEst = StatTile("Est. out (+9h)", 1, new Thickness(2, 0, 2, 0));
        var tEnd = StatTile("Remaining", 2, new Thickness(4, 0, 0, 0));
        root.Children.Add(tilesGrid);

        // ---- Interactive actions ----
        var primaryBtn = new Border
        {
            CornerRadius = new CornerRadius(11), Background = Gfx.Gradient("#34D3A0", "#0E9F7A"), Padding = new Thickness(14, 10, 14, 10),
            Cursor = Cursors.Hand,
            Child = Gfx.Txt("Open attendance portal", 13, Brushes.White, true).With(t => t.HorizontalAlignment = HorizontalAlignment.Center),
        };
        primaryBtn.MouseEnter += (_, _) => primaryBtn.Opacity = 0.9;
        primaryBtn.MouseLeave += (_, _) => primaryBtn.Opacity = 1;
        primaryBtn.MouseLeftButtonUp += (_, _) => { AttendanceWindow.ShowSingleton(); Window.GetWindow(primaryBtn)?.Close(); };
        root.Children.Add(primaryBtn);

        var secBtn = new Border
        {
            CornerRadius = new CornerRadius(10), Background = Theme.TileBg,
            BorderBrush = Theme.PillBorder, BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(0, 8, 0, 0), Cursor = Cursors.Hand,
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center,
                Children =
                {
                    Gfx.Glyph("\uE8A7", 12, Theme.Accent).With(g => { g.Margin = new Thickness(0, 0, 6, 0); g.VerticalAlignment = VerticalAlignment.Center; }),
                    Gfx.Txt("Open in browser", 11.5, Theme.Fg, true).With(t => t.VerticalAlignment = VerticalAlignment.Center),
                },
            },
        };
        secBtn.MouseEnter += (_, _) => secBtn.Background = Theme.Hover;
        secBtn.MouseLeave += (_, _) => secBtn.Background = Theme.TileBg;
        secBtn.MouseLeftButtonUp += (_, _) =>
        {
            try { Process.Start(new ProcessStartInfo(AttendanceWindow.Url) { UseShellExecute = true }); } catch { }
            Window.GetWindow(secBtn)?.Close();
        };
        root.Children.Add(secBtn);

        void Render()
        {
            var inAt = AttendanceProbe.SignedInAt;
            var outAt = AttendanceProbe.SignedOutAt;

            if (inAt is DateTime a && outAt is DateTime o && o > a)
            {
                var w = o - a;
                var est = a.AddHours(9);
                double pct = Math.Clamp(w.TotalHours / 9.0, 0, 1);
                statusText.Text = "Signed out"; statusText.Foreground = Gfx.Green;
                heroVal.Text = $"{(int)w.TotalHours:00}h {w.Minutes:00}m";
                heroSub.Text = "Total time worked today";
                progress.Set(pct);
                goalRight.Text = $"{Math.Round(pct * 100)}%";
                tIn.val.Text = a.ToString("t", CultureInfo.CurrentCulture);
                tEst.val.Text = est.ToString("t", CultureInfo.CurrentCulture);
                tEst.val.Foreground = Theme.Fg;
                tEnd.lbl.Text = "Signed out";
                tEnd.val.Text = o.ToString("t", CultureInfo.CurrentCulture);
                tEnd.val.Foreground = Gfx.Green;
            }
            else if (inAt is DateTime s)
            {
                var el = DateTime.Now - s; if (el < TimeSpan.Zero) el = TimeSpan.Zero;
                var estOut = s.AddHours(9);
                var rem = estOut - DateTime.Now;
                double pct = Math.Clamp(el.TotalHours / 9.0, 0, 1);
                bool done9h = rem <= TimeSpan.Zero;

                statusText.Text = done9h ? "9h complete" : "Clocked in";
                statusText.Foreground = done9h ? Gfx.Green : Theme.Accent;
                heroVal.Text = $"{(int)el.TotalHours:00}:{el.Minutes:00}:{el.Seconds:00}";
                heroSub.Text = done9h ? $"9h shift completed at {estOut:t}" : $"Est. time-out at {estOut:t}";
                progress.Set(pct);
                goalRight.Text = $"{Math.Round(pct * 100)}%";

                tIn.val.Text = s.ToString("t", CultureInfo.CurrentCulture);
                tEst.val.Text = estOut.ToString("t", CultureInfo.CurrentCulture);
                tEst.val.Foreground = done9h ? Gfx.Green : Theme.Accent;
                if (done9h)
                {
                    var over = -rem;
                    tEnd.lbl.Text = "Overtime";
                    tEnd.val.Text = $"+{(int)over.TotalHours}h {over.Minutes:00}m";
                    tEnd.val.Foreground = Gfx.Amber;
                }
                else
                {
                    tEnd.lbl.Text = "Remaining";
                    tEnd.val.Text = $"{(int)rem.TotalHours}h {rem.Minutes:00}m";
                    tEnd.val.Foreground = Theme.Fg;
                }
            }
            else
            {
                statusText.Text = AttendanceProbe.Checked ? "Not signed in" : "Portal closed";
                statusText.Foreground = AttendanceProbe.Checked ? Gfx.Amber : Theme.FgDim;
                heroVal.Text = "–";
                heroSub.Text = AttendanceProbe.Checked ? "The portal shows no sign-in for today." : "Open the attendance portal to sync today's sign-in.";
                progress.Set(0);
                goalRight.Text = "0%";
                tIn.val.Text = "–";
                tEst.val.Text = "–";
                tEst.val.Foreground = Theme.Fg;
                tEnd.lbl.Text = "Remaining";
                tEnd.val.Text = "–";
                tEnd.val.Foreground = Theme.Fg;
            }
        }

        Render();
        Action updated = Render;
        AttendanceProbe.Updated += updated;
        System.Windows.Threading.DispatcherTimer? timer = null;
        if (AttendanceWindow.IsOpen)
        {
            timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            timer.Tick += (_, _) => { if (!AttendanceWindow.IsOpen) timer?.Stop(); else Render(); };
            timer.Start();
        }
        root.Unloaded += (_, _) => { timer?.Stop(); AttendanceProbe.Updated -= updated; };
        return root;
    }

    public override void Tick()
    {
        RefreshDisplay();
    }

    private void RefreshDisplay()
    {
        var inAt = AttendanceProbe.SignedInAt; var outAt = AttendanceProbe.SignedOutAt;
        var ci = CultureInfo.CurrentCulture;
        static string Short(DateTime t) => t.ToString("h:mm", CultureInfo.InvariantCulture) + (t.Hour < 12 ? "a" : "p");      // 8:19p
        void Set(string title, string value, Brush valueBrush, double progress, Brush bar, string caption)
        {
            tile.Title.Text = title; tile.Value.Text = value; tile.Value.Foreground = valueBrush; tile.Bar.Set(progress, bar); tile.Caption.Text = caption;
        }

        if (inAt is DateTime since && outAt is DateTime signedOut && signedOut > since)
        {
            var worked = signedOut - since;
            Set(since.ToString("t", ci), "✓ " + Short(signedOut), Gfx.Green, Math.Clamp(worked.TotalHours / 9.0, 0, 1), Gfx.Green, $"{(int)worked.TotalHours}h {worked.Minutes:00}m worked");
            card.ToolTip = $"Signed out at {signedOut:t}. Time worked: {(int)worked.TotalHours}h {worked.Minutes:00}m.";
            AlertGlow.Set(card, null);
            return;
        }
        if (inAt is DateTime start)
        {
            var estOut = start.AddHours(9);
            var rem = estOut - DateTime.Now;
            bool nineHoursPassed = rem <= TimeSpan.Zero;
            double pct = Math.Clamp((DateTime.Now - start).TotalHours / 9.0, 0, 1);
            if (nineHoursPassed) { var over = -rem; Set(start.ToString("t", ci), "→ " + Short(estOut), Gfx.Amber, 1, Gfx.Green, $"+{(int)over.TotalHours}h {over.Minutes:00}m · sign out"); }
            else Set(start.ToString("t", ci), "→ " + Short(estOut), Gfx.Green, pct, Gfx.Green, $"{(int)rem.TotalHours}h {rem.Minutes:00}m");
            AlertGlow.Set(card, nineHoursPassed ? "#34D3A0" : null);
            card.ToolTip = nineHoursPassed
                ? $"Signed in at {start:t}. 9 hours have passed (since {estOut:t}) — remember to sign out."
                : $"Signed in at {start:t}. Est. time-out (+9h): {estOut:t}. {(int)rem.TotalHours}h {rem.Minutes:00}m to go.";
            return;
        }
        if (AttendanceProbe.Checked)
        {
            Set("Not in", "–", Gfx.Amber, 0, Gfx.Amber, "sign in at portal");
            AlertGlow.Set(card, "#FFB84D");
            card.ToolTip = "The portal shows no sign-in for today. Click to open it.";
            return;
        }
        Set("Attendance", "–", Theme.FgDim, 0, Gfx.Green, "not synced");
        AlertGlow.Set(card, "#FFB84D");
        card.ToolTip = "Not signed in yet. Click to open the attendance portal and sync your login time.";
    }
}
