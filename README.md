# TaskbarAutoHideGuard

A lightweight, event-driven Windows utility that automatically restores Windows 11's **"Automatically hide the taskbar"** setting when Windows turns it off after sleep, automatic screen-off, or multi-monitor wakeups.

## Why this exists

Windows 11 has a long-standing shell bug (especially common on multi-monitor and OLED setups) where displays waking out of sync from sleep or automatic screen-off cause `explorer.exe` to uncheck **Automatically hide the taskbar**.

Unlike scripts that kill and restart `explorer.exe` (which closes open File Explorer windows and flickers the desktop), `TaskbarAutoHideGuard` uses the native Win32 `SHAppBarMessage(ABM_SETSTATE)` API to re-enable auto-hide cleanly in place.

## How it works

- Runs as a hidden, single-instance Win32 message loop (**0% idle CPU**, no console window, no admin privileges required).
- Listens for native Windows power, display, and session events:
  - Screen-off → screen-on (`GUID_SESSION_DISPLAY_STATUS`, `GUID_CONSOLE_DISPLAY_STATE`, `GUID_MONITOR_POWER_ON`)
  - Sleep / Modern Standby resume (`WM_POWERBROADCAST`)
  - Display topology / monitor reconnect (`WM_DISPLAYCHANGE`)
  - Workstation unlock (`WTS_SESSION_UNLOCK`) and Explorer restarts (`TaskbarCreated`)
- After any of those events, checks `SHAppBarMessage(ABM_GETSTATE)` over a 15-second window (`0.5s`, `1.5s`, `3s`, `6s`, `10s`, `15s`) to handle slow external DisplayPort/HDMI monitor wakeups.
- If auto-hide is already enabled, it does nothing. If Windows turned it off, it re-enables `ABS_AUTOHIDE` via `SHAppBarMessage(ABM_SETSTATE)` and logs the restoration.
- Stays completely idle between wake/display events, so it will not fight you if you intentionally uncheck the setting manually during a session.

## Installation

No .NET SDK or external dependencies required—the installer compiles the single C# file locally using Windows' built-in `.NET Framework 4.x` compiler (`csc.exe`).

```powershell
git clone https://github.com/ketr4x/taskbar-autohide-guard.git
cd taskbar-autohide-guard
powershell -ExecutionPolicy Bypass -File .\install.ps1
```

This will:
1. Compile `TaskbarAutoHideGuard.exe` (~12 KB) into `%LOCALAPPDATA%\TaskbarAutoHideFix\`
2. Add a per-user startup entry under `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` (visible in **Task Manager → Startup apps**)
3. Start the guard immediately in the background

### One-shot check

You can also run a single check without keeping the background process running:

```powershell
& "$env:LOCALAPPDATA\TaskbarAutoHideFix\TaskbarAutoHideGuard.exe" --once
```

### Logs

Events and restorations are logged (with automatic 128 KB rotation) to:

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
