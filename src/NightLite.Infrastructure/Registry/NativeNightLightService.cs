using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using NightLite.Core.Codec;
using NightLite.Core.Models;

namespace NightLite.Infrastructure.Registry;

public sealed record ActivityLogEntry(DateTime Timestamp, string Category, string Message);

public sealed record NativeNightLightSnapshot(
    bool IsSupported,
    bool IsEnabled,
    int Kelvin,
    bool WindowsScheduleEnabled,
    string? ErrorMessage = null);

public sealed class RegistryBackupRecord
{
    public DateTime CapturedUtc { get; set; }
    public string OsVersion { get; set; } = string.Empty;
    public string StateBase64 { get; set; } = string.Empty;
    public string SettingsBase64 { get; set; } = string.Empty;
}

/// <summary>
/// Strictly HKCU-only, zero-GPU-API controller for Windows 10/11 native Night Light.
/// Automatically snapshots original registry bytes before modifying anything and supports
/// Dry-Run mode, validation guardrails, 1-click restore, and passive 2-way Windows sync.
/// </summary>
public sealed class NativeNightLightService : IDisposable
{
    private const string CloudStoreBase =
        @"Software\Microsoft\Windows\CurrentVersion\CloudStore\Store\DefaultAccount\Current";

    private const string CloudStoreCloudBase =
        @"Software\Microsoft\Windows\CurrentVersion\CloudStore\Store\DefaultAccount\Cloud";

    private const string StateSubKey =
        CloudStoreBase + @"\default$windows.data.bluelightreduction.bluelightreductionstate\windows.data.bluelightreduction.bluelightreductionstate";

    private const string SettingsSubKey =
        CloudStoreBase + @"\default$windows.data.bluelightreduction.settings\windows.data.bluelightreduction.settings";

    private const string CloudStateSubKey =
        CloudStoreCloudBase + @"\default$windows.data.bluelightreduction.bluelightreductionstate\windows.data.bluelightreduction.bluelightreductionstate";

    private const string CloudSettingsSubKey =
        CloudStoreCloudBase + @"\default$windows.data.bluelightreduction.settings\windows.data.bluelightreduction.settings";

    private readonly string _backupFilePath;
    private readonly object _syncLock = new();
    private readonly List<ActivityLogEntry> _logs = new();
    private DateTime _lastSelfWriteUtc = DateTime.MinValue;

    private CancellationTokenSource? _watchCts;
    private Thread? _watchThread;

    // In-memory state used only when DryRunMode == true
    private bool _dryRunEnabled;
    private int _dryRunKelvin = ColorTemperature.DefaultWarmKelvin;

    public bool DryRunMode { get; set; }
    public bool HasOriginalBackup => File.Exists(_backupFilePath);

    public event Action<NativeNightLightSnapshot>? ExternalStateChanged;
    public event Action<ActivityLogEntry>? LogAdded;

    public NativeNightLightService(string? appDataDir = null)
    {
        string baseDir = appDataDir ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "NightLite");

