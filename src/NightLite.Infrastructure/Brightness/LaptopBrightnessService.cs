using System.Management;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using NightLite.Core.Models;

namespace NightLite.Infrastructure.Brightness;

public sealed record LaptopBrightnessCapabilities(
    bool IsSupported,
    string PanelId,
    int? CurrentBrightness,
    bool IsHdrActive,
    bool IsBatterySaverActive,
    bool IsOnBattery,
    WindowsPowerMode PowerMode,
    string StatusMessage);

public sealed record PowerEnvironmentState(
    bool IsBatterySaverActive,
    bool IsOnBattery,
    WindowsPowerMode PowerMode);

/// <summary>
/// 100% native, zero-overlay internal laptop backlight controller using Windows WMI
/// (WmiMonitorBrightness / WmiMonitorBrightnessMethods / WmiMonitorBrightnessEvent).
/// Automatically reports IsSupported = false on desktop PCs with external monitors only.
/// </summary>
public sealed class LaptopBrightnessService : IDisposable
{
    private const string WmiScopePath = @"\\.\root\wmi";

    private readonly object _sync = new();
    private ManagementEventWatcher? _brightnessWatcher;
    private IntPtr _powerModeRegHandle;
    private EffectivePowerModeCallback? _powerModeCallback;
    private bool _isWatching;
    private bool _disposed;

    private DateTime _lastSelfWriteUtc = DateTime.MinValue;
    private int? _lastSelfWritePercent;
    private bool _lastWriteFailedInHdr;
    private string? _activeInstanceName;
    private byte[] _supportedLevels = Array.Empty<byte>();
    private bool _preferPowerApiFallback;
    public string ActiveControlMethod { get; private set; } = "Native WMI";

    public LaptopBrightnessCapabilities Capabilities { get; private set; } =
        new(false, "None", null, false, false, false, WindowsPowerMode.Balanced, "Probing internal display...");

    /// <summary>
    /// Fires when the user or Windows changes brightness externally (e.g., Fn keys, Quick Settings, Battery Saver).
    /// </summary>
    public event Action<int>? ExternalBrightnessChanged;

    /// <summary>
    /// Fires when display topology, HDR state, or panel availability changes.
    /// </summary>
    public event Action<LaptopBrightnessCapabilities>? CapabilitiesChanged;

    public LaptopBrightnessService()
    {
        RefreshCapabilities();
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        TryRegisterEffectivePowerModeWatcher();
    }

