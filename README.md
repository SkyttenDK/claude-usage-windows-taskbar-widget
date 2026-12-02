# Usage Gadget

A small Windows 11 taskbar gadget that shows Claude, GPT (Codex) and Gemini (Antigravity) usage:
the 5-hour window and the weekly window, with time left until each resets.

```
Claude · 4m          GPT                  Gemini
▬▬▭▭▭ 42% · 2h10     ▭▭▭▭▭ –              ▬▭▭▭▭ 24% · 2h53
▬▭▭▭▭ 18% · 3d       ▬▭▭▭▭ 12% · 6d       ▬▬▭▭▭ 32% · 6d
```

Fork of [Zrnik/claude-usage-windows-taskbar-widget](https://github.com/Zrnik/claude-usage-windows-taskbar-widget)
(MIT), cut down to one purpose. See [DECISIONS.md](DECISIONS.md) for the audit and every design
choice, [CHANGELOG.md](CHANGELOG.md) for versions.

## Install

1. Build or copy `dist\UsageGadget.exe` (self-contained, x64, no .NET install needed).
2. Run it. The gadget appears in the empty taskbar area left of the tray.
3. Right-click it and tick **Start with Windows** if you want it at sign-in.
4. By default it shows only on the primary monitor. Right-click and choose **All monitors** to
   show it on every taskbar. If you switch the primary monitor in Windows, the gadget follows.

Requirements on each PC, signed in as the same user that runs the gadget:

| Column | Needs | Read from |
|---|---|---|
| Claude | Claude Code signed in (`claude auth login`) | `%USERPROFILE%\.claude\.credentials.json` (or `%CLAUDE_CONFIG_DIR%`) |
| GPT | Codex CLI signed in with ChatGPT (`codex login`) and `cli_auth_credentials_store = "file"` in `%USERPROFILE%\.codex\config.toml` | `%USERPROFILE%\.codex\auth.json` (or `%CODEX_HOME%`) |
| Gemini | Antigravity CLI `agy` installed and signed in | `agy --print /usage`, run hidden |

The `cli_auth_credentials_store` line must sit above the first `[section]` in `config.toml`.

## Reading it

- Row 1: 5-hour window, `42% · 2h10` = 42% used, resets in 2 h 10 min.
- Row 2: weekly window, `18% · 3d` = 18% used, about 3 days left. The weekly bar is drawn at 60%
  opacity.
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
- Network calls: `GET https://api.anthropic.com/api/oauth/usage` and
  `GET https://chatgpt.com/backend-api/wham/usage`, each with that CLI's own token, every
  5 minutes. Gemini comes from the local `agy` process. Nothing else: no telemetry, no update
  check.
- The usage read does not spend quota (upstream sent a real model request every minute).
- Local files: `%LOCALAPPDATA%\UsageGadget\` (error log, capped, without tokens; a working folder
  for `agy`). Settings: `HKCU\Software\UsageGadget` and, if enabled, the per-user Run key.

## Troubleshooting

`UsageGadget.exe --probe` reads all three providers once and writes the result (no tokens) to
`%LOCALAPPDATA%\UsageGadget\probe.txt`.

## Build

Needs the .NET 10 SDK.

```powershell
dotnet test UsageGadget.slnx
dotnet publish UsageGadget\UsageGadget.csproj -c Release -o dist
```

The Release configuration publishes a self-contained single-file `win-x64` exe.

## License

MIT, see [LICENSE](LICENSE). Third-party notices in
[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
