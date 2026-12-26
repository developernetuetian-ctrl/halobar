using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32;

namespace Halobar;

/// <summary>Tracks foreground-app time per day (local only, %AppData%\Halobar\screentime.json).</summary>
internal static class ScreenTime
{
    public sealed class Seg { public int Start { get; set; } public int End { get; set; } public string App { get; set; } = ""; }

    public sealed class Day
    {
        public Dictionary<string, int> Apps { get; set; } = new();
        public int[] Hours { get; set; } = new int[24];
        public List<Seg> Segs { get; set; } = new();
        public int Rounds { get; set; }
        public int Total() => Apps.Values.Sum();
    }

    [StructLayout(LayoutKind.Sequential)] private struct LASTINPUTINFO { public uint cbSize; public uint dwTime; }
    [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LASTINPUTINFO p);

    private static Dictionary<string, Day> data = new();
    private static bool loaded;
    private static DateTime lastSave = DateTime.Now;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };
    private static string FilePath => Path.Combine(Settings.Dir, "screentime.json");

    private static void Load()
    {
        if (loaded) return;
        loaded = true;
        try { if (File.Exists(FilePath)) data = JsonSerializer.Deserialize<Dictionary<string, Day>>(File.ReadAllText(FilePath)) ?? new(); }
        catch { data = new(); }
    }

    public static Day Get(DateTime date)
    {
        Load();
        var key = date.ToString("yyyy-MM-dd");
        if (!data.TryGetValue(key, out var d)) data[key] = d = new Day();
        return d;
    }

    public static Day Today => Get(DateTime.Today);

    public static void AddRound() { Today.Rounds++; }

    public static void Tick()
    {
        Load();
        var now = DateTime.Now;
        var li = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
        bool idle = GetLastInputInfo(ref li) && unchecked((uint)Environment.TickCount - li.dwTime) > 120_000;

        if (!idle)
        {
            var h = Native.GetForegroundWindow();
            if (h != IntPtr.Zero)
            {
                Native.GetWindowThreadProcessId(h, out uint pid);
                if (pid != Environment.ProcessId && pid != 0)
                {
                    var exe = Native.ExeOf(pid);
                    if (exe.Length > 0)
                    {
                        var name = Path.GetFileNameWithoutExtension(exe);
                        var d = Today;
                        d.Apps[name] = d.Apps.GetValueOrDefault(name) + 1;
                        d.Hours[now.Hour]++;
                        int minute = now.Hour * 60 + now.Minute;
                        var last = d.Segs.Count > 0 ? d.Segs[^1] : null;
                        if (last != null && last.App == name && minute <= last.End) last.End = minute + 1;
                        else d.Segs.Add(new Seg { Start = minute, End = minute + 1, App = name });
                    }
                }
            }
        }
        if ((now - lastSave).TotalSeconds > 120) Save();      // also saved on exit
    }

    public static void Save()
    {
        if (!loaded) return;
        lastSave = DateTime.Now;
        try
        {
            var cutoff = DateTime.Today.AddDays(-14).ToString("yyyy-MM-dd");
            foreach (var k in data.Keys.Where(k => string.CompareOrdinal(k, cutoff) < 0).ToList()) data.Remove(k);
            Directory.CreateDirectory(Settings.Dir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(data, Json));
        }
        catch { }
    }
}

/// <summary>Microphones available for dictation (Windows capture devices).</summary>
internal static class MicDevices
{
    public static List<string> Names()
    {
        var list = new List<string>();
        try { for (int i = 0; i < NAudio.Wave.WaveInEvent.DeviceCount; i++) list.Add(NAudio.Wave.WaveInEvent.GetCapabilities(i).ProductName); }
        catch { }
        return list;
    }

    /// <summary>Device number for the chosen microphone, or -1 for the Windows default.</summary>
    public static int IndexOf(string name)
    {
        if (string.IsNullOrEmpty(name)) return -1;
        var all = Names();
        int i = all.IndexOf(name);
        return i;
    }
}

/// <summary>Reads the microphone level for a few seconds (Settings → Test microphone).</summary>
internal sealed class MicMeter
{
    private NAudio.Wave.WaveInEvent? wave;
    public event Action<double>? Level;
    public bool Running => wave != null;

