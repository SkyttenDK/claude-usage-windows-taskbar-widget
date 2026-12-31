# Decisions

Fork of Zrnik/claude-usage-windows-taskbar-widget (MIT). This file records the audit of the
upstream source (as of upstream commit 5239228) and every major decision taken in this fork,
with the reason.

## 1. Audit of the upstream source

### 1.1 How Claude credentials are read

- `CredentialStore.cs` reads `~/.claude/.credentials.json` (field `claudeAiOauth.accessToken`,
  `refreshToken`, `expiresAt`) from two places, in this order: WSL first (via the
  `\\wsl.localhost\<distro>\home\*` UNC share for a hard-coded list of distro names, falling back
  to `wsl.exe -- bash -c "cat ..."`), then `%USERPROFILE%\.claude\.credentials.json`.
- It enumerates every user home in every known WSL distro, so on a shared machine it can pick up
  another Linux user's credentials if the share is readable.
- Expired tokens are skipped at load time; accounts are de-duplicated by JWT claims.

### 1.2 How Codex credentials are read

- Reads `~/.codex/auth.json` (`tokens.access_token`, `tokens.refresh_token`), WSL first, then
  Windows. Also reads `~/.hermes/auth.json` (a third-party orchestrator) as a Codex source.
- Expiry is taken from the JWT `exp` claim.
- Codex is never refreshed by upstream (`RefreshTokenAsync` returns false for Codex).

### 1.3 Does anything refresh or write credential files? Yes (Claude)

- `ClaudeApiClient.RefreshTokenAsync` posts the Claude refresh token to
  `https://console.anthropic.com/v1/oauth/token` (`grant_type=refresh_token`, no client id) when
  the access token is expired or a request returns 401/403.
- On success `CredentialStore.SaveCredential` **rewrites the Claude credentials file**: on Windows
  with `File.WriteAllText` (not atomic), and for WSL by piping JSON into
  `wsl.exe -- bash -c 'cat > ~/.claude/.credentials.json'`. It rebuilds the `claudeAiOauth`
  object with only three fields, so it drops fields Claude Code keeps there (scopes,
  subscription type, refresh token expiry, account and organization ids).
- Risks: refresh-token rotation races with Claude Code itself (both may hold and rotate the same
  refresh token, so one of them ends up with a revoked token and a forced re-login), a
  non-atomic write can leave a truncated file if the process dies mid-write, and lost fields can
  change Claude Code behaviour.
- Codex and Antigravity credential files are never written.

### 1.4 Every network call

| Call | When | Sends |
|---|---|---|
| `POST https://api.anthropic.com/v1/messages` (model `claude-haiku-4-5-20251001`, `max_tokens: 1`, prompt `"."`) | Every 60 s per Claude account | Claude OAuth access token |
| `POST https://console.anthropic.com/v1/oauth/token` | When the Claude token is expired or rejected | Claude refresh token |
| `GET https://chatgpt.com/backend-api/wham/usage` | Every 60 s per Codex account | Codex access token, spoofed Chrome `User-Agent`, `Referer` and `sec-fetch-*` headers |
| `GET https://api.github.com/repos/Zrnik/.../releases/latest` | At startup | IP and `User-Agent: ClaudeUsageWidget/<version>` |
| Download of the upstream release exe via `curl.exe`, then `Copy-Item` over the running exe | When the user clicks "Update" | Replaces this fork's binary with **upstream's** binary, unsigned, no hash check |
| Toggl API `https://api.track.toggl.com/api/v9/...` | Every 5 min if a Toggl key is set | Toggl API key |
| Jira REST API on the configured site | Every 5 min if Jira is configured | Jira email and API token (Basic auth) |
| `agy -p /usage --output-format json` and `agy -p /credits ...` (local process; agy then calls Google) | Every 5 min | Nothing from the widget itself |

There is no telemetry or analytics endpoint in the Windows app.

### 1.5 Are tokens logged or stored?

