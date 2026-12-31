using UsageGadget.Core;
using Xunit;

namespace UsageGadget.Tests;

public class ClaudeTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 20, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Parses_five_hour_and_weekly()
    {
        var r = ClaudeUsage.ParseUsage("""
            {"five_hour":{"utilization":9.0,"resets_at":"2026-12-02T23:40:00.332880+00:00"},
             "seven_day":{"utilization":8.0,"resets_at":"2026-12-09T07:00:00.332897+00:00"},
             "seven_day_opus":null}
            """)!;
        Assert.Equal(9, r.FiveHour!.Percent);
        var expected = new DateTimeOffset(2026, 12, 2, 23, 40, 0, TimeSpan.Zero);
        Assert.True(Math.Abs((r.FiveHour.ResetsAt!.Value - expected).TotalSeconds) < 1);
        Assert.Equal(8, r.Weekly!.Percent);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("""{"five_hour":null,"seven_day":null}""")]
    [InlineData("""{"five_hour":{"utilization":"high"}}""")]
    public void Rejects_unusable_responses(string json) => Assert.Null(ClaudeUsage.ParseUsage(json));

    [Fact]
    public void Valid_token_is_returned()
    {
        var exp = Now.AddHours(2).ToUnixTimeMilliseconds();
        var c = ClaudeUsage.ReadToken($$$"""{"claudeAiOauth":{"accessToken":"tok","expiresAt":{{{exp}}}}}""", Now);
        Assert.Equal(CredentialProblem.None, c.Problem);
        Assert.Equal("tok", c.Token);
    }

    [Fact]
    public void Expired_or_nearly_expired_token_is_never_used()
    {
        var exp = Now.AddSeconds(30).ToUnixTimeMilliseconds();
        var c = ClaudeUsage.ReadToken($$$"""{"claudeAiOauth":{"accessToken":"tok","expiresAt":{{{exp}}}}}""", Now);
        Assert.Equal(CredentialProblem.Expired, c.Problem);
        Assert.Null(c.Token);
    }

    [Theory]
    [InlineData("""{"claudeAiOauth":{"accessToken":""}}""", CredentialProblem.Missing)]
    [InlineData("""{"other":1}""", CredentialProblem.Unreadable)]
    [InlineData("{", CredentialProblem.Unreadable)]
    public void Bad_credential_files(string json, CredentialProblem expected) =>
        Assert.Equal(expected, ClaudeUsage.ReadToken(json, Now).Problem);
}

public class CodexTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 20, 0, 0, TimeSpan.Zero);

    private static string Jwt(long exp)
    {
        static string B64(string s) => Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(s)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return $"{B64("{\"alg\":\"none\"}")}.{B64($"{{\"exp\":{exp}}}")}.sig";
    }

    [Fact]
    public void Weekly_only_plan_leaves_five_hour_empty()
    {
        var r = CodexUsage.ParseUsage("""
            {"rate_limit":{"primary_window":{"used_percent":11,"limit_window_seconds":604800,"reset_at":1796834650},
             "secondary_window":null}}
            """)!;
        Assert.Null(r.FiveHour);
        Assert.Equal(11, r.Weekly!.Percent);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1796834650), r.Weekly.ResetsAt);
    }

    [Fact]
    public void Five_hour_and_weekly_are_mapped_by_length_not_position()
    {
        var r = CodexUsage.ParseUsage("""
            {"rate_limit":{"primary_window":{"used_percent":70,"limit_window_seconds":604800,"reset_at":1796834650},
             "secondary_window":{"used_percent":42,"limit_window_seconds":18000,"reset_at":1796240000}}}
            """)!;
        Assert.Equal(42, r.FiveHour!.Percent);
        Assert.Equal(70, r.Weekly!.Percent);
    }

    [Fact]
    public void Missing_rate_limit_is_rejected() =>
        Assert.Null(CodexUsage.ParseUsage("""{"rate_limit":null}"""));

    [Fact]
    public void Token_expiry_comes_from_the_jwt()
    {
        var ok = CodexUsage.ReadToken($$$"""{"tokens":{"access_token":"{{{Jwt(Now.AddDays(3).ToUnixTimeSeconds())}}}","account_id":"acc"}}""", Now);
        Assert.Equal(CredentialProblem.None, ok.Problem);
        Assert.Equal("acc", ok.AccountId);

        var expired = CodexUsage.ReadToken($$$"""{"tokens":{"access_token":"{{{Jwt(Now.AddMinutes(-1).ToUnixTimeSeconds())}}}"}}""", Now);
        Assert.Equal(CredentialProblem.Expired, expired.Problem);
    }

    [Fact]
    public void Api_key_only_file_counts_as_not_signed_in() =>
        Assert.Equal(CredentialProblem.Missing,
            CodexUsage.ReadToken("""{"auth_mode":"apikey","OPENAI_API_KEY":"x","tokens":null}""", Now).Problem);
}

