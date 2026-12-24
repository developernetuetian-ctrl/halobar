using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Halobar;

/// <summary>Hover card on the Chrome dock icon listing every open tab; click a tab to switch to it.</summary>
internal static class ChromeTabs
{
    public sealed record Tab(string Title, bool Selected, AutomationElement Element);
    public sealed record ChromeWindow(IntPtr Handle, string Title, List<Tab> Tabs);

    public static bool IsChrome(string path) =>
        Path.GetFileNameWithoutExtension(path).Equals("chrome", StringComparison.OrdinalIgnoreCase);

    public static void Attach(FrameworkElement anchor) => HoverFlyout.Attach(anchor, Build, interactive: true);

    /// <summary>Reads each Chrome window's tab strip through Windows accessibility (no extension or debug port needed).</summary>
    public static List<ChromeWindow> Read()
    {
        var result = new List<ChromeWindow>();
        foreach (var w in Native.GetAppWindows().Where(x => IsChrome(x.ExePath)))
        {
            try
            {
                var root = AutomationElement.FromHandle(w.Handle);
                var cond = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.TabItem);
                var found = root.FindAll(TreeScope.Descendants, cond);
                if (found.Count == 0)
                {
                    System.Threading.Thread.Sleep(400);                    // Chrome builds its accessibility tree on the first request
                    found = root.FindAll(TreeScope.Descendants, cond);
                }
                // Tabs drawn inside a web page (for example Jira's "Comments / History") are not browser tabs: Chrome's own
                // tab strip sits above the page area, so skip anything inside the page's bounds.
                double pageTop = double.MaxValue;
                try
                {
                    var doc = root.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document));
                    if (doc != null) pageTop = doc.Current.BoundingRectangle.Top;
                }
                catch { }

                var tabs = new List<Tab>();
                foreach (AutomationElement el in found)
                {
                    string name = el.Current.Name;
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    var rect = el.Current.BoundingRectangle;
                    if (rect.IsEmpty || rect.Top >= pageTop - 2) continue;                 // inside the page content
                    bool selected = false;
                    try { selected = ((SelectionItemPattern)el.GetCurrentPattern(SelectionItemPattern.Pattern)).Current.IsSelected; } catch { }
                    tabs.Add(new Tab(name, selected, el));
                }
                if (tabs.Count > 0) result.Add(new ChromeWindow(w.Handle, w.Title, tabs));
            }
            catch { }
        }
        return result;
    }

    private static void Activate(ChromeWindow win, Tab tab)
    {
        try
        {
            if (tab.Element.TryGetCurrentPattern(SelectionItemPattern.Pattern, out var sp)) ((SelectionItemPattern)sp).Select();
            else if (tab.Element.TryGetCurrentPattern(InvokePattern.Pattern, out var ip)) ((InvokePattern)ip).Invoke();
        }
        catch { }
        if (Native.IsIconic(win.Handle)) Native.ShowWindow(win.Handle, 9);
        Native.SetForegroundWindow(win.Handle);
    }

    private static string Shorten(string s) => s.Length > 70 ? s[..69] + "…" : s;

    private static UIElement Build()
    {
        var root = new StackPanel { Width = 360 };
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var count = Gfx.Txt("", 11, Theme.FgDim); DockPanel.SetDock(count, Dock.Right); count.VerticalAlignment = VerticalAlignment.Center;
        head.Children.Add(count);
        head.Children.Add(Gfx.Txt("Chrome tabs", 15, Theme.Fg, true));
        root.Children.Add(head);

        var body = new StackPanel();
        var scroller = new ScrollViewer { MaxHeight = 380, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = body };
        root.Children.Add(scroller);
        body.Children.Add(Gfx.Txt("Reading your tabs…", 12, Theme.FgDim));

        Task.Run(() =>
        {
            var windows = Read();
            Gfx.UiPost(() => Render(windows, body, count));
        });
        return root;
    }

    private static void Render(List<ChromeWindow> windows, StackPanel body, TextBlock count)
    {
        body.Children.Clear();
        int total = windows.Sum(w => w.Tabs.Count);
        count.Text = total == 0 ? "" : $"{total} tab{(total == 1 ? "" : "s")}";
        if (total == 0)
        {
            body.Children.Add(Gfx.Txt("No tabs could be read. Open Chrome and try again.", 12, Theme.FgDim));
            return;
        }

        int index = 0;
        foreach (var win in windows)
        {
            index++;
            if (windows.Count > 1)
                body.Children.Add(Gfx.Txt($"Window {index} · {win.Tabs.Count} tab{(win.Tabs.Count == 1 ? "" : "s")}", 11, Theme.FgDim, true).With(t => t.Margin = new Thickness(2, index == 1 ? 0 : 10, 0, 4)));

            foreach (var tab in win.Tabs)
            {
                var dot = new Border { Width = 6, Height = 6, CornerRadius = new CornerRadius(3), Background = tab.Selected ? Theme.Accent : Brushes.Transparent, Margin = new Thickness(0, 0, 9, 0), VerticalAlignment = VerticalAlignment.Center };
                var title = Gfx.Txt(Shorten(tab.Title), 12.5, tab.Selected ? Theme.Fg : Theme.FgDim, tab.Selected);
                title.VerticalAlignment = VerticalAlignment.Center;
                var line = new StackPanel { Orientation = Orientation.Horizontal };
                line.Children.Add(dot); line.Children.Add(title);

                var row = new Border { CornerRadius = new CornerRadius(9), Padding = new Thickness(9, 7, 9, 7), Margin = new Thickness(0, 0, 0, 2), Child = line, Cursor = Cursors.Hand, Background = Brushes.Transparent, ToolTip = tab.Title };
                row.MouseEnter += (_, _) => row.Background = Theme.Hover;
                row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;
                var w = win; var t = tab;
                row.MouseLeftButtonUp += (_, _) => { Activate(w, t); Window.GetWindow(row)?.Close(); };
                body.Children.Add(row);
            }
        }
    }
}