- Not logged. The crash log (`<exe>.log`, next to the exe) records exception text and, at
  startup, the number of accounts with service and source label (for example
  `Claude/claude-windows`). No token values. Exception messages from `HttpClient` do not contain
  request headers.
- Claude/Codex tokens are kept in memory only, apart from the Claude write-back in 1.3.
- Toggl API key and Jira API token are stored **in plain text** in
  `HKCU\Software\ClaudeUsageWidget`.
- Usage history (per account key, which embeds the Claude organization id or Codex account id)
  is written to `%ProgramData%\ClaudeUsageWidget\history\`, a machine-wide folder readable by
  other local users.
- The hover popup shows the credential file path.

### 1.6 Why `/v1/messages` headers instead of `api.anthropic.com/api/oauth/usage`, and the cost

- Upstream gives no reason in code, docs or planning notes; its research notes simply keep the
  existing inference call. Observation: every Messages API response carries the
  `anthropic-ratelimit-unified-5h/7d-utilization` and `-reset` headers, so one tiny inference
  call yields both windows with an endpoint that is part of the public Messages API.
  Assumption: the oauth usage endpoint was either unknown to upstream at the time or avoided
  because it is undocumented and rate limited.
- Cost: each poll is a real model call (about 10 input tokens and 1 output token on Haiku 4.5)
  billed against the subscription's own 5-hour and weekly limits, which is exactly the quota the
  widget measures. At 60 s per account that is 1,440 inference requests per day per PC, running
  even when the user is idle, so the gadget slowly consumes the quota it reports and keeps the
  5-hour window "active". Per request the quota share is very small, but it is not zero and it
  is not reported anywhere as widget usage. With two PCs it doubles.
- `GET https://api.anthropic.com/api/oauth/usage` (header `anthropic-beta: oauth-2025-04-20`)
  is the endpoint Claude Code's own `/usage` view reads. It is a plain read: no inference, no
  quota spent. Verified on 2026-12-02 against a signed-in account: HTTP 200 with
  `five_hour.utilization`, `five_hour.resets_at`, `seven_day.utilization`,
  `seven_day.resets_at`. It is undocumented and can change or rate limit (HTTP 429), which the
  fork has to handle.

### 1.7 Antigravity (upstream)

- Runs `agy --log-file NUL -p /usage --output-format json --print-timeout 15s` and a parallel
  `/credits` call over redirected pipes with `CreateNoWindow`, every 5 minutes, also probing WSL.
- No back-off after failure beyond the normal 5-minute cache.

### 1.8 Other findings

- The app kills any other process with the same exe name at startup (single instance by force).
- `.NET 8` reached end of support on 10 November 2026. A self-contained build would ship an
  unpatched runtime.

## 2. Decisions for this fork

### D1. Scope: a single-purpose three-column gadget

Claude, GPT (Codex) and Gemini (Antigravity), 5-hour and weekly windows only. Removed: Toggl,
Jira, history charts, popups, toast notifications, settings window, self-updater, WSL discovery,
Hermes, the Linux daemon, the Plasma applet and packaging, upstream planning notes.
**Why:** the brief is a small gadget for two Windows PCs. Every removed part was either a network
call, a stored secret, or code we would have to audit and maintain without using it. The
self-updater in particular would replace this fork with upstream's unsigned binary.

### D2. Claude usage from `GET /api/oauth/usage`, not a `/v1/messages` probe

**Why:** zero quota cost, see 1.6. Polled every 5 minutes. HTTP 429 honours `Retry-After`
(seconds or HTTP date) with a 5-minute minimum. A manual refresh (left click) is limited to one
attempt per 60 seconds.

### D3. Credentials are strictly read-only; expired means "login needed", with click to re-login

Choice between (a) refreshing through the CLI itself and (b) a "login needed" state with a
click to re-login. **Chosen: (b).**
**Why:**
- No documented Claude Code command refreshes the token without running a prompt. `claude -p`
  works but spends quota and creates a session; `claude auth status` might refresh, but that is
  undocumented and could not be verified here because the token was valid.