    public bool Start()
    {
        try
        {
            wave = new NAudio.Wave.WaveInEvent { DeviceNumber = MicDevices.IndexOf(AppState.S.MicDevice), WaveFormat = new NAudio.Wave.WaveFormat(16000, 16, 1), BufferMilliseconds = 50 };
            wave.DataAvailable += (_, e) => { double l = Dictation.LevelOf(e.Buffer, e.BytesRecorded); Gfx.UiPost(() => Level?.Invoke(l)); };
            wave.StartRecording();
            return true;
        }
        catch { Stop(); return false; }
    }

    public void Stop()
    {
        try { wave?.StopRecording(); wave?.Dispose(); } catch { }
        wave = null;
    }
}

/// <summary>Blocking audio pipe: the microphone writes, the speech engine reads.</summary>
internal sealed class PushStream : Stream
{
    private readonly System.Collections.Concurrent.BlockingCollection<byte[]> queue = new();
    private byte[]? current; private int pos;

    public void Push(byte[] buffer, int count)
    {
        var copy = new byte[count];
        Buffer.BlockCopy(buffer, 0, copy, 0, count);
        if (!queue.IsAddingCompleted) { try { queue.Add(copy); } catch { } }
    }
    public void Complete() { try { queue.CompleteAdding(); } catch { } }

    public override int Read(byte[] buffer, int offset, int count)
    {
        // SAPI treats a short read as end-of-stream, so block until the full request is available
        // (or the stream is completed, in which case the rest is returned as it is).
        int total = 0;
        while (total < count)
        {
            if (current == null || pos >= current.Length)
            {
                if (!queue.TryTake(out var next, System.Threading.Timeout.Infinite)) break;   // completed
                current = next; pos = 0;
            }
            int n = Math.Min(count - total, current.Length - pos);
            Buffer.BlockCopy(current, pos, buffer, offset + total, n);
            pos += n; total += n; position += n;
        }
        return total;
    }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => long.MaxValue;   // live stream: the speech engine only asks once, at setup
    public override long Position { get => position; set { } }
    private long position;
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => position;   // live stream: report the position, never rewind
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

/// <summary>
/// Offline voice dictation: captures the chosen microphone (NAudio) and feeds the Windows speech recognizer.
/// Raises live events so the UI can show that sound is heard and that speech is being converted.
/// </summary>
internal sealed class Dictation : IVoice
{
    private System.Speech.Recognition.SpeechRecognitionEngine? engine;
    private NAudio.Wave.WaveInEvent? wave;
    private PushStream? stream;
    private System.Windows.Threading.DispatcherTimer? watchdog;
    private DateTime startedAt;
    private volatile bool heard;

    public event Action<double>? Level;        // microphone level 0..1
    public event Action<string>? Status;       // human-readable state
    public event Action<string>? Hypothesis;   // partial text while the engine is still converting
    public bool Listening => engine != null;
    public bool Busy => false;

    public static double LevelOf(byte[] buffer, int bytes)
    {
        long sum = 0; int n = bytes / 2;
        if (n == 0) return 0;
        for (int i = 0; i < n; i++) { short s = (short)(buffer[2 * i] | (buffer[2 * i + 1] << 8)); sum += (long)s * s; }
        double rms = Math.Sqrt(sum / (double)n);
        return Math.Clamp(rms / 5000.0, 0, 1);
    }

    private static string DeviceLabel() => string.IsNullOrEmpty(AppState.S.MicDevice) ? "the default microphone" : AppState.S.MicDevice;

