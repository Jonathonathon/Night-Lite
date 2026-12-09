using System.Text.Json.Serialization;

namespace NightLite.Core.Models;

public sealed class ScheduleStop
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Label { get; set; } = "Transition";
    /// <summary>
    /// Minutes since midnight (0..1439). Stored as int for clean JSON serialization and binding.
    /// </summary>
    public int MinuteOfDay { get; set; } = 21 * 60;
    public bool Enabled { get; set; } = true;
    public int Kelvin { get; set; } = 3200;
    /// <summary>
    /// Smooth ramp duration in minutes leading into this stop (0 = immediate).
    /// </summary>
    public int TransitionMinutes { get; set; } = 20;
    /// <summary>
    /// Optional ID of a saved WarmthPreset applied to this stop (null = Custom).
    /// </summary>
    public string? PresetId { get; set; }
    /// <summary>
    /// Optional internal laptop brightness target (0..100). Null leaves display brightness unchanged.
    /// </summary>
    public int? BrightnessPercent { get; set; }

    public TimeSpan TimeOfDay => TimeSpan.FromMinutes(Math.Clamp(MinuteOfDay, 0, 1439));
}

public sealed class DaySchedule
{
    public DayOfWeek Day { get; set; }
    public bool UseSchedule { get; set; } = true;
    public List<ScheduleStop> Stops { get; set; } = new();
}

public sealed class ScheduleProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = "Standard Week";
    public string Description { get; set; } = "Balanced weekday wind-down with relaxed weekends.";
    public string AccentHex { get; set; } = "#FF9E44";
    public List<DaySchedule> Days { get; set; } = new();

    public DaySchedule GetDay(DayOfWeek day)
    {
        var found = Days.FirstOrDefault(d => d.Day == day);
        if (found is not null) return found;
        var created = new DaySchedule { Day = day, UseSchedule = true };
        Days.Add(created);
        return created;
    }

    public ScheduleProfile Clone(string newName)
    {
        return new ScheduleProfile
        {
            Id = Guid.NewGuid().ToString("N")[..8],
            Name = newName,
            Description = Description,
            AccentHex = AccentHex,
            Days = Days.Select(d => new DaySchedule
            {
                Day = d.Day,
                UseSchedule = d.UseSchedule,
                Stops = d.Stops.Select(s => new ScheduleStop
                {
                    Id = Guid.NewGuid().ToString("N")[..8],
                    Label = s.Label,
                    MinuteOfDay = s.MinuteOfDay,
                    Enabled = s.Enabled,
                    Kelvin = s.Kelvin,
                    TransitionMinutes = s.TransitionMinutes,
                    PresetId = s.PresetId,
                    BrightnessPercent = s.BrightnessPercent
                }).ToList()
            }).ToList()
        };
    }
}

/// <summary>
/// Assigns a saved ScheduleProfile to a specific calendar date or inclusive date range.
/// </summary>
public sealed class DateProfileRule
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Label { get; set; } = "Special Schedule";
    public string ProfileId { get; set; } = string.Empty;
    public string StartDateIso { get; set; } = DateOnly.FromDateTime(DateTime.Today).ToString("yyyy-MM-dd");
    public string EndDateIso { get; set; } = DateOnly.FromDateTime(DateTime.Today).ToString("yyyy-MM-dd");
    public bool Enabled { get; set; } = true;

    public bool TryGetRange(out DateOnly start, out DateOnly end)
    {
        bool ok1 = DateOnly.TryParse(StartDateIso, out start);
        bool ok2 = DateOnly.TryParse(EndDateIso, out end);
        if (ok1 && ok2 && end < start)
            (start, end) = (end, start);
        return ok1 && ok2;
    }

    public bool AppliesTo(DateOnly date)
    {
        if (!Enabled || !TryGetRange(out var start, out var end))
            return false;
        return date >= start && date <= end;
    }

    public int SpanDays => TryGetRange(out var s, out var e) ? (e.DayNumber - s.DayNumber) + 1 : int.MaxValue;
}

