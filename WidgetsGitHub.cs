using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Halobar;

/// <summary>GitHub client: pull requests created in the last N days for the configured repositories.</summary>
internal static class GitHubClient
{
    public sealed record Pr(string Repo, int Number, string Title, string Author, string State, DateTime Created, string Url);
    public sealed record Snapshot(List<Pr> Prs, string? Me, List<string> Problems, bool NotConfigured);

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };

    public static List<string> Repos => (AppState.S.GitHubRepos ?? "")
        .Split(new[] { ',', ';', '\n', '\r', ' ' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(r => r.Replace("https://github.com/", "", StringComparison.OrdinalIgnoreCase).Trim('/'))
        .Where(r => r.Count(c => c == '/') == 1).Distinct(StringComparer.OrdinalIgnoreCase).Take(12).ToList();

    private static HttpRequestMessage Req(string url)
    {
        var r = new HttpRequestMessage(HttpMethod.Get, url);
        r.Headers.UserAgent.Add(new ProductInfoHeaderValue("Halobar", "1.0"));
        r.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        r.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
        var token = AppState.S.GitHubToken;
        if (!string.IsNullOrWhiteSpace(token)) r.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Trim());
        return r;
    }

    private static string Explain(HttpStatusCode code) => code switch
    {
        HttpStatusCode.Unauthorized => "GitHub rejected the token.",
        HttpStatusCode.Forbidden => "access denied or rate limit reached (add a token).",
        HttpStatusCode.NotFound => "not found. For a private repository, use a token that can read it.",
        _ => $"GitHub returned {(int)code}.",
    };

    /// <summary>Checks the token and returns the signed-in login.</summary>
    public static async Task<(bool Ok, string Text)> TestAsync()
    {
        try
        {
            if (string.IsNullOrWhiteSpace(AppState.S.GitHubToken)) return (false, "Enter a token first.");
            using var resp = await Http.SendAsync(Req("https://api.github.com/user")).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return (false, Explain(resp.StatusCode));
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync().ConfigureAwait(false));
            var lines = new List<string> { "Connected as " + doc.RootElement.GetProperty("login").GetString() };

            // Being signed in says nothing about the repositories: check each one the widget will read.
            bool allOk = true;
            var repos = Repos;
            if (repos.Count == 0) { lines.Add("No repositories are listed yet."); allOk = false; }
            foreach (var repo in repos)
            {
                try
                {
                    using var r = await Http.SendAsync(Req($"https://api.github.com/repos/{repo}/pulls?state=open&per_page=100")).ConfigureAwait(false);
                    if (!r.IsSuccessStatusCode) { lines.Add($"✗ {repo}: {Explain(r.StatusCode)}"); allOk = false; continue; }
                    int open = ParsePulls(await r.Content.ReadAsStringAsync().ConfigureAwait(false), repo).Count;
                    lines.Add($"✓ {repo}: {open} open pull request{(open == 1 ? "" : "s")}");
                }
                catch (Exception ex) { lines.Add($"✗ {repo}: {ex.Message}"); allOk = false; }
            }
            return (allOk, string.Join("\n", lines));
        }
        catch (Exception ex) { return (false, "Could not reach GitHub: " + ex.Message); }
    }

    public static async Task<Snapshot> FetchAsync()
    {
        if (Environment.GetEnvironmentVariable("HALOBAR_FAKE_GITHUB") == "1") return Sample();       // self-test only
        var repos = Repos;
        if (repos.Count == 0) return new Snapshot(new(), null, new(), true);

        var problems = new List<string>();
        string? me = string.IsNullOrWhiteSpace(AppState.S.GitHubUser) ? null : AppState.S.GitHubUser.Trim();
        try
        {
            if (me == null && !string.IsNullOrWhiteSpace(AppState.S.GitHubToken))
            {
                using var resp = await Http.SendAsync(Req("https://api.github.com/user")).ConfigureAwait(false);
                if (resp.IsSuccessStatusCode)
                {
                    using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync().ConfigureAwait(false));
                    me = doc.RootElement.GetProperty("login").GetString();
                }
                else problems.Add("Token: " + Explain(resp.StatusCode));
            }
        }
        catch (Exception ex) { problems.Add("Could not reach GitHub: " + ex.Message); }

        var cutoff = DateTime.UtcNow.AddDays(-Math.Max(1, AppState.S.GitHubDays));
        // Every PR that is still open counts, whatever its age (an old unmerged PR is still unmerged), plus every PR
        // created inside the chosen window in any state (merged and closed ones included).
        var byKey = new Dictionary<string, Pr>();
        foreach (var repo in repos)
        {
            try
            {
                bool failed = false;
                foreach (var (state, windowOnly) in new[] { ("open", false), ("all", true) })
                {
                    for (int page = 1; page <= 3 && !failed; page++)
                    {
                        using var resp = await Http.SendAsync(Req($"https://api.github.com/repos/{repo}/pulls?state={state}&sort=created&direction=desc&per_page=100&page={page}")).ConfigureAwait(false);
                        if (!resp.IsSuccessStatusCode) { problems.Add($"{repo}: {Explain(resp.StatusCode)}"); failed = true; break; }
                        var batch = ParsePulls(await resp.Content.ReadAsStringAsync().ConfigureAwait(false), repo);
                        foreach (var p in batch.Where(p => !windowOnly || p.Created >= cutoff)) byKey[$"{repo}#{p.Number}"] = p;
                        if (batch.Count < 100 || (windowOnly && batch.Any(p => p.Created < cutoff))) break;       // no more pages / older than the window
                    }
                    if (failed) break;
                }
            }
            catch (Exception ex) { problems.Add($"{repo}: {ex.Message}"); }
        }
        return new Snapshot(byKey.Values.OrderByDescending(p => p.Created).ToList(), me, problems, false);
    }

    public static List<Pr> ParsePulls(string json, string repo)
    {
        var list = new List<Pr>();
        using var doc = JsonDocument.Parse(json);
        foreach (var p in doc.RootElement.EnumerateArray())
        {
            string stateRaw = p.GetProperty("state").GetString() ?? "open";
            bool merged = p.TryGetProperty("merged_at", out var m) && m.ValueKind == JsonValueKind.String;
            bool draft = p.TryGetProperty("draft", out var d) && d.ValueKind == JsonValueKind.True;
            string state = merged ? "merged" : stateRaw == "closed" ? "closed" : draft ? "draft" : "open";
            var created = p.GetProperty("created_at").GetDateTime().ToLocalTime();
            string author = p.TryGetProperty("user", out var u) && u.ValueKind == JsonValueKind.Object ? u.GetProperty("login").GetString() ?? "" : "";
            list.Add(new Pr(repo, p.GetProperty("number").GetInt32(), p.GetProperty("title").GetString() ?? "", author, state, created, p.GetProperty("html_url").GetString() ?? ""));
        }
        return list;
    }

    private static Snapshot Sample()
    {
        var now = DateTime.Now;
        return new Snapshot(new()
        {
            new("acme/trader-ui", 482, "Fix order book flicker on reconnect", "nedo", "open", now.AddHours(-3), "https://github.com/acme/trader-ui/pull/482"),
            new("acme/trader-ui", 479, "Add SSO login for the desktop client", "sara-khan", "open", now.AddHours(-20), "https://github.com/acme/trader-ui/pull/479"),
            new("acme/risk-core", 233, "Bump protocol version to 2.4", "nedo", "draft", now.AddDays(-2), "https://github.com/acme/risk-core/pull/233"),
            new("acme/risk-core", 231, "Refactor position limits", "ahmed-raza", "merged", now.AddDays(-3), "https://github.com/acme/risk-core/pull/231"),
            new("acme/trader-ui", 470, "Update release notes", "nedo", "merged", now.AddDays(-5), "https://github.com/acme/trader-ui/pull/470"),
            new("acme/trader-ui", 466, "Remove dead feature flags", "nedo", "closed", now.AddDays(-9), "https://github.com/acme/trader-ui/pull/466"),
        }, "nedo", new(), false);
    }
}