    public bool Start(Action<string> onText, Action<string> onError)
    {
        try
        {
            var all = System.Speech.Recognition.SpeechRecognitionEngine.InstalledRecognizers();
            var ui = System.Globalization.CultureInfo.CurrentUICulture;
            var info = all.FirstOrDefault(r => r.Culture.Name == ui.Name)
                    ?? all.FirstOrDefault(r => r.Culture.TwoLetterISOLanguageName == ui.TwoLetterISOLanguageName)
                    ?? all.FirstOrDefault();
            if (info == null) { onError("no speech recognizer is installed"); return false; }

            stream = new PushStream();
            engine = new System.Speech.Recognition.SpeechRecognitionEngine(info);
            engine.LoadGrammar(new System.Speech.Recognition.DictationGrammar());
            engine.SetInputToAudioStream(stream, new System.Speech.AudioFormat.SpeechAudioFormatInfo(16000, System.Speech.AudioFormat.AudioBitsPerSample.Sixteen, System.Speech.AudioFormat.AudioChannel.Mono));

            engine.SpeechHypothesized += (_, e) => Gfx.UiPost(() => { Hypothesis?.Invoke(e.Result.Text); Status?.Invoke("Converting speech to text…"); });
            engine.SpeechRecognized += (_, e) =>
            {
                string t = e.Result.Text; double conf = e.Result.Confidence;
                Gfx.UiPost(() =>
                {
                    Hypothesis?.Invoke("");
                    if (!string.IsNullOrWhiteSpace(t) && conf >= 0.2) { onText(t); Status?.Invoke($"Added: “{t}”"); }
                    else Status?.Invoke("Couldn't make that out. Please try again.");
                });
            };
            engine.SpeechRecognitionRejected += (_, _) => Gfx.UiPost(() => { Hypothesis?.Invoke(""); Status?.Invoke("Couldn't make that out. Please try again."); });
            engine.AudioStateChanged += (_, e) =>
            {
                if (e.AudioState == System.Speech.Recognition.AudioState.Speech) Gfx.UiPost(() => Status?.Invoke("Hearing you…"));
            };

            wave = new NAudio.Wave.WaveInEvent { DeviceNumber = MicDevices.IndexOf(AppState.S.MicDevice), WaveFormat = new NAudio.Wave.WaveFormat(16000, 16, 1), BufferMilliseconds = 50 };
            wave.DataAvailable += (_, e) =>
            {
                stream?.Push(e.Buffer, e.BytesRecorded);
                double l = LevelOf(e.Buffer, e.BytesRecorded);
                if (l > 0.03) heard = true;
                Gfx.UiPost(() => Level?.Invoke(l));
            };
            heard = false; startedAt = DateTime.Now;
            if (Environment.GetEnvironmentVariable("HALOBAR_FAKE_AUDIO") == "1") FeedSynthetic();   // self-test only
            else wave.StartRecording();
            engine.RecognizeAsync(System.Speech.Recognition.RecognizeMode.Multiple);

            watchdog = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            watchdog.Tick += (_, _) =>
            {
                if (!heard && (DateTime.Now - startedAt).TotalSeconds > 5)
                    Status?.Invoke($"No sound from {DeviceLabel()}. Check the Windows microphone privacy setting, or choose another microphone in Halobar Settings.");
            };
            watchdog.Start();
            Status?.Invoke("Listening… speak now");
            return true;
        }
        catch (Exception ex)
        {
            Stop();
            onError(ex.Message);
            return false;
        }
    }

    /// <summary>Self-test: speaks a sentence into the recognizer (set HALOBAR_FAKE_AUDIO=1) without a microphone.</summary>
    private void FeedSynthetic()
    {
        var target = stream;
        System.Threading.Tasks.Task.Run(() =>
        {
            using var pcm = new MemoryStream();
            using (var synth = new System.Speech.Synthesis.SpeechSynthesizer())
            {
                synth.SetOutputToAudioStream(pcm, new System.Speech.AudioFormat.SpeechAudioFormatInfo(16000, System.Speech.AudioFormat.AudioBitsPerSample.Sixteen, System.Speech.AudioFormat.AudioChannel.Mono));
                synth.Speak("Buy milk and call the bank tomorrow morning");
            }
            var bytes = pcm.ToArray();
            System.Threading.Thread.Sleep(1500);
            for (int i = 0; i < bytes.Length && ReferenceEquals(target, stream); i += 1600)
            {
                int n = Math.Min(1600, bytes.Length - i);
                var chunk = new byte[n]; Array.Copy(bytes, i, chunk, 0, n);
                target?.Push(chunk, n);
                double l = LevelOf(chunk, n); if (l > 0.03) heard = true;
                Gfx.UiPost(() => Level?.Invoke(l));
                System.Threading.Thread.Sleep(50);
            }
            while (ReferenceEquals(target, stream)) { target?.Push(new byte[1600], 1600); System.Threading.Thread.Sleep(50); }
        });
    }