public sealed class WarmthPreset
{
    private static readonly HashSet<string> BuiltInIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "p-day", "p-focus", "p-evening", "p-cinema", "p-asleep"
    };

    private static readonly HashSet<string> RetiredBuiltInIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "p-sleep"
    };

    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = "Warm Focus";
    public string Subtitle { get; set; } = "Comfortable evening work";
    public bool Enabled { get; set; } = true;
    public int Kelvin { get; set; } = 3400;
    /// <summary>
    /// Optional internal laptop brightness target (0..100). Ignored if laptop brightness control is disabled.
    /// </summary>
    public int? BrightnessPercent { get; set; }
    /// <summary>
    /// Built-in presets cannot be deleted from the UI; only user-created custom presets can be removed.
    /// </summary>
    public bool IsBuiltIn { get; set; }

    [JsonIgnore]
    public bool CanDelete => !IsBuiltIn && !IsBuiltInPresetId(Id);

    public static bool IsBuiltInPresetId(string? id) =>
        !string.IsNullOrWhiteSpace(id) && BuiltInIds.Contains(id);

    public static bool IsRetiredBuiltInPresetId(string? id) =>
        !string.IsNullOrWhiteSpace(id) && RetiredBuiltInIds.Contains(id);
}

public enum PauseMode
{
    None,
    Timed,
    UntilNextTransition,
    UntilTomorrow
}

public sealed class PauseState
{
    public PauseMode Mode { get; set; } = PauseMode.None;
    public DateTimeOffset? PauseUntil { get; set; }
    public string Label { get; set; } = string.Empty;

    public bool IsActiveAt(DateTimeOffset now) =>
        Mode != PauseMode.None && PauseUntil.HasValue && PauseUntil.Value > now;
}

public sealed class ExcludedAppRule
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string ProcessName { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public bool Enabled { get; set; } = true;

    public static string NormalizeProcessName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return string.Empty;
        string trimmed = Path.GetFileName(name.Trim());
        if (trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            trimmed = trimmed[..^4];
        return trimmed.ToLowerInvariant();
    }

    public bool MatchesProcess(string? foregroundProcessName)
    {
        if (!Enabled) return false;
        string target = NormalizeProcessName(ProcessName);
        string current = NormalizeProcessName(foregroundProcessName);
        return !string.IsNullOrEmpty(target) && target == current;
    }
}

public sealed class ConditionalPauseSettings
{
    public const uint DefaultPauseHotkeyModifiers = 0x0001; // MOD_ALT
    public const uint DefaultPauseHotkeyVirtualKey = 0x23;  // VK_END

    public bool SuppressOnFullscreen { get; set; } = false;
    public bool SuppressOnExcludedApps { get; set; } = true;
    public bool SmoothFadeTransitions { get; set; } = true;
    public int FadeDurationSeconds { get; set; } = 3;
    public bool PauseHotkeyEnabled { get; set; } = false;
    public string PauseHotkeyDuration { get; set; } = "60m";
    public uint PauseHotkeyModifiers { get; set; } = DefaultPauseHotkeyModifiers;
    public uint PauseHotkeyVirtualKey { get; set; } = DefaultPauseHotkeyVirtualKey;
    public List<ExcludedAppRule> ExcludedApps { get; set; } = new();
}

public enum WindowsPowerMode
{
    BestPowerEfficiency,
    Balanced,
    BestPerformance
}

public sealed class BrightnessSettings
{
    /// <summary>
    /// Master opt-in switch for internal laptop display brightness control.
    /// Automatically unavailable on desktops without an OS-managed internal backlight.
    /// </summary>
    public bool Enabled { get; set; } = false;

    /// <summary>
    /// When Windows Battery Saver is active, schedules will not brighten the display above its current level.
    /// </summary>
    public bool RespectBatterySaver { get; set; } = true;

