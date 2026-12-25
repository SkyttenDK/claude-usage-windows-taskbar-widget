using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using UsageGadget.Core;

namespace UsageGadget;

/// <summary>
/// Borderless topmost window in the empty taskbar area left of the tray, one per taskbar.
/// Positioning, auto-hide and fullscreen handling follow upstream's MainWindow (MIT).
/// </summary>
internal sealed class GadgetWindow : Window
{
    public const double GadgetHeight = 40;

    private readonly IntPtr _taskbar;
    private readonly bool _primary;
    private readonly UsageService _service;
    private readonly Dictionary<ProviderKind, UsageColumn> _columns = [];
    private readonly System.Windows.Controls.Primitives.UniformGrid _row = new() { Rows = 1 };
    private readonly Dictionary<uint, bool> _explorerPids = [];
    private DispatcherTimer? _trayTimer, _visibilityTimer;
    private TopMostEnforcer? _topMost;
    private int _lastTrayWidth;
    private RECT _lastTaskbarRect;
    private bool _fullscreen, _checkingVisibility;

    public GadgetWindow(IntPtr taskbar, bool primary, UsageService service)
    {
        _taskbar = taskbar;
        _primary = primary;
        _service = service;

        WindowStyle = WindowStyle.None;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        Topmost = true;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Title = "Usage Gadget";
        Height = 48;

        BuildColumns();
        Content = new Border
        {
            // Alpha 1 keeps the whole area clickable; fully transparent pixels pass clicks through.
            Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)),
            Height = GadgetHeight,
            VerticalAlignment = VerticalAlignment.Center,
            Child = _row,
        };
        MouseRightButtonUp += OnRightClick;

        Theme.Changed += Render;
        _service.Changed += Render;
        _service.ColumnsChanged += OnColumnsChanged;
        Loaded += (_, _) =>
        {
            SetTaskbarHeight();
            PositionWindow();
            Render();
            _trayTimer = new DispatcherTimer(TimeSpan.FromSeconds(2), DispatcherPriority.Background, async (_, _) =>
            {
                var (w, rect) = await Task.Run(() => (GetTrayWidth(), TaskbarRect()));
                if (w == _lastTrayWidth && rect.Equals(_lastTaskbarRect)) return;
                // The taskbar resized or moved, for example to a new primary monitor.
                SetTaskbarHeight();
                PositionWindow();
            }, Dispatcher);
            _visibilityTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(500), DispatcherPriority.Background,
                (_, _) => CheckVisibility(), Dispatcher);
        };
        Closed += (_, _) =>
        {
            _service.Changed -= Render;
            _service.ColumnsChanged -= OnColumnsChanged;
            Theme.Changed -= Render;
            _trayTimer?.Stop();
            _visibilityTimer?.Stop();
            _topMost?.Dispose();
        };
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        SetWindowLong(hwnd, GWL_EXSTYLE, GetWindowLong(hwnd, GWL_EXSTYLE) | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW);
        HwndSource.FromHwnd(hwnd).AddHook((IntPtr _, int msg, IntPtr _, IntPtr _, ref bool handled) =>
        {
            if (msg != WM_MOUSEACTIVATE) return IntPtr.Zero;
            handled = true;
            return new IntPtr(MA_NOACTIVATE);
        });
        _topMost = new TopMostEnforcer(hwnd);
    }

    /// <summary>One fixed-width column per visible provider; the window grows to the left.</summary>
    private void BuildColumns()
    {
        _row.Children.Clear();
        _columns.Clear();
        foreach (var kind in _service.VisibleKinds)
        {
            var col = new UsageColumn(kind);
            col.MouseLeftButtonUp += (_, _) => OnColumnClick(kind);
            _columns[kind] = col;
            _row.Children.Add(col);
        }
        _row.Columns = _columns.Count;
        Width = _columns.Count * UsageColumn.ColumnWidth;
    }

    private void OnColumnsChanged()
    {
        BuildColumns();
        if (IsLoaded) PositionWindow();
        Render();
    }

    private void Render()
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var (kind, column) in _columns)
            column.Show(ColumnView.From(kind, _service.Slot(kind), now, TimeZoneInfo.Local));
    }

    private void OnColumnClick(ProviderKind kind)
    {
        if (ColumnView.From(kind, _service.Slot(kind), DateTimeOffset.UtcNow, TimeZoneInfo.Local).Status == ColumnStatus.LoginNeeded)
            _service.StartLogin(kind);
        else
            _service.RefreshNow(kind);
    }

    private void OnRightClick(object sender, MouseButtonEventArgs e)
    {
        var menu = new ContextMenuWindow();
        menu.AddItem("Refresh now", _service.RefreshAll);
        var startup = Startup.IsEnabled;
        menu.AddItem("Start with Windows", () =>
        {
            try { Startup.Set(!startup); }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
            {
                Log.Write("Start with Windows: " + ex.Message);
            }
        }, isChecked: startup);
        menu.AddSeparator();
        var mode = Settings.Monitors;
        menu.AddItem("Primary monitor only", () => SetMonitors(MonitorMode.PrimaryOnly), isChecked: mode == MonitorMode.PrimaryOnly);
        menu.AddItem("All monitors", () => SetMonitors(MonitorMode.All), isChecked: mode == MonitorMode.All);
        menu.AddSeparator();
        menu.AddItem($"Usage Gadget {App.Version}", () => { }, enabled: false);
        menu.AddItem("Quit", () => ((App)Application.Current).Quit());
        var p = e.GetPosition(this);
        menu.ShowAbove(Left + p.X, Top);
        e.Handled = true;
    }

    private static void SetMonitors(MonitorMode mode)
    {
        try { ((App)Application.Current).SetMonitorMode(mode); }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            Log.Write("Monitor setting: " + ex.Message);
        }
    }

    // Placement

    private double MonitorScale()
    {
        var monitor = MonitorFromWindow(_taskbar, MONITOR_DEFAULTTONEAREST);
        return GetDpiForMonitor(monitor, MDT_EFFECTIVE_DPI, out var dpiX, out _) == 0 ? dpiX / 96.0 : 1.0;
    }

    private void SetTaskbarHeight()
    {
        if (!GetWindowRect(_taskbar, out var r) || r.Bottom - r.Top <= 0) return;
        Height = Math.Max(GadgetHeight, (r.Bottom - r.Top) / MonitorScale());
    }

    private (bool IsBottom, RECT Rect) TaskbarInfo()
    {
        if (_primary)
        {
            var data = new APPBARDATA { cbSize = (uint)Marshal.SizeOf<APPBARDATA>() };
            SHAppBarMessage(ABM_GETTASKBARPOS, ref data);
            return (data.uEdge == ABE_BOTTOM, data.rc);
        }
        GetWindowRect(_taskbar, out var rect);
        var mi = new MONITORINFO { cbSize = (uint)Marshal.SizeOf<MONITORINFO>() };
        GetMonitorInfo(MonitorFromWindow(_taskbar, MONITOR_DEFAULTTONEAREST), ref mi);
        return (rect.Top > (mi.rcMonitor.Top + mi.rcMonitor.Bottom) / 2, rect);
    }

    private RECT TaskbarRect() => GetWindowRect(_taskbar, out var r) ? r : default;

    private int GetTrayWidth()
    {
        if (_primary)
        {
            var tray = FindWindowEx(_taskbar, IntPtr.Zero, "TrayNotifyWnd", null);
            return tray != IntPtr.Zero && GetWindowRect(tray, out var r) ? r.Right - r.Left : 200;
        }
        if (!GetWindowRect(_taskbar, out var bar)) return 150;
        var minLeft = bar.Right;
        var barWidth = bar.Right - bar.Left;
        EnumChildWindows(_taskbar, (child, _) =>
        {
            if (IsWindowVisible(child) && GetWindowRect(child, out var cr) &&
                cr.Left > (bar.Left + bar.Right) / 2 && cr.Right - cr.Left < barWidth / 2 && cr.Left < minLeft)
                minLeft = cr.Left;
            return true;
        }, IntPtr.Zero);
        var width = bar.Right - minLeft;
        return width is > 20 and < 600 ? width : 120;
    }

    private void PositionWindow()
    {
        var (isBottom, bar) = TaskbarInfo();
        if (!isBottom) return; // only bottom taskbars are supported, as upstream
        var scale = MonitorScale();
        _lastTrayWidth = GetTrayWidth();
        _lastTaskbarRect = TaskbarRect();
        var x = bar.Right - _lastTrayWidth - (int)(Width * scale);
        SetWindowPos(new WindowInteropHelper(this).Handle, IntPtr.Zero, x, bar.Top, 0, 0,
            SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOZORDER);
        Left = x / scale;
        Top = bar.Top / scale;
    }

    // Auto-hide and fullscreen

    private async void CheckVisibility()
    {
        if (_checkingVisibility) return;
        _checkingVisibility = true;
        try
        {
            var (taskbarVisible, fullscreen) = await Task.Run(() => (IsTaskbarVisible(), IsFullscreenOnMyMonitor()));
            if (fullscreen != _fullscreen)
            {
                _fullscreen = fullscreen;
                if (fullscreen) { _trayTimer?.Stop(); _topMost?.Pause(); }
                else { _trayTimer?.Start(); _topMost?.Resume(); }
                if (_visibilityTimer != null)
                    _visibilityTimer.Interval = TimeSpan.FromMilliseconds(fullscreen ? 2000 : 500);
            }
            Visibility = taskbarVisible && !fullscreen ? Visibility.Visible : Visibility.Hidden;
        }
        finally { _checkingVisibility = false; }
    }

    private bool IsTaskbarVisible()
    {
        if (_primary)
        {
            var state = new APPBARDATA { cbSize = (uint)Marshal.SizeOf<APPBARDATA>() };
            if ((SHAppBarMessage(ABM_GETSTATE, ref state) & ABS_AUTOHIDE) == 0) return true;
            if (!GetWindowRect(_taskbar, out var actual)) return true;
            var pos = new APPBARDATA { cbSize = (uint)Marshal.SizeOf<APPBARDATA>() };
            SHAppBarMessage(ABM_GETTASKBARPOS, ref pos);
            return actual.Top <= pos.rc.Bottom;
        }
        if (!GetWindowRect(_taskbar, out var bar)) return true;
        var mi = new MONITORINFO { cbSize = (uint)Marshal.SizeOf<MONITORINFO>() };
        return !GetMonitorInfo(MonitorFromWindow(_taskbar, MONITOR_DEFAULTTONEAREST), ref mi) ||
               bar.Top < mi.rcMonitor.Bottom - 2;
    }

    private bool IsFullscreenOnMyMonitor()
    {
        var fg = GetForegroundWindow();
        if (fg == IntPtr.Zero) return false;
        var cls = new System.Text.StringBuilder(256);
        GetClassName(fg, cls, cls.Capacity);
        if (cls.ToString() is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd"
            or "TaskListThumbnailWnd" or "MultitaskingViewFrame")
            return false;

        // Explorer owns the taskbar, thumbnails and Aero Peek: never a fullscreen app.
        GetWindowThreadProcessId(fg, out var pid);
        lock (_explorerPids)
        {
            if (!_explorerPids.TryGetValue(pid, out var isExplorer))
            {
                try { isExplorer = System.Diagnostics.Process.GetProcessById((int)pid).ProcessName.Equals("explorer", StringComparison.OrdinalIgnoreCase); }
                catch (ArgumentException) { isExplorer = false; }
                catch (InvalidOperationException) { isExplorer = false; }
                _explorerPids[pid] = isExplorer;
            }
            if (isExplorer) return false;
        }

        var mine = MonitorFromWindow(_taskbar, MONITOR_DEFAULTTONEAREST);
        if (MonitorFromWindow(fg, MONITOR_DEFAULTTONEAREST) != mine) return false;
        var mi = new MONITORINFO { cbSize = (uint)Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(mine, ref mi) || !GetWindowRect(fg, out var r)) return false;
        var m = mi.rcMonitor;
        return r.Left <= m.Left && r.Top <= m.Top && r.Right >= m.Right && r.Bottom >= m.Bottom;
    }

    // Win32

    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_NOACTIVATE = 0x08000000;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WM_MOUSEACTIVATE = 0x0021;
    private const int MA_NOACTIVATE = 3;
    private const uint ABM_GETSTATE = 0x4, ABM_GETTASKBARPOS = 0x5, ABS_AUTOHIDE = 0x1, ABE_BOTTOM = 3;
    private const uint MONITOR_DEFAULTTONEAREST = 2;
    private const int MDT_EFFECTIVE_DPI = 0;
    private const uint SWP_NOSIZE = 0x0001, SWP_NOZORDER = 0x0004, SWP_NOACTIVATE = 0x0010;

    [StructLayout(LayoutKind.Sequential)]
    private record struct RECT(int Left, int Top, int Right, int Bottom);

    [StructLayout(LayoutKind.Sequential)]
    private struct APPBARDATA
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uCallbackMessage, uEdge;
        public RECT rc;
        public IntPtr lParam;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public uint cbSize;
        public RECT rcMonitor, rcWork;
        public uint dwFlags;
    }

    private delegate bool EnumChildProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hWnd, int nIndex);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int value);
    [DllImport("shell32.dll")] private static extern uint SHAppBarMessage(uint msg, ref APPBARDATA data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string? title);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr parent, EnumChildProc proc, IntPtr lParam);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO mi);
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint dpiX, out uint dpiY);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hWnd, System.Text.StringBuilder cls, int max);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
}
