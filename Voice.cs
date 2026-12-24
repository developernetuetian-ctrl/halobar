using System;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace Halobar;

/// <summary>A way of turning speech into text for the to-do list and the meeting notes.</summary>
internal interface IVoice
{
    event Action<double>? Level;        // microphone level 0..1 (for the animation)
    event Action<string>? Status;       // what is happening, in words
    event Action<string>? Hypothesis;   // partial text while converting
    bool Listening { get; }
    bool Busy { get; }                  // still working after Stop (waiting for the text to arrive)
    bool Start(Action<string> onText, Action<string> onError);
    void Stop();
}

internal static class Voice
{
    /// <param name="target">The text box that receives the dictated text.</param>
    /// <param name="capture">True for the to-do box (the text is taken as a new task), false for notes (the text stays in the box).</param>
    /// <param name="refocus">Brings the popup and its text box back to the front.</param>
    public static IVoice Create(Func<System.Windows.Controls.Primitives.TextBoxBase> target, bool capture, Action refocus) =>
        AppState.S.VoiceEngine == "Windows" ? new Dictation() : new WisprDictation(target, capture, refocus);
}

/// <summary>Parses shortcuts like "Ctrl+Win" or "Ctrl+Alt+Space" and presses / releases them.</summary>
internal static class Hotkey
{
    public static System.Collections.Generic.List<byte> Parse(string text)
    {
        var keys = new System.Collections.Generic.List<byte>();
        foreach (var raw in (text ?? "").Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var t = raw.ToLowerInvariant();
            byte vk = t switch
            {
                "ctrl" or "control" => 0xA2, "alt" => 0xA4, "shift" => 0xA0, "win" or "windows" or "meta" => 0x5B,
                "space" => 0x20, "enter" or "return" => 0x0D, "tab" => 0x09, "esc" or "escape" => 0x1B, "capslock" => 0x14,
                _ when t.Length == 1 && char.IsLetterOrDigit(t[0]) => (byte)char.ToUpperInvariant(t[0]),
                _ when t.Length >= 2 && t[0] == 'f' && int.TryParse(t[1..], out int n) && n is >= 1 and <= 24 => (byte)(0x70 + n - 1),
                _ => 0,
            };
            if (vk != 0) keys.Add(vk);
        }
        return keys;
    }

    public static void Down(System.Collections.Generic.IEnumerable<byte> keys) { foreach (var k in keys) Native.keybd_event(k, 0, 0, UIntPtr.Zero); }
    public static void Up(System.Collections.Generic.IEnumerable<byte> keys) { foreach (var k in keys.Reverse()) Native.keybd_event(k, 0, 2, UIntPtr.Zero); }
}

/// <summary>
/// Dictation through Wispr Flow. Wispr Flow types what you say into whichever text box has focus, so this focuses the
/// box, holds Wispr Flow's push-to-talk shortcut while you speak, and then picks up the text that appears.
/// </summary>
internal sealed class WisprDictation : IVoice
{
    private const string WisprAppId = "com.squirrel.WisprFlow.WisprFlow";

    private readonly Func<System.Windows.Controls.Primitives.TextBoxBase> target;
    private readonly bool capture;
    private readonly Action refocus;
    private readonly MicMeter meter = new();             // only drives the level animation
    private System.Collections.Generic.List<byte> held = new();
    private DispatcherTimer? watcher;
    private DateTime deadline;
    private string before = "";
    private bool pinned;
    private Action<string>? deliver;

    public event Action<double>? Level;
    public event Action<string>? Status;
    public event Action<string>? Hypothesis;
    public bool Listening { get; private set; }
    public bool Busy => !Listening && watcher is { IsEnabled: true };

    public WisprDictation(Func<System.Windows.Controls.Primitives.TextBoxBase> target, bool capture, Action refocus)
    {
        this.target = target; this.capture = capture; this.refocus = refocus;
        meter.Level += l => Level?.Invoke(l);
    }

    private static bool WisprRunning() => Process.GetProcesses().Any(p => p.ProcessName.Contains("wispr", StringComparison.OrdinalIgnoreCase));

    public bool Start(Action<string> onText, Action<string> onError)
    {
        deliver = onText;
        Listening = true;
        if (!pinned) { PopupWindow.Pin++; pinned = true; }
        meter.Start();

        bool needsLaunch = !WisprRunning();
        if (needsLaunch)
        {
            Status?.Invoke("Starting Wispr Flow…");
            try { Process.Start(new ProcessStartInfo(@"shell:AppsFolder\" + WisprAppId) { UseShellExecute = true }); }
            catch { Listening = false; Release(); onError("Wispr Flow is not installed. Install it, or switch to the Windows engine in Halobar Settings."); return false; }
        }

        var begin = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(needsLaunch ? 4000 : 80) };
        begin.Tick += (_, _) =>
        {
            begin.Stop();
            if (!Listening) return;
            refocus();
            before = ReadText(target());
            held = AppState.S.WisprSendHotkey ? Hotkey.Parse(AppState.S.WisprHotkey) : new();
            if (held.Count > 0) { Hotkey.Down(held); Status?.Invoke("Wispr Flow is listening. Speak, then click the mic to finish."); }
            else Status?.Invoke($"Hold your Wispr Flow shortcut ({AppState.S.WisprHotkey}) and speak. Click the mic when you're done.");
            StartWatching(TimeSpan.FromMinutes(5));
        };
        begin.Start();
        return true;
    }

    public void Stop()
    {
        if (!Listening) return;
        Listening = false;
        meter.Stop();
        if (held.Count > 0) { Hotkey.Up(held); held = new(); }
        Status?.Invoke("Transcribing with Wispr Flow…");
        refocus();                                         // the pasted text goes to the focused box
        StartWatching(TimeSpan.FromSeconds(12));
    }

    private void StartWatching(TimeSpan span)
    {
        deadline = DateTime.Now + span;
        watcher?.Stop();
        watcher = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        int stable = 0; string last = before;
        watcher.Tick += (_, _) =>
        {
            string now = ReadText(target());
            if (now != before)
            {
                // Wait until the text stops changing, so a pasted result is taken once and whole.
                if (now == last) stable++; else { stable = 0; last = now; Status?.Invoke("Converting speech to text…"); }
                if (stable >= 2) { Handle(now); return; }
            }
            if (DateTime.Now > deadline)
            {
                watcher?.Stop();
                if (!Listening) { Status?.Invoke("Nothing came back from Wispr Flow. Make sure it is running and that its shortcut matches Settings."); Release(); }
            }
        };
        watcher.Start();
    }

    private void Handle(string now)
    {
        if (capture)
        {
            var box = target();
            string text = now.Trim();
            if (box is TextBox tb) tb.Clear();
            else if (box is RichTextBox rtb) rtb.Document.Blocks.Clear();
            before = ReadText(box);
            if (text.Length > 0) { deliver?.Invoke(text); Status?.Invoke($"Added: “{text}”"); }
        }
        else
        {
            before = now;
            Status?.Invoke("Inserted into the note.");
        }
        watcher?.Stop();
        if (!Listening) Release();
        else StartWatching(TimeSpan.FromMinutes(5));       // hands-free mode keeps listening
    }

    private static string ReadText(System.Windows.Controls.Primitives.TextBoxBase b) => b switch
    {
        TextBox tb => tb.Text,
        RichTextBox rtb => new System.Windows.Documents.TextRange(rtb.Document.ContentStart, rtb.Document.ContentEnd).Text,
        _ => "",
    };

    private void Release()
    {
        if (pinned) { PopupWindow.Pin = Math.Max(0, PopupWindow.Pin - 1); pinned = false; }
    }
}