    /// <summary>
    /// Safety floor (20..50%) preventing relative schedules/moods from dropping total brightness below 20%.
    /// </summary>
    public int MinimumScheduleBrightness { get; set; } = 20;

    /// <summary>
    /// Baseline display brightness (20..100%) used as 100% reference when plugged into AC power.
    /// </summary>
    public int PluggedInBaselinePercent { get; set; } = 80;

    /// <summary>
    /// Baseline display brightness (20..100%) used as 100% reference when running on battery.
    /// </summary>
    public int OnBatteryBaselinePercent { get; set; } = 50;

    /// <summary>
    /// Baseline display brightness (20..100%) used as 100% reference when Windows Energy Saver is active.
    /// </summary>
    public int EnergySaverBaselinePercent { get; set; } = 35;

    public int GetBaselineForPower(bool isOnBattery, bool isBatterySaverActive)
    {
        if (isBatterySaverActive)
            return BrightnessHelper.ClampBaseline(EnergySaverBaselinePercent);
        return BrightnessHelper.ClampBaseline(isOnBattery ? OnBatteryBaselinePercent : PluggedInBaselinePercent);
    }
}

public static class BrightnessHelper
{
    public const int MinManualPercent = 15;
    public const int MaxManualPercent = 100;
    public const int MinSafetyFloorPercent = 20;
    public const int MaxSafetyFloorPercent = 50;
    public const int MinRelativeScalePercent = 20;
    public const int MaxRelativeScalePercent = 100;

    public static int ClampManual(int percent) =>
        Math.Clamp(percent, MinManualPercent, MaxManualPercent);

    public static int ClampBaseline(int percent) =>
        Math.Clamp(percent, MinSafetyFloorPercent, MaxManualPercent);

    public static int ClampFloor(int floorPercent) =>
        Math.Clamp(floorPercent, MinSafetyFloorPercent, MaxSafetyFloorPercent);

    public static int ClampSchedule(int percent, int floorPercent = MinSafetyFloorPercent) =>
        Math.Clamp(percent, ClampFloor(floorPercent), MaxManualPercent);

    public static int ClampRelativeScale(int scalePercent) =>
        Math.Clamp(scalePercent, MinRelativeScalePercent, MaxRelativeScalePercent);

    /// <summary>
    /// Converts a relative brightness scale (20..100%) into an absolute hardware brightness
    /// level against the active power-mode baseline, guaranteeing total brightness is never below 20%.
    /// </summary>
    public static int ResolveAbsoluteFromRelative(int relativeScalePercent, int baselinePercent, int floorPercent = MinSafetyFloorPercent)
    {
        int safeBaseline = ClampBaseline(baselinePercent);
        int safeScale = ClampRelativeScale(relativeScalePercent);
        int raw = (int)Math.Round(safeBaseline * (safeScale / 100.0));
        return ClampSchedule(raw, floorPercent);
    }

    /// <summary>
    /// Converts a current absolute hardware brightness into a relative scale (20..100%)
    /// against the active power-mode baseline (used when saving a new Mood Preset).
    /// </summary>
    public static int ToRelativeScale(int currentAbsolutePercent, int baselinePercent)
    {
        int safeBaseline = Math.Max(MinSafetyFloorPercent, ClampBaseline(baselinePercent));
        int safeCurrent = ClampManual(currentAbsolutePercent);
        int raw = (int)Math.Round((safeCurrent * 100.0) / safeBaseline);
        return ClampRelativeScale(raw);
    }
}

public sealed record ForegroundAppSnapshot(
    string ProcessName,
    string WindowTitle,
    bool IsFullscreen,
    bool IsDesktopOrShell);

public sealed class AppSettings
{
    public bool SchedulerEnabled { get; set; } = true;
    public string ActiveDefaultProfileId { get; set; } = "default-week";
    public List<ScheduleProfile> Profiles { get; set; } = new();
    public List<DateProfileRule> DateRules { get; set; } = new();
    public List<WarmthPreset> Presets { get; set; } = new();
    public ConditionalPauseSettings ConditionalPause { get; set; } = new();
    public BrightnessSettings Brightness { get; set; } = new();