/// <summary>Pull requests from the configured GitHub repositories, with my unmerged ones counted on the tile.</summary>
internal sealed class GitHubWidget : Widget
{
    public override string[] AppKeys => new[] { "githubdesktop" };
    private const string DesktopAppId = "com.squirrel.GitHubDesktop.GitHubDesktop";
    private const string MarkPath = "M8 0C3.58 0 0 3.58 0 8c0 3.54 2.29 6.53 5.47 7.59.4.07.55-.17.55-.38 0-.19-.01-.82-.01-1.49-2.01.37-2.53-.49-2.69-.94-.09-.23-.48-.94-.82-1.13-.28-.15-.68-.52-.01-.53.63-.01 1.08.58 1.23.82.72 1.21 1.87.87 2.33.66.07-.52.28-.87.51-1.07-1.78-.2-3.64-.89-3.64-3.95 0-.87.31-1.59.82-2.15-.08-.2-.36-1.02.08-2.12 0 0 .67-.21 2.2.82.64-.18 1.32-.27 2-.27.68 0 1.36.09 2 .27 1.53-1.04 2.2-.82 2.2-.82.44 1.1.16 1.92.08 2.12.51.56.82 1.27.82 2.15 0 3.07-1.87 3.75-3.65 3.95.29.25.54.73.54 1.48 0 1.07-.01 1.93-.01 2.2 0 .21.15.46.55.38A8.013 8.013 0 0 0 16 8c0-4.42-3.58-8-8-8z";