    public void Stop()
    {
        watchdog?.Stop(); watchdog = null;
        try { wave?.StopRecording(); wave?.Dispose(); } catch { }
        wave = null;
        stream?.Complete();
        try { engine?.RecognizeAsyncCancel(); engine?.Dispose(); } catch { }
        engine = null; stream = null;
    }
}

/// <summary>System switches: notification banners (DND), app theme, display brightness.</summary>
internal static class SysToggle
{
    private const string Push = @"Software\Microsoft\Windows\CurrentVersion\PushNotifications";
    private const string Personalize = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    public static bool DndOn
    {
        get { using var k = Registry.CurrentUser.OpenSubKey(Push); return k?.GetValue("ToastEnabled") is int v && v == 0; }
        set { using var k = Registry.CurrentUser.CreateSubKey(Push); k.SetValue("ToastEnabled", value ? 0 : 1, RegistryValueKind.DWord); }
    }

    public static bool DarkMode
    {
        get { using var k = Registry.CurrentUser.OpenSubKey(Personalize); return k?.GetValue("AppsUseLightTheme") is int v && v == 0; }
        set
        {
            using var k = Registry.CurrentUser.CreateSubKey(Personalize);
            int light = value ? 0 : 1;
            k.SetValue("AppsUseLightTheme", light, RegistryValueKind.DWord);
            k.SetValue("SystemUsesLightTheme", light, RegistryValueKind.DWord);
            Native.SendMessageTimeout(new IntPtr(0xFFFF), 0x1A, IntPtr.Zero, "ImmersiveColorSet", 2, 200, out _);
        }
    }

    public static bool TransparencyEffects
    {
        get { using var k = Registry.CurrentUser.OpenSubKey(Personalize); return k?.GetValue("EnableTransparency") is not int v || v != 0; }
        set
        {
            using var k = Registry.CurrentUser.CreateSubKey(Personalize);
            k.SetValue("EnableTransparency", value ? 1 : 0, RegistryValueKind.DWord);
            ApplyTransparencyLive();
        }
    }

    /// <summary>Makes Start/Search/flyouts pick up a changed transparency setting immediately (no sign-out).</summary>
    private static void ApplyTransparencyLive()
    {
        System.Threading.Tasks.Task.Run(() =>
        {
            foreach (var topic in new[] { "ImmersiveColorSet", "WindowsThemeElement" })
                Native.SendMessageTimeout(new IntPtr(0xFFFF), 0x1A, IntPtr.Zero, topic, 2, 500, out _);
            // These shell hosts cache the acrylic state; Windows relaunches them on demand.
            foreach (var name in new[] { "StartMenuExperienceHost", "SearchHost", "ShellExperienceHost" })
                foreach (var pr in System.Diagnostics.Process.GetProcessesByName(name))
                    try { pr.Kill(); } catch { }
        });
    }

    /// <summary>Built-in display brightness 0..100, or null when unsupported (desktop monitors).</summary>
    public static int? GetBrightness()
    {
        try
        {
            using var s = new ManagementObjectSearcher(@"root\WMI", "SELECT CurrentBrightness FROM WmiMonitorBrightness");
            foreach (ManagementObject o in s.Get()) return Convert.ToInt32(o["CurrentBrightness"]);
        }
        catch { }
        return null;
    }

    public static void SetBrightness(int percent)
    {
        try
        {
            using var s = new ManagementObjectSearcher(@"root\WMI", "SELECT * FROM WmiMonitorBrightnessMethods");
            foreach (ManagementObject o in s.Get()) o.InvokeMethod("WmiSetBrightness", new object[] { (uint)1, (byte)Math.Clamp(percent, 0, 100) });
        }
        catch { }
    }
}

/// <summary>Claude Code usage estimated from local session logs (no sign-in, nothing leaves the PC).</summary>
/// <summary>
/// What the local Claude Code logs add up to in dollars: today, this week and this month. The subscription renews on the 1st, so only logs from the
/// current month count (a week that started last month is cut at the 1st).
/// Every assistant message is counted once (the same message is repeated across session files and streamed in several lines, which is what
/// inflated the old numbers), and priced from its own token counts with Anthropic's published per-model prices.
/// </summary>
internal static class ClaudeUsage
{
    private sealed record Msg(DateTime Ts, string Model, long In, long Out, long Cw5m, long Cw1h, long Cr, bool Fast, bool UsGeo);
    private sealed class FileData { public DateTime Write; public long Len; public Dictionary<string, Msg> Msgs = new(); }
    private static readonly Dictionary<string, FileData> Cache = new();

