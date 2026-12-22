using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using UsageGadget.Core;

namespace UsageGadget;

/// <summary>
/// Reads usage for one provider. Credential files are opened read-only and never written.
/// Tokens live only in local variables for the duration of one request.
/// </summary>
internal interface IUsageProvider
{
    ProviderKind Kind { get; }
    Task<FetchResult> FetchAsync(CancellationToken ct);
    /// <summary>The official CLI sign-in command, run in a visible terminal.</summary>
    string LoginCommand { get; }
    /// <summary>False hides the column and stops polling. Checked on the 2-second reconcile loop, so keep it cheap.</summary>
    bool IsAvailable { get; }
}

internal static class Http
{
    public static readonly HttpClient Client = CreateClient();

    private static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        c.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("UsageGadget", App.Version));
        return c;
    }

    public static FetchResult FromException(Exception ex) => ex switch
    {
        HttpRequestException { StatusCode: null } => FetchResult.Offline("No connection: " + ex.Message),
        TaskCanceledException => FetchResult.Offline("Request timed out"),
        _ => FetchResult.Failed(ex.Message),
    };

    public static TimeSpan? RetryAfter(HttpResponseMessage response)
    {
        var ra = response.Headers.RetryAfter;
        if (ra?.Delta is { } delta) return delta;
        if (ra?.Date is { } date) return date - DateTimeOffset.UtcNow;
        return null;
    }

    public static string ReadShared(string path)
    {
        // The CLI may be rewriting the file at the same moment: share everything, read once.
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var sr = new StreamReader(fs);
        return sr.ReadToEnd();
    }
}

/// <summary>Remembers the last token the server rejected so it is not sent again every 30 s.</summary>
internal abstract class TokenProvider : IUsageProvider
{
    private string? _rejectedToken;

    public abstract ProviderKind Kind { get; }
    public abstract string LoginCommand { get; }
    public virtual bool IsAvailable => true;
    protected abstract string CredentialPath { get; }
    protected abstract string ProductName { get; }
    protected abstract CredentialCheck ReadToken(string json, DateTimeOffset now);
    protected abstract HttpRequestMessage BuildRequest(CredentialCheck cred);
    protected abstract UsageReading? Parse(string json);

    public async Task<FetchResult> FetchAsync(CancellationToken ct)
    {
        CredentialCheck cred;
        try
        {
            if (!File.Exists(CredentialPath))
                return FetchResult.Login($"No {ProductName} sign-in found at {CredentialPath}");
            cred = ReadToken(Http.ReadShared(CredentialPath), DateTimeOffset.UtcNow);
        }
        catch (IOException ex) { return FetchResult.Failed("Cannot read credentials: " + ex.Message); }
        catch (UnauthorizedAccessException ex) { return FetchResult.Failed("Cannot read credentials: " + ex.Message); }

        switch (cred.Problem)
        {
            case CredentialProblem.Missing: return FetchResult.Login($"No {ProductName} sign-in found");
            case CredentialProblem.Expired: return FetchResult.Login($"{ProductName} token has expired");
            case CredentialProblem.Unreadable: return FetchResult.Failed($"{ProductName} credential file is not valid JSON");
        }
        if (cred.Token == _rejectedToken)
            return FetchResult.Login($"{ProductName} rejected the current token");

        try
        {
            using var request = BuildRequest(cred);
            using var response = await Http.Client.SendAsync(request, ct);
            switch (response.StatusCode)
            {
                case HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden:
                    _rejectedToken = cred.Token;
                    return FetchResult.Login($"{ProductName} rejected the current token (HTTP {(int)response.StatusCode})");
                case HttpStatusCode.TooManyRequests:
                    return FetchResult.Limited(Http.RetryAfter(response));
            }
            if (!response.IsSuccessStatusCode)
                return FetchResult.Failed($"HTTP {(int)response.StatusCode} from the usage endpoint");

            var reading = Parse(await response.Content.ReadAsStringAsync(ct));
            return reading == null
                ? FetchResult.Failed("Usage response had no 5-hour or weekly window")
                : FetchResult.Success(reading);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return Http.FromException(ex);
        }
    }
}

/// <summary>
/// One Claude Code account, identified by its config folder. Claude Code keeps
/// .credentials.json in the folder CLAUDE_CONFIG_DIR names, so each folder holds its own sign-in.
/// </summary>
internal sealed class ClaudeProvider : TokenProvider
{
    private readonly string _configDir;
    private readonly bool _optional;

    private ClaudeProvider(ProviderKind kind, string configDir, bool optional)
    {
        Kind = kind;
        _configDir = configDir;
        _optional = optional;
    }

    private static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    /// <summary>The default folder: CLAUDE_CONFIG_DIR if set, else %USERPROFILE%\.claude. Always shown.</summary>
    public static ClaudeProvider Work() => new(ProviderKind.ClaudeWork,
        Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR") is { Length: > 0 } dir ? dir : Path.Combine(Home, ".claude"),
        optional: false);