public class AgyTests
{
    private static readonly TimeZoneInfo Utc = TimeZoneInfo.Utc;

    // Captured from agy 1.5.21 on 2026-12-02 (`agy --print /usage`).
    private const string Tsv =
        "Gemini Models\tWeekly Limit Remaining\t68%\t2026-12-08T20:05:29Z\n" +
        "Gemini Models\tFive Hour Limit Remaining\t76%\t2026-12-02T22:21:50Z\n" +
        "Claude and GPT models\tWeekly Limit Remaining\t100%\t1970-01-01T00:00:00Z\n" +
        "Claude and GPT models\tFive Hour Limit Remaining\t100%\t1970-01-01T00:00:00Z\n";

    [Fact]
    public void Parses_gemini_rows_from_the_tab_separated_report()
    {
        var r = AgyUsage.Parse(Tsv, Utc);
        Assert.Equal(FetchOutcome.Ok, r.Outcome);
        Assert.Equal(24, r.Reading!.FiveHour!.Percent);
        Assert.Equal(new DateTimeOffset(2026, 12, 2, 22, 21, 50, TimeSpan.Zero), r.Reading.FiveHour.ResetsAt);
        Assert.Equal(32, r.Reading.Weekly!.Percent);
        Assert.Contains("Claude and GPT models", r.Reading.Detail);
    }

    [Fact]
    public void Unused_claude_and_gpt_quota_is_read_but_not_marked_used()
    {
        // agy 1.6.4 on 2026-12-25 leaves the reset of an unused bucket empty (1.5.21 printed the epoch).
        var r = AgyUsage.Parse(
            "Gemini Models\tWeekly Limit Remaining\t95%\t2026-12-28T20:46:21Z\n" +
            "Gemini Models\tFive Hour Limit Remaining\t85%\t2026-12-25T05:04:47Z\n" +
            "Claude and GPT models\tWeekly Limit Remaining\t100%\t\n" +
            "Claude and GPT models\tFive Hour Limit Remaining\t100%\t\n", Utc);
        Assert.Equal(new UsageWindow(0, null), r.Reading!.Other!.FiveHour);
        Assert.Equal(new UsageWindow(0, null), r.Reading.Other.Weekly);
        Assert.False(r.Reading.Other.IsUsed);
        Assert.True(r.Reading.IsUsed);
    }

    [Fact]
    public void Used_claude_and_gpt_quota_gets_its_own_column_from_the_gemini_slot()
    {
        var now = new DateTimeOffset(2026, 12, 2, 20, 0, 0, TimeSpan.Zero);
        var r = AgyUsage.Parse(
            "Gemini Models\tWeekly Limit Remaining\t68%\t2026-12-08T20:05:29Z\n" +
            "Gemini Models\tFive Hour Limit Remaining\t76%\t2026-12-02T22:21:50Z\n" +
            "Claude and GPT models\tWeekly Limit Remaining\t90%\t2026-12-07T20:30:00Z\n" +
            "Claude and GPT models\tFive Hour Limit Remaining\t60%\t2026-12-02T23:10:00Z\n", Utc);
        Assert.True(r.Reading!.Other!.IsUsed);

        var slot = new ProviderSlot(ProviderKind.Gemini);
        slot.Begin(now);
        slot.Complete(r, now);
        var gemini = ColumnView.From(ProviderKind.Gemini, slot, now, Utc);
        var other = ColumnView.From(ProviderKind.AntigravityOther, slot, now, Utc);
        Assert.Equal("24% · 2h21", gemini.FiveHourText);
        Assert.Equal("40% · 3h10", other.FiveHourText);
        Assert.Equal("10% · 5d", other.WeeklyText);
        Assert.StartsWith("Claude and GPT models in Antigravity", other.Tooltip);
    }

    [Fact]
    public void Report_without_a_claude_and_gpt_group_has_no_other_quota() =>
        Assert.Null(AgyUsage.Parse("Gemini Models\tFive Hour Limit Remaining\t76%\t2026-12-02T22:21:50Z\n", Utc).Reading!.Other);