    public sealed record Result(bool Found, double Today, double Week, double Month, int Messages, int Unpriced, DateTime WeekStart, DateTime MonthStart);
    public sealed record BudgetInfo(double Remaining, double PerDay, double PerWeek, double ThisWeek, int WorkingDaysLeft, int ThisWeekWorkingDays);

    /// <summary>Splits remaining monthly Claude credits across the working days (Mon–Fri) left in the current month.</summary>
    public static BudgetInfo Budget(double monthlyLimit, double monthlySpent, DateTime? asOf = null)
    {
        var today = (asOf ?? DateTime.Today).Date;
        var monthEnd = new DateTime(today.Year, today.Month, DateTime.DaysInMonth(today.Year, today.Month));
        var weekEnd = StartOfWeek(today).AddDays(6);
        if (weekEnd > monthEnd) weekEnd = monthEnd;

        int workingDaysLeft = 0, thisWeekWorkingDays = 0;
        for (var d = today; d <= monthEnd; d = d.AddDays(1))
        {
            if (d.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) continue;
            workingDaysLeft++;
            if (d <= weekEnd) thisWeekWorkingDays++;
        }

        double remaining = Math.Max(0, monthlyLimit - monthlySpent);
        double perDay = workingDaysLeft > 0 ? remaining / workingDaysLeft : remaining;
        double perWeek = workingDaysLeft > 0 ? perDay * Math.Min(5, workingDaysLeft) : remaining;
        double thisWeek = workingDaysLeft > 0 ? perDay * thisWeekWorkingDays : remaining;
        return new BudgetInfo(remaining, perDay, perWeek, thisWeek, workingDaysLeft, thisWeekWorkingDays);
    }

    // Published prices in USD per million tokens (platform.claude.com pricing page): input, output, 5-minute cache write, 1-hour cache write, cache read.
    private readonly record struct Rates(double In, double Out, double Cw5m, double Cw1h, double Cr);

    private static Rates? PriceOf(string model, long promptTokens, out bool fastDoubles)
    {
        fastDoubles = false;
        var m = model.ToLowerInvariant();
        if (m.Contains("fable-5-2") || m.Contains("mythos-5-2")) { fastDoubles = true; return new Rates(8, 40, 10, 16, 0.20); }
        if (m.Contains("fable-5-1") || m.Contains("mythos-5-1")) return new Rates(10, 50, 12.5, 20, 0.25);
        if (m.Contains("fable-5") || m.Contains("mythos-5")) return new Rates(10, 50, 12.5, 20, 1);
        if (m.Contains("opus-5-5")) { fastDoubles = true; return new Rates(4, 20, 5, 8, 0.20); }
        if (m.Contains("opus-5")) { fastDoubles = true; return new Rates(5, 25, 6.25, 10, 0.50); }
        if (m.Contains("opus-4") || m.Contains("opus-3"))
        {
            var v = System.Text.RegularExpressions.Regex.Match(m, @"opus-4-(\d{1,2})(?!\d)");
            int minor = v.Success ? int.Parse(v.Groups[1].Value) : 0;
            return minor >= 5 ? new Rates(5, 25, 6.25, 10, 0.50) : new Rates(15, 75, 18.75, 30, 1.50);        // Opus 4 and 4.1 cost three times as much
        }
        if (m.Contains("sonnet-5-5")) return new Rates(2, 10, 2.5, 4, 0.10);
        if (m.Contains("sonnet-5")) return new Rates(2, 10, 2.5, 4, 0.20);
        if (m.Contains("sonnet-4") || m.Contains("sonnet-3-7") || m.Contains("3-7-sonnet") || m.Contains("3-5-sonnet")) return new Rates(3, 15, 3.75, 6, 0.30);
        if (m.Contains("haiku-5-5")) return promptTokens > 100_000 ? new Rates(0.50, 2.50, 0.625, 1, 0.05) : new Rates(0.10, 0.50, 0.125, 0.20, 0.01);
        if (m.Contains("haiku-4-5")) return new Rates(1, 5, 1.25, 2, 0.10);
        if (m.Contains("haiku-3-5") || m.Contains("3-5-haiku")) return new Rates(0.8, 4, 1, 1.6, 0.08);
        if (m.Contains("haiku")) return new Rates(0.25, 1.25, 0.30, 0.50, 0.03);
        return null;
    }

