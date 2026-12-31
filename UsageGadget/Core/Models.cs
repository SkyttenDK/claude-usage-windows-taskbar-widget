namespace UsageGadget.Core;

/// <summary>One column each. AntigravityOther is the second quota in the Gemini column's agy report.</summary>
public enum ProviderKind { ClaudeWork, ClaudePersonal, ClaudeExtra, Codex, Gemini, AntigravityOther }

/// <summary>One quota window. Percent is the share used (0 to 100).</summary>
public sealed record UsageWindow(double Percent, DateTimeOffset? ResetsAt)
{
    public static readonly TimeSpan SoonBefore = TimeSpan.FromMinutes(30);

    public bool ResetsSoon(DateTimeOffset now) => ResetsAt is { } r && r > now && r - now <= SoonBefore;
}

/// <summary><paramref name="Other"/> is a second quota from the same report, shown in its own column.</summary>
public sealed record UsageReading(UsageWindow? FiveHour, UsageWindow? Weekly, string? Detail = null, UsageReading? Other = null)
{
    public bool IsUsed => FiveHour?.Percent > 0 || Weekly?.Percent > 0;
}

public enum FetchOutcome { Ok, LoginNeeded, Offline, RateLimited, Error }

public sealed record FetchResult(FetchOutcome Outcome, UsageReading? Reading, string Message, TimeSpan? RetryAfter = null)
{
    public static FetchResult Success(UsageReading reading) => new(FetchOutcome.Ok, reading, "");
    public static FetchResult Login(string message) => new(FetchOutcome.LoginNeeded, null, message);
    public static FetchResult Offline(string message) => new(FetchOutcome.Offline, null, message);
    public static FetchResult Failed(string message) => new(FetchOutcome.Error, null, message);
    public static FetchResult Limited(TimeSpan? retryAfter) =>
        new(FetchOutcome.RateLimited, null, "Rate limited by the provider", retryAfter);
}

public enum CredentialProblem { None, Missing, Expired, Unreadable }

/// <summary>A bearer token read from a CLI's credential file. Never logged or displayed.</summary>
public sealed record CredentialCheck(string? Token, string? AccountId, CredentialProblem Problem)
{
    public static CredentialCheck Fail(CredentialProblem problem) => new(null, null, problem);
}