    private TextBlock big = null!; private Border card = null!;
    private GitHubClient.Snapshot? snap; private int n; private bool busy; private bool refreshing;
    private readonly List<Action> waiting = new();
    private string tab = "mine";           // Mine first (Open when no token tells who "mine" is)

    /// <summary>The GitHub mark (octocat silhouette) as a vector icon.</summary>
    public static FrameworkElement Mark(double size, Brush fill) => new System.Windows.Shapes.Path
    {
        Data = Geometry.Parse(MarkPath), Fill = fill, Stretch = Stretch.Uniform, Width = size, Height = size,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
    };

    private bool IsMine(GitHubClient.Pr p) => snap?.Me != null && string.Equals(p.Author, snap.Me, StringComparison.OrdinalIgnoreCase);
    private int MyUnmerged => snap == null ? 0 : snap.Prs.Count(p => IsMine(p) && p.State is "open" or "draft");

    public override FrameworkElement Build()
    {
        double h = Size;
        card = Gfx.Card(h);
        card.Padding = new Thickness(h * 0.3, 0, h * 0.3, 0);
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var icon = Mark(h * 0.4, Theme.Fg); icon.Margin = new Thickness(0, 0, 9, 0);
        row.Children.Add(icon);
        big = Gfx.Txt("–", h * 0.36, Theme.Fg, true);
        big.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(big);
        card.Child = row;
        card.MouseLeftButtonUp += (_, _) => PopupWindow.ShowFor(card, BuildPanel());
        Refresh();                                   // one load when the widget appears; after that only the refresh button in the popup fetches
        return card;
    }

    // No background polling: pull requests are fetched when the widget appears and whenever the refresh button is pressed.

    private void Refresh(Action? done = null)
    {
        if (done != null) waiting.Add(done);
        if (busy) return;
        busy = true;
        Task.Run(async () =>
        {
            var s = await GitHubClient.FetchAsync().ConfigureAwait(false);
            Gfx.UiPost(() =>
            {
                snap = s; Update(); busy = false;
                var cbs = waiting.ToArray(); waiting.Clear();
                foreach (var cb in cbs) cb();
            });
        });
    }

