using System.Text.Json.Nodes;

namespace UsageGadget.Core;

/// <summary>Claude Code credentials and the oauth usage response. Pure parsing, no I/O.</summary>
public static class ClaudeUsage
{
    public const string UsageUrl = "https://api.anthropic.com/api/oauth/usage";
    public const string BetaHeader = "oauth-2025-04-20";

    /// <summary>A token this close to expiry is treated as expired, so it is never sent.</summary>
    public static readonly TimeSpan ExpirySkew = TimeSpan.FromSeconds(60);

    public static CredentialCheck ReadToken(string json, DateTimeOffset now)
    {
        if (Json.Parse(json) is not JsonObject root || root["claudeAiOauth"] is not JsonObject oauth)
            return CredentialCheck.Fail(CredentialProblem.Unreadable);

        var token = Json.Str(oauth["accessToken"]);
        if (string.IsNullOrEmpty(token)) return CredentialCheck.Fail(CredentialProblem.Missing);

        var expiresAtMs = Json.Long(oauth["expiresAt"]);
        if (expiresAtMs is > 0 &&
            now >= DateTimeOffset.FromUnixTimeMilliseconds(expiresAtMs.Value) - ExpirySkew)
            return CredentialCheck.Fail(CredentialProblem.Expired);

        return new CredentialCheck(token, null, CredentialProblem.None);
    }

    public static UsageReading? ParseUsage(string json)
    {
        if (Json.Parse(json) is not JsonObject root) return null;
        var five = ReadWindow(root["five_hour"]);
        var week = ReadWindow(root["seven_day"]);
        return five == null && week == null ? null : new UsageReading(five, week);
    }

    private static UsageWindow? ReadWindow(JsonNode? node)
    {
        if (node is not JsonObject obj) return null;
        var pct = Json.Num(obj["utilization"]);
        if (pct == null) return null;
        DateTimeOffset? reset = DateTimeOffset.TryParse(Json.Str(obj["resets_at"]),
            System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeUniversal, out var r) ? r : null;
        return new UsageWindow(Math.Clamp(pct.Value, 0, 100), reset);
    }
}
