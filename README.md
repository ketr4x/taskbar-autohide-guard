# TaskbarAutoHideGuard

A lightweight, event-driven Windows utility that automatically restores Windows 11's **"Automatically hide the taskbar"** setting when Windows turns it off after sleep, automatic screen-off, or multi-monitor wakeups—and automatically dismisses Windows' bogus *"A toolbar is already hidden on this side of your screen"* popup.

## Why this exists

Windows 11 has a long-standing shell bug (especially common on multi-monitor / DisplayPort OLED setups) where monitors disconnecting/reconnecting during sleep or automatic screen-off cause `explorer.exe` to:
1. Show the legacy modal popup: *"A toolbar is already hidden on this side of your screen. You can have only one auto-hide toolbar per side."*
2. Uncheck **Automatically hide the taskbar**.

Unlike scripts that kill and restart `explorer.exe` (which closes open File Explorer windows and flickers the desktop), `TaskbarAutoHideGuard` uses the native Win32 `SHAppBarMessage(ABM_SETSTATE)` API to re-enable auto-hide cleanly in place.

## How it works

- Runs as a hidden, single-instance Win32 message loop (**0% idle CPU**, no console window, no admin privileges required).
- Tracks display power state (`GUID_SESSION_DISPLAY_STATUS`, `GUID_CONSOLE_DISPLAY_STATE`, `GUID_MONITOR_POWER_ON`, `PBT_APMSUSPEND`) and **pauses auto-hide restores while the display is off**, so DisplayPort standby/hotplug loops never trigger repeated popups.
- Automatically detects and dismisses Windows Explorer's exact *"A toolbar is already hidden on this side of your screen"* `#32770` popup (matched via `explorer.exe`'s localized string resource ID `705`, so it works in any Windows language without touching other dialogs).
- Once the display turns back on (screen-on, sleep resume, unlock, or active `WM_DISPLAYCHANGE`), waits for monitors to settle (`1.5s`, `4s`, `8s`, `14s`) and re-enables `ABS_AUTOHIDE` via `SHAppBarMessage(ABM_SETSTATE)` if Windows turned it off.
- Stays completely idle between wake/display events, so it will not fight you if you intentionally uncheck the setting manually during a session.

## Installation

No .NET SDK or external dependencies required—the installer compiles the single C# file locally using Windows' built-in `.NET Framework 4.x` compiler (`csc.exe`).

```powershell
git clone https://github.com/ketr4x/taskbar-autohide-guard.git
cd taskbar-autohide-guard
powershell -ExecutionPolicy Bypass -File .\install.ps1
```

This will:
1. Compile `TaskbarAutoHideGuard.exe` (~15 KB) into `%LOCALAPPDATA%\TaskbarAutoHideFix\`
2. Add a per-user startup entry under `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` (visible in **Task Manager → Startup apps**)
3. Start the guard immediately in the background

### One-shot check

You can also run a single check (and dismiss any open conflict popup) without keeping the background process running:

```powershell
& "$env:LOCALAPPDATA\TaskbarAutoHideFix\TaskbarAutoHideGuard.exe" --once
```

### Logs

Events, dismissed popups, and restorations are logged (with automatic 128 KB rotation) to:

```text
%LOCALAPPDATA%\TaskbarAutoHideFix\guard.log
```

## Uninstall

```powershell
powershell -ExecutionPolicy Bypass -File .\uninstall.ps1 -RemoveFiles
```

Or disable **TaskbarAutoHideGuard** directly in **Task Manager → Startup apps**.

## License

[MIT](LICENSE)
