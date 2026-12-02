using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using UsageGadget.Core;

namespace UsageGadget;

internal sealed class App : Application
{
    public static string Version { get; } =
        Assembly.GetExecutingAssembly().GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "0.0.0";

    public static string DataDir { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "UsageGadget");

    private static Mutex? _mutex;
    private UsageService? _service;
    private readonly Dictionary<IntPtr, GadgetWindow> _windows = [];

    [STAThread]
    private static void Main()
    {
        Directory.CreateDirectory(DataDir);
        if (Environment.GetCommandLineArgs().Contains("--probe"))
        {
            Probe();
            return;
        }

        _mutex = new Mutex(true, @"Local\UsageGadget-7c1f", out var createdNew);
        if (!createdNew) return; // already running

        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Write("Unhandled: " + e.ExceptionObject);
        TaskScheduler.UnobservedTaskException += (_, e) => { Log.Write("Unobserved task: " + e.Exception); e.SetObserved(); };

        var app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.DispatcherUnhandledException += (_, e) => { Log.Write("UI: " + e.Exception); e.Handled = true; };
        app.Run();
        GC.KeepAlive(_mutex);
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.BelowNormal;

        _service = new UsageService([new ClaudeProvider(), new CodexProvider(), new GeminiProvider()], Dispatcher);

        Reconcile();
        // Taskbars come and go (primary monitor switch, monitor plugged in, Explorer restart) and the
        // setting can change, so the window set is checked against both every two seconds.
        new DispatcherTimer(TimeSpan.FromSeconds(2), DispatcherPriority.Background, (_, _) => Reconcile(), Dispatcher).Start();
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += (_, _) => Dispatcher.InvokeAsync(Reconcile);
        _service.Start();
    }

    public void SetMonitorMode(MonitorMode mode)
    {
        Settings.Monitors = mode;
        Reconcile();
    }

    /// <summary>Opens a gadget on each taskbar the monitor setting asks for and closes the rest.</summary>
    private void Reconcile()
    {
        var bars = FindTaskbars();
        var wanted = MonitorChoice.Select(bars.Select(b => new TaskbarInfo(b.Hwnd, b.OnPrimary)), Settings.Monitors);
        if (wanted.Count == 0) return; // taskbars are being rebuilt; keep what we have until the next check

        foreach (var (hwnd, window) in _windows.Where(w => !wanted.Contains(w.Key)).ToList())
        {
            window.Close();
            _windows.Remove(hwnd);
        }
        foreach (var hwnd in wanted.Where(h => !_windows.ContainsKey(h)))
        {
            var isTrayWnd = bars.First(b => b.Hwnd == hwnd).IsTrayWnd;
            var w = new GadgetWindow(hwnd, isTrayWnd, _service!);
            w.Show();
            _windows[hwnd] = w;
        }
    }

    /// <summary>
    /// Diagnostic run: reads each provider once and writes the outcome (never a token) to
    /// probe.txt in the data folder. Useful when setting up the second PC.
    /// </summary>
    private static void Probe()
    {
        var sb = new StringBuilder($"Usage Gadget {Version} probe {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}\n");
        IUsageProvider[] providers = [new ClaudeProvider(), new CodexProvider(), new GeminiProvider()];
        foreach (var p in providers)
        {
            var sw = Stopwatch.StartNew();
            var r = p.FetchAsync(CancellationToken.None).GetAwaiter().GetResult();
            sb.Append($"\n{ColumnView.DisplayName(p.Kind)}: {r.Outcome} in {sw.ElapsedMilliseconds} ms {r.Message}\n");
            if (r.Reading is { } reading)
            {
                var now = DateTimeOffset.UtcNow;
                sb.Append($"  row 1: {Format.FiveHour(reading.FiveHour, now)}\n  row 2: {Format.Weekly(reading.Weekly, now)}\n");
                if (reading.Detail != null) sb.Append($"  {reading.Detail}\n");
            }
        }
        File.WriteAllText(Path.Combine(DataDir, "probe.txt"), sb.ToString());
    }

    /// <summary>
    /// Every taskbar: Explorer's main one (Shell_TrayWnd) and one per other monitor. OnPrimary is
    /// whether it sits on the monitor Windows marks as primary, which is the monitor holding the
    /// desktop origin (0,0).
    /// </summary>
    private static List<(IntPtr Hwnd, bool IsTrayWnd, bool OnPrimary)> FindTaskbars()
    {
        var primaryMonitor = MonitorFromPoint(new POINT(), MONITOR_DEFAULTTOPRIMARY);
        var list = new List<(IntPtr, bool, bool)>();
        EnumWindows((hwnd, _) =>
        {
            var sb = new StringBuilder(64);
            GetClassName(hwnd, sb, sb.Capacity);
            var cls = sb.ToString();
            if (cls is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd")
                list.Add((hwnd, cls == "Shell_TrayWnd", MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST) == primaryMonitor));
            return true;
        }, IntPtr.Zero);
        // Shell_TrayWnd first, so it wins if two taskbars briefly report the primary monitor.
        return list.OrderByDescending(b => b.Item2).ToList();
    }

