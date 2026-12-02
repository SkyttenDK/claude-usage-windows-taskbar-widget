namespace UsageGadget.Core;

/// <summary>Polling state and timing policy for one provider. Not thread safe: use from the UI thread.</summary>
public sealed class ProviderSlot(ProviderKind kind)
{
    public static readonly TimeSpan PollInterval = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan FailureBackoff = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan ManualFloor = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan StaleAfter = TimeSpan.FromMinutes(15);

    public ProviderKind Kind { get; } = kind;
    public UsageReading? LastGood { get; private set; }
    public DateTimeOffset? LastGoodAt { get; private set; }
    public FetchOutcome? LastOutcome { get; private set; }
    public string Message { get; private set; } = "";
    public DateTimeOffset? LastAttemptAt { get; private set; }
    public DateTimeOffset NextAttemptAt { get; private set; } = DateTimeOffset.MinValue;
    public bool InFlight { get; private set; }

    public bool IsDue(DateTimeOffset now) => !InFlight && now >= NextAttemptAt;

    public void Begin(DateTimeOffset now)
    {
        InFlight = true;
        LastAttemptAt = now;
    }

    public void Complete(FetchResult result, DateTimeOffset now)
    {
        InFlight = false;
        LastOutcome = result.Outcome;
        Message = result.Message;
        if (result.Outcome == FetchOutcome.Ok && result.Reading != null)
        {
            LastGood = result.Reading;
            LastGoodAt = now;
        }
        NextAttemptAt = now + NextDelay(Kind, result);
    }

    /// <summary>Manual refresh, at most once per <see cref="ManualFloor"/> and never inside a rate-limit wait.</summary>
    public bool TryRequestNow(DateTimeOffset now)
    {
        if (InFlight) return false;
        if (LastOutcome == FetchOutcome.RateLimited && now < NextAttemptAt) return false;
        if (LastAttemptAt is { } last && now - last < ManualFloor) return false;
        NextAttemptAt = now;
        return true;
    }

    /// <summary>After an external sign-in the next check runs at once, whatever the floor.</summary>
    public void ForceNext(DateTimeOffset now)
    {
        if (LastOutcome != FetchOutcome.RateLimited) NextAttemptAt = now;
    }

    public static TimeSpan NextDelay(ProviderKind kind, FetchResult result)
    {
        if (result.Outcome == FetchOutcome.Ok) return PollInterval;
        // agy is a whole process start, so every Gemini failure waits the full back-off.
        if (kind == ProviderKind.Gemini) return FailureBackoff;
        return result.Outcome switch
        {
            // Only a local file check until the CLI refreshes or the user signs in: cheap, so check often.
            FetchOutcome.LoginNeeded => TimeSpan.FromSeconds(30),
            FetchOutcome.Offline => TimeSpan.FromMinutes(1),
            FetchOutcome.RateLimited => result.RetryAfter is { } ra && ra > FailureBackoff ? ra : FailureBackoff,
            _ => FailureBackoff,
        };
    }
}