        string backupDir = Path.Combine(baseDir, "backups");
        Directory.CreateDirectory(backupDir);
        _backupFilePath = Path.Combine(backupDir, "original-nightlight-backup.json");
    }

    public IReadOnlyList<ActivityLogEntry> GetRecentLogs()
    {
        lock (_syncLock)
        {
            return _logs.ToList();
        }
    }

    public DateTime? GetBackupTimestampLocal()
    {
        if (!File.Exists(_backupFilePath)) return null;
        try
        {
            var rec = JsonSerializer.Deserialize<RegistryBackupRecord>(File.ReadAllText(_backupFilePath));
            return rec?.CapturedUtc.ToLocalTime();
        }
        catch
        {
            return null;
        }
    }

    public NativeNightLightSnapshot ReadCurrent()
    {
        if (DryRunMode)
        {
            return new NativeNightLightSnapshot(true, _dryRunEnabled, _dryRunKelvin, false);
        }

        try
        {
            byte[]? stateBytes = ReadBinaryValue(StateSubKey);
            byte[]? settingsBytes = ReadBinaryValue(SettingsSubKey);

            var stateInfo = CloudStoreCodec.ParseState(stateBytes);
            var settingsInfo = CloudStoreCodec.ParseSettings(settingsBytes);

            if (!stateInfo.IsValid || !settingsInfo.IsValid)
            {
                string err = stateInfo.Error ?? settingsInfo.Error ?? "Unrecognized CloudStore layout.";
                Log("Safety", $"Read warning: {err}");
                return new NativeNightLightSnapshot(false, false, ColorTemperature.DefaultWarmKelvin, false, err);
            }

            EnsureInitialBackup(stateBytes!, settingsBytes!);
            _dryRunEnabled = stateInfo.IsEnabled;
            _dryRunKelvin = settingsInfo.Kelvin;

            return new NativeNightLightSnapshot(
                true,
                stateInfo.IsEnabled,
                settingsInfo.Kelvin,
                settingsInfo.WindowsScheduleEnabled);
        }
        catch (Exception ex)
        {
            Log("Error", $"Failed to read Night Light registry keys: {ex.Message}");
            return new NativeNightLightSnapshot(false, false, ColorTemperature.DefaultWarmKelvin, false, ex.Message);
        }
    }

    /// <summary>
    /// Pushes a lightweight live color temperature preview (Bond field 70: C2-46-01) while the user
    /// actively drags the warmth slider, matching Windows Settings' real-time slider behavior.
    /// Call <see cref="ApplyState"/> when the drag ends to commit and clear the preview flag.
    /// </summary>
    public void ApplyLivePreview(int kelvin, bool? disableWindowsSchedule = null)
    {
        if (DryRunMode) return;

        int clampedKelvin = ColorTemperature.ClampKelvin(kelvin);

        lock (_syncLock)
        {
            try
            {
                byte[]? settingsBytes = ReadBinaryValue(SettingsSubKey);
                var settingsInfo = CloudStoreCodec.ParseSettings(settingsBytes);
                if (!settingsInfo.IsValid) return;

                if (CloudStoreCodec.HasPreviewFlag(settingsBytes) &&
                    Math.Abs(settingsInfo.Kelvin - clampedKelvin) < 15)
                {
                    return;
                }

                byte[] previewSettings = CloudStoreCodec.SetTemperature(
                    settingsBytes!,
                    clampedKelvin,
                    disableWindowsSchedule: disableWindowsSchedule,
                    preview: true);

                _lastSelfWriteUtc = DateTime.UtcNow;
                WriteBinaryValue(SettingsSubKey, previewSettings);
                var previewParsed = CloudStoreCodec.ParseSettings(previewSettings);
                TryWriteCloudTimestampIfPresent(CloudSettingsSubKey, previewParsed.TimestampUnixSeconds);
            }
            catch
            {
                // Best-effort live preview during drag; final state is committed on release
            }
        }
    }

    public bool ApplyState(bool enabled, int? kelvin = null, bool? disableWindowsSchedule = null, string reason = "Manual")
    {
        int? clampedKelvin = kelvin.HasValue ? ColorTemperature.ClampKelvin(kelvin.Value) : null;

        if (DryRunMode)
        {
            bool changed = _dryRunEnabled != enabled || (clampedKelvin.HasValue && _dryRunKelvin != clampedKelvin.Value);
            _dryRunEnabled = enabled;
            if (clampedKelvin.HasValue) _dryRunKelvin = clampedKelvin.Value;
            if (changed)
            {
                Log("DryRun", $"[{reason}] Simulated -> {(enabled ? "ON" : "OFF")} @ {_dryRunKelvin}K (registry untouched)");
            }
            return true;
        }

        lock (_syncLock)
        {
            try
            {
                byte[]? stateBytes = ReadBinaryValue(StateSubKey);
                byte[]? settingsBytes = ReadBinaryValue(SettingsSubKey);

                var stateInfo = CloudStoreCodec.ParseState(stateBytes);
                var settingsInfo = CloudStoreCodec.ParseSettings(settingsBytes);

                if (!stateInfo.IsValid || !settingsInfo.IsValid)
                {
                    Log("Safety", $"Write aborted (safety check failed): {stateInfo.Error ?? settingsInfo.Error}");
                    return false;
                }

                EnsureInitialBackup(stateBytes!, settingsBytes!);

                bool wroteAnything = false;
                bool hadPreview = CloudStoreCodec.HasPreviewFlag(settingsBytes);
                bool kelvinChanged = clampedKelvin.HasValue && Math.Abs(settingsInfo.Kelvin - clampedKelvin.Value) >= 15;
                bool needsSettingsUpdate = clampedKelvin.HasValue &&
                    (kelvinChanged ||
                     (disableWindowsSchedule == true && settingsInfo.WindowsScheduleEnabled) ||
                     hadPreview);

                // If we were live-previewing from an OFF state and are now turning ON, flip state = ON
                // BEFORE clearing the preview flag so there is zero dip toward daylight on release.
                bool stateUpdatedEarly = false;
                if (hadPreview && enabled && !stateInfo.IsEnabled)
                {
                    _lastSelfWriteUtc = DateTime.UtcNow;
                    byte[] nextState = CloudStoreCodec.SetEnabled(stateBytes!, true);
                    WriteBinaryValue(StateSubKey, nextState);
                    var nextStateParsed = CloudStoreCodec.ParseState(nextState);
                    TryWriteCloudTimestampIfPresent(CloudStateSubKey, nextStateParsed.TimestampUnixSeconds);
                    stateUpdatedEarly = true;
                    wroteAnything = true;
                }

                bool needsPreviewPulse = needsSettingsUpdate && enabled && (stateInfo.IsEnabled || stateUpdatedEarly) && (!hadPreview || kelvinChanged);

                if (needsPreviewPulse)
                {
                    // Native Windows 11 Build 26300 zero-flash slider mechanism:
                    // Write settings with Bond field 70 (C2-46-01, Preview = true) so Windows immediately
                    // applies the new Kelvin without ever turning bluelightreductionstate OFF, then commit
                    // with Preview cleared (58B) so preview mode can never get stuck.
                    _lastSelfWriteUtc = DateTime.UtcNow;
                    byte[] previewSettings = CloudStoreCodec.SetTemperature(
                        settingsBytes!,
                        clampedKelvin!.Value,
                        disableWindowsSchedule: disableWindowsSchedule,
                        preview: true);
                    WriteBinaryValue(SettingsSubKey, previewSettings);
                    var previewParsed = CloudStoreCodec.ParseSettings(previewSettings);
                    TryWriteCloudTimestampIfPresent(CloudSettingsSubKey, previewParsed.TimestampUnixSeconds);

                    // Hold preview pulse long enough for hybrid GPU / Thunderbolt + internal eDP panels to latch together
                    Thread.Sleep(140);

                    _lastSelfWriteUtc = DateTime.UtcNow;
                    byte[] commitSettings = CloudStoreCodec.SetTemperature(
                        previewSettings,
                        clampedKelvin.Value,
                        disableWindowsSchedule: disableWindowsSchedule,
                        preview: false);
                    WriteBinaryValue(SettingsSubKey, commitSettings);
                    var commitParsed = CloudStoreCodec.ParseSettings(commitSettings);
                    TryWriteCloudTimestampIfPresent(CloudSettingsSubKey, commitParsed.TimestampUnixSeconds);
                    wroteAnything = true;
                }
                else if (needsSettingsUpdate)
                {
                    byte[] nextSettings = CloudStoreCodec.SetTemperature(
                        settingsBytes!,
                        clampedKelvin!.Value,
                        disableWindowsSchedule: disableWindowsSchedule,
                        preview: false);

                    _lastSelfWriteUtc = DateTime.UtcNow;
                    WriteBinaryValue(SettingsSubKey, nextSettings);
                    var nextSettingsParsed = CloudStoreCodec.ParseSettings(nextSettings);
                    TryWriteCloudTimestampIfPresent(CloudSettingsSubKey, nextSettingsParsed.TimestampUnixSeconds);
                    wroteAnything = true;
                }
                else if (!enabled && hadPreview)
                {
                    // Ensure any stray preview flag is cleared when turning Night Light OFF
                    byte[] clearedSettings = CloudStoreCodec.SetTemperature(
                        settingsBytes!,
                        settingsInfo.Kelvin,
                        disableWindowsSchedule: disableWindowsSchedule,
                        preview: false);
                    _lastSelfWriteUtc = DateTime.UtcNow;
                    WriteBinaryValue(SettingsSubKey, clearedSettings);
                    var clearedParsed = CloudStoreCodec.ParseSettings(clearedSettings);
                    TryWriteCloudTimestampIfPresent(CloudSettingsSubKey, clearedParsed.TimestampUnixSeconds);
                    wroteAnything = true;
                }

                if (!stateUpdatedEarly && stateInfo.IsEnabled != enabled)
                {
                    _lastSelfWriteUtc = DateTime.UtcNow;
                    byte[] nextState = CloudStoreCodec.SetEnabled(stateBytes!, enabled);
                    WriteBinaryValue(StateSubKey, nextState);
                    var nextStateParsed = CloudStoreCodec.ParseState(nextState);
                    TryWriteCloudTimestampIfPresent(CloudStateSubKey, nextStateParsed.TimestampUnixSeconds);
                    wroteAnything = true;
                }

                if (wroteAnything)
                {
                    _lastSelfWriteUtc = DateTime.UtcNow;
                    int displayK = clampedKelvin ?? settingsInfo.Kelvin;
                    Log("Sync", $"[{reason}] Applied -> {(enabled ? "ON" : "OFF")} @ {displayK}K");
                }

                return true;
            }
            catch (Exception ex)
            {
                Log("Error", $"Safe write failed ({reason}): {ex.Message}");
                return false;
            }
        }
    }

    public bool RestoreOriginalBackup()
    {
        if (!File.Exists(_backupFilePath))
        {
            Log("Safety", "No original backup file found to restore.");
            return false;
        }

        if (DryRunMode)
        {
            Log("DryRun", "Restore skipped because Dry-Run Mode is active.");
            return false;
        }

        lock (_syncLock)
        {
            try
            {
                var record = JsonSerializer.Deserialize<RegistryBackupRecord>(File.ReadAllText(_backupFilePath));
                if (record is null || string.IsNullOrEmpty(record.StateBase64) || string.IsNullOrEmpty(record.SettingsBase64))
                    return false;

                byte[] stateBytes = Convert.FromBase64String(record.StateBase64);
                byte[] settingsBytes = Convert.FromBase64String(record.SettingsBase64);

                // Bump timestamps slightly when restoring so Windows Shell reloads the restored state immediately
                var parsedState = CloudStoreCodec.ParseState(stateBytes);
                var parsedSettings = CloudStoreCodec.ParseSettings(settingsBytes);

                if (!parsedState.IsValid || !parsedSettings.IsValid)
                    return false;

                byte[] freshState = CloudStoreCodec.SetEnabled(stateBytes, parsedState.IsEnabled);
                byte[] freshSettings = CloudStoreCodec.SetTemperature(
                    settingsBytes,
                    parsedSettings.Kelvin,
                    disableWindowsSchedule: !parsedSettings.WindowsScheduleEnabled);

                WriteBinaryValue(SettingsSubKey, freshSettings);
                TryWriteCloudTimestampIfPresent(CloudSettingsSubKey, CloudStoreCodec.ParseSettings(freshSettings).TimestampUnixSeconds);
                WriteBinaryValue(StateSubKey, freshState);
                TryWriteCloudTimestampIfPresent(CloudStateSubKey, CloudStoreCodec.ParseState(freshState).TimestampUnixSeconds);
                _lastSelfWriteUtc = DateTime.UtcNow;

                Log("Safety", $"Restored original Windows Night Light state ({(parsedState.IsEnabled ? "ON" : "OFF")} @ {parsedSettings.Kelvin}K).");
                return true;
            }
            catch (Exception ex)
            {
                Log("Error", $"Failed to restore backup: {ex.Message}");
                return false;
            }
        }
    }

    public void StartWatching()
    {
        if (_watchThread is not null) return;

        _watchCts = new CancellationTokenSource();
        var token = _watchCts.Token;

        _watchThread = new Thread(() => WatchLoop(token))
        {
            IsBackground = true,
            Name = "NightLite.RegistryWatcher"
        };
        _watchThread.Start();
    }

    private void WatchLoop(CancellationToken token)
    {
        using var changeEvent = new AutoResetEvent(false);

        while (!token.IsCancellationRequested)
        {
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(CloudStoreBase, writable: false);
                if (key is null)
                {
                    Thread.Sleep(5000);
                    continue;
                }

                SafeRegistryHandle handle = key.Handle;
                int result = RegNotifyChangeKeyValue(
                    handle,
                    bWatchSubtree: true,
                    dwNotifyFilter: RegNotifyChangeLastSet,
                    hEvent: changeEvent.SafeWaitHandle.DangerousGetHandle(),
                    fAsynchronous: true);

                if (result != 0)
                {
                    Thread.Sleep(5000);
                    continue;
                }

                int signaled = WaitHandle.WaitAny(new[] { changeEvent, token.WaitHandle });
                if (signaled == 1 || token.IsCancellationRequested)
                    break;

                // Small coalesce delay so paired state+settings writes settle
                Thread.Sleep(150);

                if (DryRunMode) continue;
                if ((DateTime.UtcNow - _lastSelfWriteUtc).TotalMilliseconds < 600) continue;

                var snap = ReadCurrent();
                if (snap.IsSupported)
                {
                    Log("Windows", $"External sync detected -> {(snap.IsEnabled ? "ON" : "OFF")} @ {snap.Kelvin}K");
                    ExternalStateChanged?.Invoke(snap);
                }
            }
            catch
            {
                if (!token.IsCancellationRequested)
                    Thread.Sleep(3000);
            }
        }
    }

    private void EnsureInitialBackup(byte[] stateBytes, byte[] settingsBytes)
    {
        if (File.Exists(_backupFilePath)) return;

        try
        {
            var record = new RegistryBackupRecord
            {
                CapturedUtc = DateTime.UtcNow,
                OsVersion = Environment.OSVersion.VersionString,
                StateBase64 = Convert.ToBase64String(stateBytes),
                SettingsBase64 = Convert.ToBase64String(settingsBytes)
            };

            string json = JsonSerializer.Serialize(record, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(_backupFilePath, json);
            Log("Safety", "Created automatic first-run backup of original Windows Night Light registry state.");
        }
        catch (Exception ex)
        {
            Log("Warning", $"Could not save initial backup: {ex.Message}");
        }
    }

    private static byte[]? ReadBinaryValue(string subKeyPath)
    {
        using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(subKeyPath, writable: false);
        return key?.GetValue("Data") as byte[];
    }

    private static void TryWriteCloudTimestampIfPresent(string subKeyPath, long timestampUnixSeconds)
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(subKeyPath, writable: true);
            if (key is null) return;
            byte[] cloudBlob = CloudStoreCodec.BuildCloudTimestampBlob(timestampUnixSeconds);
            key.SetValue("Data", cloudBlob, RegistryValueKind.Binary);
        }
        catch
        {
            // Cloud mirror key is optional on local-only accounts
        }
    }

    private static void WriteBinaryValue(string subKeyPath, byte[] data)
    {
        using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(subKeyPath, writable: true)
                        ?? throw new InvalidOperationException($"Registry key not writable: HKCU\\{subKeyPath}");
        key.SetValue("Data", data, RegistryValueKind.Binary);
    }

    public void LogExternal(string category, string message) => Log(category, message);

    private void Log(string category, string message)
    {
        var entry = new ActivityLogEntry(DateTime.Now, category, message);
        lock (_syncLock)
        {
            _logs.Insert(0, entry);
            if (_logs.Count > 100)
                _logs.RemoveAt(_logs.Count - 1);
        }
        LogAdded?.Invoke(entry);
    }

    public void Dispose()
    {
        _watchCts?.Cancel();
        _watchCts?.Dispose();
    }

    private const uint RegNotifyChangeLastSet = 0x00000004;

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern int RegNotifyChangeKeyValue(
        SafeRegistryHandle hKey,
        [MarshalAs(UnmanagedType.Bool)] bool bWatchSubtree,
        uint dwNotifyFilter,
        IntPtr hEvent,
        [MarshalAs(UnmanagedType.Bool)] bool fAsynchronous);
}
