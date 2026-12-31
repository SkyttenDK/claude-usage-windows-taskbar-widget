# Changelog

Versioning is MAJOR.MEDIUM.MINOR. 1.0.0 means taken into use.

## 0.5.0 (2026-12-31)

### What users see

- A row glows softly in its column's colour during the last 30 minutes before that window resets.
  The top row is the 5-hour window, the bottom row the weekly one. It stops within 30 seconds after
  the reset.
- The glow is steady instead of pulsing when animation effects are turned off in Windows.

### Under the hood

- `UsageWindow.ResetsSoon` holds the 30-minute rule, and `ColumnView` carries one flag per row.
- New `Glow` element in UsageColumn.cs: a cached blurred shape with a 15 fps opacity pulse.
- Decision D18 in DECISIONS.md. 7 new test cases (68 in total).

## 0.4.0 (2026-12-25)

### What users see

- New column **AG Claude/GPT**: Antigravity's separate quota for the Claude and GPT models it offers.
  It is hidden while that quota is unused, appears within a few minutes of use and shortens to
  "AG C/GPT" when the name and status do not fit.
- **Gemini** is now called **AG Gemini**, because it shows the Gemini models quota in Antigravity,
  not the Gemini app.
- More compact: columns are 100 px wide instead of 118 px at 100% scaling. Five columns take 500 px
  (590 px before), six take 600 px.

### Under the hood

- Both AG columns come from one `agy /usage` run and one polling slot, so there are no extra calls.
  Clicking either one refreshes both.
- The parser reads the "Claude and GPT models" rows into `UsageReading.Other`. `ColumnView.From` now
  takes the column kind, since two columns can share a slot.
- `--probe` also reports the second quota and whether its column is shown.
- Decision D17 in DECISIONS.md. 4 new test cases (61 in total), one with agy 1.6.4 output, which
  leaves the reset time of an unused quota empty.

## 0.3.0 (2026-12-22)

### What users see

- A third Claude column, **Claude Extra**, for the Claude Code sign-in in the `.claude-claude2`
  folder. Five columns in all: Claude Work, Claude Personal, Claude Extra, GPT, Gemini.
- It works like Claude Personal: hidden until that folder holds a sign-in, appears within a few
  seconds after signing in, shortens to "Claude E" when the name and status do not fit, and its
  "login" click runs `claude auth login` for its own folder only.
- With all five columns the gadget is 590 px wide at 100% scaling (472 px with four).

### Under the hood

- New `ProviderKind.ClaudeExtra` and `ClaudeProvider.Extra()`, the same optional-folder provider
  as the personal account. Own polling slot, own 429 wait.
- The two folder-based login hints share one helper.
- Decision D16 in DECISIONS.md. 2 new test cases (57 in total).

## 0.2.1 (2026-12-04)

### What users see

- Fixed: the gadget could close itself a few seconds after the Gemini check (`agy /usage`)
  timed out. A timed-out or failed Gemini check now only shows on the Gemini column (error, or
  the last reading as stale) and is retried after 5 minutes; the other columns are not affected.

### Under the hood

- ConPty teardown: kill the job, close the pseudo console, then let the reader thread end on EOF.
  The reader thread now owns the output pipe, disposes it itself and catches every exception;
  before, `Run` could dispose the pipe under a blocked read, and the next read threw an
  `ObjectDisposedException` that ended the process. Details in D15 in DECISIONS.md.
- The job is now terminated after every run, not only on timeout, so leftover child processes
  cannot keep the pseudo console open.
- The crash log line now says when an unhandled exception is terminating. The
  `UnhandledException` and `UnobservedTaskException` handlers only log; they do not keep the
  gadget alive.
- `ConPty.cs` is compiled into the test project. 4 new tests (55 in total): the reader survives
  its stream being disposed during a blocked read (this test crashes the test host with the
  0.2.0 code), a timed-out teardown leaves a blocked reader to end on its own, and real `PING.EXE`
  runs for timeout and normal exit.

## 0.2.0 (2026-12-03)

### What users see

- Two Claude columns: **Claude Work** (the default Claude Code sign-in, as before) and
  **Claude Personal** (a second Claude Code sign-in in the `.claude-personal` folder). Four columns
  in all: Claude Work, Claude Personal, GPT, Gemini.
- Both Claude columns use the Claude colour; the name line tells them apart. If the name and the
  status do not fit, it shortens to "Claude W" or "Claude P".
- No personal sign-in on this PC: the personal column is hidden and the gadget looks as before.
  Sign in once and the column appears within a few seconds, without restarting the gadget.
- Clicking "login" on the personal column opens the official `claude auth login` for the personal
  folder, so it never signs out or replaces the work account.
- The gadget is wider with four columns (472 px instead of 355 px at 100% scaling) and still sits
  left of the tray.

### Under the hood

- One Claude provider class, created twice with different config folders. Each account has its
  own polling slot: own 5-minute timer, own 429 `Retry-After` wait, own manual-refresh floor.
- The 2-second reconcile loop also checks whether `.claude-personal\.credentials.json` exists and
  rebuilds the columns when that changes. Hidden providers are not polled.
- The window width is now 118 px per visible column instead of a fixed 355 px.
- `--probe` reports both Claude accounts and says when the personal one is not set up.
- New decision D14 in DECISIONS.md, based on the Claude Code docs on `CLAUDE_CONFIG_DIR`.
- 6 new unit tests (51 in total).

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