- Codex refreshes its own tokens during normal use; its access tokens last days.
- (b) keeps the gadget free of any credential write and any hidden quota spend. The CLIs stay the
  only owners of their OAuth lifecycle.

Behaviour:
- The gadget never sends an expired token: Claude `expiresAt` and the Codex JWT `exp` are checked
  first. A 401 or 403 also means "login needed".
- Hover text explains that simply using Claude Code or Codex refreshes the token, so an overnight
  expiry does not force a new browser login.
- Click on a column in "login needed" opens a visible terminal with the official command:
  `claude auth login`, `codex login`, or `agy` (interactive sign-in). The column refreshes when
  that terminal closes.
- Known limitation: Claude access tokens currently last about 8 hours, so after a long idle
  period Claude shows "login needed" until Claude Code is used or the click is taken.

### D4. Codex requires `cli_auth_credentials_store = "file"`

Codex can keep credentials in the OS keyring (`keyring`), in `CODEX_HOME/auth.json` (`file`), or
choose (`auto`). Only `file` guarantees `auth.json` exists and is kept current. The gadget reads
`%CODEX_HOME%\auth.json` (default `%USERPROFILE%\.codex\auth.json`) and shows "login needed" with
a hint about this setting if the file is missing. Requests send only the bearer token and the
`ChatGPT-Account-Id` header with a plain `User-Agent`; the upstream browser header spoofing is
removed.

### D5. Gemini from the official `agy` CLI usage report in a hidden pseudo console

- Command, verified against the docs and by running it here with agy 1.5.21:
  `agy --sandbox --log-file NUL --print-timeout 30s --print /usage`.
  Docs (antigravity.google/docs/cli/headless): slash commands such as `/usage` "produce a text
  report rather than a standard event stream", and `agy -p /model` is the documented standalone
  pattern. `/usage` (alias `/quota`) is documented under CLI commands.
- Output observed here: one line per bucket, tab separated:
  `Gemini Models<TAB>Five Hour Limit Remaining<TAB>76%<TAB>2026-12-02T22:21:50Z`. Older CLIs
  printed space-aligned columns with local time and a zone label; the parser accepts both.
  An unused bucket reports reset `1970-01-01T00:00:00Z`, treated as "no reset yet".
- `--output-format json` also returns a structured `command.data.groups` block, but that is not
  documented, so the gadget parses the documented text report.
- Runs inside a real Windows pseudo console (ConPTY) with no window, in a Job Object that kills
  the whole process tree on timeout (45 s) or exit, from a private working folder, with
  `AGY_CLI_DISABLE_AUTO_UPDATE=true` so the CLI's own updater cannot pop up a terminal.
  **Why ConPTY:** a GUI process has no console to lend; a child console process then gets a
  newly allocated console, which Windows Terminal (default terminal) can intercept and flash on
  screen. Under a pseudo console the child is attached to a headless console and nothing is
  shown. Codenotch's Windows README describes the flash problem; note that its `agy_cli.rs`,
  despite the module comment, actually uses hidden pipes plus a Job Object and no
  `CreatePseudoConsole` call. Ideas taken from codenotch (MIT): the command line, the
  auto-update environment variable, the Job Object clean-up, the output sanitising and the
  tolerant row parser. No code was copied verbatim; the C# is written for this project. Its
  license notice is kept in `THIRD-PARTY-NOTICES.md` anyway, since the approach follows it
  closely.
- Refresh at startup and whenever the last reading is older than 5 minutes; after a failure, wait
  5 minutes before the next attempt (the timer checks every 30 s).
- Signed-in CLI required. Output that contains no quota rows and mentions sign-in or
  authentication shows "login needed".

### D6. States

- **login needed**: no credentials, expired token, 401/403, or agy not signed in. Name line shows
  "login" in amber; click opens the sign-in terminal.
- **offline**: network unreachable, DNS failure or timeout (for agy: Go network errors such as
  `dial tcp` or `connectex` in its output). Name line shows "offline".
- **stale**: last good reading older than 15 minutes. Bars and text are dimmed and the name
  line shows the age, for example "Claude · 23m".
