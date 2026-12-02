using System.Globalization;

namespace UsageGadget.Core;

public static class Format
{
    public const string Missing = "–";

    /// <summary>Row 1: "42% · 2h10", under an hour "42% · 35m".</summary>
    public static string FiveHour(UsageWindow? w, DateTimeOffset now)
    {
        if (w == null) return Missing;
        var left = TimeLeft(w, now);
        if (left == null) return Pct(w);
        var t = left.Value;
        return t.TotalHours >= 1
            ? $"{Pct(w)} · {(int)t.TotalHours}h{t.Minutes:00}"
            : $"{Pct(w)} · {Minutes(t)}m";
    }

    /// <summary>Row 2: "18% · 3d" (whole days left), under a day "18% · 14h".</summary>
    public static string Weekly(UsageWindow? w, DateTimeOffset now)
    {
        if (w == null) return Missing;
        var left = TimeLeft(w, now);
        if (left == null) return Pct(w);
        var t = left.Value;
        if (t.TotalDays >= 1) return $"{Pct(w)} · {(int)t.TotalDays}d";
        if (t.TotalHours >= 1) return $"{Pct(w)} · {(int)t.TotalHours}h";
        return $"{Pct(w)} · {Minutes(t)}m";
    }

    /// <summary>Compact age for the name line: "4m", "2h", "3d".</summary>
    public static string Age(TimeSpan age)
    {
        if (age.TotalHours < 1) return $"{Math.Max(1, (int)age.TotalMinutes)}m";
        if (age.TotalDays < 1) return $"{(int)age.TotalHours}h";
        return $"{(int)age.TotalDays}d";
    }

    /// <summary>Readable length for tooltips: "5h", "7d", "2h 10m", "35m".</summary>
    public static string Duration(TimeSpan t)
    {
        if (t.TotalDays >= 1 && t.Hours == 0 && t.Minutes == 0) return $"{(int)t.TotalDays}d";
        if (t.TotalDays >= 1) return $"{(int)t.TotalDays}d {t.Hours}h";
        if (t.TotalHours >= 1) return t.Minutes == 0 ? $"{(int)t.TotalHours}h" : $"{(int)t.TotalHours}h {t.Minutes}m";
        return $"{Math.Max(1, (int)Math.Ceiling(t.TotalMinutes))}m";
    }

    public static string WindowDetail(string name, UsageWindow? w, DateTimeOffset now, TimeZoneInfo zone)
    {
        if (w == null) return $"{name}: not reported";
        var line = $"{name}: {Pct(w)} used";
        if (TimeLeft(w, now) is { } left && w.ResetsAt is { } reset)
        {
            var local = TimeZoneInfo.ConvertTime(reset, zone);
            var when = local.Date == TimeZoneInfo.ConvertTime(now, zone).Date
                ? local.ToString("HH:mm", CultureInfo.InvariantCulture)
                : local.ToString("ddd d MMM HH:mm", CultureInfo.InvariantCulture);
            line += $", resets {when} (in {Duration(left)})";
        }
        return line;
    }

    private static string Pct(UsageWindow w) =>
        Math.Round(w.Percent).ToString("0", CultureInfo.InvariantCulture) + "%";

    private static int Minutes(TimeSpan t) => Math.Max(1, (int)Math.Ceiling(t.TotalMinutes));

    private static TimeSpan? TimeLeft(UsageWindow w, DateTimeOffset now) =>
        w.ResetsAt is { } r && r > now ? r - now : null;
}