    private static double CostOf(Msg g, out bool priced)
    {
        var r = PriceOf(g.Model, g.In + g.Cr + g.Cw5m + g.Cw1h, out bool fastDoubles);
        priced = r != null;
        if (r is not Rates p) return 0;
        double c = (g.In * p.In + g.Out * p.Out + g.Cw5m * p.Cw5m + g.Cw1h * p.Cw1h + g.Cr * p.Cr) / 1_000_000.0;
        if (g.Fast && fastDoubles) c *= 2;            // fast mode is billed at twice the standard price
        if (g.UsGeo) c *= 1.1;                        // US-only inference carries a 10 % premium
        return c;
    }

    public static Result Scan()
    {
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "projects");
        var monthStart = new DateTime(DateTime.Now.Year, DateTime.Now.Month, 1);
        var weekStart = StartOfWeek(DateTime.Now);
        if (!Directory.Exists(root)) return new Result(false, 0, 0, 0, 0, 0, weekStart < monthStart ? monthStart : weekStart, monthStart);

        // One entry per message across ALL files; when a message shows up again keep the largest counts (streaming repeats a message with a growing output_tokens).
        var all = new Dictionary<string, Msg>();
        var seenFiles = new HashSet<string>();
        foreach (var f in Directory.EnumerateFiles(root, "*.jsonl", SearchOption.AllDirectories))
        {
            try
            {
                seenFiles.Add(f);
                var fi = new FileInfo(f);
                if (!Cache.TryGetValue(f, out var fd) || fd.Write != fi.LastWriteTimeUtc || fd.Len != fi.Length)
                {
                    fd = new FileData { Write = fi.LastWriteTimeUtc, Len = fi.Length, Msgs = Parse(f) };
                    Cache[f] = fd;
                }
                foreach (var (key, g) in fd.Msgs)
                    all[key] = all.TryGetValue(key, out var old) ? Merge(old, g) : g;
            }
            catch { }
        }
        foreach (var gone in Cache.Keys.Where(k => !seenFiles.Contains(k)).ToList()) Cache.Remove(gone);       // deleted logs

        var todayStart = DateTime.Today;
        double today = 0, week = 0, month = 0; int unpriced = 0, msgs = 0;
        if (weekStart < monthStart) weekStart = monthStart;                    // nothing from before the 1st counts
        foreach (var g in all.Values)
        {
            var local = g.Ts.ToLocalTime();
            if (local < monthStart) continue;                                   // last month's logs are ignored
            double c = CostOf(g, out bool priced);
            if (!priced) { unpriced++; continue; }
            msgs++; month += c;
            if (local >= weekStart) week += c;
            if (local >= todayStart) today += c;
        }
        return new Result(true, today, week, month, msgs, unpriced, weekStart, monthStart);
    }

    /// <summary>Monday 00:00 of the current week (local time).</summary>
    private static DateTime StartOfWeek(DateTime now)
    {
        int back = ((int)now.DayOfWeek + 6) % 7;
        return now.Date.AddDays(-back);
    }

    private static Msg Merge(Msg a, Msg b) => a with
    {
        Ts = a.Ts <= b.Ts ? a.Ts : b.Ts,
        In = Math.Max(a.In, b.In), Out = Math.Max(a.Out, b.Out), Cw5m = Math.Max(a.Cw5m, b.Cw5m), Cw1h = Math.Max(a.Cw1h, b.Cw1h), Cr = Math.Max(a.Cr, b.Cr),
        Fast = a.Fast || b.Fast,
    };

