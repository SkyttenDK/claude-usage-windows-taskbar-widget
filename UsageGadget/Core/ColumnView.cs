namespace UsageGadget.Core;

public enum ColumnStatus { Loading, Ok, Stale, LoginNeeded, Offline, Error }

/// <summary>Everything one column shows, computed from a slot at a moment. No UI types.</summary>
public sealed record ColumnView(
    string Name,
    string ShortName,
    string Suffix,
    ColumnStatus Status,
    bool Dimmed,
    double? FiveHourPercent,
    string FiveHourText,
    bool FiveHourResetsSoon,
    double? WeeklyPercent,
    string WeeklyText,
    bool WeeklyResetsSoon,
    string Tooltip)
{
    public static string DisplayName(ProviderKind kind) => kind switch
    {
        ProviderKind.ClaudeWork => "Claude Work",
        ProviderKind.ClaudePersonal => "Claude Personal",
        ProviderKind.ClaudeExtra => "Claude Extra",
        ProviderKind.Codex => "GPT",
        ProviderKind.AntigravityOther => "AG Claude/GPT",
        _ => "AG Gemini",
    };

    /// <summary>Used when the full name plus status does not fit the column.</summary>
    public static string ShortDisplayName(ProviderKind kind) => kind switch
    {
        ProviderKind.ClaudeWork => "Claude W",
        ProviderKind.ClaudePersonal => "Claude P",
        ProviderKind.ClaudeExtra => "Claude E",
        ProviderKind.AntigravityOther => "AG C/GPT",
        _ => DisplayName(kind),
    };

    /// <summary><paramref name="kind"/> is the column; AntigravityOther reads the Gemini slot's second quota.</summary>
    public static ColumnView From(ProviderKind kind, ProviderSlot slot, DateTimeOffset now, TimeZoneInfo zone)
    {
        var name = DisplayName(kind);
        var reading = kind == ProviderKind.AntigravityOther ? slot.LastGood?.Other : slot.LastGood;
        var age = slot.LastGoodAt is { } at ? now - at : (TimeSpan?)null;
        var stale = age > ProviderSlot.StaleAfter;

        var status = slot.LastOutcome switch
        {
            null => ColumnStatus.Loading,
            FetchOutcome.LoginNeeded => ColumnStatus.LoginNeeded,
            FetchOutcome.Offline => ColumnStatus.Offline,
            FetchOutcome.Ok => stale ? ColumnStatus.Stale : ColumnStatus.Ok,
            // Rate limited or a one-off error: keep showing the last reading until it goes stale.
            _ when reading != null && !stale => ColumnStatus.Ok,
            _ when reading != null => ColumnStatus.Stale,
            _ => ColumnStatus.Error,
        };

        var suffix = status switch
        {
            ColumnStatus.Loading => "…",
            ColumnStatus.LoginNeeded => "login",
            ColumnStatus.Offline => "offline",
            ColumnStatus.Error => "error",
            ColumnStatus.Stale => Format.Age(age!.Value),
            _ => "",
        };

        var lines = new List<string> { ProviderTitle(kind) };
        if (reading != null)
        {
            lines.Add(Format.WindowDetail("5-hour", reading.FiveHour, now, zone));
            lines.Add(Format.WindowDetail("Weekly", reading.Weekly, now, zone));
            if (reading.Detail != null) lines.Add(reading.Detail);
            lines.Add($"Updated {Format.Age(age!.Value)} ago");
        }
        else if (status == ColumnStatus.Loading)
        {
            lines.Add("Reading usage…");
        }
        if (status is ColumnStatus.LoginNeeded) lines.Add(LoginHint(kind, slot.Message));
        else if (status is ColumnStatus.Offline or ColumnStatus.Error or ColumnStatus.Stale &&
                 !string.IsNullOrEmpty(slot.Message))
            lines.Add(slot.Message);
        if (status != ColumnStatus.LoginNeeded) lines.Add("Click to refresh. Right-click for options.");

        return new ColumnView(
            name,
            ShortDisplayName(kind),
            suffix,
            status,
            Dimmed: reading != null && status != ColumnStatus.Ok,
            reading?.FiveHour?.Percent,
            reading == null ? Format.Missing : Format.FiveHour(reading.FiveHour, now),
            reading?.FiveHour?.ResetsSoon(now) ?? false,
            reading?.Weekly?.Percent,
            reading == null ? Format.Missing : Format.Weekly(reading.Weekly, now),
            reading?.Weekly?.ResetsSoon(now) ?? false,
            string.Join("\n", lines));
    }

    private static string ProviderTitle(ProviderKind kind) => kind switch
    {
        ProviderKind.ClaudeWork => "Claude Work (Claude Code sign-in, default config folder)",
        ProviderKind.ClaudePersonal => "Claude Personal (Claude Code sign-in in the .claude-personal folder)",
        ProviderKind.ClaudeExtra => "Claude Extra (Claude Code sign-in in the .claude-claude2 folder)",
        ProviderKind.Codex => "GPT (Codex sign-in)",
        ProviderKind.AntigravityOther => "Claude and GPT models in Antigravity (Antigravity CLI)",
        _ => "Gemini models in Antigravity (Antigravity CLI)",
    };

    private static string LoginHint(ProviderKind kind, string message) => kind switch
    {
        ProviderKind.ClaudeWork =>
            $"{message}.\nUsing Claude Code refreshes the token by itself.\nClick to run 'claude auth login'.",
        ProviderKind.ClaudePersonal => FolderLoginHint(message, ".claude-personal"),
        ProviderKind.ClaudeExtra => FolderLoginHint(message, ".claude-claude2"),
        ProviderKind.Codex =>
            $"{message}.\nUsing Codex refreshes the token by itself. Codex must store its login in a file:\n" +
            "cli_auth_credentials_store = \"file\" in config.toml.\nClick to run 'codex login'.",
        _ => $"{message}.\nClick to open agy and sign in.",
    };

    private static string FolderLoginHint(string message, string folder) =>
        $"{message}.\nUsing Claude Code with CLAUDE_CONFIG_DIR set to {folder} refreshes the token by itself.\n" +
        $"Click to run 'claude auth login' for the {folder} folder.";
}
