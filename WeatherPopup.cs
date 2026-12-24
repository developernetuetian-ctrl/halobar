using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Halobar;

/// <summary>Click popup for the Weather widget: tabs for the next 10 days (default) and the next 24 hours, with the chance of rain.</summary>
internal static class WeatherPopup
{
    private sealed record Hour(DateTime Time, int Code, double Temp, int RainChance);
    private sealed record Day(DateTime Date, int Code, double Max, double Min, int RainChance, int? Aqi = null);
    private sealed record Forecast(string City, List<Hour> Hours, List<Day> Days);

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };

    // ---- local cache: the forecast is kept on disk for the entire calendar date so opening the popup does not hit the network again until the next day ----
    private sealed record Cached(string Key, DateTime FetchedAt, Forecast Data);
    private static Cached? cache; private static bool cacheLoaded;
    private static string CachePath => Path.Combine(Settings.Dir, "weather-forecast.json");
    private static string KeyOf(string city, bool celsius) => "v2|" + city.Trim().ToLowerInvariant() + "|" + (celsius ? "C" : "F");       // v2: the forecast now carries the air quality

    private static Cached? Load()
    {
        if (!cacheLoaded)
        {
            cacheLoaded = true;
            try { if (File.Exists(CachePath)) cache = JsonSerializer.Deserialize<Cached>(File.ReadAllText(CachePath)); } catch { cache = null; }
        }
        return cache;
    }

    /// <summary>The cached forecast for this city and unit, if it was fetched today; reused all day and refreshed on the first visit of the next day.</summary>
    private static Forecast? Fresh(string city, bool celsius)
    {
        var c = Load();
        return c != null && c.Key == KeyOf(city, celsius) && c.FetchedAt.Date == DateTime.Today ? c.Data : null;
    }

    private static Forecast? Stale(string city, bool celsius) { var c = Load(); return c != null && c.Key == KeyOf(city, celsius) ? c.Data : null; }

    private static void Store(string city, bool celsius, Forecast data)
    {
        cache = new Cached(KeyOf(city, celsius), DateTime.Now, data);
        try { Directory.CreateDirectory(Settings.Dir); File.WriteAllText(CachePath, JsonSerializer.Serialize(cache)); } catch { }
    }

    private static bool showHours;                         // the 10-day tab is shown first, each time the popup opens

    private sealed class Hdr { public TextBlock Title = null!, Summary = null!, Now = null!, Cond = null!, HL = null!; public Border IconHost = null!; }

    private static readonly Brush Line = Gfx.Hex("#1FFFFFFF");

    private static string Condition(int c) => c switch
    {
        0 => "Clear", 1 => "Mostly clear", 2 => "Partly cloudy", 3 => "Cloudy", 45 or 48 => "Fog",
        >= 51 and <= 57 => "Drizzle", >= 61 and <= 67 => "Rain", >= 71 and <= 77 => "Snow", >= 80 and <= 82 => "Showers",
        85 or 86 => "Snow showers", >= 95 => "Thunderstorm", _ => "—",
    };

    public static void ShowFor(FrameworkElement anchor)
    {
        showHours = false;
        var root = new StackPanel { Width = 350 };
        var H = new Hdr();

        var top = new DockPanel();
        var tabs = new StackPanel { Orientation = Orientation.Horizontal };
        var tabBox = new Border { Background = Theme.TileBg, BorderBrush = Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(9), Padding = new Thickness(3), Child = tabs, VerticalAlignment = VerticalAlignment.Top };
        DockPanel.SetDock(tabBox, Dock.Right); top.Children.Add(tabBox);

        var left = new StackPanel();
        var cityRow = new StackPanel { Orientation = Orientation.Horizontal };
        var pin = new Grid { Width = 14, Height = 18, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        pin.Children.Add(new System.Windows.Shapes.Path { Data = Geometry.Parse("M6.5,1 A5.5,5.5 0 0 1 12,6.5 C12,10.5 6.5,16 6.5,16 C6.5,16 1,10.5 1,6.5 A5.5,5.5 0 0 1 6.5,1 Z"), Stroke = Theme.Accent, StrokeThickness = 1.5, Stretch = Stretch.None });
        pin.Children.Add(new System.Windows.Shapes.Ellipse { Width = 4, Height = 4, Fill = Theme.Accent, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 5.5, 0, 0) });
        cityRow.Children.Add(pin);
        H.Title = Gfx.Txt(AppState.S.WeatherCity, 17, Theme.Fg, true);
        cityRow.Children.Add(H.Title);
        left.Children.Add(cityRow);

        var nowRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
        H.Now = Gfx.Txt("…", 40, Theme.Fg, true); H.Now.VerticalAlignment = VerticalAlignment.Center;
        nowRow.Children.Add(H.Now);
        var condCol = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 0, 0) };
        var condRow = new StackPanel { Orientation = Orientation.Horizontal };
        H.IconHost = new Border { Width = 20, Height = 20, Margin = new Thickness(0, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center };
        H.Cond = Gfx.Txt("", 13.5, Theme.Fg, true); H.Cond.VerticalAlignment = VerticalAlignment.Center;
        condRow.Children.Add(H.IconHost); condRow.Children.Add(H.Cond);
        H.HL = Gfx.Txt("", 12, Theme.FgDim); H.HL.Margin = new Thickness(0, 2, 0, 0);
        condCol.Children.Add(condRow); condCol.Children.Add(H.HL);
        nowRow.Children.Add(condCol);
        left.Children.Add(nowRow);
        top.Children.Add(left);
        root.Children.Add(top);

        H.Summary = Gfx.Txt("Loading the forecast…", 12.5, Theme.FgDim);
        H.Summary.TextWrapping = TextWrapping.Wrap; H.Summary.TextTrimming = TextTrimming.None; H.Summary.Margin = new Thickness(0, 12, 0, 12);
        root.Children.Add(H.Summary);
        root.Children.Add(new Border { Height = 1, Background = Line, Margin = new Thickness(0, 0, 0, 12) });

        var list = new StackPanel();
        root.Children.Add(list);                                  // the whole forecast is shown, no scrolling
        PopupWindow.ShowFor(anchor, root);

        string city = AppState.S.WeatherCity; bool celsius = AppState.S.Celsius;
        Forecast? f = Fresh(city, celsius); string? error = null;                  // a still-valid cached forecast shows at once, no request
        void Draw()
        {
            tabs.Children.Clear();
            void Tab(string text, bool hours)
            {
                bool sel = showHours == hours;
                var b = new Border { Padding = new Thickness(13, 5, 13, 5), CornerRadius = new CornerRadius(7), Cursor = Cursors.Hand, Background = sel ? Theme.Accent : Brushes.Transparent, Child = Gfx.Txt(text, 12, sel ? Gfx.Dark : Theme.Fg, sel) };
                b.MouseLeftButtonUp += (_, _) => { showHours = hours; Draw(); };
                tabs.Children.Add(b);
            }
            Tab("10 days", false); Tab("24 hours", true);
            Render(f, error, H, list);
        }
        Draw();

        // The current temperature is read fresh every time the popup opens (it is not part of the daily cache).
        Task.Run(async () =>
        {
            string text = "–";
            try { text = $"{await FetchCurrentAsync(city, celsius).ConfigureAwait(false):0}°"; } catch { }
            Gfx.UiPost(() => H.Now.Text = text);
        });

        if (f != null) return;                                                      // cache hit: nothing to fetch
        Task.Run(async () =>
        {
            Forecast? got = null; string? err = null;
            try { got = await FetchAsync(city, celsius).ConfigureAwait(false); Store(city, celsius, got); }
            catch (Exception ex) { got = Stale(city, celsius); if (got == null) err = ex.Message; }      // offline: show the last forecast we have
            Gfx.UiPost(() => { f = got; error = err; Draw(); });
        });
    }

    private static readonly Dictionary<string, (double Lat, double Lon)> Coords = new();

    /// <summary>The temperature right now for the city (one small request; the coordinates are remembered).</summary>
    private static async Task<double> FetchCurrentAsync(string city, bool celsius)
    {
        (double Lat, double Lon) pos;
        bool known; lock (Coords) known = Coords.TryGetValue(city, out pos);
        if (!known)
        {
            var geo = await Http.GetStringAsync($"https://geocoding-api.open-meteo.com/v1/search?name={Uri.EscapeDataString(city)}&count=1").ConfigureAwait(false);
            using var g = JsonDocument.Parse(geo);
            var r = g.RootElement.GetProperty("results")[0];
            pos = (r.GetProperty("latitude").GetDouble(), r.GetProperty("longitude").GetDouble());
            lock (Coords) Coords[city] = pos;
        }
        var url = string.Create(CultureInfo.InvariantCulture, $"https://api.open-meteo.com/v1/forecast?latitude={pos.Lat}&longitude={pos.Lon}&current=temperature_2m&timezone=auto&temperature_unit={(celsius ? "celsius" : "fahrenheit")}");
        using var w = JsonDocument.Parse(await Http.GetStringAsync(url).ConfigureAwait(false));
        return w.RootElement.GetProperty("current").GetProperty("temperature_2m").GetDouble();
    }

    private static async Task<Forecast> FetchAsync(string city, bool celsius)
    {
        var geo = await Http.GetStringAsync($"https://geocoding-api.open-meteo.com/v1/search?name={Uri.EscapeDataString(city)}&count=1").ConfigureAwait(false);
        using var g = JsonDocument.Parse(geo);
        var r = g.RootElement.GetProperty("results")[0];
        double lat = r.GetProperty("latitude").GetDouble(), lon = r.GetProperty("longitude").GetDouble();
        string name = r.GetProperty("name").GetString() ?? city;
        var url = string.Create(CultureInfo.InvariantCulture,
            $"https://api.open-meteo.com/v1/forecast?latitude={lat}&longitude={lon}&hourly=temperature_2m,weather_code,precipitation_probability&daily=weather_code,temperature_2m_max,temperature_2m_min,precipitation_probability_max&forecast_days=10&timezone=auto&temperature_unit={(celsius ? "celsius" : "fahrenheit")}");
        using var w = JsonDocument.Parse(await Http.GetStringAsync(url).ConfigureAwait(false));

        var h = w.RootElement.GetProperty("hourly");
        var times = h.GetProperty("time"); var temps = h.GetProperty("temperature_2m"); var codes = h.GetProperty("weather_code"); var pops = h.GetProperty("precipitation_probability");
        var hours = new List<Hour>();
        var from = DateTime.Now.AddMinutes(-30);
        for (int i = 0; i < times.GetArrayLength(); i++)
        {
            var t = DateTime.Parse(times[i].GetString()!, CultureInfo.InvariantCulture);
            if (t < from) continue;
            int pop = pops[i].ValueKind == JsonValueKind.Number ? pops[i].GetInt32() : 0;
            hours.Add(new Hour(t, codes[i].GetInt32(), temps[i].GetDouble(), pop));
            if (hours.Count == 48) break;                        // more than the 24 shown: a cached copy keeps lasting after the first hours pass
        }

        var dd = w.RootElement.GetProperty("daily");
        var dt = dd.GetProperty("time"); var dc = dd.GetProperty("weather_code"); var mx = dd.GetProperty("temperature_2m_max"); var mn = dd.GetProperty("temperature_2m_min"); var dp = dd.GetProperty("precipitation_probability_max");
        // Air quality (US AQI, hourly, 5 days ahead): the day's highest reading. Optional: a failure just leaves the column empty.
        var aqi = new Dictionary<DateTime, int>();
        try
        {
            var aurl = string.Create(CultureInfo.InvariantCulture, $"https://air-quality-api.open-meteo.com/v1/air-quality?latitude={lat}&longitude={lon}&hourly=us_aqi&timezone=auto&forecast_days=5");
            using var aq = JsonDocument.Parse(await Http.GetStringAsync(aurl).ConfigureAwait(false));
            var ah = aq.RootElement.GetProperty("hourly"); var at = ah.GetProperty("time"); var av = ah.GetProperty("us_aqi");
            for (int i = 0; i < at.GetArrayLength(); i++)
            {
                if (av[i].ValueKind != JsonValueKind.Number) continue;
                var day = DateTime.Parse(at[i].GetString()!, CultureInfo.InvariantCulture).Date;
                aqi[day] = Math.Max(aqi.GetValueOrDefault(day), (int)Math.Round(av[i].GetDouble()));
            }
        }
        catch { }

        var days = new List<Day>();
        for (int i = 0; i < dt.GetArrayLength() && days.Count < 10; i++)
        {
            var date = DateTime.Parse(dt[i].GetString()!, CultureInfo.InvariantCulture);
            days.Add(new Day(date, dc[i].GetInt32(), mx[i].GetDouble(), mn[i].GetDouble(), dp[i].ValueKind == JsonValueKind.Number ? dp[i].GetInt32() : 0, aqi.TryGetValue(date.Date, out var q) ? q : null));
        }
        return new Forecast(name, hours, days);
    }

    private static string Clock(DateTime t) => t.ToString(AppState.S.Clock24 ? "HH:mm" : "h tt", CultureInfo.CurrentCulture);

    private static void Render(Forecast? f, string? error, Hdr h, StackPanel list)
    {
        list.Children.Clear();
        if (f == null)
        {
            h.Summary.Text = error == null ? "Loading the forecast…" : "Couldn't load the forecast: " + error;
            h.Summary.Foreground = error == null ? Theme.FgDim : Gfx.Amber;
            return;
        }
        if (f.City != AppState.S.WeatherCity) h.Title.Text = f.City;
        h.Summary.Foreground = Theme.FgDim;
        if (f.Days.Count > 0)
        {
            var t = f.Days[0];
            h.Cond.Text = Condition(t.Code); h.HL.Text = $"H:{t.Max:0}°  L:{t.Min:0}°";
            h.IconHost.Child = Gfx.WeatherIcon(t.Code, 20);
        }

        if (!showHours)
        {
            var wet = f.Days.Where(d => d.RainChance >= 40).ToList();
            string RangeOf()
            {
                string N(Day d) => d.Date.ToString("ddd", CultureInfo.CurrentCulture);
                return wet.Count == 1 ? N(wet[0]) : N(wet[0]) + "–" + N(wet[^1]);
            }
            h.Summary.Text = wet.Count == 0 ? "No significant rain expected in the next 10 days." : $"Rain likely on {wet.Count} of the next {f.Days.Count} days ({RangeOf()}).";
            list.Children.Add(TempChart(f.Days));
            list.Children.Add(DayHeader());
            double lo = f.Days.Min(d => d.Min), hi = f.Days.Max(d => d.Max);
            foreach (var d in f.Days) list.Children.Add(DayRow(d, lo, hi));
            return;
        }

        var upcoming = f.Hours.Where(x => x.Time >= DateTime.Now.AddMinutes(-30)).Take(24).ToList();
        var best = upcoming.Count == 0 ? null : upcoming.OrderByDescending(x => x.RainChance).First();
        h.Summary.Text = best == null || best.RainChance < 20 ? "No rain expected in the next 24 hours." : $"Highest chance of rain: {best.RainChance}% around {Clock(best.Time)}.";
        list.Children.Add(HourHeader());
        DateTime? lastDay = null;
        foreach (var x in upcoming)
        {
            if (lastDay != null && x.Time.Date != lastDay)
                list.Children.Add(Gfx.Txt(x.Time.Date == DateTime.Today.AddDays(1) ? "Tomorrow" : x.Time.ToString("dddd", CultureInfo.CurrentCulture), 11, Theme.FgDim, true).With(t => t.Margin = new Thickness(2, 8, 0, 4)));
            lastDay = x.Time.Date;
            list.Children.Add(HourRow(x, x == f.Hours[0]));
        }
    }

    private static Brush AqiColor(int v) => v <= 50 ? Gfx.Green : v <= 100 ? Gfx.Amber : v <= 150 ? Gfx.Hex("#FB923C") : v <= 200 ? Gfx.Red : v <= 300 ? Gfx.Purple : Gfx.Hex("#B91C1C");
    private static string AqiName(int v) => v <= 50 ? "Good" : v <= 100 ? "Moderate" : v <= 150 ? "Unhealthy for sensitive groups" : v <= 200 ? "Unhealthy" : v <= 300 ? "Very unhealthy" : "Hazardous";

    private static Brush WithAlpha(Brush b, byte a) { var c = b is SolidColorBrush s ? s.Color : Colors.Gray; return new SolidColorBrush(Color.FromArgb(a, c.R, c.G, c.B)); }

    /// <summary>High and low temperature for each day as two lines (the high with a soft area under it), inside a card with a legend.</summary>
    private static UIElement TempChart(List<Day> days)
    {
        const double W = 322, H = 128, padX = 18, top = 22, bottom = 40;
        var high = Gfx.Hex("#FBBF24"); var low = Gfx.Blue;
        var outer = new StackPanel();
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 2) };
        var legend = new StackPanel { Orientation = Orientation.Horizontal };
        void Key(string text, Brush c) { legend.Children.Add(new System.Windows.Shapes.Ellipse { Width = 7, Height = 7, Fill = c, Margin = new Thickness(10, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center }); legend.Children.Add(Gfx.Txt(text, 11, Theme.FgDim)); }
        Key("High", high); Key("Low", low);
        DockPanel.SetDock(legend, Dock.Right); head.Children.Add(legend);
        head.Children.Add(Gfx.Txt("Temperature trend", 12, Theme.FgDim));
        outer.Children.Add(head);

        var canvas = new Canvas { Width = W, Height = H };
        outer.Children.Add(canvas);
        if (days.Count >= 2)
        {
            double hi = days.Max(d => d.Max), lo = days.Min(d => d.Min);
            if (hi - lo < 1) { hi += 1; lo -= 1; }
            double X(int i) => padX + i * (W - 2 * padX) / (days.Count - 1);
            double Y(double v) => top + (hi - v) / (hi - lo) * (H - top - bottom);
            double baseY = H - bottom + 4;

            var area = new PointCollection(days.Select((d, i) => new Point(X(i), Y(d.Max)))) { new Point(X(days.Count - 1), baseY), new Point(X(0), baseY) };
            canvas.Children.Add(new System.Windows.Shapes.Polygon { Points = area, Fill = new LinearGradientBrush(Color.FromArgb(70, 0xFB, 0xBF, 0x24), Color.FromArgb(0, 0xFB, 0xBF, 0x24), 90) });

            void Line(Func<Day, double> pick, Brush brush, bool above)
            {
                var pts = new PointCollection(days.Select((d, i) => new Point(X(i), Y(pick(d)))));
                canvas.Children.Add(new System.Windows.Shapes.Polyline { Points = pts, Stroke = brush, StrokeThickness = 2, StrokeLineJoin = PenLineJoin.Round });
                for (int i = 0; i < days.Count; i++)
                {
                    var dot = new System.Windows.Shapes.Ellipse { Width = 6, Height = 6, Fill = brush };
                    Canvas.SetLeft(dot, X(i) - 3); Canvas.SetTop(dot, Y(pick(days[i])) - 3);
                    canvas.Children.Add(dot);
                    var t = Gfx.Txt($"{pick(days[i]):0}°", 10, Theme.Fg, true); t.Width = 30; t.TextAlignment = TextAlignment.Center;
                    Canvas.SetLeft(t, X(i) - 15); Canvas.SetTop(t, Y(pick(days[i])) + (above ? -19 : 5));
                    canvas.Children.Add(t);
                }
            }
            Line(d => d.Max, high, true);
            Line(d => d.Min, low, false);
            for (int i = 0; i < days.Count; i++)
            {
                bool today = days[i].Date.Date == DateTime.Today;
                string nm = today ? "Tod" : days[i].Date.ToString("ddd", CultureInfo.CurrentCulture);
                var t = Gfx.Txt($"{(nm.Length > 3 ? nm[..3] : nm)} {days[i].Date.Day}", 9, today ? Theme.Accent : Theme.FgDim, today);
                t.Width = 32; t.TextAlignment = TextAlignment.Center;
                Canvas.SetLeft(t, X(i) - 16); Canvas.SetTop(t, H - 16);
                canvas.Children.Add(t);
            }
        }
        return new Border { CornerRadius = new CornerRadius(12), Background = Theme.TileBg, BorderBrush = Line, BorderThickness = new Thickness(1), Padding = new Thickness(12, 10, 12, 6), Margin = new Thickness(0, 0, 0, 14), Child = outer };
    }

    // ---- 10-day table: Day | icon | low | range bar | high | AQI | rain ----
    private static Grid DayCols()
    {
        var g = new Grid();
        foreach (var w in new[] { 86.0, 30, 30, 0, 32, 48, 52 })
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = w == 0 ? new GridLength(1, GridUnitType.Star) : new GridLength(w) });
        return g;
    }

    private static TextBlock Cap(string text, TextAlignment al = TextAlignment.Left)
    {
        var t = Gfx.Txt(text, 10.5, Theme.FgDim, true); t.TextAlignment = al; t.VerticalAlignment = VerticalAlignment.Center;
        return t;
    }

    private static UIElement DayHeader()
    {
        var g = DayCols(); g.Margin = new Thickness(10, 0, 10, 6);
        void Add(UIElement e, int col, int span = 1) { Grid.SetColumn(e, col); Grid.SetColumnSpan(e, span); g.Children.Add(e); }
        Add(Cap("DAY"), 0);
        Add(Cap("TEMP RANGE", TextAlignment.Center), 2, 3);
        Add(Cap("AQI", TextAlignment.Center), 5);
        Add(Cap("RAIN", TextAlignment.Right), 6);
        return g;
    }

    private static UIElement DayRow(Day d, double lo, double hi)
    {
        bool today = d.Date.Date == DateTime.Today;
        string label = today ? "Today" : d.Date.Date == DateTime.Today.AddDays(1) ? "Tomorrow" : d.Date.ToString("ddd d MMM", CultureInfo.CurrentCulture);
        var g = DayCols();
        var l = Gfx.Txt(label, 13, today ? Theme.Accent : Theme.Fg, true);
        var icon = Gfx.WeatherIcon(d.Code, 20); icon.HorizontalAlignment = HorizontalAlignment.Left;
        var mn = Gfx.Txt($"{d.Min:0}°", 12.5, Theme.FgDim); mn.TextAlignment = TextAlignment.Right; mn.Margin = new Thickness(0, 0, 6, 0);
        var mx = Gfx.Txt($"{d.Max:0}°", 13, Theme.Fg, true); mx.Margin = new Thickness(6, 0, 0, 0);

        double span = Math.Max(hi - lo, 1), a = (d.Min - lo) / span, b = (d.Max - lo) / span;
        var bar = new Grid { Height = 5 };
        bar.Children.Add(new Border { Background = Gfx.Track, CornerRadius = new CornerRadius(2.5) });
        var fill = new Grid();
        fill.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(a, 0), GridUnitType.Star) });
        fill.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(b - a, 0.06), GridUnitType.Star) });
        fill.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(1 - b, 0), GridUnitType.Star) });
        var seg = new Border { CornerRadius = new CornerRadius(2.5), Background = new LinearGradientBrush(Gfx.Blue is SolidColorBrush sb ? sb.Color : Colors.DodgerBlue, (Color)ColorConverter.ConvertFromString("#FBBF24"), 0) };
        Grid.SetColumn(seg, 1); fill.Children.Add(seg);
        bar.Children.Add(fill);

        FrameworkElement aq;
        if (d.Aqi is int q)
        {
            var c = AqiColor(q);
            aq = new Border
            {
                CornerRadius = new CornerRadius(6), Padding = new Thickness(0, 3, 0, 3), Width = 38, HorizontalAlignment = HorizontalAlignment.Center,
                Background = WithAlpha(c, 0x30), BorderBrush = WithAlpha(c, 0x90), BorderThickness = new Thickness(1),
                Child = Gfx.Txt(q.ToString(), 12, c, true).With(t => t.TextAlignment = TextAlignment.Center),
                ToolTip = $"US AQI {q}: {AqiName(q)} (day's highest)",
            };
        }
        else aq = Gfx.Txt("—", 12.5, Theme.FgDim).With(t => { t.HorizontalAlignment = HorizontalAlignment.Center; t.ToolTip = "No air-quality forecast this far ahead"; });

        var rain = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        bool wet = d.RainChance >= 50;
        if (wet) rain.Children.Add(Drop());
        rain.Children.Add(Gfx.Txt($"{d.RainChance}%", 12.5, wet ? Gfx.Blue : Theme.FgDim, wet));

        int col = 0;
        foreach (FrameworkElement el in new FrameworkElement[] { l, icon, mn, bar, mx, aq, rain }) { el.VerticalAlignment = VerticalAlignment.Center; Grid.SetColumn(el, col++); g.Children.Add(el); }
        return new Border
        {
            CornerRadius = new CornerRadius(10), Padding = new Thickness(10, 9, 10, 9), Margin = new Thickness(0, 0, 0, 2), Child = g,
            Background = today ? Theme.TileBg : Brushes.Transparent, BorderBrush = today ? Gfx.Hex("#33FFFFFF") : Brushes.Transparent, BorderThickness = new Thickness(1),
        };
    }

    private static FrameworkElement Drop() => new System.Windows.Shapes.Path
    {
        Data = Geometry.Parse("M4.5,0 C4.5,0 0,5 0,7.5 A4.5,4.5 0 0 0 9,7.5 C9,5 4.5,0 4.5,0 Z"), Fill = Gfx.Blue, Stretch = Stretch.None,
        Margin = new Thickness(0, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center,
    };

    // ---- 24-hour table: Time | icon | temp | rain ----
    private static Grid HourCols()
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(86) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(60) });
        return g;
    }

    private static UIElement HourHeader()
    {
        var g = HourCols(); g.Margin = new Thickness(10, 0, 10, 6);
        void Add(UIElement e, int col) { Grid.SetColumn(e, col); g.Children.Add(e); }
        Add(Cap("TIME"), 0); Add(Cap("TEMP"), 2); Add(Cap("RAIN", TextAlignment.Right), 3);
        return g;
    }

    private static UIElement HourRow(Hour x, bool now)
    {
        var g = HourCols();
        var l = Gfx.Txt(now ? "Now" : Clock(x.Time), 13, now ? Theme.Accent : Theme.Fg, true);
        var icon = Gfx.WeatherIcon(x.Code, 20); icon.HorizontalAlignment = HorizontalAlignment.Left;
        var tp = Gfx.Txt($"{x.Temp:0}°", 13.5, Theme.Fg, true);
        var rain = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        bool wet = x.RainChance >= 50;
        if (wet) rain.Children.Add(Drop());
        rain.Children.Add(Gfx.Txt($"{x.RainChance}%", 12.5, wet ? Gfx.Blue : Theme.FgDim, wet));
        int c = 0;
        foreach (FrameworkElement el in new FrameworkElement[] { l, icon, tp, rain }) { el.VerticalAlignment = VerticalAlignment.Center; Grid.SetColumn(el, c++); g.Children.Add(el); }
        return new Border
        {
            CornerRadius = new CornerRadius(10), Padding = new Thickness(10, 7, 10, 7), Margin = new Thickness(0, 0, 0, 2), Child = g,
            Background = now ? Theme.TileBg : Brushes.Transparent, BorderBrush = now ? Gfx.Hex("#33FFFFFF") : Brushes.Transparent, BorderThickness = new Thickness(1),
        };
    }
}