    private static Dictionary<string, Msg> Parse(string path)
    {
        var map = new Dictionary<string, Msg>();
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var sr = new StreamReader(fs);
        string? line; int lineNo = 0;
        while ((line = sr.ReadLine()) != null)
        {
            lineNo++;
            if (!line.Contains("\"usage\"")) continue;
            try
            {
                using var doc = JsonDocument.Parse(line);
                var root = doc.RootElement;
                if (!root.TryGetProperty("message", out var msg) || msg.ValueKind != JsonValueKind.Object || !msg.TryGetProperty("usage", out var u) || u.ValueKind != JsonValueKind.Object) continue;
                string model = msg.TryGetProperty("model", out var mo) && mo.ValueKind == JsonValueKind.String ? mo.GetString() ?? "" : "";
                if (model.Length == 0 || model.StartsWith("<")) continue;                      // "<synthetic>" placeholders carry no real usage
                if (!root.TryGetProperty("timestamp", out var t) || !DateTime.TryParse(t.GetString(), null, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var ts)) continue;

                long Tok(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt64() : 0;
                long input = Tok(u, "input_tokens"), output = Tok(u, "output_tokens"), cr = Tok(u, "cache_read_input_tokens"), cw = Tok(u, "cache_creation_input_tokens");
                long cw5 = cw, cw1 = 0;
                if (u.TryGetProperty("cache_creation", out var cc) && cc.ValueKind == JsonValueKind.Object)
                {
                    cw1 = Tok(cc, "ephemeral_1h_input_tokens"); cw5 = Tok(cc, "ephemeral_5m_input_tokens");
                    if (cw5 + cw1 < cw) cw5 += cw - (cw5 + cw1);                              // anything not broken down is the 5-minute kind
                }
                if (input + output + cr + cw5 + cw1 <= 0) continue;

                bool fast = u.TryGetProperty("speed", out var sp) && sp.ValueKind == JsonValueKind.String && sp.GetString() == "fast";
                bool us = u.TryGetProperty("inference_geo", out var geo) && geo.ValueKind == JsonValueKind.String && geo.GetString() == "us";
                string id = (msg.TryGetProperty("id", out var i) && i.ValueKind == JsonValueKind.String ? i.GetString() : null) + "|" +
                            (root.TryGetProperty("requestId", out var r) && r.ValueKind == JsonValueKind.String ? r.GetString() : null);
                string key = id.Length > 1 ? id : path + "#" + lineNo;                           // no id: this very line, never merged with another
                var g = new Msg(ts, model, input, output, cw5, cw1, cr, fast, us);
                map[key] = map.TryGetValue(key, out var old) ? Merge(old, g) : g;
            }
            catch { }
        }
        return map;
    }
}


/// <summary>Upcoming calendar entries from classic Outlook (only while Outlook is running).</summary>
internal static class CalendarProbe
{
    public sealed record Meeting(DateTime Start, DateTime End, string Subject, string Location, string EntryId = "", string JoinUrl = "");
    private static readonly System.Text.RegularExpressions.Regex JoinRx = new(@"https://(?:teams\.microsoft\.com/l/meetup-join|teams\.live\.com/meet|[\w.-]+\.teams\.microsoft\.com/meet)/[^\s<>""')\]]+", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    public sealed record Result(bool Available, List<Meeting> Meetings);

    [DllImport("ole32.dll")] private static extern int CLSIDFromProgID([MarshalAs(UnmanagedType.LPWStr)] string progId, out Guid clsid);
    [DllImport("oleaut32.dll")] private static extern int GetActiveObject(ref Guid clsid, IntPtr reserved, [MarshalAs(UnmanagedType.IUnknown)] out object obj);

    public static Result Read(int hoursAhead = 24, int max = 6)
    {
        var list = new List<Meeting>();
        try
        {
            if (CLSIDFromProgID("Outlook.Application", out var clsid) != 0) return new Result(false, list);
            if (GetActiveObject(ref clsid, IntPtr.Zero, out var app) != 0 || app == null) return new Result(false, list);

            dynamic items = ((dynamic)app).GetNamespace("MAPI").GetDefaultFolder(9).Items;     // olFolderCalendar
            items.IncludeRecurrences = true;
            items.Sort("[Start]");
            var now = DateTime.Now; var end = now.Date.AddDays(1);       // only the rest of today (until midnight)
            dynamic found = null!;
            foreach (var culture in new[] { System.Globalization.CultureInfo.CurrentCulture, System.Globalization.CultureInfo.GetCultureInfo("en-US") })
            {
                try
                {
                    string filter = $"[Start] <= '{end.ToString("g", culture)}' AND [End] >= '{now.ToString("g", culture)}'";
                    found = items.Restrict(filter);
                    break;
                }
                catch { }
            }
            if (found == null) return new Result(true, list);

            int guard = 0;
            foreach (dynamic it in found)
            {
                if (++guard > 60) break;
                try
                {
                    DateTime s = it.Start, e = it.End;
                    if (e < now || s >= end) continue;
                    if ((bool)it.AllDayEvent) continue;
                    string entryId = "";
                    try { entryId = (string)(it.EntryID ?? ""); } catch { }
                    string loc = ""; try { loc = (string)(it.Location ?? ""); } catch { }
                    string join = "";
                    try
                    {
                        var mt = JoinRx.Match(loc);
                        if (!mt.Success) mt = JoinRx.Match((string)(it.Body ?? ""));               // the Teams link is in the invitation body
                        if (mt.Success) join = System.Net.WebUtility.HtmlDecode(mt.Value);
                    }
                    catch { }
                    list.Add(new Meeting(s, e, (string)(it.Subject ?? "(no subject)"), loc, entryId, join));
                }
                catch { }
            }
            list = list.OrderBy(m => m.Start).Take(max).ToList();
            return new Result(true, list);
        }
        catch { return new Result(false, list); }
    }
}

/// <summary>Reads the Outlook (classic) inbox unread count if Outlook is already running.</summary>
internal static class MailProbe
{
    [DllImport("ole32.dll")] private static extern int CLSIDFromProgID([MarshalAs(UnmanagedType.LPWStr)] string progId, out Guid clsid);
    [DllImport("oleaut32.dll")] private static extern int GetActiveObject(ref Guid clsid, IntPtr reserved, [MarshalAs(UnmanagedType.IUnknown)] out object obj);