    public LaptopBrightnessCapabilities RefreshCapabilities()
    {
        var power = ReadPowerState();
        bool hdrActive = TryDetectInternalDisplayHdr();

        try
        {
            string? activeInstance = null;
            int? currentLevel = null;
            int levelCount = 0;
            byte[] supportedLevels = Array.Empty<byte>();

            using (var searcher = new ManagementObjectSearcher(WmiScopePath,
                "SELECT InstanceName, Active, CurrentBrightness, Levels, Level FROM WmiMonitorBrightness"))
            using (var results = searcher.Get())
            {
                foreach (ManagementObject obj in results)
                {
                    using (obj)
                    {
                        bool active = obj["Active"] is bool b && b;
                        if (!active) continue;

                        activeInstance = obj["InstanceName"]?.ToString();
                        currentLevel = obj["CurrentBrightness"] is not null
                            ? Convert.ToInt32(obj["CurrentBrightness"])
                            : null;
                        levelCount = obj["Levels"] is not null
                            ? Convert.ToInt32(obj["Levels"])
                            : 0;
                        if (obj["Level"] is byte[] rawLevels && rawLevels.Length > 0)
                        {
                            supportedLevels = rawLevels;
                        }
                        break;
                    }
                }
            }

            lock (_sync)
            {
                _activeInstanceName = activeInstance;
                _supportedLevels = supportedLevels;
            }

            bool hasMethods = false;
            if (!string.IsNullOrWhiteSpace(activeInstance))
            {
                using var methodSearcher = new ManagementObjectSearcher(WmiScopePath,
                    "SELECT InstanceName, Active FROM WmiMonitorBrightnessMethods");
                using var methodResults = methodSearcher.Get();
                foreach (ManagementObject mObj in methodResults)
                {
                    using (mObj)
                    {
                        bool active = mObj["Active"] is bool b && b;
                        string? name = mObj["InstanceName"]?.ToString();
                        if (active && string.Equals(name, activeInstance, StringComparison.OrdinalIgnoreCase))
                        {
                            hasMethods = true;
                            break;
                        }
                    }
                }
            }

            if (!string.IsNullOrWhiteSpace(activeInstance) && hasMethods && levelCount > 0 && currentLevel.HasValue)
            {
                string shortPanel = ExtractFriendlyPanelId(activeInstance);
                string hdrTag = hdrActive ? "HDR Active" : "SDR";
                string methodTag = _preferPowerApiFallback ? "Windows Power API fallback" : "Native WMI backlight";
                string status = _lastWriteFailedInHdr && hdrActive
                    ? $"Panel {shortPanel} ({hdrTag}) · Panel driver locked backlight in HDR"
                    : $"Internal panel {shortPanel} detected · {hdrTag} · {methodTag} ready";

                Capabilities = new LaptopBrightnessCapabilities(
                    IsSupported: true,
                    PanelId: shortPanel,
                    CurrentBrightness: BrightnessHelper.ClampManual(currentLevel.Value),
                    IsHdrActive: hdrActive,
                    IsBatterySaverActive: power.IsBatterySaverActive,
                    IsOnBattery: power.IsOnBattery,
                    PowerMode: power.PowerMode,
                    StatusMessage: status);
                return Capabilities;
            }
        }
        catch
        {
            // Desktop PCs without internal WMI backlight classes throw ManagementException ("Not supported")
        }

        Capabilities = new LaptopBrightnessCapabilities(
            IsSupported: false,
            PanelId: "None",
            CurrentBrightness: null,
            IsHdrActive: hdrActive,
            IsBatterySaverActive: power.IsBatterySaverActive,
            IsOnBattery: power.IsOnBattery,
            PowerMode: power.PowerMode,
            StatusMessage: "No built-in laptop display detected — unavailable on desktop monitors");
        return Capabilities;
    }