    private void Update()
    {
        if (snap == null) return;
        if (snap.NotConfigured) { big.Text = "–"; card.ToolTip = "GitHub is not set up. Add repositories (and a token) in Halobar settings."; return; }
        big.Text = snap.Me == null ? snap.Prs.Count(p => p.State is "open" or "draft").ToString() : MyUnmerged.ToString();
        string mine = snap.Me == null ? "Add a token to count your own pull requests." : $"{MyUnmerged} unmerged pull request{(MyUnmerged == 1 ? "" : "s")} by {snap.Me}";
        card.ToolTip = $"{mine} · {snap.Prs.Count} PRs in the last {AppState.S.GitHubDays} days" + (snap.Problems.Count > 0 ? " · some repositories failed" : "");
    }

    private static string Ago(DateTime t)
    {
        var d = DateTime.Now - t;
        if (d.TotalMinutes < 1) return "just now";
        if (d.TotalHours < 1) return $"{(int)d.TotalMinutes}m ago";
        if (d.TotalDays < 1) return $"{(int)d.TotalHours}h ago";
        return $"{(int)d.TotalDays}d ago";
    }

    private static (string Label, Brush Color) StateLook(string s) => s switch
    {
        "merged" => ("Merged", Gfx.Purple), "closed" => ("Closed", Gfx.Red), "draft" => ("Draft", Gfx.Hex("#9AA3B2")), _ => ("Open", Gfx.Green),
    };

    /// <summary>Open GitHub Desktop (or bring it to the front).</summary>
    public static void OpenDesktop()
    {
        var wins = Native.GetAppWindows().Where(w => w.Info.Contains("githubdesktop")).Select(w => w.Handle).ToList();
        if (wins.Count > 0)
        {
            var t = wins[0];
            if (Native.IsIconic(t)) Native.ShowWindow(t, 9);
            Native.SetForegroundWindow(t);
            return;
        }
        try { Process.Start(new ProcessStartInfo(@"shell:AppsFolder\" + DesktopAppId) { UseShellExecute = true }); } catch { }
    }

    private static void OpenInBrowser(string url) { try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { } }

    // ---- popup ---------------------------------------------------------------------------------------------
    private UIElement BuildPanel()
    {
        var host = new Border();
        host.Child = BuildContent(host, false);
        return host;
    }

    private void StartRefresh(Border host, Border button, StackPanel? list)
    {
        if (refreshing) return;
        refreshing = true;
        var started = DateTime.Now;
        if (button.Child is UIElement glyph)
        {
            var rot = new RotateTransform();
            glyph.RenderTransformOrigin = new Point(0.5, 0.5); glyph.RenderTransform = rot;
            rot.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(0, 360, TimeSpan.FromMilliseconds(700)) { RepeatBehavior = RepeatBehavior.Forever });
        }
        list?.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.55, 0.22, TimeSpan.FromMilliseconds(550)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever });
        Refresh(() =>
        {
            var remain = TimeSpan.FromMilliseconds(900) - (DateTime.Now - started);
            void Finish() { refreshing = false; host.Child = BuildContent(host, true); }
            if (remain > TimeSpan.Zero) { var t = new DispatcherTimer { Interval = remain }; t.Tick += (_, _) => { t.Stop(); Finish(); }; t.Start(); }
            else Finish();
        });
    }

    private static readonly Brush Line = Gfx.Hex("#1FFFFFFF");

    private static Brush Tint(Brush b, byte a) { var c = b is SolidColorBrush s ? s.Color : Colors.Gray; return new SolidColorBrush(Color.FromArgb(a, c.R, c.G, c.B)); }

    private static string Initials(string name)
    {
        var parts = System.Text.RegularExpressions.Regex.Split(name.Trim(), @"[^A-Za-z]+").Where(x => x.Length > 0).ToList();
        string s = parts.Count >= 2 ? $"{parts[0][0]}{parts[1][0]}" : parts.Count == 1 ? parts[0][..Math.Min(2, parts[0].Length)] : "?";
        return s.ToUpperInvariant();
    }