- The last good values stay on screen in every error state (dimmed), never replaced by zeros.

### D7. No telemetry, no personal data

The only outbound calls are the two usage endpoints (Claude, Codex) and the local `agy` process.
No update check, no analytics, no crash upload. Tokens are read from disk on each poll, held in
memory for the request only, and never logged or displayed. The local log
(`%LOCALAPPDATA%\UsageGadget\gadget.log`, capped at 256 KB) records only exception types and
messages. Nothing is written to `%ProgramData%`.

### D8. Layout

355 x 40 px, three equal columns (four from 0.2.0, see D14). Name line, then two rows of bar plus text: row 1 the 5-hour
window (`42% · 2h10`, under an hour `42% · 35m`), row 2 the weekly window (`18% · 3d`, under a
day `18% · 14h`). Colours Claude `#D97757`, GPT `#10A37F`, Gemini `#4285F4`; weekly bar at 60%
opacity. A window the provider does not report (for example a Codex plan with only a weekly
window) shows `–`. Placed in the empty taskbar area left of the tray, on every monitor with a
bottom taskbar, keeping upstream's auto-hide and fullscreen detection. Text colour follows the
Windows light or dark taskbar setting.

### D9. Runtime: .NET 10, self-contained single file, x64

.NET 8 is out of support since 10 November 2026 (see 1.8). .NET 10 is the current LTS (support to
November 2028) and is the SDK installed here. Published self-contained, single file, x64, into
`dist/`, so the second PC needs no runtime.

### D10. Start with Windows

Optional, off by default, toggled from the right-click menu. Uses
`HKCU\Software\Microsoft\Windows\CurrentVersion\Run`, value `UsageGadget`, pointing at the
running exe. Per user, no elevation.

### D11. Single instance

A named mutex. A second start exits quietly instead of killing the first one by process name.

### D12. Branch

