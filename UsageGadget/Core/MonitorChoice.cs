namespace UsageGadget.Core;

public enum MonitorMode { PrimaryOnly, All }

/// <summary>A taskbar window and whether it sits on the monitor Windows marks as primary.</summary>
public sealed record TaskbarInfo(IntPtr Handle, bool OnPrimaryMonitor);

public static class MonitorChoice
{
    public const MonitorMode Default = MonitorMode.PrimaryOnly;

    /// <summary>
    /// The taskbars that should carry a gadget. Primary only: the taskbar on the primary monitor,
    /// or none while Windows is still moving taskbars after a primary switch (the caller then keeps
    /// what it has and tries again on the next check).
    /// </summary>
    public static IReadOnlyList<IntPtr> Select(IEnumerable<TaskbarInfo> taskbars, MonitorMode mode) =>
        mode == MonitorMode.All
            ? taskbars.Select(t => t.Handle).ToList()
            : taskbars.Where(t => t.OnPrimaryMonitor).Select(t => t.Handle).Take(1).ToList();

    public static MonitorMode Parse(string? stored) =>
        string.Equals(stored, "all", StringComparison.OrdinalIgnoreCase) ? MonitorMode.All : Default;

    public static string ToStored(MonitorMode mode) => mode == MonitorMode.All ? "all" : "primary";
}