    /// <summary>A small pull-request glyph drawn from lines and circles.</summary>
    private static FrameworkElement PrIcon(Brush stroke)
    {
        var c = new Canvas { Width = 16, Height = 16, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        void Dot(double x, double y) { var e = new System.Windows.Shapes.Ellipse { Width = 4, Height = 4, Stroke = stroke, StrokeThickness = 1.4 }; Canvas.SetLeft(e, x - 2); Canvas.SetTop(e, y - 2); c.Children.Add(e); }
        void Line(params Point[] pts) => c.Children.Add(new System.Windows.Shapes.Polyline { Points = new PointCollection(pts), Stroke = stroke, StrokeThickness = 1.4, StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });
        Dot(3, 2.5); Dot(3, 13.5); Dot(13, 13.5);
        Line(new Point(3, 4.8), new Point(3, 11.2));
        Line(new Point(13, 11.2), new Point(13, 6), new Point(10.2, 6));
        Line(new Point(11.6, 4.4), new Point(10, 6), new Point(11.6, 7.6));
        return c;
    }

    private UIElement BuildContent(Border host, bool animateIn)
    {
        var root = new StackPanel { Width = 390 };
        StackPanel? listRef = null;

        var head = new DockPanel();
        Border refresh = null!;
        refresh = Gfx.RoundButton("\uE72C", 36, Theme.TileBg, Theme.Fg, () => StartRefresh(host, refresh, listRef), "Refresh");
        refresh.CornerRadius = new CornerRadius(11); refresh.BorderBrush = Line; refresh.BorderThickness = new Thickness(1);
        DockPanel.SetDock(refresh, Dock.Right);
        head.Children.Add(refresh);
        var badge = new Border
        {
            Width = 38, Height = 38, CornerRadius = new CornerRadius(11), Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center,
            Background = Tint(Gfx.Green, 0x22), BorderBrush = Tint(Gfx.Green, 0x55), BorderThickness = new Thickness(1), Child = PrIcon(Gfx.Green),
        };
        DockPanel.SetDock(badge, Dock.Left); head.Children.Add(badge);
        var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var nameRow = new StackPanel { Orientation = Orientation.Horizontal };
        nameRow.Children.Add(Gfx.Txt("Pull requests", 17, Theme.Fg, true));
        titles.Children.Add(nameRow);
        head.Children.Add(titles);
        root.Children.Add(head);

        if (snap == null) { titles.Children.Add(Gfx.Txt("Loading…", 12, Theme.FgDim)); return root; }
        if (snap.NotConfigured)
        {
            titles.Children.Add(Gfx.Txt("Not set up yet", 12, Theme.FgDim));
            root.Children.Add(Gfx.Txt("Add the repositories to watch (owner/repo) and a GitHub token in Halobar settings.", 12.5, Theme.FgDim).With(t => { t.TextWrapping = TextWrapping.Wrap; t.Margin = new Thickness(0, 12, 0, 0); }));
            var link = Gfx.Txt("Open Halobar settings", 12.5, Theme.Accent, true).With(t => { t.Margin = new Thickness(0, 10, 0, 0); t.Cursor = Cursors.Hand; t.HorizontalAlignment = HorizontalAlignment.Left; });
            link.MouseLeftButtonUp += (_, _) => SettingsWindow.ShowSingleton();
            root.Children.Add(link);
            root.Children.Add(DesktopButton());
            return root;
        }

        int days = Math.Max(1, AppState.S.GitHubDays);
        int open = snap.Prs.Count(p => p.State is "open" or "draft");
        int closed = snap.Prs.Count - open;
        nameRow.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(10), Padding = new Thickness(9, 2, 9, 2), Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
            Background = Gfx.Track, BorderBrush = Line, BorderThickness = new Thickness(1), Child = Gfx.Txt($"{snap.Prs.Count} total", 11, Theme.Fg, true),
        });
        titles.Children.Add(Gfx.Txt($"{open} open" + (snap.Me != null ? $" · {MyUnmerged} yours" : "") + $" · {closed} merged/closed ({days}d)", 12, Theme.FgDim).With(t => { t.Margin = new Thickness(0, 3, 0, 0); t.TextWrapping = TextWrapping.Wrap; t.TextTrimming = TextTrimming.None; }));