    [Fact]
    public void Parses_pseudo_console_output_with_escape_codes_and_cursor_moves()
    {
        var pty = "\x1b[?9001h\x1b[?1004h\x1b[?25l\x1b[2J\x1b[m\x1b[H" +
                  "Gemini Models\x1b[3CFive Hour Limit Remaining\x1b[2C76%\x1b[3C2026-12-02T22:21:50Z\x1b[2;1H" +
                  "Gemini Models\x1b[3CWeekly Limit Remaining\x1b[2C68%\x1b[3C2026-12-08T20:05:29Z\r\n" +
                  "\x1b]0;agy\x07\x1b[?25h";
        var r = AgyUsage.Parse(pty, Utc);
        Assert.Equal(FetchOutcome.Ok, r.Outcome);
        Assert.Equal(24, r.Reading!.FiveHour!.Percent);
        Assert.Equal(32, r.Reading.Weekly!.Percent);
    }

    [Fact]
    public void Parses_older_space_aligned_rows_with_local_time()
    {
        var text = "Quota:\nGemini Models          Weekly Limit Remaining     95%   2026-10-10 22:31 +07\n" +
                   "Gemini Models          Five Hour Limit Remaining  100%  2026-10-06 21:01 UTC\n";
        var r = AgyUsage.Parse(text, Utc);
        Assert.Equal(5, r.Reading!.Weekly!.Percent);
        Assert.Equal(new DateTimeOffset(2026, 10, 10, 15, 31, 0, TimeSpan.Zero), r.Reading.Weekly.ResetsAt!.Value.ToUniversalTime());
        Assert.Equal(0, r.Reading.FiveHour!.Percent);
    }

    [Fact]
    public void Network_failure_is_offline_not_error()
    {
        // agy 1.5.21 behind an unreachable proxy, 2026-12-02.
        var r = AgyUsage.Parse("error: /usage failed: retrieving quota summary: failed to get load code assist response: " +
            "Post \"https://daily-cloudcode-pa.googleapis.com/v1internal:loadCodeAssist\": proxyconnect tcp: dial tcp 127.0.0.1:9: " +
            "connectex: No connection could be made because the target machine actively refused it.", Utc);
        Assert.Equal(FetchOutcome.Offline, r.Outcome);
    }

    [Fact]
    public void Unused_bucket_epoch_reset_means_no_reset() =>
        Assert.Null(AgyUsage.ParseReset("1970-01-01T00:00:00Z", Utc));

    [Fact]
    public void Signed_out_output_means_login_needed() =>
        Assert.Equal(FetchOutcome.LoginNeeded, AgyUsage.Parse("Please sign in to continue: run agy\n", Utc).Outcome);

    [Theory]
    [InlineData("")]
    [InlineData("something went wrong")]
    [InlineData("Gemini Models\tFive Hour Limit Remaining\t101%\t2026-12-02T22:21:50Z")]
    [InlineData("Gemini Models\tFive Hour Limit Remaining\tNaN%\t2026-12-02T22:21:50Z")]
    public void Garbage_is_an_error_not_zero_percent(string text) =>
        Assert.Equal(FetchOutcome.Error, AgyUsage.Parse(text, Utc).Outcome);
}

public class FormatTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 20, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Five_hour_text() =>
        Assert.Equal("42% · 2h10", Format.FiveHour(new UsageWindow(42.4, Now.AddHours(2).AddMinutes(10).AddSeconds(30)), Now));

    [Fact]
    public void Five_hour_under_an_hour_shows_minutes() =>
        Assert.Equal("90% · 35m", Format.FiveHour(new UsageWindow(90, Now.AddMinutes(34).AddSeconds(10)), Now));

    [Fact]
    public void Weekly_shows_whole_days_left() =>
        Assert.Equal("18% · 3d", Format.Weekly(new UsageWindow(18, Now.AddDays(3).AddHours(20)), Now));

    [Fact]
    public void Weekly_under_a_day_shows_hours() =>
        Assert.Equal("18% · 14h", Format.Weekly(new UsageWindow(18, Now.AddHours(14).AddMinutes(5)), Now));

    [Fact]
    public void Missing_window_and_passed_reset()
    {
        Assert.Equal("–", Format.FiveHour(null, Now));
        Assert.Equal("7%", Format.Weekly(new UsageWindow(7, Now.AddMinutes(-1)), Now));
        Assert.Equal("7%", Format.Weekly(new UsageWindow(7, null), Now));
    }
}