    public int? ReadCurrentBrightness()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(WmiScopePath,
                "SELECT Active, CurrentBrightness FROM WmiMonitorBrightness");
            using var results = searcher.Get();
            foreach (ManagementObject obj in results)
            {
                using (obj)
                {
                    if (obj["Active"] is bool b && b && obj["CurrentBrightness"] is not null)
                    {
                        return BrightnessHelper.ClampManual(Convert.ToInt32(obj["CurrentBrightness"]));
                    }
                }
            }
        }
        catch
        {
            // Panel temporarily unavailable (e.g. lid closed or Optimus MUX switch)
        }
        return null;
    }

    public bool TrySetBrightness(int percent, out string? failureReason)
    {
        failureReason = null;
        int clamped = BrightnessHelper.ClampManual(percent);
        byte targetByte = SnapToSupportedLevel(clamped);

        bool usePowerApiFirst;
        lock (_sync)
        {
            _lastSelfWritePercent = targetByte;
            _lastSelfWriteUtc = DateTime.UtcNow;
            usePowerApiFirst = _preferPowerApiFallback;
        }

        if (usePowerApiFirst)
        {
            if (TrySetBrightnessViaPowerApi(targetByte, out _))
            {
                _lastWriteFailedInHdr = false;
                ActiveControlMethod = "Windows Power API";
                return true;
            }
            // Fall through and retry WMI if Power API stopped working (e.g. after driver reset)
        }

        int? beforeLevel = ReadCurrentBrightness();
        string? wmiError = null;
        bool wmiInvoked = false;

        try
        {
            using var searcher = new ManagementObjectSearcher(WmiScopePath,
                "SELECT * FROM WmiMonitorBrightnessMethods");
            using var results = searcher.Get();

            foreach (ManagementObject obj in results)
            {
                using (obj)
                {
                    bool active = obj["Active"] is bool b && b;
                    if (!active) continue;

                    using var inParams = obj.GetMethodParameters("WmiSetBrightness");
                    inParams["Timeout"] = (uint)1;
                    inParams["Brightness"] = targetByte;
                    obj.InvokeMethod("WmiSetBrightness", inParams, null);
                    wmiInvoked = true;
                }
            }

            if (!wmiInvoked)
            {
                wmiError = "Internal laptop panel is currently inactive in WMI.";
            }
        }
        catch (Exception ex)
        {
            wmiError = $"{ex.GetType().Name}: {ex.Message}";
        }

        if (wmiInvoked)
        {
            // Verify whether WMI actually moved the panel when target differs noticeably from prior level.
            // Some ASUS OLED / MUX drivers return success from WmiSetBrightness as a silent no-op.
            bool looksLikeNoOp = false;
            if (beforeLevel.HasValue && Math.Abs(beforeLevel.Value - targetByte) >= 4)
            {
                Thread.Sleep(45);
                int? afterLevel = ReadCurrentBrightness();
                if (afterLevel.HasValue && Math.Abs(afterLevel.Value - beforeLevel.Value) <= 1)
                {
                    looksLikeNoOp = true;
                }
            }

            if (!looksLikeNoOp)
            {
                _lastWriteFailedInHdr = false;
                ActiveControlMethod = "Native WMI";
                return true;
            }

            // WMI silently ignored the write — try standard-user Windows Power Scheme brightness API
            if (TrySetBrightnessViaPowerApi(targetByte, out string? powerFallbackErr))
            {
                lock (_sync) { _preferPowerApiFallback = true; }
                _lastWriteFailedInHdr = false;
                ActiveControlMethod = "Windows Power API (WMI no-op fallback)";
                return true;
            }

            failureReason = $"WMI brightness write was ignored by the panel driver and Power API fallback failed ({powerFallbackErr}).";
            return false;
        }

        // WMI threw or had no active instance — try standard-user Windows Power Scheme brightness API
        if (TrySetBrightnessViaPowerApi(targetByte, out string? powerErr))
        {
            lock (_sync) { _preferPowerApiFallback = true; }
            _lastWriteFailedInHdr = false;
            ActiveControlMethod = "Windows Power API (fallback)";
            return true;
        }

        bool hdr = TryDetectInternalDisplayHdr();
        if (hdr)
        {
            _lastWriteFailedInHdr = true;
            failureReason = $"Display driver blocked brightness while HDR is active (WMI: {wmiError}; Power API: {powerErr}).";
        }
        else
        {
            failureReason = $"Could not set internal brightness (WMI: {wmiError}; Power API: {powerErr}).";
        }
        return false;
    }

    private byte SnapToSupportedLevel(int desiredPercent)
    {
        byte[] levels;
        lock (_sync)
        {
            levels = _supportedLevels;
        }

        if (levels.Length == 0)
            return (byte)Math.Clamp(desiredPercent, 0, 100);

        byte best = 0;
        bool found = false;
        int bestDiff = int.MaxValue;
        for (int i = 0; i < levels.Length; i++)
        {
            byte candidate = levels[i];
            if (candidate < BrightnessHelper.MinManualPercent)
                continue;
            int diff = Math.Abs(candidate - desiredPercent);
            if (diff < bestDiff)
            {
                best = candidate;
                bestDiff = diff;
                found = true;
            }
        }
        return found ? best : (byte)Math.Clamp(desiredPercent, BrightnessHelper.MinManualPercent, 100);
    }

    private static bool TrySetBrightnessViaPowerApi(int percent, out string? error)
    {
        error = null;
        IntPtr schemePtr = IntPtr.Zero;
        try
        {
            uint getErr = PowerGetActiveScheme(IntPtr.Zero, out schemePtr);
            if (getErr != 0 || schemePtr == IntPtr.Zero)
            {
                error = $"PowerGetActiveScheme={getErr}";
                return false;
            }

            var power = ReadPowerState();
            Guid subGroup = VideoSubgroupGuid;
            Guid setting = VideoBrightnessGuid;
            uint level = (uint)Math.Clamp(percent, BrightnessHelper.MinManualPercent, 100);

            uint writeErr = power.IsOnBattery
                ? PowerWriteDCValueIndex(IntPtr.Zero, schemePtr, ref subGroup, ref setting, level)
                : PowerWriteACValueIndex(IntPtr.Zero, schemePtr, ref subGroup, ref setting, level);
            if (writeErr != 0)
            {
                error = $"PowerWriteValueIndex={writeErr}";
                return false;
            }

            uint applyErr = PowerSetActiveScheme(IntPtr.Zero, schemePtr);
            if (applyErr != 0)
            {
                error = $"PowerSetActiveScheme={applyErr}";
                return false;
            }

            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
        finally
        {
            if (schemePtr != IntPtr.Zero)
            {
                LocalFree(schemePtr);
            }
        }
    }

    public void StartWatching()
    {
        lock (_sync)
        {
            if (_disposed || _isWatching || !Capabilities.IsSupported)
                return;

            try
            {
                var scope = new ManagementScope(WmiScopePath);
                scope.Connect();
                var query = new WqlEventQuery("SELECT * FROM WmiMonitorBrightnessEvent");
                _brightnessWatcher = new ManagementEventWatcher(scope, query);
                _brightnessWatcher.EventArrived += OnBrightnessEventArrived;
                _brightnessWatcher.Start();
                _isWatching = true;
            }
            catch
            {
                StopWatchingInternal();
            }
        }
    }

    public void StopWatching()
    {
        lock (_sync)
        {
            StopWatchingInternal();
        }
    }

    private void StopWatchingInternal()
    {
        _isWatching = false;
        if (_brightnessWatcher is not null)
        {
            try
            {
                _brightnessWatcher.EventArrived -= OnBrightnessEventArrived;
                _brightnessWatcher.Stop();
                _brightnessWatcher.Dispose();
            }
            catch
            {
                // Best-effort cleanup
            }
            finally
            {
                _brightnessWatcher = null;
            }
        }
    }

    private void OnBrightnessEventArrived(object sender, EventArrivedEventArgs e)
    {
        try
        {
            var raw = e.NewEvent?["Brightness"];
            if (raw is null) return;
            int level = BrightnessHelper.ClampManual(Convert.ToInt32(raw));

            lock (_sync)
            {
                double msSinceWrite = (DateTime.UtcNow - _lastSelfWriteUtc).TotalMilliseconds;
                if (msSinceWrite < 650 && _lastSelfWritePercent.HasValue && Math.Abs(_lastSelfWritePercent.Value - level) <= 1)
                {
                    return; // Echo from our own WmiSetBrightness call
                }
            }

            ExternalBrightnessChanged?.Invoke(level);
        }
        catch
        {
            // Ignore malformed WMI event payloads
        }
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        if (_disposed) return;
        _ = Task.Run(async () =>
        {
            // Brief settle delay for Optimus MUX switches or HDR mode transitions
            await Task.Delay(600);
            if (_disposed) return;
            var caps = RefreshCapabilities();
            CapabilitiesChanged?.Invoke(caps);
        });
    }

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (_disposed) return;
        _ = Task.Run(async () =>
        {
            // Brief settle delay so Windows applies its own AC/Battery brightness transition first
            await Task.Delay(750);
            if (_disposed) return;
            var caps = RefreshCapabilities();
            CapabilitiesChanged?.Invoke(caps);
        });
    }

    private void TryRegisterEffectivePowerModeWatcher()
    {
        try
        {
            _powerModeCallback = (_, _) =>
            {
                if (_disposed) return;
                _ = Task.Run(async () =>
                {
                    await Task.Delay(400);
                    if (_disposed) return;
                    var caps = RefreshCapabilities();
                    CapabilitiesChanged?.Invoke(caps);
                });
            };

            int hr = PowerRegisterForEffectivePowerModeNotifications(
                EffectivePowerModeV2,
                _powerModeCallback,
                IntPtr.Zero,
                out _powerModeRegHandle);
            if (hr != 0)
            {
                _powerModeRegHandle = IntPtr.Zero;
            }
        }
        catch
        {
            _powerModeRegHandle = IntPtr.Zero;
        }
    }

    public static PowerEnvironmentState ReadPowerState()
    {
        bool batterySaver = false;
        bool onBattery = false;
        try
        {
            if (GetSystemPowerStatus(out var status))
            {
                batterySaver = (status.SystemStatusFlag & 1) != 0;
                onBattery = status.ACLineStatus == 0;
            }
        }
        catch
        {
            // Safe fallback
        }

        return new PowerEnvironmentState(batterySaver, onBattery, ReadWindowsPowerMode());
    }

    private static WindowsPowerMode ReadWindowsPowerMode()
    {
        try
        {
            if (PowerGetEffectiveOverlayScheme(out Guid overlay) == 0)
            {
                if (overlay == BestPowerEfficiencyGuid)
                    return WindowsPowerMode.BestPowerEfficiency;
                if (overlay == BestPerformanceGuid)
                    return WindowsPowerMode.BestPerformance;
            }
        }
        catch
        {
            // Older OS or unsupported SKU falls back to Balanced
        }
        return WindowsPowerMode.Balanced;
    }

    public static string FormatPowerMode(WindowsPowerMode mode) => mode switch
    {
        WindowsPowerMode.BestPowerEfficiency => "Best Power Efficiency",
        WindowsPowerMode.BestPerformance => "Best Performance",
        _ => "Balanced"
    };

    private static string ExtractFriendlyPanelId(string instanceName)
    {
        // Typical format: "DISPLAY\BOE0C58\4&19f4dc16&0&UID8388688_0"
        var parts = instanceName.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 2 ? parts[1] : instanceName;
    }

    /// <summary>
    /// Pure read-only Win32 DisplayConfig query to detect if HDR (Advanced Color) is enabled
    /// on the internal laptop panel (or any active panel if none is tagged internal).
    /// Zero GPU hooks and zero admin privileges.
    /// </summary>
    private static bool TryDetectInternalDisplayHdr()
    {
        try
        {
            const uint QdcOnlyActivePaths = 0x00000002;
            int err = GetDisplayConfigBufferSizes(QdcOnlyActivePaths, out uint pathCount, out uint modeCount);
            if (err != 0 || pathCount == 0) return false;

            var paths = new DISPLAYCONFIG_PATH_INFO[pathCount];
            var modes = new DISPLAYCONFIG_MODE_INFO[modeCount];
            err = QueryDisplayConfig(QdcOnlyActivePaths, ref pathCount, paths, ref modeCount, modes, IntPtr.Zero);
            if (err != 0) return false;

            bool anyHdr = false;
            bool foundInternal = false;

            for (int i = 0; i < pathCount; i++)
            {
                var p = paths[i];
                bool isInternal = IsInternalOutputTechnology(p.targetInfo.outputTechnology);

                var colorInfo = new DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO
                {
                    header = new DISPLAYCONFIG_DEVICE_INFO_HEADER
                    {
                        type = DisplayConfigDeviceInfoGetAdvancedColorInfo,
                        size = (uint)Marshal.SizeOf<DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO>(),
                        adapterId = p.targetInfo.adapterId,
                        id = p.targetInfo.id
                    }
                };

                if (DisplayConfigGetDeviceInfo(ref colorInfo) == 0)
                {
                    // Bit 1 (0x2) = advancedColorEnabled (HDR active)
                    bool hdrEnabled = (colorInfo.value & 0x2) != 0;
                    if (isInternal)
                    {
                        foundInternal = true;
                        if (hdrEnabled) return true;
                    }
                    else if (hdrEnabled)
                    {
                        anyHdr = true;
                    }
                }
            }

            return !foundInternal && anyHdr;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsInternalOutputTechnology(uint tech)
    {
        const uint Lvds = 6;
        const uint DisplayPortEmbedded = 11;
        const uint UdiEmbedded = 13;
        const uint Internal = 0x80000000;
        return tech is Lvds or DisplayPortEmbedded or UdiEmbedded or Internal;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        if (_powerModeRegHandle != IntPtr.Zero)
        {
            try
            {
                PowerUnregisterFromEffectivePowerModeNotifications(_powerModeRegHandle);
            }
            catch
            {
                // Best-effort cleanup
            }
            _powerModeRegHandle = IntPtr.Zero;
        }
        StopWatching();
    }

    #region Read-Only Win32 Interop (Power & DisplayConfig HDR)

    private const uint EffectivePowerModeV2 = 2;
    private static readonly Guid BestPowerEfficiencyGuid = new("961cc777-2547-4f9d-8174-7d86181b8a7a");
    private static readonly Guid BestPerformanceGuid = new("ded574b5-45a0-4f42-8737-46345c09c238");
    private static readonly Guid VideoSubgroupGuid = new("7516b95f-f776-4464-8c53-06167f40cc99");
    private static readonly Guid VideoBrightnessGuid = new("aded5e82-b909-4619-9949-f5d71dac0bcb");

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void EffectivePowerModeCallback(int mode, IntPtr context);

    [DllImport("powrprof.dll", SetLastError = true)]
    private static extern uint PowerGetActiveScheme(IntPtr userRootPowerKey, out IntPtr activePolicyGuid);

    [DllImport("powrprof.dll", SetLastError = true)]
    private static extern uint PowerWriteACValueIndex(
        IntPtr rootPowerKey,
        IntPtr schemeGuid,
        ref Guid subGroupOfPowerSettingsGuid,
        ref Guid powerSettingGuid,
        uint acValueIndex);

    [DllImport("powrprof.dll", SetLastError = true)]
    private static extern uint PowerWriteDCValueIndex(
        IntPtr rootPowerKey,
        IntPtr schemeGuid,
        ref Guid subGroupOfPowerSettingsGuid,
        ref Guid powerSettingGuid,
        uint dcValueIndex);

    [DllImport("powrprof.dll", SetLastError = true)]
    private static extern uint PowerSetActiveScheme(IntPtr userRootPowerKey, IntPtr schemeGuid);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr hMem);

    [DllImport("powrprof.dll", SetLastError = true)]
    private static extern uint PowerGetEffectiveOverlayScheme(out Guid effectiveOverlayGuid);

    [DllImport("powrprof.dll", SetLastError = true)]
    private static extern int PowerRegisterForEffectivePowerModeNotifications(
        uint version,
        EffectivePowerModeCallback callback,
        IntPtr context,
        out IntPtr registrationHandle);

    [DllImport("powrprof.dll", SetLastError = true)]
    private static extern int PowerUnregisterFromEffectivePowerModeNotifications(IntPtr registrationHandle);

    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEM_POWER_STATUS
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS lpSystemPowerStatus);

    private const uint DisplayConfigDeviceInfoGetAdvancedColorInfo = 9;

    [StructLayout(LayoutKind.Sequential)]
    private struct LUID
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_RATIONAL
    {
        public uint Numerator;
        public uint Denominator;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_PATH_SOURCE_INFO
    {
        public LUID adapterId;
        public uint id;
        public uint modeInfoIdx;
        public uint statusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_PATH_TARGET_INFO
    {
        public LUID adapterId;
        public uint id;
        public uint modeInfoIdx;
        public uint outputTechnology;
        public uint rotation;
        public uint scaling;
        public DISPLAYCONFIG_RATIONAL refreshRate;
        public uint scanLineOrdering;
        [MarshalAs(UnmanagedType.Bool)]
        public bool targetAvailable;
        public uint statusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_PATH_INFO
    {
        public DISPLAYCONFIG_PATH_SOURCE_INFO sourceInfo;
        public DISPLAYCONFIG_PATH_TARGET_INFO targetInfo;
        public uint flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_MODE_INFO
    {
        public uint infoType;
        public uint id;
        public LUID adapterId;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 48)]
        public byte[] modeInfoData;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_DEVICE_INFO_HEADER
    {
        public uint type;
        public uint size;
        public LUID adapterId;
        public uint id;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        public uint value;
        public uint colorEncoding;
        public uint bitsPerColorChannel;
    }

    [DllImport("user32.dll")]
    private static extern int GetDisplayConfigBufferSizes(
        uint flags,
        out uint numPathArrayElements,
        out uint numModeInfoArrayElements);

    [DllImport("user32.dll")]
    private static extern int QueryDisplayConfig(
        uint flags,
        ref uint numPathArrayElements,
        [Out] DISPLAYCONFIG_PATH_INFO[] pathArray,
        ref uint numModeInfoArrayElements,
        [Out] DISPLAYCONFIG_MODE_INFO[] modeInfoArray,
        IntPtr currentTopologyId);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO requestPacket);

    #endregion
}