    public bool DryRunMode { get; set; } = false;
    public bool LaunchAtStartup { get; set; } = false;
    public bool MinimizeToTray { get; set; } = true;
    public bool LowMotionUi { get; set; } = false;
    public bool DisableWindowsBuiltInSchedule { get; set; } = true;

    public static AppSettings CreateDefaults()
    {
        var standard = CreateStandardProfile();
        var lateNight = CreateLateNightProfile();
        var gentleHoliday = CreateHolidayProfile();

        return new AppSettings
        {
            SchedulerEnabled = true,
            ActiveDefaultProfileId = standard.Id,
            Profiles = new List<ScheduleProfile> { standard, lateNight, gentleHoliday },
            DateRules = new List<DateProfileRule>(),
            Presets = CreateBuiltInPresets(),
            DryRunMode = false,
            LaunchAtStartup = false,
            MinimizeToTray = true,
            LowMotionUi = false,
            DisableWindowsBuiltInSchedule = true
        };
    }

    public static List<WarmthPreset> CreateBuiltInPresets() => new()
    {
        new() { Id = "p-day", Name = "Daylight", Subtitle = "Night Light off · True color", Enabled = false, Kelvin = 6500, IsBuiltIn = true },
        new() { Id = "p-focus", Name = "Soft Focus", Subtitle = "Subtle eye relief for dusk", Enabled = true, Kelvin = 4600, IsBuiltIn = true },
        new() { Id = "p-evening", Name = "Amber Evening", Subtitle = "Balanced warm glow", Enabled = true, Kelvin = 3200, IsBuiltIn = true },
        new() { Id = "p-cinema", Name = "Cinema Warm", Subtitle = "Cozy movie & late browsing", Enabled = true, Kelvin = 2500, IsBuiltIn = true },
        new() { Id = "p-asleep", Name = "Falling Asleep", Subtitle = "Deep warmth + gentle bedtime dim", Enabled = true, Kelvin = 1600, BrightnessPercent = 85, IsBuiltIn = true }
    };

