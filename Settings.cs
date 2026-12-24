using System.Linq;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace Halobar;

public sealed class NoteItem
{
    public string Text { get; set; } = "";
    public string Xaml { get; set; } = "";
}

public sealed class TodoItem
{
    public string Text { get; set; } = "";
    public bool Done { get; set; }
    public DateTime? Due { get; set; }          // optional due date and time
}

public sealed class Settings
{
    public string Position { get; set; } = "Bottom";   // Top | Bottom
    public bool AllMonitors { get; set; }                // false: the taskbar is on the main monitor only; true: on every monitor
    public string Style { get; set; } = "Glass";       // Glass | Dark | Light | Midnight
    public string Accent { get; set; } = "#7C9CFF";
    public int IconSize { get; set; } = 44;
    public int PopupAlpha { get; set; } = 100;           // 20-100 (%): opacity of the popup background
    public int BarOpacity { get; set; } = 100;           // 20-100 (%): opacity of the bar background
    public double Distance { get; set; } = 8;
    public bool AutoHide { get; set; }
    public bool HideTaskbar { get; set; } = true;
    public bool Magnify { get; set; } = true;
    public string AttendanceUrl { get; set; } = "https://logiciel.flowhcm.com/";
    public DateTime? AttendanceSignedOut { get; set; }         // today's sign-out time, when the portal shows one
    public DateTime? AttendanceSignedIn { get; set; }          // today's sign-in time read from the portal
    public string GitHubRepos { get; set; } = "";             // owner/repo, owner/repo
    public int GitHubDays { get; set; } = 14;                    // pull requests created in the last N days
    public string GitHubUser { get; set; } = "";                 // optional: your login (otherwise read from the token)
    public string GitHubTokenEnc { get; set; } = "";             // personal access token, encrypted for this Windows user (DPAPI)

    [System.Text.Json.Serialization.JsonIgnore]
    public string GitHubToken
    {
        get
        {
            try { return string.IsNullOrEmpty(GitHubTokenEnc) ? "" : System.Text.Encoding.UTF8.GetString(System.Security.Cryptography.ProtectedData.Unprotect(Convert.FromBase64String(GitHubTokenEnc), null, System.Security.Cryptography.DataProtectionScope.CurrentUser)); }
            catch { return ""; }
        }
        set => GitHubTokenEnc = string.IsNullOrEmpty(value) ? "" : Convert.ToBase64String(System.Security.Cryptography.ProtectedData.Protect(System.Text.Encoding.UTF8.GetBytes(value), null, System.Security.Cryptography.DataProtectionScope.CurrentUser));
    }

    public string AttendanceUser { get; set; } = "";
    public string AttendancePassEnc { get; set; } = "";       // encrypted for this Windows user (DPAPI)
    public bool AttendanceAutoLogin { get; set; } = true;

    [System.Text.Json.Serialization.JsonIgnore]
    public string AttendancePass
    {
        get
        {
            try { return string.IsNullOrEmpty(AttendancePassEnc) ? "" : System.Text.Encoding.UTF8.GetString(System.Security.Cryptography.ProtectedData.Unprotect(Convert.FromBase64String(AttendancePassEnc), null, System.Security.Cryptography.DataProtectionScope.CurrentUser)); }
            catch { return ""; }
        }
        set => AttendancePassEnc = string.IsNullOrEmpty(value) ? "" : Convert.ToBase64String(System.Security.Cryptography.ProtectedData.Protect(System.Text.Encoding.UTF8.GetBytes(value), null, System.Security.Cryptography.DataProtectionScope.CurrentUser));
    }

    public string JiraSite { get; set; } = "";          // e.g. https://yourteam.atlassian.net
    public string JiraEmail { get; set; } = "";
    public string JiraTokenEnc { get; set; } = "";       // API token, encrypted for this Windows user (DPAPI)

    [System.Text.Json.Serialization.JsonIgnore]
    public string JiraToken
    {
        get
        {
            try { return string.IsNullOrEmpty(JiraTokenEnc) ? "" : System.Text.Encoding.UTF8.GetString(System.Security.Cryptography.ProtectedData.Unprotect(Convert.FromBase64String(JiraTokenEnc), null, System.Security.Cryptography.DataProtectionScope.CurrentUser)); }
            catch { return ""; }
        }
        set => JiraTokenEnc = string.IsNullOrEmpty(value) ? "" : Convert.ToBase64String(System.Security.Cryptography.ProtectedData.Protect(System.Text.Encoding.UTF8.GetBytes(value), null, System.Security.Cryptography.DataProtectionScope.CurrentUser));
    }