    public void Quit()
    {
        foreach (var w in _windows.Values) w.Close();
        Shutdown();
    }

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    private const uint MONITOR_DEFAULTTOPRIMARY = 1, MONITOR_DEFAULTTONEAREST = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(POINT pt, uint flags);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);
}

/// <summary>Per-user settings in HKCU\Software\UsageGadget. "Start with Windows" lives in the Run key.</summary>
internal static class Settings
{
    private const string Key = @"Software\UsageGadget";

    public static MonitorMode Monitors
    {
        get
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(Key);
            return MonitorChoice.Parse(key?.GetValue("Monitors") as string);
        }
        set
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(Key);
            key.SetValue("Monitors", MonitorChoice.ToStored(value));
        }
    }
}

/// <summary>Local error log only. Never contains tokens; nothing is uploaded.</summary>
internal static class Log
{
    private const long MaxBytes = 256 * 1024;
    private static readonly object Gate = new();

    public static void Write(string message)
    {
        try
        {
            lock (Gate)
            {
                var path = Path.Combine(App.DataDir, "gadget.log");
                if (File.Exists(path) && new FileInfo(path).Length > MaxBytes)
                    File.Move(path, path + ".old", overwrite: true);
                File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}{Environment.NewLine}");
            }
        }
        catch (IOException) { /* logging must never break the gadget */ }
        catch (UnauthorizedAccessException) { }
    }
}

/// <summary>Optional "start with Windows" through the per-user Run key.</summary>
internal static class Startup
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "UsageGadget";

    private static string Command => $"\"{Environment.ProcessPath}\"";

    public static bool IsEnabled
    {
        get
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey);
            return string.Equals(key?.GetValue(ValueName) as string, Command, StringComparison.OrdinalIgnoreCase);
        }
    }

    public static void Set(bool enabled)
    {
        using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled) key.SetValue(ValueName, Command);
        else key.DeleteValue(ValueName, throwOnMissingValue: false);
    }
}

/// <summary>
/// Owns the three provider slots, runs due fetches and tells the windows to redraw.
/// All state changes happen on the UI thread.
/// </summary>
internal sealed class UsageService(IReadOnlyList<IUsageProvider> providers, Dispatcher dispatcher)
{
    private readonly Dictionary<ProviderKind, (IUsageProvider Provider, ProviderSlot Slot)> _items =
        providers.ToDictionary(p => p.Kind, p => (p, new ProviderSlot(p.Kind)));
    private DispatcherTimer? _timer;

    public event Action? Changed;

    public IEnumerable<ProviderSlot> Slots => _items.Values.Select(i => i.Slot);

    public void Start()
    {
        _timer = new DispatcherTimer(TimeSpan.FromSeconds(30), DispatcherPriority.Background, (_, _) => Tick(), dispatcher);
        _timer.Start();
        Tick();
    }

    private void Tick()
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var (provider, slot) in _items.Values)
            if (slot.IsDue(now)) _ = RunAsync(provider, slot);
        Changed?.Invoke(); // countdowns and ages move even without new data
    }

    private async Task RunAsync(IUsageProvider provider, ProviderSlot slot)
    {
        slot.Begin(DateTimeOffset.UtcNow);
        FetchResult result;
        try
        {
            result = await provider.FetchAsync(CancellationToken.None);
        }
        catch (Exception ex)
        {
            result = FetchResult.Failed(ex.Message);
        }
        if (result.Outcome != FetchOutcome.Ok && result.Outcome != slot.LastOutcome)
            Log.Write($"{provider.Kind}: {result.Outcome} {result.Message}");
        slot.Complete(result, DateTimeOffset.UtcNow);
        Changed?.Invoke();
    }

    public void RefreshNow(ProviderKind kind)
    {
        var (provider, slot) = _items[kind];
        if (slot.TryRequestNow(DateTimeOffset.UtcNow)) _ = RunAsync(provider, slot);
    }

    public void RefreshAll()
    {
        foreach (var kind in _items.Keys) RefreshNow(kind);
    }

    /// <summary>Opens a visible terminal with the CLI's own sign-in; re-reads as soon as it closes.</summary>
    public void StartLogin(ProviderKind kind)
    {
        var (provider, slot) = _items[kind];
        try
        {
            var proc = Process.Start(new ProcessStartInfo("cmd.exe", $"/k {provider.LoginCommand}")
            {
                UseShellExecute = true,
                WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            });
            if (proc == null) return;
            proc.EnableRaisingEvents = true;
            proc.Exited += (_, _) => dispatcher.InvokeAsync(() =>
            {
                slot.ForceNext(DateTimeOffset.UtcNow);
                Tick();
            });
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            Log.Write($"{kind}: could not open sign-in terminal: {ex.Message}");
        }
    }
}
