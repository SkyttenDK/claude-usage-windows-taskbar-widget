using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace UsageGadget.Core;

/// <summary>
/// Parses the text report of <c>agy --print /usage</c>. Approach follows codenotch
/// (github.com/vinzdg/codenotch, windows/codenotch/src/agy_cli.rs, MIT); see THIRD-PARTY-NOTICES.md.
/// Rows look like (tab separated in agy 1.5, space aligned with local time in older CLIs):
/// <c>Gemini Models	Five Hour Limit Remaining	76%	2026-12-02T22:21:50Z</c>
/// </summary>
public static partial class AgyUsage
{
    public const string GeminiGroup = "Gemini Models";
    public const string OtherGroup = "Claude and GPT";

    public static FetchResult Parse(string rawOutput, TimeZoneInfo localZone)
    {
        var text = Sanitize(rawOutput);
        UsageWindow? five = null, week = null, otherFive = null, otherWeek = null;
        var others = new List<string>();
        var rows = 0;

        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine.Trim();
            if (!line.Contains("Limit Remaining", StringComparison.OrdinalIgnoreCase)) continue;
            var row = ParseRow(line, localZone);
            if (row == null) continue;
            rows++;

            var (label, remaining, reset) = row.Value;
            var window = new UsageWindow(Math.Round(100 - remaining, 1), reset);
            if (label.StartsWith(GeminiGroup, StringComparison.OrdinalIgnoreCase))
            {
                if (label.Contains("Five Hour", StringComparison.OrdinalIgnoreCase)) five ??= window;
                else if (label.Contains("Weekly", StringComparison.OrdinalIgnoreCase)) week ??= window;
            }
            else
            {
                if (label.StartsWith(OtherGroup, StringComparison.OrdinalIgnoreCase))
                {
                    if (label.Contains("Five Hour", StringComparison.OrdinalIgnoreCase)) otherFive ??= window;
                    else if (label.Contains("Weekly", StringComparison.OrdinalIgnoreCase)) otherWeek ??= window;
                }
                others.Add($"{label.Replace(" Remaining", "", StringComparison.OrdinalIgnoreCase)}: {window.Percent:0}% used");
            }
        }

        if (rows == 0)
        {
            if (NetworkError().IsMatch(text)) return FetchResult.Offline("agy could not reach Google: " + FirstLine(text));
            if (LooksSignedOut(text)) return FetchResult.Login("Antigravity CLI is not signed in");
            var first = FirstLine(text);
            return FetchResult.Failed(first.Length > 0 ? "agy: " + first : "agy returned no quota report");
        }
        if (five == null && week == null)
            return FetchResult.Failed("agy reported no Gemini quota");