public class SlotTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 2, 20, 0, 0, TimeSpan.Zero);
    private static readonly UsageReading Reading = new(new UsageWindow(10, T0.AddHours(3)), new UsageWindow(20, T0.AddDays(4)));

    [Fact]
    public void Success_waits_five_minutes()
    {
        var s = new ProviderSlot(ProviderKind.ClaudeWork);
        Assert.True(s.IsDue(T0));
        s.Begin(T0);
        Assert.False(s.IsDue(T0));
        s.Complete(FetchResult.Success(Reading), T0);
        Assert.False(s.IsDue(T0.AddMinutes(4)));
        Assert.True(s.IsDue(T0.AddMinutes(5)));
    }

    [Fact]
    public void Gemini_backs_off_five_minutes_after_any_failure()
    {
        Assert.Equal(TimeSpan.FromMinutes(5), ProviderSlot.NextDelay(ProviderKind.Gemini, FetchResult.Offline("x")));
        Assert.Equal(TimeSpan.FromMinutes(5), ProviderSlot.NextDelay(ProviderKind.Gemini, FetchResult.Login("x")));
    }

    [Fact]
    public void Rate_limit_honours_a_longer_retry_after() =>
        Assert.Equal(TimeSpan.FromMinutes(12),
            ProviderSlot.NextDelay(ProviderKind.ClaudeWork, FetchResult.Limited(TimeSpan.FromMinutes(12))));

    [Fact]
    public void Manual_refresh_is_floored_at_one_minute()
    {
        var s = new ProviderSlot(ProviderKind.Codex);
        s.Begin(T0);
        s.Complete(FetchResult.Success(Reading), T0);
        Assert.False(s.TryRequestNow(T0.AddSeconds(30)));
        Assert.True(s.TryRequestNow(T0.AddSeconds(61)));
        Assert.True(s.IsDue(T0.AddSeconds(61)));
    }

    [Fact]
    public void Errors_keep_the_last_reading_and_go_stale_with_age()
    {
        var s = new ProviderSlot(ProviderKind.ClaudeWork);
        s.Begin(T0);
        s.Complete(FetchResult.Success(Reading), T0);
        s.Begin(T0.AddMinutes(5));
        s.Complete(FetchResult.Offline("No connection"), T0.AddMinutes(5));

        var v = ColumnView.From(s.Kind, s, T0.AddMinutes(6), TimeZoneInfo.Utc);
        Assert.Equal(ColumnStatus.Offline, v.Status);
        Assert.True(v.Dimmed);
        Assert.Equal(10, v.FiveHourPercent);

        s.Begin(T0.AddMinutes(20));
        s.Complete(FetchResult.Failed("HTTP 500"), T0.AddMinutes(20));
        var stale = ColumnView.From(s.Kind, s, T0.AddMinutes(23), TimeZoneInfo.Utc);
        Assert.Equal(ColumnStatus.Stale, stale.Status);
        Assert.Equal("23m", stale.Suffix);
    }

    [Fact]
    public void Login_needed_without_any_reading()
    {
        var s = new ProviderSlot(ProviderKind.ClaudeWork);
        s.Begin(T0);
        s.Complete(FetchResult.Login("Claude token has expired"), T0);
        var v = ColumnView.From(s.Kind, s, T0, TimeZoneInfo.Utc);
        Assert.Equal(ColumnStatus.LoginNeeded, v.Status);
        Assert.Equal("login", v.Suffix);
        Assert.Equal("–", v.FiveHourText);
        Assert.Contains("claude auth login", v.Tooltip);
    }
}

public class ResetsSoonTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 2, 20, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(31, false)]
    [InlineData(30, true)]
    [InlineData(1, true)]
    [InlineData(0, false)]
    [InlineData(-1, false)]
    public void Window_resets_soon_in_the_last_half_hour(int minutesLeft, bool expected) =>
        Assert.Equal(expected, new UsageWindow(50, T0.AddMinutes(minutesLeft)).ResetsSoon(T0));

    [Fact]
    public void Window_without_a_reset_time_never_resets_soon() =>
        Assert.False(new UsageWindow(50, null).ResetsSoon(T0));

    [Fact]
    public void Only_the_window_about_to_reset_is_marked()
    {
        var s = new ProviderSlot(ProviderKind.ClaudeWork);
        var before = ColumnView.From(s.Kind, s, T0, TimeZoneInfo.Utc);
        Assert.False(before.FiveHourResetsSoon || before.WeeklyResetsSoon);

        s.Begin(T0);
        s.Complete(FetchResult.Success(new(new UsageWindow(10, T0.AddHours(3)), new UsageWindow(20, T0.AddHours(6)))), T0);
        var fiveHour = ColumnView.From(s.Kind, s, T0.AddHours(2.75), TimeZoneInfo.Utc);
        Assert.True(fiveHour.FiveHourResetsSoon);
        Assert.False(fiveHour.WeeklyResetsSoon);

        var weekly = ColumnView.From(s.Kind, s, T0.AddHours(5.75), TimeZoneInfo.Utc);
        Assert.False(weekly.FiveHourResetsSoon);
        Assert.True(weekly.WeeklyResetsSoon);
    }
}