        bool hasMe = snap.Me != null;
        if (tab == "mine" && !hasMe) tab = "open";
        int nMine = hasMe ? snap.Prs.Count(p => IsMine(p) && p.State is "open" or "draft") : 0;

        // ---- Mine / Open / Closed ----
        var strip = new Grid();
        var tabs = new List<(string Key, string Text)>();
        if (hasMe) tabs.Add(("mine", $"Mine ({nMine})"));
        tabs.Add(("open", $"Open ({open})")); tabs.Add(("closed", $"Closed ({closed})"));
        for (int c = 0; c < tabs.Count; c++)
        {
            strip.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var (key, text) = tabs[c]; bool sel = tab == key;
            var b = new Border { Padding = new Thickness(8, 7, 8, 7), CornerRadius = new CornerRadius(9), Cursor = Cursors.Hand, Background = sel ? Theme.Accent : Brushes.Transparent, Child = Gfx.Txt(text, 12.5, sel ? Gfx.Dark : Theme.Fg, sel).With(t => t.HorizontalAlignment = HorizontalAlignment.Center) };
            b.MouseLeftButtonUp += (_, _) => { tab = key; host.Child = BuildContent(host, false); };
            Grid.SetColumn(b, c); strip.Children.Add(b);
        }
        root.Children.Add(new Border { Background = Theme.TileBg, BorderBrush = Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(3), Margin = new Thickness(0, 14, 0, 0), Child = strip });
        root.Children.Add(new Border { Height = 1, Background = Line, Margin = new Thickness(0, 14, 0, 14) });

        var list = new StackPanel();
        listRef = list;
        root.Children.Add(new ScrollViewer { MaxHeight = 440, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = list });

        var shown = snap.Prs.Where(p => tab switch
        {
            "mine" => IsMine(p) && p.State is "open" or "draft",
            "closed" => p.State is "merged" or "closed",
            _ => p.State is "open" or "draft",
        }).ToList();
        if (shown.Count == 0) list.Children.Add(Gfx.Txt(tab switch { "mine" => "No unmerged pull requests of yours.", "closed" => "Nothing merged or closed lately.", _ => "No unmerged pull requests." }, 12.5, Theme.FgDim).With(t => t.Margin = new Thickness(2, 0, 0, 10)));

