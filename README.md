# Usage Gadget

A small Windows 11 taskbar gadget that shows Claude (a work, a personal and an extra account), GPT
(Codex) and Antigravity (Gemini models, and Claude and GPT models) usage: the 5-hour window and the
weekly window, with time left until each resets.

```
Claude Work         Claude P · login    Claude Extra        GPT                 AG Gemini           AG Claude/GPT
▬▬▭▭ 42% · 2h10     ▬▭▭▭ 12% · 4h05     ▬▬▭▭ 61% · 1h20     ▭▭▭▭ –              ▬▭▭▭ 24% · 2h53     ▬▬▭▭ 40% · 3h10
▬▭▭▭ 18% · 3d       ▬▭▭▭ 9% · 5d        ▬▭▭▭ 35% · 4d       ▬▭▭▭ 12% · 6d       ▬▭▭▭ 32% · 6d       ▬▭▭▭ 10% · 5d
```

Fork of [Zrnik/claude-usage-windows-taskbar-widget](https://github.com/Zrnik/claude-usage-windows-taskbar-widget)
(MIT), cut down to one purpose. See [DECISIONS.md](DECISIONS.md) for the audit and every design
choice, [CHANGELOG.md](CHANGELOG.md) for versions.

## Install on a new PC

1. Download `UsageGadget.exe` from the
   [latest release](https://github.com/SkyttenDK/claude-usage-windows-taskbar-widget/releases/latest).
   It is self-contained (x64), so no .NET install is needed. The release notes list its SHA-256;
   check it with `Get-FileHash .\UsageGadget.exe` in PowerShell if you like.
2. Put it in a permanent folder, for example `%LOCALAPPDATA%\Programs\UsageGadget\`. Start with
   Windows points at the exe where it is, so do not run it from Downloads and move it later.
3. Run it. The exe is not code-signed, so Windows SmartScreen shows "Windows protected your PC".
   Choose **More info**, then **Run anyway**. This is needed once per downloaded file.
4. The gadget appears in the empty taskbar area left of the tray. Right-click it and tick
   **Start with Windows** so it starts at sign-in.
5. By default it shows only on the primary monitor. Right-click and choose **All monitors** to
   show it on every taskbar. If you switch the primary monitor in Windows, the gadget follows.

To update, quit the gadget (right-click, Quit), replace the exe in the same folder and run it.

Requirements on each PC, signed in as the same user that runs the gadget:

| Column | Needs | Read from |
|---|---|---|
| Claude Work | Claude Code signed in (`claude auth login`) | `%USERPROFILE%\.claude\.credentials.json` (or `%CLAUDE_CONFIG_DIR%`) |
| Claude Personal (optional) | Claude Code signed in to the second config folder, see below | `%USERPROFILE%\.claude-personal\.credentials.json` |
| Claude Extra (optional) | Claude Code signed in to the third config folder, see below | `%USERPROFILE%\.claude-claude2\.credentials.json` |
| GPT | Codex CLI signed in with ChatGPT (`codex login`) and `cli_auth_credentials_store = "file"` in `%USERPROFILE%\.codex\config.toml` | `%USERPROFILE%\.codex\auth.json` (or `%CODEX_HOME%`) |
| AG Gemini | Antigravity CLI `agy` installed and signed in | `agy --print /usage`, run hidden |
| AG Claude/GPT (hidden while unused) | Same as AG Gemini | The same `agy` report |

The `cli_auth_credentials_store` line must sit above the first `[section]` in `config.toml`.

### More Claude accounts

Claude Code keeps each account's sign-in in its own config folder, chosen with the
`CLAUDE_CONFIG_DIR` environment variable. Two optional columns read their own folder and stay
hidden until that folder holds a sign-in, so a PC with only one account shows three columns:

| Column | Folder |
|---|---|
| Claude Personal | `%USERPROFILE%\.claude-personal` |
| Claude Extra | `%USERPROFILE%\.claude-claude2` |

To add one, in PowerShell as your normal user (no elevation), with the folder from the table:

```powershell
$env:CLAUDE_CONFIG_DIR = "$env:USERPROFILE\.claude-personal"; claude auth login; Remove-Item Env:CLAUDE_CONFIG_DIR
```

The column appears within a few seconds. To use Claude Code with that account, start it the same
way (`$env:CLAUDE_CONFIG_DIR = "$env:USERPROFILE\.claude-personal"; claude`); doing so also keeps
its token fresh.

### Antigravity

Antigravity (AG) has two quotas: one for Gemini models and one shared by the Claude and GPT models it
offers. **AG Claude/GPT** is that second quota, not your Claude or ChatGPT subscription. The column
appears once some of it is used and hides again when both windows are back at 0%; until then it is
listed in the AG Gemini hover text. Limits in the Gemini app (gemini.google.com) are not shown: no
documented way to read them was found.

## Reading it

- Row 1: 5-hour window, `42% · 2h10` = 42% used, resets in 2 h 10 min.
- Row 2: weekly window, `18% · 3d` = 18% used, about 3 days left. The weekly bar is drawn at 60%
  opacity.
- A row glows in its column's colour during the last 30 minutes before that window resets. The glow
  is steady if animation effects are off in Windows.
- `–` means the provider does not report that window for your plan (for example a Codex plan
  with only a weekly limit).
- Hover a column for exact reset times, when it was last updated, and any error.
- Name line status:
  - `· login` (amber): no valid sign-in. Click the column to open the CLI's own sign-in in a
    terminal. Using Claude Code or Codex normally also refreshes an expired token by itself.
  - `· offline`: no connection. Last values stay, dimmed.
  - `· 23m`: the last good reading is that old (stale after 15 minutes), dimmed.
  - `· error`: something else failed and there is nothing to show yet; hover for the reason.
- Left click a column: refresh it now (at most once a minute). Right-click: Refresh now, Start
  with Windows, Primary monitor only / All monitors, Quit.

## Privacy

- Credential files are only read, never written or refreshed.
- Network calls: `GET https://api.anthropic.com/api/oauth/usage` (once per Claude account) and
  `GET https://chatgpt.com/backend-api/wham/usage`, each with that CLI's own token, every
  5 minutes. The AG columns come from the local `agy` process. Nothing else: no telemetry, no update
  check.
- The usage read does not spend quota (upstream sent a real model request every minute).
- Local files: `%LOCALAPPDATA%\UsageGadget\` (error log, capped, without tokens; a working folder
  for `agy`). Settings: `HKCU\Software\UsageGadget` and, if enabled, the per-user Run key.

## Troubleshooting

`UsageGadget.exe --probe` reads every provider once and writes the result (no tokens) to
`%LOCALAPPDATA%\UsageGadget\probe.txt`.

## Build

Needs the .NET 10 SDK.

```powershell
dotnet test UsageGadget.slnx
dotnet publish UsageGadget\UsageGadget.csproj -c Release -o dist
```

The Release configuration publishes a self-contained single-file `win-x64` exe. Releases are
tagged with the plain version (`0.1.1`); the `v0.x` tags in this repository are upstream's.

## License

MIT, see [LICENSE](LICENSE). Third-party notices in
[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