public class ClaudeAccountTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 2, 20, 0, 0, TimeSpan.Zero);
    private static readonly UsageReading Reading = new(new UsageWindow(10, T0.AddHours(3)), new UsageWindow(20, T0.AddDays(4)));

    [Theory]
    [InlineData(ProviderKind.ClaudeWork, "Claude Work", "Claude W")]
    [InlineData(ProviderKind.ClaudePersonal, "Claude Personal", "Claude P")]
    [InlineData(ProviderKind.ClaudeExtra, "Claude Extra", "Claude E")]
    [InlineData(ProviderKind.Codex, "GPT", "GPT")]
    [InlineData(ProviderKind.Gemini, "AG Gemini", "AG Gemini")]
    [InlineData(ProviderKind.AntigravityOther, "AG Claude/GPT", "AG C/GPT")]
    public void Columns_have_a_full_and_a_short_label(ProviderKind kind, string full, string shortName)
    {
        var s = new ProviderSlot(kind);
        s.Begin(T0);
        s.Complete(FetchResult.Success(Reading), T0);
        var v = ColumnView.From(s.Kind, s, T0, TimeZoneInfo.Utc);
        Assert.Equal(full, v.Name);
        Assert.Equal(shortName, v.ShortName);
    }

    [Theory]
    [InlineData(ProviderKind.ClaudePersonal, ".claude-personal")]
    [InlineData(ProviderKind.ClaudeExtra, ".claude-claude2")]
    public void Optional_account_login_hint_names_its_own_folder(ProviderKind kind, string folder)
    {
        var s = new ProviderSlot(kind);
        s.Begin(T0);
        s.Complete(FetchResult.Login("Claude token has expired"), T0);
        var tooltip = ColumnView.From(s.Kind, s, T0, TimeZoneInfo.Utc).Tooltip;
        Assert.Contains($"CLAUDE_CONFIG_DIR set to {folder}", tooltip);
        Assert.Contains($"for the {folder} folder", tooltip);
    }

    [Fact]
    public void A_rate_limit_on_one_account_does_not_delay_the_other()
    {
        var work = new ProviderSlot(ProviderKind.ClaudeWork);
        var personal = new ProviderSlot(ProviderKind.ClaudePersonal);
        work.Begin(T0);
        personal.Begin(T0);
        work.Complete(FetchResult.Limited(TimeSpan.FromMinutes(20)), T0);
        personal.Complete(FetchResult.Success(Reading), T0);

        Assert.True(personal.IsDue(T0.AddMinutes(5)));
        Assert.False(work.IsDue(T0.AddMinutes(5)));
        Assert.False(work.TryRequestNow(T0.AddMinutes(10)));
        Assert.True(personal.TryRequestNow(T0.AddMinutes(10)));
        Assert.True(work.IsDue(T0.AddMinutes(20)));
    }
}

public class MonitorChoiceTests
{
    private static readonly TaskbarInfo[] Bars =
    [
        new(1, OnPrimaryMonitor: false),
        new(2, OnPrimaryMonitor: true),
        new(3, OnPrimaryMonitor: false),
    ];

    [Fact]
    public void Default_is_primary_only() => Assert.Equal(MonitorMode.PrimaryOnly, MonitorChoice.Parse(null));

    [Theory]
    [InlineData("all", MonitorMode.All)]
    [InlineData("ALL", MonitorMode.All)]
    [InlineData("primary", MonitorMode.PrimaryOnly)]
    [InlineData("garbage", MonitorMode.PrimaryOnly)]
    public void Stored_value_round_trips(string stored, MonitorMode expected)
    {
        Assert.Equal(expected, MonitorChoice.Parse(stored));
        Assert.Equal(expected, MonitorChoice.Parse(MonitorChoice.ToStored(expected)));
    }

    [Fact]
    public void Primary_only_picks_the_taskbar_on_the_primary_monitor() =>
        Assert.Equal([(IntPtr)2], MonitorChoice.Select(Bars, MonitorMode.PrimaryOnly));

    [Fact]
    public void All_picks_every_taskbar() =>
        Assert.Equal([(IntPtr)1, 2, 3], MonitorChoice.Select(Bars, MonitorMode.All));

    [Fact]
    public void No_taskbar_on_primary_yet_selects_nothing() =>
        Assert.Empty(MonitorChoice.Select([new TaskbarInfo(1, false)], MonitorMode.PrimaryOnly));
}