using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using NightLite.Core.Models;

namespace NightLite.Infrastructure.Watchers;

public sealed record RunningAppInfo(string ProcessName, string WindowTitle)
{
    public string DisplayLabel => string.IsNullOrWhiteSpace(WindowTitle)
        ? ProcessName
        : $"{ProcessName} — {WindowTitle}";
}

/// <summary>
/// 100% passive, out-of-process Win32 foreground window & fullscreen detector.
/// Uses zero DLL injection, zero DirectX/GPU hooks, and zero admin privileges
/// (uses PROCESS_QUERY_LIMITED_INFORMATION so even elevated apps/games are read safely).
/// </summary>
public sealed class ForegroundMonitorService : IDisposable
{
    private static readonly HashSet<string> ShellWindowClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman",
        "WorkerW",
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
        "NotifyIconOverflowWindow",
        "Windows.UI.Core.CoreWindow",
        "TaskListThumbnailWnd",
        "MultitaskingViewFrame"
    };

    private readonly int _selfProcessId = Environment.ProcessId;
    private Timer? _pollTimer;
    private ForegroundAppSnapshot? _lastSnapshot;

    public event Action<ForegroundAppSnapshot>? ForegroundChanged;

    public ForegroundAppSnapshot CurrentSnapshot =>
        _lastSnapshot ?? new ForegroundAppSnapshot(string.Empty, string.Empty, false, true);

    public void Start(int intervalMs = 1500)
    {
        if (_pollTimer is not null) return;
        _pollTimer = new Timer(_ => PollForeground(), null, 500, Math.Max(750, intervalMs));
    }

    public ForegroundAppSnapshot ProbeNow()
    {
        IntPtr hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero)
            return new ForegroundAppSnapshot(string.Empty, string.Empty, false, true);

        GetWindowThreadProcessId(hwnd, out uint pid);

        // Night Lite's own windows are never fullscreen and must not keep a prior fullscreen/excluded app stuck active
        if (pid == (uint)_selfProcessId)
            return new ForegroundAppSnapshot(string.Empty, string.Empty, false, true);

        string className = ReadClassName(hwnd);
        string title = ReadWindowTitle(hwnd);
        string processName = ReadProcessExeName(pid);

        bool isDesktopOrShell = IsDesktopOrShellWindow(hwnd, className, processName);
        bool isFullscreen = !isDesktopOrShell && IsWindowFullscreen(hwnd);

        return new ForegroundAppSnapshot(processName, title, isFullscreen, isDesktopOrShell);
    }

    /// <summary>
    /// Lists currently open visible desktop applications so the user can add exclusions in one click.
    /// </summary>
    public List<RunningAppInfo> GetRunningDesktopApps()
    {
        var seen = new Dictionary<string, RunningAppInfo>(StringComparer.OrdinalIgnoreCase);

        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd)) return true;

            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == 0 || pid == (uint)_selfProcessId) return true;

            string title = ReadWindowTitle(hwnd);
            if (string.IsNullOrWhiteSpace(title)) return true;

            string className = ReadClassName(hwnd);
            string procName = ReadProcessExeName(pid);
            if (string.IsNullOrWhiteSpace(procName)) return true;
            if (IsDesktopOrShellWindow(hwnd, className, procName)) return true;

            if (!seen.ContainsKey(procName))
            {
                string shortTitle = title.Length > 42 ? title[..42] + "…" : title;
                seen[procName] = new RunningAppInfo(procName, shortTitle);
            }
            return true;
        }, IntPtr.Zero);

        return seen.Values.OrderBy(a => a.ProcessName, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private void PollForeground()
    {
        try
        {
            var snap = ProbeNow();
            bool changed = _lastSnapshot is null
                           || !string.Equals(_lastSnapshot.ProcessName, snap.ProcessName, StringComparison.OrdinalIgnoreCase)
                           || _lastSnapshot.IsFullscreen != snap.IsFullscreen
                           || _lastSnapshot.IsDesktopOrShell != snap.IsDesktopOrShell;

            if (changed)
            {
                _lastSnapshot = snap;
                ForegroundChanged?.Invoke(snap);
            }
        }
        catch
        {
            // Passive monitor must never crash the host app
        }
    }

    private static bool IsDesktopOrShellWindow(IntPtr hwnd, string className, string processName)
    {
        if (hwnd == GetDesktopWindow() || hwnd == GetShellWindow())
            return true;

        if (ShellWindowClasses.Contains(className))
            return true;

        // Explorer desktop/taskbar shells (still allow actual File Explorer folder windows with class CabinetWClass)
        if (string.Equals(processName, "explorer.exe", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(className, "CabinetWClass", StringComparison.OrdinalIgnoreCase))
            return true;

        if (string.Equals(processName, "SearchHost.exe", StringComparison.OrdinalIgnoreCase)
            || string.Equals(processName, "StartMenuExperienceHost.exe", StringComparison.OrdinalIgnoreCase)
            || string.Equals(processName, "ShellExperienceHost.exe", StringComparison.OrdinalIgnoreCase))
            return true;

        return false;
    }

    private static bool IsWindowFullscreen(IntPtr hwnd)
    {
        if (!IsWindowVisible(hwnd) || IsIconic(hwnd))
            return false;

        // Check Windows Shell's official D3D fullscreen / presentation mode signal
        if (SHQueryUserNotificationState(out var qstate) == 0 &&
            (qstate == QueryUserNotificationState.RunningD3DFullScreen ||
             qstate == QueryUserNotificationState.PresentationMode))
        {
            return true;
        }

        // Check borderless / standard fullscreen window bounds against its monitor's full rect
        IntPtr monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
        if (monitor == IntPtr.Zero) return false;

        var monitorInfo = new MonitorInfo { cbSize = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(monitor, ref monitorInfo)) return false;

        if (!GetWindowRect(hwnd, out var rect)) return false;

        // Require covering the full monitor (including taskbar area) within 2px tolerance
        const int tolerance = 2;
        bool coversFullMonitor =
            rect.Left <= monitorInfo.rcMonitor.Left + tolerance &&
            rect.Top <= monitorInfo.rcMonitor.Top + tolerance &&
            rect.Right >= monitorInfo.rcMonitor.Right - tolerance &&
            rect.Bottom >= monitorInfo.rcMonitor.Bottom - tolerance;

        if (!coversFullMonitor)
            return false;

        // Distinguish maximized normal windows (which leave taskbar visible unless auto-hidden)
        // by verifying the window doesn't have a standard caption/thickframe border OR covers beyond work area
        long style = GetWindowLongPtr(hwnd, GwlStyle).ToInt64();
        bool hasCaption = (style & WsCaption) == WsCaption;
        bool taskbarVisible = monitorInfo.rcWork.Bottom < monitorInfo.rcMonitor.Bottom
                              || monitorInfo.rcWork.Top > monitorInfo.rcMonitor.Top
                              || monitorInfo.rcWork.Left > monitorInfo.rcMonitor.Left
                              || monitorInfo.rcWork.Right < monitorInfo.rcMonitor.Right;

        // If the taskbar exists and the window covers the entire monitor including over the taskbar, it's fullscreen!
        if (taskbarVisible)
            return true;

        // If taskbar is auto-hidden, require borderless/no-caption so normal maximized windows aren't misclassified
        return !hasCaption;
    }

    private static string ReadProcessExeName(uint pid)
    {
        if (pid == 0) return string.Empty;

        IntPtr hProcess = OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (hProcess != IntPtr.Zero)
        {
            try
            {
                var sb = new StringBuilder(512);
                int len = sb.Capacity;
                if (QueryFullProcessImageName(hProcess, 0, sb, ref len) && len > 0)
                {
                    return Path.GetFileName(sb.ToString(0, len));
                }
            }
            finally
            {
                CloseHandle(hProcess);
            }
        }

        try
        {
            using var proc = Process.GetProcessById((int)pid);
            return proc.ProcessName + ".exe";
        }
        catch
        {
            return string.Empty;
        }
    }

    private static string ReadClassName(IntPtr hwnd)
    {
        var sb = new StringBuilder(256);
        int len = GetClassName(hwnd, sb, sb.Capacity);
        return len > 0 ? sb.ToString(0, len) : string.Empty;
    }

    private static string ReadWindowTitle(IntPtr hwnd)
    {
        var sb = new StringBuilder(256);
        int len = GetWindowText(hwnd, sb, sb.Capacity);
        return len > 0 ? sb.ToString(0, len) : string.Empty;
    }

    public void Dispose()
    {
        _pollTimer?.Dispose();
        _pollTimer = null;
    }

    // --- Win32 P/Invoke (read-only metadata queries only) ---
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint MonitorDefaultToNearest = 2;
    private const int GwlStyle = -16;
    private const long WsCaption = 0x00C00000L;

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    private enum QueryUserNotificationState
    {
        NotPresent = 1,
        Busy = 2,
        RunningD3DFullScreen = 3,
        PresentationMode = 4,
        AcceptsNotifications = 5,
        QuietTime = 6,
        App = 7
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int cbSize;
        public Rect rcMonitor;
        public Rect rcWork;
        public uint dwFlags;
    }

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern IntPtr GetDesktopWindow();
    [DllImport("user32.dll")] private static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, StringBuilder lpClassName, int nMaxCount);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hwnd, StringBuilder lpString, int nMaxCount);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out Rect lpRect);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MonitorInfo lpmi);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr")] private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int nIndex);

    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageName(IntPtr hProcess, int dwFlags, StringBuilder lpExeName, ref int lpdwSize);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("shell32.dll")] private static extern int SHQueryUserNotificationState(out QueryUserNotificationState pquns);
}
