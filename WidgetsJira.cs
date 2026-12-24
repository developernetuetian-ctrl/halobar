using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Halobar;

/// <summary>Jira Cloud client: my issues in the active sprint, with status, time logged and due dates.</summary>
internal static class JiraClient
{
    public sealed record Issue(string Key, string Summary, string Status, string Category, DateTime? Due, long LoggedSeconds, long EstimateSeconds);
    public sealed record Snapshot(List<Issue> Issues, string? SprintName, DateTime? SprintStart, DateTime? SprintEnd, string? Error, string? User, Dictionary<DateTime, long>? Daily = null);

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };
    private static string? sprintFieldSite, sprintField;

    public static bool Configured => !string.IsNullOrWhiteSpace(AppState.S.JiraSite) && !string.IsNullOrWhiteSpace(AppState.S.JiraEmail) && !string.IsNullOrWhiteSpace(AppState.S.JiraToken);

    public static string Site
    {
        get
        {
            var s = (AppState.S.JiraSite ?? "").Trim().TrimEnd('/');
            if (s.Length > 0 && !s.StartsWith("http", StringComparison.OrdinalIgnoreCase)) s = "https://" + s;
            return s;
        }
    }

    public static string IssueUrl(string key) => $"{Site}/browse/{key}";

    private static HttpRequestMessage Req(string path)
    {
        var r = new HttpRequestMessage(HttpMethod.Get, Site + path);
        var cred = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{AppState.S.JiraEmail.Trim()}:{AppState.S.JiraToken.Trim()}"));
        r.Headers.Authorization = new AuthenticationHeaderValue("Basic", cred);
        r.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return r;
    }

    private static string Explain(HttpStatusCode code) => code switch
    {
        HttpStatusCode.Unauthorized => "Jira rejected the email or API token.",
        HttpStatusCode.Forbidden => "Jira denied access (check the API token's permissions).",
        HttpStatusCode.NotFound => "Jira site not found. Use your full address, e.g. https://yourteam.atlassian.net",
        _ => $"Jira returned {(int)code} {code}.",
    };

    /// <summary>Checks the credentials and returns the account's display name (or an error text).</summary>
    public static async Task<(bool Ok, string Text)> TestAsync()
    {
        try
        {
            using var resp = await Http.SendAsync(Req("/rest/api/3/myself")).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return (false, Explain(resp.StatusCode));
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync().ConfigureAwait(false));
            return (true, "Connected as " + (doc.RootElement.TryGetProperty("displayName", out var n) ? n.GetString() : "your account"));
        }
        catch (Exception ex) { return (false, "Could not reach Jira: " + ex.Message); }
    }

    private static async Task<string> SprintFieldAsync()
    {
        if (sprintFieldSite == Site && sprintField != null) return sprintField;
        using var resp = await Http.SendAsync(Req("/rest/api/3/field")).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync().ConfigureAwait(false));
        string id = "customfield_10020";                                         // the usual id, if discovery finds nothing
        foreach (var f in doc.RootElement.EnumerateArray())
        {
            if (f.TryGetProperty("schema", out var sc) && sc.TryGetProperty("custom", out var cu) && (cu.GetString() ?? "").Contains("gh-sprint"))
            { id = f.GetProperty("id").GetString() ?? id; break; }
        }
        sprintFieldSite = Site; sprintField = id;
        return id;
    }

    // ---- time logged by me, per day, since the sprint started ---------------------------------------------------------
    private static string? myAccountId, myAccountKey;
    private static readonly Dictionary<string, (string Updated, List<(DateTime Day, long Secs)> Logs)> WorklogCache = new();

    private static async Task<string?> MyAccountIdAsync()
    {
        string key = Site + "|" + AppState.S.JiraEmail;
        if (myAccountId != null && myAccountKey == key) return myAccountId;
        using var resp = await Http.SendAsync(Req("/rest/api/3/myself")).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) return null;
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync().ConfigureAwait(false));
        myAccountId = doc.RootElement.TryGetProperty("accountId", out var a) ? a.GetString() : null;
        myAccountKey = key;
        return myAccountId;
    }

    /// <summary>
    /// Hours I logged on each day from <paramref name="since"/> until now, on any issue. One search finds the issues I logged work on; each issue's worklogs are
    /// fetched only when the issue changed since last time (its "updated" stamp), so a refresh is normally a single request.
    /// </summary>
    private static async Task<Dictionary<DateTime, long>?> DailyAsync(DateTime since)
    {
        string? me = await MyAccountIdAsync().ConfigureAwait(false);
        if (me == null) return null;
        string jql = $"worklogAuthor = currentUser() AND worklogDate >= \"{since:yyyy-MM-dd}\"";
        string query = $"jql={Uri.EscapeDataString(jql)}&maxResults=100&fields=updated";
        HttpResponseMessage resp = await Http.SendAsync(Req("/rest/api/3/search/jql?" + query)).ConfigureAwait(false);
        if (resp.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone or HttpStatusCode.MethodNotAllowed)
        {
            resp.Dispose();
            resp = await Http.SendAsync(Req("/rest/api/3/search?" + query)).ConfigureAwait(false);
        }
        var issues = new List<(string Key, string Updated)>();
        using (resp)
        {
            if (!resp.IsSuccessStatusCode) return null;
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync().ConfigureAwait(false));
            foreach (var it in doc.RootElement.GetProperty("issues").EnumerateArray())
                issues.Add((Str(it, "key"), it.TryGetProperty("fields", out var f) ? Str(f, "updated") : ""));
        }

        long startedAfter = new DateTimeOffset(since.Date.AddDays(-1)).ToUnixTimeMilliseconds();
        var stale = issues.Where(i => !WorklogCache.TryGetValue(i.Key, out var c) || c.Updated != i.Updated || i.Updated.Length == 0).ToList();
        await Task.WhenAll(stale.Select(async i =>
        {
            var logs = new List<(DateTime, long)>();
            using var r = await Http.SendAsync(Req($"/rest/api/3/issue/{i.Key}/worklog?startedAfter={startedAfter}&maxResults=1000")).ConfigureAwait(false);
            if (!r.IsSuccessStatusCode) return;
            using var d = JsonDocument.Parse(await r.Content.ReadAsStringAsync().ConfigureAwait(false));
            if (!d.RootElement.TryGetProperty("worklogs", out var wl)) return;
            foreach (var w in wl.EnumerateArray())
            {
                if (!w.TryGetProperty("author", out var au) || Str(au, "accountId") != me) continue;               // only my own time
                if (!DateTimeOffset.TryParse(Str(w, "started"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var st)) continue;
                logs.Add((st.DateTime.Date, Num(w, "timeSpentSeconds")));                                         // the day as Jira shows it
            }
            lock (WorklogCache) WorklogCache[i.Key] = (i.Updated, logs);
        })).ConfigureAwait(false);

        var daily = new Dictionary<DateTime, long>();
        foreach (var i in issues)
        {
            if (!WorklogCache.TryGetValue(i.Key, out var c)) continue;
            foreach (var (day, secs) in c.Logs)
                if (day >= since.Date) daily[day] = daily.GetValueOrDefault(day) + secs;
        }
        return daily;
    }

    public static async Task<Snapshot> FetchAsync()
    {
        if (Environment.GetEnvironmentVariable("HALOBAR_FAKE_JIRA") == "1") return Sample();       // self-test only
        if (!Configured) return new Snapshot(new(), null, null, null, "not-configured", null);
        try
        {
            string field = await SprintFieldAsync().ConfigureAwait(false);
            string jql = "assignee = currentUser() AND sprint in openSprints() ORDER BY duedate ASC, status ASC";
            string query = $"jql={Uri.EscapeDataString(jql)}&maxResults=100&fields=summary,status,duedate,timespent,timeoriginalestimate,{field}";

            HttpResponseMessage resp = await Http.SendAsync(Req("/rest/api/3/search/jql?" + query)).ConfigureAwait(false);
            if (resp.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone or HttpStatusCode.MethodNotAllowed)
            {
                resp.Dispose();
                resp = await Http.SendAsync(Req("/rest/api/3/search?" + query)).ConfigureAwait(false);       // older sites
            }
            using (resp)
            {
                if (!resp.IsSuccessStatusCode) return new Snapshot(new(), null, null, null, Explain(resp.StatusCode), null);
                var snap = ParseSearch(await resp.Content.ReadAsStringAsync().ConfigureAwait(false), field);
                if (snap.SprintStart is DateTime started)
                {
                    try { snap = snap with { Daily = await DailyAsync(started).ConfigureAwait(false) }; } catch { }          // the day-by-day view is optional
                }
                return snap;
            }
        }
        catch (Exception ex) { return new Snapshot(new(), null, null, null, "Could not reach Jira: " + ex.Message, null); }
    }

    private static string Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
    private static long Num(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt64() : 0;

    /// <summary>Turns a Jira search response into issues plus the active sprint's dates.</summary>
    public static Snapshot ParseSearch(string json, string sprintFieldId)
    {
        using var doc = JsonDocument.Parse(json);
        var issues = new List<Issue>();
        string? sprintName = null; DateTime? sprintStart = null, sprintEnd = null;

        foreach (var it in doc.RootElement.GetProperty("issues").EnumerateArray())
        {
            var f = it.GetProperty("fields");
            var status = f.GetProperty("status");
            string category = status.TryGetProperty("statusCategory", out var sc) ? Str(sc, "key") : "";
            DateTime? due = null;
            var dueText = Str(f, "duedate");
            if (dueText.Length > 0 && DateTime.TryParse(dueText, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) due = d.Date;

            issues.Add(new Issue(Str(it, "key"), Str(f, "summary"), Str(status, "name"), category, due, Num(f, "timespent"), Num(f, "timeoriginalestimate")));

            if (f.TryGetProperty(sprintFieldId, out var sprints) && sprints.ValueKind == JsonValueKind.Array)
                foreach (var sp in sprints.EnumerateArray())
                {
                    if (Str(sp, "state") != "active") continue;
                    if (!DateTimeOffset.TryParse(Str(sp, "endDate"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var end)) continue;
                    var endLocal = end.LocalDateTime;
                    if (sprintEnd == null || endLocal < sprintEnd)                  // several boards: the sprint that ends first
                    {
                        sprintEnd = endLocal; sprintName = Str(sp, "name");
                        sprintStart = DateTimeOffset.TryParse(Str(sp, "startDate"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var st) ? st.LocalDateTime : null;
                    }
                }
        }

        issues = issues.OrderBy(i => i.Category == "done" ? 1 : 0).ThenBy(i => i.Due ?? DateTime.MaxValue).ThenBy(i => i.Key).ToList();
        return new Snapshot(issues, sprintName, sprintStart, sprintEnd, null, null);
    }

    private static Snapshot Sample()
    {
        var today = DateTime.Today;
        return new Snapshot(new()
        {
            new("VT-482", "Fix order book flicker on reconnect", "In Progress", "indeterminate", today.AddDays(1), 3 * 3600 + 1800, 8 * 3600),
            new("VT-501", "Add SSO login for the desktop client", "To Do", "new", today.AddDays(3), 0, 16 * 3600),
            new("VT-476", "Review risk protocol changes", "In Review", "indeterminate", today.AddDays(-1), 5 * 3600, 4 * 3600),
            new("VT-455", "Update release notes", "Done", "done", null, 2 * 3600, 2 * 3600),
        }, "Sprint 42", today.AddDays(-9), today.AddDays(4).AddHours(17), null, "Sample", new Dictionary<DateTime, long>
        {
            [today.AddDays(-9)] = 7 * 3600,
            [today.AddDays(-8)] = 8 * 3600 + 1800,
            [today.AddDays(-7)] = 6 * 3600,
            [today.AddDays(-4)] = 8 * 3600,
            [today.AddDays(-3)] = 5 * 3600 + 900,
            [today.AddDays(-2)] = 7 * 3600 + 1800,
            [today.AddDays(-1)] = 8 * 3600,
        });
    }
}

/// <summary>My tasks in the current Jira sprint. Click for the list with status, logged time, due dates and links.</summary>
internal sealed class JiraWidget : Widget
{
    private StatTile tile = null!; private Border card = null!;
    private JiraClient.Snapshot? snap; private int n; private bool busy;

    public override FrameworkElement Build()
    {
        tile = new StatTile(Size, Gfx.Blue, Size * 2.3, false);
        card = tile.Card;
        tile.Title.Text = "Sprint"; tile.Value.Text = "–"; tile.Value.Foreground = Gfx.Blue;
        card.MouseLeftButtonUp += (_, _) => PopupWindow.ShowFor(card, BuildPanel());
        Refresh();                                   // one load when the widget appears; after that only the refresh button in the popup fetches
        return card;
    }

    // No background polling: tasks are fetched when the widget appears and whenever the refresh button is pressed.

    private readonly List<Action> waiting = new();

    private void Refresh(Action? done = null)
    {
        if (done != null) waiting.Add(done);
        if (busy) return;
        busy = true;
        Task.Run(async () =>
        {
            var s = await JiraClient.FetchAsync().ConfigureAwait(false);
            Gfx.UiPost(() =>
            {
                snap = s; Update(); busy = false;
                var callbacks = waiting.ToArray(); waiting.Clear();
                foreach (var cb in callbacks) cb();
            });
        });
    }

    // ---- refresh animation in the popup ----------------------------------------------------------------
    private bool refreshing;

    /// <summary>Spins the refresh icon and dims the list while the tasks are fetched again, then redraws the list with its rows sliding in.</summary>
    private void StartRefresh(Border host, Border refreshBtn, StackPanel? list)
    {
        if (refreshing) return;
        refreshing = true;
        var started = DateTime.Now;

        if (refreshBtn.Child is UIElement glyph)
        {
            var rot = new RotateTransform();
            glyph.RenderTransformOrigin = new Point(0.5, 0.5);
            glyph.RenderTransform = rot;
            rot.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(0, 360, TimeSpan.FromMilliseconds(700)) { RepeatBehavior = RepeatBehavior.Forever });
        }
        refreshBtn.Background = Theme.Hover;
        list?.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.55, 0.22, TimeSpan.FromMilliseconds(550)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever });

        Refresh(() =>
        {
            // Show the "fetching" state long enough to be seen even when the answer comes back instantly.
            var remain = TimeSpan.FromMilliseconds(900) - (DateTime.Now - started);
            void Finish() { refreshing = false; host.Child = BuildContent(host, true); }
            if (remain > TimeSpan.Zero)
            {
                var t = new DispatcherTimer { Interval = remain };
                t.Tick += (_, _) => { t.Stop(); Finish(); };
                t.Start();
            }
            else Finish();
        });
    }

    /// <summary>Days left until the sprint ends, not counting Saturdays and Sundays (partial working days round up).</summary>
    private static int DaysLeft(DateTime end)
    {
        var now = DateTime.Now;
        if (end <= now) return 0;
        double total = 0;
        for (var day = now.Date; day <= end.Date; day = day.AddDays(1))
        {
            if (day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) continue;
            var from = day == now.Date ? now : day;
            var to = day == end.Date ? end : day.AddDays(1);
            if (to > from) total += (to - from).TotalDays;
        }
        return (int)Math.Ceiling(total);
    }

    private static string DaysText(DateTime? end)
    {
        if (end == null) return "";
        if (end < DateTime.Now) return "Sprint ended";
        int d = DaysLeft(end.Value);
        return d <= 1 ? "Ends today" : $"{d} days left";
    }

    private void Update()
    {
        if (snap == null) return;
        void Set(string title, string value, Brush valueBrush, double progress, Brush bar, string caption)
        {
            tile.Title.Text = title; tile.Value.Text = value; tile.Value.Foreground = valueBrush; tile.Bar.Set(progress, bar); tile.Caption.Text = caption;
        }
        if (snap.Error == "not-configured") { Set("Jira", "Set up", Theme.FgDim, 0, Gfx.Blue, ""); card.ToolTip = "Jira is not set up. Add your site, email and API token in Halobar settings."; return; }
        if (snap.Error != null) { Set("Jira", "!", Gfx.Red, 0, Gfx.Red, "couldn't load"); card.ToolTip = snap.Error; return; }
        int total = snap.Issues.Count, open = snap.Issues.Count(i => i.Category != "done"), done = total - open;
        string sprint = string.IsNullOrWhiteSpace(snap.SprintName) ? "Sprint" : snap.SprintName!;
        int daysLeft = snap.SprintEnd != null ? DaysLeft(snap.SprintEnd.Value) : int.MaxValue;
        bool ending = snap.SprintEnd != null && daysLeft <= 1 && open > 0;                    // the last day with work still open: warm colour
        Brush state = open == 0 ? Gfx.Green : ending ? Gfx.Amber : Gfx.Blue;
        double elapsed = snap.SprintStart is DateTime st && snap.SprintEnd is DateTime en && en > st
            ? Math.Clamp((DateTime.Now - st).TotalSeconds / (en - st).TotalSeconds, 0, 1)      // the bar follows the sprint calendar, like the timeline in the popup
            : total == 0 ? 0 : (double)done / total;
        Set(sprint, open == 0 ? "All done" : $"{open} left", state, elapsed, state, "");
        card.ToolTip = $"{done} of {total} done · {open} open in {snap.SprintName ?? "the current sprint"}" + (snap.SprintEnd != null ? " · " + DaysText(snap.SprintEnd) : "");
    }

    private static void OpenInBrowser(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
    }

    private static readonly HashSet<string> GraySummaryStatuses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Done", "Ready For QA", "QA Testing Passed", "QA Testing In Progress", "Resolved",
        "Cancelled", "Canceled", "Ready for Test Case Review", "Frozen",
    };

    private static readonly HashSet<string> GreenSummaryStatuses = new(StringComparer.OrdinalIgnoreCase)
    {
        "To Do", "Ready For Dev", "Dev In Progress", "Requirement Analysis",
        "Code Review Requested", "Code Review In Progress", "Requirement Documentation",
        "Pending PO Review", "QA Testing Failed",
    };

    private static Brush SummaryBrush(JiraClient.Issue issue)
    {
        if (GraySummaryStatuses.Contains(issue.Status)) return Brushes.Gray;
        if (GreenSummaryStatuses.Contains(issue.Status)) return Gfx.Green;
        return issue.Category == "done" ? Theme.FgDim : Theme.Fg;
    }

    private static Brush CategoryBrush(string cat) => cat switch { "done" => Gfx.Green, "indeterminate" => Gfx.Blue, _ => Gfx.Hex("#9AA3B2") };

    private UIElement BuildPanel()
    {
        var host = new Border();
        host.Child = BuildContent(host, false);
        return host;
    }

    private string issueFilter = "all";

    private static Brush WithAlpha(Brush b, byte a) { var c = b is SolidColorBrush s ? s.Color : Colors.Gray; return new SolidColorBrush(Color.FromArgb(a, c.R, c.G, c.B)); }

    /// <summary>One task: key and status pill, summary, then a logged-versus-estimate bar (or a plain line when there is no estimate).</summary>
    private static UIElement IssueCard(JiraClient.Issue i, Brush lineBrush)
    {
        var tone = i.Category switch { "done" => Gfx.Green, "indeterminate" => Theme.Accent, _ => Gfx.Hex("#9AA3B2") };
        var key = Gfx.Txt(i.Key, 12, Theme.FgDim); key.FontFamily = new FontFamily("Cascadia Mono, Consolas"); key.VerticalAlignment = VerticalAlignment.Center;
        var pill = new Border
        {
            CornerRadius = new CornerRadius(11), Padding = new Thickness(10, 3, 11, 3), BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Center,
            Background = WithAlpha(tone, 0x26), BorderBrush = WithAlpha(tone, 0x66),
            Child = new StackPanel { Orientation = Orientation.Horizontal, Children =
            {
                new System.Windows.Shapes.Ellipse { Width = 6, Height = 6, Fill = tone, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center },
                Gfx.Txt(i.Status, 11.5, Theme.Fg, true),
            } },
        };
        var top = new DockPanel();
        DockPanel.SetDock(pill, Dock.Right); top.Children.Add(pill); top.Children.Add(key);

        var summary = Gfx.Txt(i.Summary, 14, SummaryBrush(i), true);
        summary.TextWrapping = TextWrapping.Wrap; summary.TextTrimming = TextTrimming.None; summary.MaxHeight = 42; summary.Margin = new Thickness(0, 10, 0, 10);

        UIElement meta;
        if (i.EstimateSeconds > 0)
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition()); g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var bar = new Meter(6, i.LoggedSeconds > i.EstimateSeconds ? Gfx.Amber : Gfx.Green) { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0) };
            bar.Set((double)i.LoggedSeconds / i.EstimateSeconds);
            var txt = new StackPanel { Orientation = Orientation.Horizontal };
            if (i.LoggedSeconds > 0) txt.Children.Add(Gfx.Txt(Gfx.Dur((int)i.LoggedSeconds), 12, Theme.Fg, true)); else txt.Children.Add(Gfx.Txt("no time logged", 12, Theme.FgDim));
            txt.Children.Add(Gfx.Txt(" / " + Gfx.Dur((int)i.EstimateSeconds), 12, Theme.FgDim));
            Grid.SetColumn(txt, 1); g.Children.Add(bar); g.Children.Add(txt);
            meta = g;
        }
        else
        {
            var facts = new StackPanel { Orientation = Orientation.Horizontal };
            var clock = Gfx.Glyph("\uE121", 12, Theme.FgDim); clock.Margin = new Thickness(0, 0, 6, 0);
            facts.Children.Add(clock);
            facts.Children.Add(Gfx.Txt((i.LoggedSeconds > 0 ? Gfx.Dur((int)i.LoggedSeconds) + " logged" : "No time logged") + " · No estimate", 12, Theme.FgDim));
            meta = facts;
        }

        var body = new StackPanel(); body.Children.Add(top); body.Children.Add(summary); body.Children.Add(meta);
        if (i.Due is DateTime due)
        {
            bool late = due < DateTime.Today && i.Category != "done", soon = due == DateTime.Today && i.Category != "done";
            var dueBrush = late ? Gfx.Red : soon ? Gfx.Amber : Theme.FgDim;
            var dueRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 7, 0, 0) };
            dueRow.Children.Add(Gfx.Glyph("\uE787", 12, dueBrush).With(c => c.Margin = new Thickness(0, 0, 6, 0)));
            dueRow.Children.Add(Gfx.Txt((late ? "Overdue " : "Due ") + due.ToString("ddd d MMM", CultureInfo.CurrentCulture), 11.5, dueBrush));
            body.Children.Add(dueRow);
        }
        var rowCard = new Border { CornerRadius = new CornerRadius(14), Background = Theme.TileBg, BorderBrush = lineBrush, BorderThickness = new Thickness(1), Padding = new Thickness(15, 12, 15, 13), Margin = new Thickness(0, 0, 0, 8), Child = body, Cursor = Cursors.Hand };
        rowCard.MouseEnter += (_, _) => rowCard.Background = Theme.Hover;
        rowCard.MouseLeave += (_, _) => rowCard.Background = Theme.TileBg;
        if (i.Category == "done") rowCard.Opacity = 0.45;                    // greyed out
        string url = JiraClient.IssueUrl(i.Key);
        rowCard.MouseLeftButtonUp += (_, _) => OpenInBrowser(url);         // anywhere on the card opens the issue
        return rowCard;
    }

    private UIElement BuildContent(Border host, bool animateIn)
    {
        var root = new StackPanel { Width = 390 };
        StackPanel? listRef = null;

        var head = new DockPanel();
        Border refresh = null!;
        refresh = Gfx.RoundButton("", 34, Theme.TileBg, Theme.Fg, () => StartRefresh(host, refresh, listRef), "Refresh");
        DockPanel.SetDock(refresh, Dock.Right);
        head.Children.Add(refresh);
        var badge = new Border
        {
            Width = 38, Height = 38, CornerRadius = new CornerRadius(11), Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center,
            Background = WithAlpha(Theme.Accent, 0x26), BorderBrush = WithAlpha(Theme.Accent, 0x55), BorderThickness = new Thickness(1),
            Child = Gfx.Glyph("\uE895", 16, Theme.Accent),
        };
        head.Children.Add(badge); DockPanel.SetDock(badge, Dock.Left);
        var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var nameRow = new StackPanel { Orientation = Orientation.Horizontal };
        nameRow.Children.Add(Gfx.Txt(snap?.SprintName ?? "Jira", 17, Theme.Fg, true));
        titles.Children.Add(nameRow);
        head.Children.Add(titles);
        root.Children.Add(head);

        if (snap == null)
        {
            titles.Children.Add(Gfx.Txt("Loading…", 12, Theme.FgDim));
            return root;
        }
        if (snap.Error == "not-configured")
        {
            titles.Children.Add(Gfx.Txt("Not set up yet", 12, Theme.FgDim));
            root.Children.Add(Gfx.Txt("Add your Jira site, email and an API token to see your sprint tasks here.", 12.5, Theme.FgDim).With(t => { t.TextWrapping = TextWrapping.Wrap; t.Margin = new Thickness(0, 12, 0, 0); }));
            var link = Gfx.Txt("Open Halobar settings", 12.5, Theme.Accent, true).With(t => { t.Margin = new Thickness(0, 10, 0, 0); t.Cursor = Cursors.Hand; t.HorizontalAlignment = HorizontalAlignment.Left; });
            link.MouseLeftButtonUp += (_, _) => SettingsWindow.ShowSingleton();
            root.Children.Add(link);
            return root;
        }
        if (snap.Error != null)
        {
            titles.Children.Add(Gfx.Txt("Couldn't load", 12, Gfx.Amber));
            root.Children.Add(Gfx.Txt(snap.Error, 12.5, Theme.FgDim).With(t => { t.TextWrapping = TextWrapping.Wrap; t.Margin = new Thickness(0, 12, 0, 0); }));
            return root;
        }

        // ---- sprint header: name + days-left chip, end date, elapsed timeline ----
        var lineBrush = Gfx.Hex("#1FFFFFFF");
        if (snap.SprintEnd is DateTime end)
        {
            int days = DaysLeft(end);
            bool warm = days <= 2;
            var tint = warm ? Gfx.Amber : Theme.Accent;
            var chip = new Border
            {
                CornerRadius = new CornerRadius(11), Padding = new Thickness(9, 3, 10, 3), Margin = new Thickness(9, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
                Background = WithAlpha(tint, 0x24), BorderBrush = WithAlpha(tint, 0x66), BorderThickness = new Thickness(1), ToolTip = "Weekends are not counted",
                Child = new StackPanel { Orientation = Orientation.Horizontal, Children =
                {
                    new System.Windows.Shapes.Ellipse { Width = 6, Height = 6, Fill = tint, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center },
                    Gfx.Txt(DaysText(end), 11.5, tint, true),
                } },
            };
            nameRow.Children.Add(chip);
            titles.Children.Add(Gfx.Txt("Ends " + end.ToString("ddd d MMM, h:mm tt", CultureInfo.CurrentCulture), 11.5, Theme.FgDim).With(t => t.Margin = new Thickness(0, 3, 0, 0)));
            if (snap.SprintStart is DateTime st && end > st)
            {
                double pct = Math.Clamp((DateTime.Now - st).TotalSeconds / (end - st).TotalSeconds, 0, 1);
                var lab = new DockPanel { Margin = new Thickness(0, 14, 0, 0) };
                var pctText = Gfx.Txt($"{pct * 100:0}% elapsed", 11.5, Theme.Accent, true); DockPanel.SetDock(pctText, Dock.Right);
                lab.Children.Add(pctText); lab.Children.Add(Gfx.Txt("Sprint timeline", 11.5, Theme.FgDim));
                root.Children.Add(lab);
                var bar = new Meter(6, Theme.Accent) { Margin = new Thickness(0, 6, 0, 0) };
                bar.Set(pct);
                root.Children.Add(bar);
            }
        }
        root.Children.Add(new Border { Height = 1, Background = lineBrush, Margin = new Thickness(0, 14, 0, 14) });

        // ---- logged time by day ----
        if (snap.Daily != null && snap.SprintStart is DateTime sprintBegin)
        {
            var days = new List<DateTime>();
            for (var d = sprintBegin.Date; d <= DateTime.Today && days.Count < 31; d = d.AddDays(1))
                if (d.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday) || snap.Daily.ContainsKey(d)) days.Add(d);
            if (days.Count > 0)
            {
                long sum = snap.Daily.Where(kv => kv.Key >= sprintBegin.Date).Sum(kv => kv.Value);
                long target = 8 * 3600, peak = Math.Max(target, days.Max(d => snap.Daily.GetValueOrDefault(d)));
                var box = new Border { CornerRadius = new CornerRadius(14), Background = Theme.TileBg, BorderBrush = lineBrush, BorderThickness = new Thickness(1), Padding = new Thickness(16, 14, 16, 12), Margin = new Thickness(0, 0, 0, 14) };
                var inner = new StackPanel();
                var line = new DockPanel();
                var totalText = Gfx.Txt(Gfx.Dur((int)sum), 20, Theme.Fg, true); DockPanel.SetDock(totalText, Dock.Right); totalText.VerticalAlignment = VerticalAlignment.Center;
                line.Children.Add(totalText);
                var lt = new StackPanel();
                lt.Children.Add(Gfx.Txt("Your logged time by day", 13.5, Theme.Fg, true));
                lt.Children.Add(Gfx.Txt($"8h daily target · {days[0].ToString("MMM d", CultureInfo.CurrentCulture)} – {days[^1].ToString("MMM d", CultureInfo.CurrentCulture)}", 11, Theme.FgDim).With(t => t.Margin = new Thickness(0, 2, 0, 0)));
                line.Children.Add(lt);
                inner.Children.Add(line);

                const double barMax = 64, labelH = 18;
                var chart = new Grid { Margin = new Thickness(0, 10, 0, 0) };
                var grid = new Grid();
                for (int c = 0; c < days.Count; c++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                for (int c = 0; c < days.Count; c++)
                {
                    var day = days[c]; long secs = snap.Daily.GetValueOrDefault(day);
                    bool isToday = day == DateTime.Today;
                    var col = new StackPanel { HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(3, 0, 3, 0), Background = Brushes.Transparent };
                    col.ToolTip = $"{day.ToString("dddd d MMM", CultureInfo.CurrentCulture)}: " + (secs > 0 ? Gfx.Dur((int)secs) : "nothing logged");
                    var slot = new Grid { Height = barMax + labelH };
                    double hgt = secs > 0 ? Math.Max(4, barMax * secs / peak) : 4;
                    FrameworkElement barEl = secs == 0 && isToday
                        ? new System.Windows.Shapes.Rectangle { Height = 8, VerticalAlignment = VerticalAlignment.Bottom, RadiusX = 2, RadiusY = 2, Stroke = Theme.Accent, StrokeThickness = 1, StrokeDashArray = new DoubleCollection { 2, 2 }, Fill = WithAlpha(Theme.Accent, 0x22) }
                        : new Border { Height = hgt, VerticalAlignment = VerticalAlignment.Bottom, CornerRadius = new CornerRadius(5, 5, 2, 2), Background = secs == 0 ? Gfx.Track : isToday ? Theme.Accent : Gfx.Hex("#3B76D8") };
                    slot.Children.Add(barEl);
                    if (secs > 0)
                        slot.Children.Add(Gfx.Txt((secs / 3600.0).ToString("0.#", CultureInfo.InvariantCulture) + "h", 11, Theme.Fg, true).With(t => { t.HorizontalAlignment = HorizontalAlignment.Center; t.VerticalAlignment = VerticalAlignment.Bottom; t.Margin = new Thickness(0, 0, 0, hgt + 3); }));
                    col.Children.Add(slot);
                    col.Children.Add(Gfx.Txt(day.ToString("ddd", CultureInfo.CurrentCulture)[..2], 11, isToday ? Theme.Accent : Theme.Fg, isToday).With(t => { t.HorizontalAlignment = HorizontalAlignment.Center; t.Margin = new Thickness(0, 6, 0, 0); }));
                    col.Children.Add(Gfx.Txt(day.Day.ToString(), 10.5, isToday ? Theme.Accent : Theme.FgDim, isToday).With(t => t.HorizontalAlignment = HorizontalAlignment.Center));
                    Grid.SetColumn(col, c); grid.Children.Add(col);
                }
                chart.Children.Add(grid);
                chart.Children.Add(new System.Windows.Shapes.Line
                {
                    X1 = 0, X2 = 1, Stretch = Stretch.Fill, Stroke = Gfx.Hex("#33FFFFFF"), StrokeThickness = 1, StrokeDashArray = new DoubleCollection { 3, 4 },
                    VerticalAlignment = VerticalAlignment.Top, Height = 1, Margin = new Thickness(0, labelH + barMax * (1 - (double)target / peak), 0, 0), IsHitTestVisible = false,
                });
                inner.Children.Add(chart);
                box.Child = inner;
                root.Children.Add(box);
            }
        }

        // ---- filter tabs + totals ----
        int open = snap.Issues.Count(i => i.Category != "done");
        long logged = snap.Issues.Sum(i => i.LoggedSeconds);
        int nProg = snap.Issues.Count(i => i.Category == "indeterminate"), nTodo = snap.Issues.Count(i => i.Category is not ("done" or "indeterminate")), nDone = snap.Issues.Count - open;

        var list = new StackPanel();
        listRef = list;
        var tabsRow = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var totals = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        totals.Children.Add(Gfx.Txt($"{nDone} done · ", 11.5, Theme.FgDim));
        totals.Children.Add(Gfx.Txt(Gfx.Dur((int)logged), 11.5, Theme.Fg, true));
        totals.Children.Add(Gfx.Txt(" logged", 11.5, Theme.FgDim));
        DockPanel.SetDock(totals, Dock.Right); tabsRow.Children.Add(totals);
        var tabs = new StackPanel { Orientation = Orientation.Horizontal };
        tabsRow.Children.Add(new Border { Background = Theme.TileBg, BorderBrush = lineBrush, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(3), HorizontalAlignment = HorizontalAlignment.Left, Child = tabs });
        root.Children.Add(tabsRow);

        void DrawTabs()
        {
            tabs.Children.Clear();
            void Tab(string key, string text, int count)
            {
                if (key != "all" && count == 0) return;
                bool sel = issueFilter == key;
                var row = new StackPanel { Orientation = Orientation.Horizontal };
                row.Children.Add(Gfx.Txt(text, 12, sel ? Theme.Fg : Theme.FgDim, sel));
                row.Children.Add(Gfx.Txt(count.ToString(), 12, Theme.FgDim).With(t => t.Margin = new Thickness(6, 0, 0, 0)));
                var b = new Border { Padding = new Thickness(11, 4, 11, 4), CornerRadius = new CornerRadius(7), Cursor = Cursors.Hand, Background = sel ? Theme.Hover : Brushes.Transparent, Child = row };
                b.MouseLeftButtonUp += (_, _) => { issueFilter = key; DrawTabs(); DrawList(); };
                tabs.Children.Add(b);
            }
            Tab("all", "All", snap.Issues.Count); Tab("progress", "In Progress", nProg); Tab("todo", "To Do", nTodo); Tab("done", "Done", nDone);
        }

        var sortedIssues = snap.Issues
            .OrderBy(i => GreenSummaryStatuses.Contains(i.Status) ? 0 : (GraySummaryStatuses.Contains(i.Status) || i.Category == "done") ? 2 : 1)
            .ThenBy(i => i.Status, StringComparer.OrdinalIgnoreCase)
            .ThenBy(i => i.Due ?? DateTime.MaxValue)
            .ThenBy(i => i.Key)
            .ToList();

        void DrawList()
        {
            list.Children.Clear();
            var shown = sortedIssues.Where(i => issueFilter switch { "progress" => i.Category == "indeterminate", "todo" => i.Category is not ("done" or "indeterminate"), "done" => i.Category == "done", _ => true }).ToList();
            if (shown.Count == 0) list.Children.Add(Gfx.Txt(snap.Issues.Count == 0 ? "No tasks assigned to you in the current sprint." : "Nothing here.", 12.5, Theme.FgDim));
            foreach (var i in shown) list.Children.Add(IssueCard(i, lineBrush));
        }
        DrawTabs(); DrawList();
        root.Children.Add(new ScrollViewer { MaxHeight = 420, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = list });

        if (animateIn)
        {
            // Fresh data: each row fades in and slides up a little after the one above it.
            int idx = 0;
            foreach (var el in list.Children.OfType<Border>())
            {
                double target = el.Opacity;
                var slide = new TranslateTransform(0, 16);
                el.RenderTransform = slide;
                el.Opacity = 0;
                var delay = TimeSpan.FromMilliseconds(70 * idx++);
                el.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, target, TimeSpan.FromMilliseconds(280)) { BeginTime = delay });
                slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(16, 0, TimeSpan.FromMilliseconds(280)) { BeginTime = delay, EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            }
            root.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.5, 1, TimeSpan.FromMilliseconds(220)));
        }
        return root;
    }
}