        foreach (var p in shown)
        {
            var (label, color) = StateLook(p.State);
            bool mine = IsMine(p);
            var pill = new Border
            {
                CornerRadius = new CornerRadius(11), Padding = new Thickness(10, 3, 11, 3), BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Center,
                Background = Tint(color, 0x22), BorderBrush = Tint(color, 0x66),
                Child = new StackPanel { Orientation = Orientation.Horizontal, Children =
                {
                    new System.Windows.Shapes.Ellipse { Width = 6, Height = 6, Fill = color, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center },
                    Gfx.Txt(label, 11.5, color, true),
                } },
            };
            var top = new DockPanel();
            DockPanel.SetDock(pill, Dock.Right); top.Children.Add(pill);
            var repoLine = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            repoLine.Children.Add(Gfx.Txt(p.Repo, 12, Theme.FgDim));
            repoLine.Children.Add(Gfx.Txt($"#{p.Number}", 12, Theme.Accent, true).With(t => t.Margin = new Thickness(8, 0, 0, 0)));
            top.Children.Add(repoLine);

            var title = Gfx.Txt(p.Title, 14, Theme.Fg, true);
            title.TextWrapping = TextWrapping.Wrap; title.TextTrimming = TextTrimming.None; title.MaxHeight = 40; title.Margin = new Thickness(0, 10, 0, 10);

            var who = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            who.Children.Add(new Border
            {
                Width = 26, Height = 26, CornerRadius = new CornerRadius(13), Margin = new Thickness(0, 0, 9, 0),
                Background = mine ? Tint(Theme.Accent, 0x44) : Theme.Hover, Child = Gfx.Txt(Initials(mine ? "You" : p.Author), 10, mine ? Theme.Accent : Theme.FgDim, true).With(t => { t.HorizontalAlignment = HorizontalAlignment.Center; t.VerticalAlignment = VerticalAlignment.Center; }),
            });
            who.Children.Add(Gfx.Txt(mine ? "You" : p.Author, 12.5, mine ? Theme.Fg : Theme.FgDim, mine).With(t => t.VerticalAlignment = VerticalAlignment.Center));
            if (mine)
                who.Children.Add(new Border { CornerRadius = new CornerRadius(5), Padding = new Thickness(7, 1, 7, 2), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Background = Tint(Theme.Accent, 0x30), BorderBrush = Tint(Theme.Accent, 0x66), BorderThickness = new Thickness(1), Child = Gfx.Txt("Yours", 10.5, Theme.Accent, true) });
            var ago = Gfx.Txt(Ago(p.Created), 12, Theme.FgDim); ago.VerticalAlignment = VerticalAlignment.Center;
            var meta = new DockPanel(); DockPanel.SetDock(ago, Dock.Right); meta.Children.Add(ago); meta.Children.Add(who);

            var body = new StackPanel(); body.Children.Add(top); body.Children.Add(title); body.Children.Add(meta);
            var rowCard = new Border
            {
                CornerRadius = new CornerRadius(14), Padding = new Thickness(15, 12, 15, 12), Margin = new Thickness(0, 0, 0, 9), Child = body, Cursor = Cursors.Hand, BorderThickness = new Thickness(1),
                Background = mine ? Tint(Theme.Accent, 0x14) : Theme.TileBg, BorderBrush = mine ? Tint(Theme.Accent, 0x55) : Line,
            };
            if (p.State is "merged" or "closed") rowCard.Opacity = 0.7;
            var rest = rowCard.Background;
            rowCard.MouseEnter += (_, _) => rowCard.Background = mine ? Tint(Theme.Accent, 0x24) : Theme.Hover;
            rowCard.MouseLeave += (_, _) => rowCard.Background = rest;
            string url = p.Url;
            rowCard.MouseLeftButtonUp += (_, _) => OpenInBrowser(url);
            list.Children.Add(rowCard);
        }

        if (snap.Problems.Count > 0)
            root.Children.Add(Gfx.Txt("Some repositories could not be read:\n" + string.Join("\n", snap.Problems.Take(4)), 10.5, Gfx.Amber).With(t => { t.TextWrapping = TextWrapping.Wrap; t.TextTrimming = TextTrimming.None; t.Margin = new Thickness(0, 6, 0, 0); }));

        root.Children.Add(DesktopButton());

        if (animateIn)
        {
            int idx = 0;
            foreach (var el in list.Children.OfType<Border>())
            {
                double target = el.Opacity;
                var slide = new TranslateTransform(0, 16);
                el.RenderTransform = slide; el.Opacity = 0;
                var delay = TimeSpan.FromMilliseconds(60 * idx++);
                el.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, target, TimeSpan.FromMilliseconds(260)) { BeginTime = delay });
                slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(16, 0, TimeSpan.FromMilliseconds(260)) { BeginTime = delay, EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            }
        }
        return root;
    }

    private static UIElement DesktopButton()
    {
        var fg = Theme.Accent;
        var content = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        content.Children.Add(Mark(16, fg)); ((FrameworkElement)content.Children[0]).Margin = new Thickness(0, 0, 9, 0);
        content.Children.Add(Gfx.Txt("Open GitHub Desktop", 13.5, fg, true));
        var btn = new Border { CornerRadius = new CornerRadius(13), Background = Theme.TileBg, BorderBrush = Theme.PillBorder, BorderThickness = new Thickness(1), Padding = new Thickness(14, 13, 14, 13), Margin = new Thickness(0, 6, 0, 0), Cursor = Cursors.Hand, Child = content };
        btn.MouseEnter += (_, _) => btn.Background = Theme.Hover;
        btn.MouseLeave += (_, _) => btn.Background = Theme.TileBg;
        btn.MouseLeftButtonUp += (_, _) => { OpenDesktop(); Window.GetWindow(btn)?.Close(); };
        return btn;
    }
}
