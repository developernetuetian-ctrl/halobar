<div align="center">

<img src="halobar.ico" width="96" alt="Halobar logo" />

# Halobar

**A floating, magnifying dock for Windows 10 / 11 that replaces the taskbar.**
Pinned apps, running windows and live widgets in one glass pill.

[![Download](https://img.shields.io/badge/Download-v1.1.0-7C9CFF?style=for-the-badge&logo=windows&logoColor=white)](https://github.com/developernetuetian-ctrl/halobar/releases/download/v1.1.0/Halobar-1.1.0-win-x64.zip)
[![Release](https://img.shields.io/github/v/release/developernetuetian-ctrl/halobar?style=for-the-badge&color=4ADE9A)](https://github.com/developernetuetian-ctrl/halobar/releases/latest)
![.NET 8](https://img.shields.io/badge/.NET-8-512BD4?style=for-the-badge&logo=dotnet&logoColor=white)
![Platform](https://img.shields.io/badge/Windows-10%20%7C%2011-0078D4?style=for-the-badge&logo=windows11&logoColor=white)

[**⬇ Download Halobar 1.1.0**](https://github.com/developernetuetian-ctrl/halobar/releases/download/v1.1.0/Halobar-1.1.0-win-x64.zip) · [All releases](https://github.com/developernetuetian-ctrl/halobar/releases) · [Report an issue](https://github.com/developernetuetian-ctrl/halobar/issues)

</div>

---

## ✨ Highlights

- 🫧 **Liquid-glass dock** with macOS-style magnification and a water-ripple hover animation
- 🧩 **Rich widgets** for Claude usage, Jira sprints, GitHub pull requests, Outlook mail and Teams meetings, weather, notes and more
- 🪟 **Real taskbar replacement** that reserves screen space and steps aside for full-screen video and games
- 🔒 **Private by design**: no telemetry, no account, everything stays in `%AppData%\Halobar\settings.json`

## 📥 Install

1. [Download the zip](https://github.com/developernetuetian-ctrl/halobar/releases/download/v1.1.0/Halobar-1.1.0-win-x64.zip) and unzip it anywhere.
2. Install the [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0) if you don't have it.
3. Run `Halobar.exe`. Right-click the dock or the tray icon for Settings.

> If Halobar is ever killed while the Windows taskbar is hidden, run `Halobar.exe --restore-taskbar`.

## 🎛 Features

### Dock
- Top or bottom, pill layout, Glass / Dark / Light / Midnight and more styles, custom accent colour
- Adjustable icon size, edge distance, **bar opacity** and **popup opacity**
- Icon animations: Zoom, Lift, Bounce, Wobble, Glow and **Liquid**

### Apps
- Drag any app, file or folder onto the dock to pin it
- Running-window dots, window-count badges and live window previews
- Click to launch, focus, minimize or cycle; middle-click for a new window; right-click to pin, unpin, reorder or close

### Taskbar replacement
- Hides the Windows taskbar on every monitor and reserves space like a real app bar
- Auto-hide mode slides in at the screen edge
- Drops behind full-screen apps such as YouTube, games and video players
- The Windows taskbar always returns on exit

### Widgets
| Work | System | Everyday |
|---|---|---|
| Jira sprint and issues | CPU, memory, network speed | Clock and calendar |
| GitHub pull requests | Battery, storage, brightness | Weather with 10-day and hourly forecast |
| Outlook unread mail and Teams meetings (with **Join**) | Volume, quick toggles, Do Not Disturb | To-do list and meeting notes |
| Claude usage and spend pace | Now playing | Pomodoro, timer, stopwatch |
| Attendance tracker | Show desktop, Recycle Bin | Day and year progress, quick search |

Enable, disable and reorder widgets in Settings.

## 🛠 Build from source

```powershell
dotnet run -c Release                     # run from source
dotnet run -c Release -- --keep-taskbar   # try it without hiding the Windows taskbar
.\publish.ps1                             # single-file exe in .\dist
```

## 🗂 Project layout

| File | Purpose |
|---|---|
| `DockWindow.cs` | Dock window, app bar, apps, magnification, liquid animation, auto-hide |
| `Widgets*.cs` | Widget base class, catalog and every widget |
| `PopupWindow.cs`, `WeatherPopup.cs` | Themed flyouts used by widgets |
| `SettingsWindow.cs` | Settings UI |
| `Native.cs`, `Shell.cs` | Win32 interop, taskbar hider, shell icons, autostart |
| `Settings.cs`, `Theme.cs`, `Gfx.cs` | Persisted settings, style brushes, shared drawing helpers |

## ⚠️ Known limits

Primary monitor by default; UWP apps group under their host process; the Start button sends the Windows key.

---

<div align="center">Made with WPF and .NET 8</div>
