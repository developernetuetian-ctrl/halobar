# Halobar

A smart dock for Windows 10/11: replaces the taskbar with a floating, magnifying dock of pinned apps, running windows and live widgets. Native WPF / .NET 8, no telemetry, no account, all data stays in `%AppData%\Halobar\settings.json`.

## Run / build

```powershell
dotnet run -c Release                 # run from source
dotnet run -c Release -- --keep-taskbar   # try it without hiding the Windows taskbar
.\publish.ps1                         # single-file exe in .\dist
```

If Halobar is ever killed while the taskbar is hidden: `Halobar.exe --restore-taskbar`.

## Features

- **Dock**: top or bottom, pill layout, glass / dark / light / midnight styles, 7 accent colors, adjustable size and edge distance, macOS-style icon magnification.
- **Apps**: drag any app, file or folder onto the dock to pin it; running-window dots, window count badge, click to launch / focus / minimize / cycle windows, middle-click for a new window, right-click to pin, unpin, reorder or close.
- **Taskbar replacement**: hides the Windows taskbar (all monitors' bars) and reserves screen space like a real app bar; auto-hide mode slides in at the screen edge; hides itself over fullscreen games and video; the taskbar always returns on exit.
- **Widgets (16)**: Clock & Calendar, Date, CPU, Memory, Network speed, Battery, Weather (Open-Meteo, no key), Pomodoro, To-do list, Notes, Quick search, Volume, Show desktop, Recycle Bin, Day progress, Year progress. Enable, disable and reorder in Settings.
- **Tray icon**: Settings, toggle taskbar, quit. Launch-at-startup option.

## Layout

| File | Purpose |
|---|---|
| `DockWindow.cs` | dock window, app bar, apps, magnification, auto-hide |
| `Widgets.cs` | widget base class, catalog, all widgets |
| `PopupWindow.cs` | themed flyouts used by widgets |
| `SettingsWindow.cs` | settings UI |
| `Native.cs`, `Shell.cs` | Win32 interop, taskbar hider, shell icons, autostart |
| `Settings.cs`, `Theme.cs` | persisted settings, style brushes |

## Known limits

Primary monitor only; UWP apps group under their host process; Start button sends the Windows key.