    /// <summary>%USERPROFILE%\.claude-personal. Hidden until that folder holds a sign-in.</summary>
    public static ClaudeProvider Personal() => new(ProviderKind.ClaudePersonal,
        Path.Combine(Home, ".claude-personal"), optional: true);

    /// <summary>%USERPROFILE%\.claude-claude2. Hidden until that folder holds a sign-in.</summary>
    public static ClaudeProvider Extra() => new(ProviderKind.ClaudeExtra,
        Path.Combine(Home, ".claude-claude2"), optional: true);

    public override ProviderKind Kind { get; }
    protected override string ProductName => "Claude";
    protected override string CredentialPath => Path.Combine(_configDir, ".credentials.json");

    public override bool IsAvailable => !_optional || File.Exists(CredentialPath);

    // An optional account's sign-in must land in its own folder; cmd's `set "NAME=value"` survives spaces in the path.
    public override string LoginCommand => _optional
        ? $"set \"CLAUDE_CONFIG_DIR={_configDir}\" && claude auth login"
        : "claude auth login";

    protected override CredentialCheck ReadToken(string json, DateTimeOffset now) => ClaudeUsage.ReadToken(json, now);
    protected override UsageReading? Parse(string json) => ClaudeUsage.ParseUsage(json);

    protected override HttpRequestMessage BuildRequest(CredentialCheck cred)
    {
        var r = new HttpRequestMessage(HttpMethod.Get, ClaudeUsage.UsageUrl);
        r.Headers.Authorization = new AuthenticationHeaderValue("Bearer", cred.Token);
        r.Headers.Add("anthropic-beta", ClaudeUsage.BetaHeader);
        return r;
    }
}

internal sealed class CodexProvider : TokenProvider
{
    public override ProviderKind Kind => ProviderKind.Codex;
    public override string LoginCommand => "codex login";
    protected override string ProductName => "Codex";

    // Codex honours CODEX_HOME; default %USERPROFILE%\.codex. Needs cli_auth_credentials_store = "file".
    protected override string CredentialPath => Path.Combine(
        Environment.GetEnvironmentVariable("CODEX_HOME") is { Length: > 0 } dir
            ? dir
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex"),
        "auth.json");

    protected override CredentialCheck ReadToken(string json, DateTimeOffset now) => CodexUsage.ReadToken(json, now);
    protected override UsageReading? Parse(string json) => CodexUsage.ParseUsage(json);

    protected override HttpRequestMessage BuildRequest(CredentialCheck cred)
    {
        var r = new HttpRequestMessage(HttpMethod.Get, CodexUsage.UsageUrl);
        r.Headers.Authorization = new AuthenticationHeaderValue("Bearer", cred.Token);
        if (!string.IsNullOrEmpty(cred.AccountId)) r.Headers.Add("ChatGPT-Account-Id", cred.AccountId);
        return r;
    }
}

/// <summary>Gemini quota from the official Antigravity CLI: <c>agy --print /usage</c> in a hidden pseudo console.</summary>
internal sealed class GeminiProvider : IUsageProvider
{
    public ProviderKind Kind => ProviderKind.Gemini;
    public string LoginCommand => "agy";
    public bool IsAvailable => true;

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(45);

    private static readonly Dictionary<string, string> Env = new()
    {
        // Stops agy's own background updater from opening a terminal (learned from codenotch).
        ["AGY_CLI_DISABLE_AUTO_UPDATE"] = "true",
    };

    public Task<FetchResult> FetchAsync(CancellationToken ct) => Task.Run(Fetch, ct);

    private static FetchResult Fetch()
    {
        var agy = FindAgy();
        if (agy == null) return FetchResult.Failed("Antigravity CLI (agy.exe) not found");

        var workDir = Path.Combine(App.DataDir, "agy-work");
        Directory.CreateDirectory(workDir);
        ConPty.Result run;
        try
        {
            run = ConPty.Run(agy,
                ["--sandbox", "--log-file", "NUL", "--print-timeout", "30s", "--print", "/usage"],
                workDir, Env, Timeout);
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            return FetchResult.Failed("Could not start agy: " + ex.Message);
        }

        if (run.TimedOut) return FetchResult.Failed("agy /usage timed out");
        var result = AgyUsage.Parse(run.Output, TimeZoneInfo.Local);
        if (result.Outcome == FetchOutcome.Error && run.ExitCode != 0 && string.IsNullOrWhiteSpace(run.Output))
            return FetchResult.Failed($"agy exited with code {run.ExitCode}");
        return result;
    }

    internal static string? FindAgy()
    {
        var local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "agy", "bin", "agy.exe");
        if (File.Exists(local)) return local;
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            try
            {
                var candidate = Path.Combine(dir.Trim().Trim('"'), "agy.exe");
                if (Path.IsPathRooted(candidate) && File.Exists(candidate)) return candidate;
            }
            catch (ArgumentException) { /* malformed PATH entry */ }
        }
        return null;
    }
}
