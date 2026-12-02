# Changelog

Versioning is MAJOR.MEDIUM.MINOR. 1.0.0 means taken into use.

## 0.1.1 (2026-12-02)

### What users see

- New right-click menu choice: **Primary monitor only** (default) or **All monitors**.
- "Primary" is the monitor Windows marks as primary. If you switch the primary monitor while the
  gadget runs, it moves to the new primary taskbar within a few seconds.
- The choice is remembered across restarts.

### Under the hood

- New per-user settings key `HKCU\Software\UsageGadget`, value `Monitors` (`primary` or `all`).
  Missing or unknown means primary.
- The app reconciles its windows against the taskbar list and the stored setting every 2 seconds
  and on display changes, so it also recovers from an Explorer restart or a monitor being
  plugged in or removed.
- The primary taskbar is the one on the monitor holding the desktop origin, not simply
  `Shell_TrayWnd`. A window follows its taskbar when that taskbar moves or resizes.
- 8 new unit tests (45 in total).

## 0.1.0 (2026-12-02)

### What users see

- New three-column gadget in the taskbar, left of the tray: Claude, GPT and Gemini.
- Each column has a name line, a 5-hour row (`42% · 2h10`) and a weekly row (`18% · 3d`), in
  the provider's colour, weekly bar at 60% opacity. `–` for a window the plan does not report.
- States on the name line: `login` (click to open the CLI's sign-in), `offline`, `error`, and the
  age of a stale reading. Old values stay visible, dimmed, instead of turning into zeros.
- Hover for exact reset times and details (tooltip opens above the gadget); left click to refresh one column; right-click for
  Refresh now, Start with Windows and Quit.
- Text colour follows the light or dark taskbar.
- Still hides with an auto-hiding taskbar and during fullscreen apps, on every monitor.
- Removed from upstream: Toggl, Jira, history charts, popups, toast notifications, the settings
  window and the self-updater.

### Under the hood

- Claude usage now comes from `GET /api/oauth/usage` instead of a real Haiku request every
  minute, so the gadget no longer spends the quota it reports.
- Credential files are strictly read-only. The upstream refresh-token flow, which rewrote
  `.credentials.json`, is gone. Expired tokens are never sent; a rejected token is not retried.
- Gemini comes from the official `agy --print /usage` text report, run in a hidden Windows pseudo
  console inside a Job Object, at startup, then when older than 5 minutes, with a 5-minute
  back-off after failures. Network errors from agy show as offline.
- Codex requests drop the spoofed browser headers; Claude 429 responses honour `Retry-After`.
- No telemetry and no update check. Local error log only, capped at 256 KB, no tokens.
- `--probe` switch writes a one-shot diagnostic to `%LOCALAPPDATA%\UsageGadget\probe.txt`.
- Retargeted from .NET 8 (out of support) to .NET 10; self-contained single-file x64 publish.
- Single instance via a named mutex instead of killing processes by name.
- Pure logic in `UsageGadget/Core` with 37 xUnit tests. Linux daemon, Plasma applet, packaging
  and upstream planning notes removed.
