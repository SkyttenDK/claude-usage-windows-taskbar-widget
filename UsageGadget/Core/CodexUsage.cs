using System.Text.Json.Nodes;

namespace UsageGadget.Core;

/// <summary>Codex auth.json and the ChatGPT usage response. Pure parsing, no I/O.</summary>
public static class CodexUsage
{
    public const string UsageUrl = "https://chatgpt.com/backend-api/wham/usage";

    public static CredentialCheck ReadToken(string json, DateTimeOffset now)
    {
        if (Json.Parse(json) is not JsonObject root || root["tokens"] is not JsonObject tokens)
            return CredentialCheck.Fail(CredentialProblem.Missing);

        var token = Json.Str(tokens["access_token"]);
        if (string.IsNullOrEmpty(token)) return CredentialCheck.Fail(CredentialProblem.Missing);

        var exp = Json.Long(Json.JwtClaim(token, "exp"));
        if (exp is > 0 && now >= DateTimeOffset.FromUnixTimeSeconds(exp.Value) - ClaudeUsage.ExpirySkew)
            return CredentialCheck.Fail(CredentialProblem.Expired);

        return new CredentialCheck(token, Json.Str(tokens["account_id"]), CredentialProblem.None);
    }

    /// <summary>
    /// Maps the primary and secondary windows by their length: a window shorter than a day goes
    /// to the 5-hour row, a longer one (weekly, or monthly on free plans) to the weekly row.
    /// Plans that report only one window leave the other row empty.
    /// </summary>
    public static UsageReading? ParseUsage(string json)
    {
        if (Json.Parse(json) is not JsonObject root || root["rate_limit"] is not JsonObject rl)
            return null;

        UsageWindow? shortWindow = null, longWindow = null;
        var lengths = new List<string>();
        foreach (var key in new[] { "primary_window", "secondary_window" })
        {
            if (rl[key] is not JsonObject w) continue;
            var pct = Json.Num(w["used_percent"]);
            if (pct == null) continue;
            var seconds = Json.Long(w["limit_window_seconds"]) ?? 0;
            var resetAt = Json.Long(w["reset_at"]);
            var window = new UsageWindow(Math.Clamp(pct.Value, 0, 100),
                resetAt is > 0 ? DateTimeOffset.FromUnixTimeSeconds(resetAt.Value) : null);
            if (seconds > 0 && seconds < 86400) shortWindow ??= window;
            else longWindow ??= window;
            if (seconds > 0) lengths.Add(Format.Duration(TimeSpan.FromSeconds(seconds)));
        }

        if (shortWindow == null && longWindow == null) return null;
        var detail = lengths.Count > 0 ? "Windows reported: " + string.Join(", ", lengths) : null;
        return new UsageReading(shortWindow, longWindow, detail);
    }
}
