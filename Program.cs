using System;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Windows;

namespace Halobar;

internal static class Program
{
    /// <summary>--keep-taskbar: never hide the Windows taskbar (handy for testing).</summary>
    public static bool KeepTaskbar { get; private set; }

    private static System.Windows.Forms.NotifyIcon? tray;
    private static Application? app;

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Contains("--diag"))   // dump how Halobar sees open windows (for matching problems)
        {
            var lines = Native.GetAppWindows().Select(w => $"{w.Title} | {w.ExePath} | {w.Info}");
            System.IO.File.WriteAllLines(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "halobar-diag.txt"), lines);
            return 0;
        }
        if (args.Contains("--diag-open-mail"))   // opens one already-read message through the same code path, then closes it
        {
            var log = new System.Collections.Generic.List<string>();
            try
            {
                var type = Type.GetTypeFromProgID("Outlook.Application");
                Guid clsid = type!.GUID;
                [System.Runtime.InteropServices.DllImport("oleaut32.dll")] static extern int GetActiveObject(ref Guid clsid, IntPtr reserved, [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.IUnknown)] out object obj);
                if (GetActiveObject(ref clsid, IntPtr.Zero, out var app) != 0) { log.Add("outlook not running"); }
                else
                {
                    dynamic outlook = app;
                    dynamic read = outlook.GetNamespace("MAPI").GetDefaultFolder(6).Items.Restrict("[Unread] = false");
                    dynamic firstRead = read.GetFirst();
                    string id = firstRead.EntryID;
                    int before = (int)outlook.Inspectors.Count;
                    MailProbe.OpenItem(id);
                    System.Threading.Thread.Sleep(2500);
                    int after = (int)outlook.Inspectors.Count;
                    log.Add($"inspectors before={before} after={after}");
                    for (int i = (int)outlook.Inspectors.Count; i >= 1; i--) { try { outlook.Inspectors[i].Close(1); } catch { } }   // olDiscard
                    log.Add($"inspectors after closing={(int)outlook.Inspectors.Count}");
                }
            }
            catch (Exception ex) { log.Add("failed: " + ex.Message); }
            System.IO.File.WriteAllLines(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "halobar-openmail.txt"), log);
            return 0;
        }
        if (args.Contains("--diag-chrome"))   // counts only: never writes tab titles
        {
            var windows = ChromeTabs.Read();
            var lines = new System.Collections.Generic.List<string> { $"chrome windows with tabs: {windows.Count}" };
            lines.AddRange(windows.Select(w => $"  tabs={w.Tabs.Count} selected={w.Tabs.Count(t => t.Selected)}"));
            System.IO.File.WriteAllLines(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "halobar-chrome.txt"), lines);
            return 0;
        }
        if (args.Contains("--diag-github"))   // parses a sample "list pull requests" response with the real parser
        {
            const string sample = """
            [{"number":12,"title":"Add thing","state":"open","draft":false,"merged_at":null,"created_at":"2026-11-28T10:00:00Z","html_url":"https://github.com/o/r/pull/12","user":{"login":"nedo"}},
             {"number":11,"title":"WIP","state":"open","draft":true,"merged_at":null,"created_at":"2026-11-27T10:00:00Z","html_url":"https://github.com/o/r/pull/11","user":{"login":"nedo"}},
             {"number":10,"title":"Shipped","state":"closed","draft":false,"merged_at":"2026-11-26T12:00:00Z","created_at":"2026-11-25T10:00:00Z","html_url":"https://github.com/o/r/pull/10","user":{"login":"sara"}},
             {"number":9,"title":"Abandoned","state":"closed","draft":false,"merged_at":null,"created_at":"2026-11-24T10:00:00Z","html_url":"https://github.com/o/r/pull/9","user":{"login":"nedo"}}]
            """;
            var prs = GitHubClient.ParsePulls(sample, "o/r");
            System.IO.File.WriteAllLines(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "halobar-github.txt"), prs.Select(p => $"#{p.Number} {p.State} by {p.Author} {p.Created:yyyy-MM-dd}"));
            return 0;
        }
        if (args.Contains("--diag-jira"))   // parses a sample Jira response with the real parser
        {
            const string sample = """
            {"issues":[
              {"key":"VT-1","fields":{"summary":"Fix flicker","status":{"name":"In Progress","statusCategory":{"key":"indeterminate"}},"duedate":"2026-12-03","timespent":12600,"timeoriginalestimate":28800,
               "customfield_10020":[{"id":1,"name":"Sprint 41","state":"closed","endDate":"2026-11-20T10:00:00.000Z"},{"id":2,"name":"Sprint 42","state":"active","startDate":"2026-11-23T09:00:00.000Z","endDate":"2026-12-07T17:00:00.000Z"}]}},
              {"key":"VT-2","fields":{"summary":"Done thing","status":{"name":"Done","statusCategory":{"key":"done"}},"duedate":null,"timespent":null,"timeoriginalestimate":null,
               "customfield_10020":[{"id":2,"name":"Sprint 42","state":"active","startDate":"2026-11-23T09:00:00.000Z","endDate":"2026-12-07T17:00:00.000Z"}]}}
            ]}
            """;
            var s = JiraClient.ParseSearch(sample, "customfield_10020");
            var lines = new System.Collections.Generic.List<string> { $"sprint={s.SprintName} start={s.SprintStart:s} end={s.SprintEnd:s} issues={s.Issues.Count}" };
            lines.AddRange(s.Issues.Select(i => $"{i.Key} | {i.Status} ({i.Category}) | due {i.Due:yyyy-MM-dd} | logged {i.LoggedSeconds}s | est {i.EstimateSeconds}s"));
            System.IO.File.WriteAllLines(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "halobar-jira.txt"), lines);
            return 0;
        }
        if (args.Contains("--diag-claude"))   // totals only; used to cross-check the numbers against an independent calculation
        {
            var cr = ClaudeUsage.Scan();
            System.IO.File.WriteAllText(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "halobar-claude.txt"), string.Create(System.Globalization.CultureInfo.InvariantCulture, $"found={cr.Found} today={cr.Today:F4} week={cr.Week:F4} month={cr.Month:F4} messages={cr.Messages} unpriced={cr.Unpriced} weekstart={cr.WeekStart:s}"));
            return 0;
        }
        if (args.Contains("--diag-teams"))   // counts only: never writes message contents
        {
            var lines = new System.Collections.Generic.List<string>();
            var um = MailProbe.UnreadList(5);
            lines.Add($"outlook unread: available={um.Available} total={um.Total} listed={um.Items.Count}");
            foreach (var x in um.Items) lines.Add($"  sender chars={x.Sender.Length} subject chars={x.Subject.Length} age={(DateTime.Now - x.Received).TotalMinutes:0}m");
            var c = CalendarProbe.Read();
            lines.Add($"calendar available={c.Available}; meetings next 24h={c.Meetings.Count}");
            foreach (var m in c.Meetings) lines.Add($"  starts in {(m.Start - DateTime.Now).TotalMinutes:0} min, lasts {(m.End - m.Start).TotalMinutes:0} min");
            System.IO.File.WriteAllLines(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "halobar-teams.txt"), lines);
            return 0;
        }
        if (args.Contains("--diag-speech"))   // synthesize a sentence and run it through the same push-stream recognizer path
        {
            var log = new System.Collections.Generic.List<string>();
            try
            {
                using var pcm = new System.IO.MemoryStream();
                using (var synth = new System.Speech.Synthesis.SpeechSynthesizer())
                {
                    synth.SetOutputToAudioStream(pcm, new System.Speech.AudioFormat.SpeechAudioFormatInfo(16000, System.Speech.AudioFormat.AudioBitsPerSample.Sixteen, System.Speech.AudioFormat.AudioChannel.Mono));
                    synth.Speak("Buy milk and call the bank tomorrow morning");
                }
                var bytes = pcm.ToArray();
                log.Add($"synthesized {bytes.Length} bytes");
                var stream = new PushStream();
                using var engine = new System.Speech.Recognition.SpeechRecognitionEngine(System.Speech.Recognition.SpeechRecognitionEngine.InstalledRecognizers()[0]);
                engine.LoadGrammar(new System.Speech.Recognition.DictationGrammar());
                engine.SetInputToAudioStream(stream, new System.Speech.AudioFormat.SpeechAudioFormatInfo(16000, System.Speech.AudioFormat.AudioBitsPerSample.Sixteen, System.Speech.AudioFormat.AudioChannel.Mono));
                engine.SpeechHypothesized += (_, e) => log.Add($"hypothesis: {e.Result.Text}");
                engine.SpeechRecognized += (_, e) => log.Add($"recognized: '{e.Result.Text}' confidence {e.Result.Confidence:0.00}");
                engine.SpeechRecognitionRejected += (_, e) => log.Add("rejected: " + e.Result.Text);
                engine.AudioStateChanged += (_, e) => log.Add("audio state: " + e.AudioState);
                int levels = 0; engine.AudioLevelUpdated += (_, e) => { if (levels++ < 3) log.Add("audio level: " + e.AudioLevel); };
                engine.RecognizeCompleted += (_, e) => log.Add("completed: " + (e.Error?.Message ?? "ok") + " cancelled=" + e.Cancelled);
                engine.RecognizeAsync(System.Speech.Recognition.RecognizeMode.Multiple);
                for (int i = 0; i < bytes.Length; i += 1600) { int n = Math.Min(1600, bytes.Length - i); var chunk = new byte[n]; Array.Copy(bytes, i, chunk, 0, n); stream.Push(chunk, n); System.Threading.Thread.Sleep(50); }
                stream.Push(new byte[32000], 32000);   // trailing silence so the phrase is finalized
                System.Threading.Thread.Sleep(3000);
                log.Add("bytes read by engine: " + stream.Position);
                stream.Complete(); engine.RecognizeAsyncCancel();
            }
            catch (Exception ex) { log.Add("failed: " + ex); }
            System.IO.File.WriteAllLines(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "halobar-speech.txt"), log);
            return 0;
        }
        if (args.Contains("--diag-mic"))    // list capture devices and measure the level for 3 seconds
        {
            var lines = new System.Collections.Generic.List<string> { "devices: " + string.Join(" | ", MicDevices.Names()) };
            double peak = 0; int chunks = 0;
            try
            {
                using var wave = new NAudio.Wave.WaveInEvent { DeviceNumber = -1, WaveFormat = new NAudio.Wave.WaveFormat(16000, 16, 1), BufferMilliseconds = 50 };
                wave.DataAvailable += (_, e) => { peak = Math.Max(peak, Dictation.LevelOf(e.Buffer, e.BytesRecorded)); chunks++; };
                wave.StartRecording(); System.Threading.Thread.Sleep(3000); wave.StopRecording();
                lines.Add($"default device: {chunks} chunks, peak level {peak:0.000}");
            }
            catch (Exception ex) { lines.Add("capture failed: " + ex.Message); }
            lines.Add("recognizers: " + string.Join(", ", System.Speech.Recognition.SpeechRecognitionEngine.InstalledRecognizers().Select(r => r.Culture.Name)));
            System.IO.File.WriteAllLines(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "halobar-mic.txt"), lines);
            return 0;
        }
        if (args.Contains("--restore-taskbar")) { TaskbarHider.Restore(force: true); return 0; }
        KeepTaskbar = args.Contains("--keep-taskbar");

        using var mutex = new Mutex(true, "Halobar.SingleInstance", out bool first);
        if (!first) return 0;

        AppState.S = Settings.Load();
        Theme.Apply(AppState.S);

        app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        // A stray UI exception is logged and swallowed so the dock keeps running (and the taskbar stays hidden).
        app.DispatcherUnhandledException += (_, e) => { Log(e.Exception); e.Handled = true; };
        AppDomain.CurrentDomain.UnhandledException += (_, e) => { Log(e.ExceptionObject as Exception); TaskbarHider.Restore(); };
        System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (_, e) => { Log(e.Exception); e.SetObserved(); };
        AppDomain.CurrentDomain.ProcessExit += (_, _) => { ScreenTime.Save(); TaskbarHider.Restore(); };
        app.SessionEnding += (_, _) => TaskbarHider.Restore();

        AppState.Dock = new DockWindow();
        AppState.Dock.Show();
        DockManager.Start();                    // a dock on every other monitor too, when the setting asks for it
        BuildTray();
        if (args.Contains("--settings")) SettingsWindow.ShowSingleton();
        if (args.Contains("--attendance")) AttendanceWindow.ShowSingleton();
        if (args.Contains("--open-tray"))   // self-test hook
        {
            var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            t.Tick += (_, _) => { t.Stop(); if (TrayWidget.LastTile != null) TrayWidget.Open(TrayWidget.LastTile); };
            t.Start();
        }

        app.Run();
        tray?.Dispose();
        TaskbarHider.Restore();
        Environment.Exit(0);
        return 0;
    }

    /// <summary>Appends an error to %AppData%\Halobar\error.log (best effort).</summary>
    public static void Log(Exception? ex)
    {
        if (ex == null) return;
        try
        {
            System.IO.Directory.CreateDirectory(Settings.Dir);
            System.IO.File.AppendAllText(System.IO.Path.Combine(Settings.Dir, "error.log"), $"[{DateTime.Now:s}] {ex}\n\n");
        }
        catch { }
    }

    public static void Quit()
    {
        // Whatever fails below, the process must end: a watchdog kills it if a clean exit hangs, and each step is isolated.
        new System.Threading.Thread(() => { System.Threading.Thread.Sleep(2000); System.Diagnostics.Process.GetCurrentProcess().Kill(); }) { IsBackground = true }.Start();
        try { ScreenTime.Save(); } catch { }
        try { TaskbarHider.Restore(); } catch { }
        try { DockManager.CloseSecondary(); } catch { }
        try { AppState.Dock?.Close(); } catch { }
        try { tray?.Dispose(); } catch { }
        try { app?.Shutdown(); } catch { }
        Environment.Exit(0);   // stray non-UI threads (WebView2, voice, timers) must not keep the process alive
    }

    private static void BuildTray()
    {
        var menu = new System.Windows.Forms.ContextMenuStrip();
        menu.Items.Add("Settings…", null, (_, _) => SettingsWindow.ShowSingleton());
        menu.Items.Add("Toggle Windows taskbar", null, (_, _) =>
        {
            AppState.S.HideTaskbar = !AppState.S.HideTaskbar; AppState.S.Save(); DockManager.ApplyAll();
        });
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add("Quit Halobar", null, (_, _) => Quit());

        tray = new System.Windows.Forms.NotifyIcon { Icon = MakeIcon(), Text = "Halobar", Visible = true, ContextMenuStrip = menu };
        tray.DoubleClick += (_, _) => SettingsWindow.ShowSingleton();
    }

    private static Icon MakeIcon() => AppIcon.Get() ?? SystemIcons.Application;
}