        return FetchResult.Success(new UsageReading(five, week,
            others.Count > 0 ? "Also in Antigravity: " + string.Join("; ", others) : null,
            otherFive != null || otherWeek != null ? new UsageReading(otherFive, otherWeek) : null));
    }

    /// <summary>
    /// Splits "label remaining% reset". The last whitespace token before '%' is the number;
    /// everything before it is the label (group plus bucket name).
    /// </summary>
    private static (string Label, double Remaining, DateTimeOffset? Reset)? ParseRow(string line, TimeZoneInfo zone)
    {
        var pct = line.LastIndexOf('%');
        if (pct <= 0) return null;
        var left = line[..pct].TrimEnd();
        var split = left.LastIndexOfAny([' ', '\t']);
        if (split <= 0) return null;
        if (!double.TryParse(left[(split + 1)..], NumberStyles.Float, CultureInfo.InvariantCulture, out var remaining) ||
            !double.IsFinite(remaining) || remaining < 0 || remaining > 100)
            return null;
        var label = WhitespaceRun().Replace(left[..split].Trim(), " ");
        return (label, remaining, ParseReset(line[(pct + 1)..].Trim(), zone));
    }

    /// <summary>RFC 3339, or "yyyy-MM-dd HH:mm ZONE" where ZONE is UTC, a numeric offset or a local abbreviation.
    /// An unused bucket reports the Unix epoch, which means "no reset scheduled".</summary>
    public static DateTimeOffset? ParseReset(string text, TimeZoneInfo localZone)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        DateTimeOffset? result = null;

        if (text.Contains('T') &&
            DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var iso))
        {
            result = iso;
        }
        else
        {
            var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 3 &&
                DateTime.TryParseExact($"{parts[0]} {parts[1]}", "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var wall))
            {
                var zone = parts[2];
                if (zone is "UTC" or "GMT" or "Z")
                    result = new DateTimeOffset(wall, TimeSpan.Zero);
                else if (TryNumericOffset(zone, out var offset))
                    result = new DateTimeOffset(wall, offset);
                else if (zone.All(char.IsAsciiLetter))
                    result = new DateTimeOffset(wall, localZone.GetUtcOffset(wall));
            }
        }

        return result is { Year: > 2000 } ? result : null;
    }

    private static bool TryNumericOffset(string zone, out TimeSpan offset)
    {
        offset = default;
        if (zone.Length is not (3 or 5) || zone[0] is not ('+' or '-')) return false;
        if (!zone[1..].All(char.IsAsciiDigit)) return false;
        var hours = int.Parse(zone.Substring(1, 2), CultureInfo.InvariantCulture);
        var minutes = zone.Length == 5 ? int.Parse(zone.Substring(3, 2), CultureInfo.InvariantCulture) : 0;
        if (hours > 14 || minutes > 59) return false;
        offset = new TimeSpan(hours, minutes, 0) * (zone[0] == '-' ? -1 : 1);
        return true;
    }

    private static bool LooksSignedOut(string text) => SignedOut().IsMatch(text);

    private static string FirstLine(string text)
    {
        var line = text.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? "";
        return line.Length > 160 ? line[..160] + "…" : line;
    }

    /// <summary>
    /// Turns pseudo console output into plain lines: cursor positioning becomes a line break,
    /// cursor-forward becomes a space, every other escape sequence and CR is dropped.
    /// </summary>
    public static string Sanitize(string input)
    {
        var sb = new StringBuilder(input.Length);
        for (var i = 0; i < input.Length; i++)
        {
            var c = input[i];
            if (c == '\x1b' && i + 1 < input.Length)
            {
                var next = input[i + 1];
                if (next == '[')
                {
                    var j = i + 2;
                    while (j < input.Length && input[j] is < '\x40' or > '\x7e') j++;
                    if (j < input.Length)
                    {
                        if (input[j] is 'H' or 'f') sb.Append('\n');
                        else if (input[j] == 'C') sb.Append(' ');
                    }
                    i = j;
                }
                else if (next == ']')
                {
                    var j = i + 2;
                    while (j < input.Length && input[j] != '\x07' && !(input[j] == '\x1b' && j + 1 < input.Length && input[j + 1] == '\\')) j++;
                    i = j < input.Length && input[j] == '\x1b' ? j + 1 : j;
                }
                else
                {
                    i++;
                }
            }
            else if (c == '\r')
            {
                if (i + 1 >= input.Length || input[i + 1] != '\n') sb.Append('\n');
            }
            else if (c == '\t' || c == '\n' || !char.IsControl(c))
            {
                sb.Append(c);
            }
        }
        return sb.ToString();
    }

    [GeneratedRegex(@"[ \t]+")]
    private static partial Regex WhitespaceRun();

    [GeneratedRegex(@"dial tcp|connectex|proxyconnect|no such host|i/o timeout|network is unreachable|connection refused|TLS handshake timeout", RegexOptions.IgnoreCase)]
    private static partial Regex NetworkError();

    [GeneratedRegex(@"sign[ -]?in|log[ -]?in|authenticat|unauthori[sz]ed|not signed", RegexOptions.IgnoreCase)]
    private static partial Regex SignedOut();
}