    public sealed record UnreadMail(string Sender, string Subject, DateTime Received, string EntryId = "");
    public sealed record UnreadResult(bool Available, int Total, List<UnreadMail> Items);

    /// <summary>The newest unread inbox messages: sender and subject (classic Outlook, while it is running).</summary>
    public static UnreadResult UnreadList(int max = 5)
    {
        var list = new List<UnreadMail>();
        try
        {
            if (CLSIDFromProgID("Outlook.Application", out var clsid) != 0) return new UnreadResult(false, 0, list);
            if (GetActiveObject(ref clsid, IntPtr.Zero, out var app) != 0 || app == null) return new UnreadResult(false, 0, list);
            dynamic items = ((dynamic)app).GetNamespace("MAPI").GetDefaultFolder(6).Items.Restrict("[Unread] = true");
            int total = (int)items.Count;
            items.Sort("[ReceivedTime]", true);                                  // newest first
            int n = 0;
            foreach (dynamic it in items)
            {
                if (++n > max) break;
                try { list.Add(new UnreadMail((string)(it.SenderName ?? ""), (string)(it.Subject ?? ""), (DateTime)it.ReceivedTime, (string)(it.EntryID ?? ""))); } catch { }
            }
            return new UnreadResult(true, total, list);
        }
        catch { return new UnreadResult(false, 0, list); }
    }

    /// <summary>Opens one message in its own Outlook window (the one the user clicked in the list).</summary>
    public static void OpenItem(string entryId)
    {
        if (string.IsNullOrEmpty(entryId)) return;
        Native.AllowSetForegroundWindow(-1);                       // let Outlook bring the message to the front
        var th = new System.Threading.Thread(() =>
        {
            try
            {
                if (CLSIDFromProgID("Outlook.Application", out var clsid) != 0) return;
                if (GetActiveObject(ref clsid, IntPtr.Zero, out var app) != 0 || app == null) return;
                dynamic item = ((dynamic)app).Session.GetItemFromID(entryId);
                item.Display();
                try { item.GetInspector.Activate(); } catch { }
            }
            catch { }
        }) { IsBackground = true };
        th.SetApartmentState(System.Threading.ApartmentState.STA);
        th.Start();
    }

    public static (int Unread, int Today, bool Available) Read()
    {
        try
        {
            if (CLSIDFromProgID("Outlook.Application", out var clsid) != 0) return (0, 0, false);
            if (GetActiveObject(ref clsid, IntPtr.Zero, out var app) != 0 || app == null) return (0, 0, false);
            dynamic inbox = ((dynamic)app).GetNamespace("MAPI").GetDefaultFolder(6);
            int unread = (int)inbox.UnReadItemCount;
            int today = 0;
            try
            {
                var filter = "[Unread] = true AND [ReceivedTime] >= '" + DateTime.Today.ToString("g", System.Globalization.CultureInfo.GetCultureInfo("en-US")) + "'";
                today = (int)inbox.Items.Restrict(filter).Count;
            }
            catch { }
            return (unread, today, true);
        }
        catch { return (0, 0, false); }
    }
}



