    public string VoiceEngine { get; set; } = "Wispr Flow";     // Wispr Flow | Windows
    public string WisprHotkey { get; set; } = "Ctrl+Win";        // Wispr Flow's push-to-talk shortcut
    public bool WisprSendHotkey { get; set; } = true;            // let Halobar press that shortcut for you
    public string MicDevice { get; set; } = "";             // "" = Windows default microphone
    public string Animation { get; set; } = "Zoom";     // None | Zoom | Lift | Bounce | Wobble | Glow | Liquid
    public bool ShowStart { get; set; } = true;
    public bool Clock24 { get; set; } = true;
    public bool Celsius { get; set; } = true;
    public string WeatherCity { get; set; } = "London";
    public List<string> Pinned { get; set; } = DefaultPinned();
    public int Version { get; set; } = 5;
    public string ClaudePlan { get; set; } = "Max 5x";
    public double ClaudeMonthlyLimit { get; set; } = 100;         // spend limit shown in the Claude card ("$142.10 of $100")
    public double ClaudeMonthlySpent { get; set; } = 142.10;      // copied from the Claude billing page
    public DateTime ClaudeSpentUpdated { get; set; } = DateTime.Now;
    public int ClaudeResetDay { get; set; } = 1;                  // the limit resets on this day of the month...
    public int ClaudeResetHour { get; set; } = 5;                 // ...at this hour (local time)    // Pro | Max 5x | Max 20x (for the usage estimate)
    public List<string> Widgets { get; set; } = new() { "cpu", "ram", "battery", "weather", "tray", "netstatus", "notifications", "clock" };
    public string Notes { get; set; } = "";                 // legacy single note (moved into NoteList)
    public List<NoteItem> NoteList { get; set; } = new();
    public int SelectedNote { get; set; }
    public List<TodoItem> Todos { get; set; } = new();

    private static List<string> DefaultPinned()
    {
        var win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var sys = Environment.GetFolderPath(Environment.SpecialFolder.System);
        var x86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var list = new List<string>
        {
            Path.Combine(win, "explorer.exe"),
            Path.Combine(x86, @"Microsoft\Edge\Application\msedge.exe"),
            Path.Combine(sys, "notepad.exe"),
            Path.Combine(sys, "calc.exe"),
        };
        list.RemoveAll(p => !File.Exists(p));
        return list;
    }

    // ---- persistence -------------------------------------------------------------------------
    public static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Halobar");
    private static string FilePath => Path.Combine(Dir, "settings.json");
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static Settings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var s = JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new Settings();
                s.Widgets.RemoveAll(id => !WidgetCatalog.All.Any(w => w.Id == id));      // widgets that no longer exist (e.g. Teams, WhatsApp)
                if (s.Version < 2) { if (!s.Widgets.Contains("tray")) s.Widgets.Add("tray"); s.Version = 2; }
                if (s.Version < 3) { if (!s.Magnify) s.Animation = "None"; s.Version = 3; }
                if (s.Version < 4)
                {
                    int v = s.Widgets.IndexOf("volume");
                    foreach (var id in new[] { "netstatus", "notifications" })
                        if (!s.Widgets.Contains(id)) { if (v >= 0) s.Widgets.Insert(++v, id); else s.Widgets.Add(id); }
                    s.Version = 4;
                }
                if (s.Version < 5)
                {
                    var sys = new HashSet<string> { "search", "volume", "netstatus", "notifications", "tray", "desktop", "bin" };
                    var time = new[] { "date", "clock" };
                    var regular = s.Widgets.Where(id => !sys.Contains(id) && !time.Contains(id)).ToList();
                    var systemIds = s.Widgets.Where(sys.Contains).ToList();
                    var timeIds = time.Where(s.Widgets.Contains).ToList();
                    s.Widgets = regular.Concat(systemIds).Concat(timeIds).ToList();
                    s.Version = 5;
                }
                return s;
            }
        }
        catch { /* corrupt file: fall back to defaults */ }
        return new Settings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Dir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Json));
        }
        catch { }
    }
}

internal static class AppState
{
    public static Settings S = new();
    public static DockWindow? Dock;
}



