Work goes to `main` (renamed from upstream's `master`), as requested. The old `master` branch is
left on GitHub untouched.

### D13. Which monitors show the gadget (0.1.1)

Setting **Primary monitor only** (default) or **All monitors**, in the right-click menu next to
Start with Windows. Stored in `HKCU\Software\UsageGadget` (`Monitors` = `primary` or `all`); this
is the first value there, because the only earlier setting was the Run key.
**Why primary by default:** the user has three or more monitors and wants one gadget, on the
monitor Windows marks as primary.
**How "primary" is found:** the taskbar on the monitor that contains the desktop origin (0,0),
which is how Windows defines the primary monitor. `Shell_TrayWnd` is not trusted blindly, since
during a primary switch Explorer moves or recreates taskbars.
**How it follows changes:** a 2-second reconcile loop (plus `DisplaySettingsChanged`) compares
the taskbars and the stored setting with the open windows, opens and closes windows as needed,
and each window repositions when its taskbar moves or resizes. Polling was chosen over relying
on events alone because Explorer finishes moving taskbars some time after the display change
event, and the same loop also covers Explorer restarts and hot-plugged monitors. Cost: one
window enumeration and one registry read every 2 seconds. While no taskbar is on the primary
monitor yet (mid-switch), the current windows are kept until the next check, so the gadget does
not flicker away.

### D14. Two Claude accounts, one config folder each (0.2.0)

Columns, left to right: **Claude Work**, **Claude Personal**, GPT, Gemini.

- Claude Work reads the default Claude Code config folder, as before: `%CLAUDE_CONFIG_DIR%` if
  set, otherwise `%USERPROFILE%\.claude`.
- Claude Personal reads `%USERPROFILE%\.claude-personal\.credentials.json`, a second Claude Code
  config folder.

**Why config folders:** verified on 2026-12-03 against the Claude Code docs. The authentication
page (code.claude.com/docs/en/authentication, "Credential management") says that with
`CLAUDE_CONFIG_DIR` set, "Claude Code keeps the `.credentials.json` file under that directory
instead", and its "Log in with multiple accounts" section recommends one config folder per account
("Each directory has its own settings, session history, and claude.ai login"). Checked here with
Claude Code 2.1.335: with `CLAUDE_CONFIG_DIR` pointing at an empty folder, `claude auth status`
reports that folder as `configDirectory` and `loggedIn: false`, while the default folder stays
signed in. Documented limit: a Claude Console sign-in without an API key is stored outside the
config folder, so two such sign-ins are not kept apart. Both columns are claude.ai subscription
sign-ins, so this does not apply.

Behaviour:
- Everything in D2, D3, D6 and D7 holds for each account separately: read-only credentials, the
  same `GET /api/oauth/usage` endpoint with that account's own token, no telemetry.
- **Independent polling.** Each account has its own slot, so its own 5-minute timer, its own 429
  `Retry-After` wait, its own one-minute manual floor and its own memory of a rejected token. A
  rate limit on one account never delays the other.
- **Hidden until set up.** If `.claude-personal` or its `.credentials.json` does not exist, the
  column is hidden and not polled, and the gadget is three columns as in 0.1.x. The office PC may
  not have a personal account. The check is one `File.Exists` on the existing 2-second reconcile
  loop (D13), so the column appears within two seconds after the first sign-in, without a
  restart, and the first reading starts at once. If the file is removed later (for example by
  `claude auth logout`), the column disappears again.
- **Login click.** "login needed" on the personal column opens a terminal that runs
  `set "CLAUDE_CONFIG_DIR=<personal folder>" && claude auth login`, so the official login writes
  into the personal folder and never touches the work sign-in. The work column still runs plain
  `claude auth login`.
- **Labels.** Both columns use the Claude colour `#D97757` and are told apart by the name line.
  When the full name plus the status (for example "Claude Personal · offline") is wider than the
  column, the name line shows "Claude W" or "Claude P" instead; this is measured with the real
  font, not guessed from character counts.
- **Width.** Every column keeps its 0.1.x width (118 px at 100% scaling), and the window is
  118 px per visible column: 354 px with three, 472 px with four. It still grows to the left from
  the tray. Measured on the primary monitor here (3440 px wide, 100% scaling): 661 px free
  between the last taskbar button and the tray, so four columns leave 189 px. Windows 11 centres
  the taskbar buttons, so each extra running app takes about 22 px of that free space.
- **No account names.** The repository is public, so code, docs, changelog and tooltips only use
  the labels Work and Personal and the folder names. Nothing reads or shows the account's email
  or organization.

**Why not more general (any number of accounts, configurable folders):** two fixed accounts is
what is needed now. A list of folders in the registry would need a settings UI or manual registry
edits, and no third account exists.

### D15. ConPty teardown: the reader thread owns the output pipe (0.2.1)

Incident 2026-12-04 00:33: `agy /usage` timed out, and 20 seconds later the gadget died with
`ObjectDisposedException: Cannot access a closed file` in the ConPty reader thread.

- **Cause, from the 0.2.0 code.** On timeout `Run` killed the job, closed the pseudo console,
  waited 3 s for the reader and then disposed the read stream in `finally`, also when the reader
  was still blocked in `Read`. The blocked native read itself was not interrupted (the
  `SafeHandle` stays referenced while the call is in progress); when late output woke it, the
  *next* `Read` threw `ObjectDisposedException`. The reader only caught `IOException`, so the
  exception left the thread, and an unhandled exception on any thread ends a .NET process. The
  `UnhandledException` handler only logged it.
- **Why the pipe stayed open past the 3 s.** Since Windows 11 24H2 (build 26100)
  `ClosePseudoConsole` returns at once, and the output pipe stays open until every console client
  has disconnected
  ([docs](https://learn.microsoft.com/en-us/windows/console/closepseudoconsole)). Which client
  kept it open for 20 s here is not known: a hypothesis is an agy helper process outside our Job
  Object.
- **Fix.** Teardown order is always: terminate the job (on a normal exit this only removes
  leftovers, the exit code is kept), close the pseudo console, wait up to 3 s for the reader to
  hit EOF, return what was read so far. `Run` never disposes the read stream once the reader has
  started: the reader disposes it when its thread ends, and catches every exception, so nothing
  can leave the thread. A failed or timed-out run stays a normal `Failed` result for the Gemini
  column (error or stale, 5-minute back-off, D5).
- **Why not cancel the blocked read** (`CancelSynchronousIo` on the reader's native thread): it
  races with the loop re-entering `Read` and needs a retry loop. A reader that outlives `Run`
  costs one idle thread until the last client disconnects, which was 20 s in the incident.

### D16. A third Claude account, Claude Extra (0.3.0)

Columns, left to right: Claude Work, Claude Personal, **Claude Extra**, GPT, Gemini.

- Claude Extra reads `%USERPROFILE%\.claude-claude2\.credentials.json`. Everything in D14 holds
  for it: optional and hidden until signed in, its own polling slot, login click scoped to its
  own folder with `CLAUDE_CONFIG_DIR`, the Claude colour, short label "Claude E".
- **Why `.claude-claude2` and not a new `.claude-extra`:** on the main PC that account was already
  signed in to three config folders, and `.claude-claude2` is the one in daily use (its token was
  refreshed the day before this change; the others were weeks old). The gadget never refreshes
  tokens (D2), so it must read the folder Claude Code keeps fresh. A new folder would show
  "login" within hours.
- **Placed after Claude Personal** so the existing columns keep their positions.
- **Width.** Five columns are 590 px at 100% scaling. D14 measured 661 px free on the main
  monitor, so this leaves about 71 px, or roughly three more running apps in the centred taskbar.
  On a smaller or busier taskbar the gadget can overlap the taskbar buttons; with no Extra
  sign-in on a PC the gadget stays at four or three columns.

### D17. Antigravity's second quota as its own column, narrower columns (0.4.0)

Columns, left to right: Claude Work, Claude Personal, Claude Extra, GPT, **AG Gemini**,
**AG Claude/GPT**.

- `agy /usage` reports two groups: "Gemini Models" and "Claude and GPT models". The second was only in
  the Gemini hover text; it now has a column. "AG" (Antigravity) in both names keeps it apart from the
  Claude and GPT subscription columns, and says that the Gemini column is not the Gemini app.
- **One run, one slot.** The new column is a second view of the Gemini slot, so it adds no `agy` run
  and always shares the age, status and back-off of AG Gemini. A click on either refreshes both.
- **Hidden while unused** (0% in both windows), to save taskbar space. It follows the last good
  reading, so a failed check does not hide it. If agy is signed out before any reading, only AG Gemini
  shows "login".
- **Gemini app limits are left out.** Google documents 5-hour and weekly limits for the app
  (support.google.com/gemini/answer/16275805 and /17004136), but no API or command to read them was
  found on 2026-12-25. Reading them through a browser session would break D3 and D7. The Gemini CLI is
  no substitute: it stopped serving individual, Pro and Ultra accounts on 2026-06-18
  (developers.google.com/gemini-code-assist/docs/deprecations/code-assist-individuals).
- **Width 100 px per column** (was 118, D8 and D14): bar 32 px (was 40), side padding 4 px (was 5), gap
  4 px (was 5). Font sizes are unchanged. The widest row text, `100% · 4h59`, measures 55 px in the real
  font, so 100 px is close to the minimum without clipping. Six columns are 600 px, which fits the
  661 px measured in D14; at 118 px they would have been 708 px.

### D18. A row glows before its window resets (0.5.0)

- **When.** The last 30 minutes before the reset, for the 5-hour and the weekly window alike, whatever
  the percentage. It follows the reset time in the last good reading, so it also works while a column
  is stale or offline.
- **The row glows, not the column**, so it is clear which of the two windows is about to reset.
- **The column's own colour**, because amber and red already mean "login" and "error" on the name line.
- **Cost.** The gadget is a transparent window drawn in software, so the blur is cached and only its
  opacity is animated, at 15 fps. Measured on the main PC in a test window with four columns and five
  glowing rows: 4.9% of one core, against 1.6% without a glow, and 2.0% while hidden.
- With animation effects off in Windows the glow is steady.