    /// <summary>
    /// Ensures all built-in presets exist and are flagged IsBuiltIn = true while preserving
    /// any user-created custom presets. Returns true if the preset list was updated.
    /// </summary>
    public bool EnsureBuiltInPresets()
    {
        Presets ??= new List<WarmthPreset>();
        var defaults = CreateBuiltInPresets();
        var existingById = Presets
            .Where(p => !string.IsNullOrWhiteSpace(p.Id))
            .GroupBy(p => p.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        bool changed = false;
        var merged = new List<WarmthPreset>();

        foreach (var def in defaults)
        {
            if (existingById.TryGetValue(def.Id, out var existing))
            {
                if (!existing.IsBuiltIn)
                {
                    existing.IsBuiltIn = true;
                    changed = true;
                }
                // Migrate previous defaults (20% or 55%) on Falling Asleep to 85% relative baseline scale
                if (string.Equals(def.Id, "p-asleep", StringComparison.OrdinalIgnoreCase) && existing.BrightnessPercent is 20 or 55)
                {
                    existing.BrightnessPercent = def.BrightnessPercent;
                    existing.Subtitle = def.Subtitle;
                    changed = true;
                }
                merged.Add(existing);
            }
            else
            {
                merged.Add(def);
                changed = true;
            }
        }

        foreach (var custom in Presets)
        {
            if (WarmthPreset.IsRetiredBuiltInPresetId(custom.Id))
            {
                changed = true;
                continue;
            }

            if (!WarmthPreset.IsBuiltInPresetId(custom.Id))
            {
                custom.IsBuiltIn = false;
                merged.Add(custom);
            }
        }

        if (changed || merged.Count != Presets.Count)
        {
            Presets = merged;
            return true;
        }

        return false;
    }

    private static ScheduleProfile CreateStandardProfile()
    {
        var profile = new ScheduleProfile
        {
            Id = "default-week",
            Name = "Standard Week",
            Description = "Earlier wind-down Mon–Thu, later schedule Fri–Sat, gentle Sunday.",
            AccentHex = "#FF9E44"
        };

        foreach (DayOfWeek day in Enum.GetValues<DayOfWeek>())
        {
            bool isWeekendNight = day is DayOfWeek.Friday or DayOfWeek.Saturday;
            profile.Days.Add(new DaySchedule
            {
                Day = day,
                UseSchedule = true,
                Stops = isWeekendNight
                    ? new List<ScheduleStop>
                    {
                        new() { Label = "Morning Daylight", MinuteOfDay = 8 * 60, Enabled = false, Kelvin = 6500, TransitionMinutes = 20 },
                        new() { Label = "Evening Warmth", MinuteOfDay = 21 * 60, Enabled = true, Kelvin = 3600, TransitionMinutes = 30 },
                        new() { Label = "Late Night Glow", MinuteOfDay = 23 * 60 + 30, Enabled = true, Kelvin = 2300, TransitionMinutes = 30 }
                    }
                    : new List<ScheduleStop>
                    {
                        new() { Label = "Morning Daylight", MinuteOfDay = 7 * 60, Enabled = false, Kelvin = 6500, TransitionMinutes = 15 },
                        new() { Label = "Sunset Focus", MinuteOfDay = 19 * 60 + 30, Enabled = true, Kelvin = 3800, TransitionMinutes = 30 },
                        new() { Label = "Deep Wind-Down", MinuteOfDay = 22 * 60, Enabled = true, Kelvin = 2300, TransitionMinutes = 30 }
                    }
            });
        }

        return profile;
    }

    private static ScheduleProfile CreateLateNightProfile()
    {
        var profile = new ScheduleProfile
        {
            Id = "late-crunch",
            Name = "Late Night / Gaming",
            Description = "Keeps daylight crisp longer and applies gentle warmth after midnight.",
            AccentHex = "#5CE1E6"
        };

        foreach (DayOfWeek day in Enum.GetValues<DayOfWeek>())
        {
            profile.Days.Add(new DaySchedule
            {
                Day = day,
                UseSchedule = true,
                Stops = new List<ScheduleStop>
                {
                    new() { Label = "Daylight", MinuteOfDay = 9 * 60, Enabled = false, Kelvin = 6500, TransitionMinutes = 15 },
                    new() { Label = "Subtle Dusk", MinuteOfDay = 22 * 60, Enabled = true, Kelvin = 4500, TransitionMinutes = 30 },
                    new() { Label = "Midnight Amber", MinuteOfDay = 23 * 60 + 45, Enabled = true, Kelvin = 2800, TransitionMinutes = 20 }
                }
            });
        }

        return profile;
    }

    private static ScheduleProfile CreateHolidayProfile()
    {
        var profile = new ScheduleProfile
        {
            Id = "relaxed-holiday",
            Name = "Holiday / Vacation",
            Description = "Relaxed mornings and cozy low-blue-light evenings every day.",
            AccentHex = "#C084FC"
        };

        foreach (DayOfWeek day in Enum.GetValues<DayOfWeek>())
        {
            profile.Days.Add(new DaySchedule
            {
                Day = day,
                UseSchedule = true,
                Stops = new List<ScheduleStop>
                {
                    new() { Label = "Slow Morning", MinuteOfDay = 9 * 60 + 30, Enabled = false, Kelvin = 6500, TransitionMinutes = 30 },
                    new() { Label = "Cozy Evening", MinuteOfDay = 19 * 60, Enabled = true, Kelvin = 3100, TransitionMinutes = 45 },
                    new() { Label = "Deep Rest", MinuteOfDay = 22 * 60 + 30, Enabled = true, Kelvin = 1900, TransitionMinutes = 30 }
                }
            });
        }

        return profile;
    }
}
