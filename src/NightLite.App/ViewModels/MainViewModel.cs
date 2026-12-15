using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using NightLite.Core.Models;
using NightLite.Core.Scheduling;
using NightLite.Infrastructure.Brightness;
using NightLite.Infrastructure.Registry;
using NightLite.Infrastructure.Storage;
using NightLite.Infrastructure.System;
using NightLite.Infrastructure.Watchers;
using Color = System.Windows.Media.Color;
using MessageBox = System.Windows.MessageBox;

namespace NightLite.App.ViewModels;

public enum NavSection
{
    Control,
    Schedules,
    AutoPause,
    Moods,
    Safety
}

public sealed record StopMoodOption(
    string? PresetId,
    string Name,
    bool Enabled,
    int Kelvin,
    int? BrightnessPercent = null);

public sealed partial class StopItemViewModel : ObservableObject
{
    private readonly Action _onChanged;
    private readonly Func<int> _getMinFloor;
    private readonly Func<int> _getActiveBaseline;
    private readonly Func<StopItemViewModel, int> _getMaxFadeMinutes;
    private readonly Action? _onTimeChanged;
    private bool _syncingMood;
    public ScheduleStop Model { get; }
    public ObservableCollection<StopMoodOption> MoodOptions { get; }

    public StopItemViewModel(
        ScheduleStop model,
        ObservableCollection<StopMoodOption> moodOptions,
        Func<int> getMinFloor,
        Func<int> getActiveBaseline,
        Func<StopItemViewModel, int> getMaxFadeMinutes,
        Action onChanged,
        Action? onTimeChanged = null)
    {
        Model = model;
        MoodOptions = moodOptions;
        _getMinFloor = getMinFloor;
        _getActiveBaseline = getActiveBaseline;
        _getMaxFadeMinutes = getMaxFadeMinutes;
        _onChanged = onChanged;
        _onTimeChanged = onTimeChanged;
        _label = model.Label;
        _timeText = $"{model.MinuteOfDay / 60:D2}:{model.MinuteOfDay % 60:D2}";
        _enabled = model.Enabled;
        _kelvin = model.Enabled ? ColorTemperature.ClampKelvin(model.Kelvin) : ColorTemperature.MaxKelvin;
        _transitionMinutes = model.TransitionMinutes;
        _controlsBrightness = model.BrightnessPercent.HasValue;
        _brightnessPercent = model.BrightnessPercent.HasValue
            ? BrightnessHelper.ClampRelativeScale(model.BrightnessPercent.Value)
            : 60;

        _selectedMood = moodOptions.FirstOrDefault(m => m.PresetId is not null && m.PresetId == model.PresetId)
                        ?? moodOptions.FirstOrDefault(m => m.PresetId is not null && m.Enabled == model.Enabled && Math.Abs(m.Kelvin - model.Kelvin) <= 20 && m.BrightnessPercent == model.BrightnessPercent)
                        ?? moodOptions.FirstOrDefault();
    }

    [ObservableProperty] private string _label;
    [ObservableProperty] private string _timeText;
    [ObservableProperty] private bool _enabled;
    [ObservableProperty] private int _kelvin;
    [ObservableProperty] private int _transitionMinutes;
    [ObservableProperty] private bool _controlsBrightness;
    [ObservableProperty] private int _brightnessPercent;
    [ObservableProperty] private StopMoodOption? _selectedMood;

    public string StrengthDisplay => Enabled
        ? $"{ColorTemperature.KelvinToStrengthPercent(Kelvin):0}% ({Kelvin}K)"
        : "OFF (Daylight)";

    public string BrightnessDisplay => ControlsBrightness
        ? $"{BrightnessPercent}% (→ {BrightnessHelper.ResolveAbsoluteFromRelative(BrightnessPercent, _getActiveBaseline(), _getMinFloor())}% now)"
        : "Leave unchanged";

    public void RefreshBrightnessPreview() => OnPropertyChanged(nameof(BrightnessDisplay));

    partial void OnSelectedMoodChanged(StopMoodOption? value)
    {
        if (_syncingMood || value is null) return;
        if (value.PresetId is null)
        {
            Model.PresetId = null;
            _onChanged();
            return;
        }

        _syncingMood = true;
        try
        {
            Model.PresetId = value.PresetId;
            Enabled = value.Enabled;
            Kelvin = value.Enabled ? ColorTemperature.ClampKelvin(value.Kelvin) : ColorTemperature.MaxKelvin;
            if (value.BrightnessPercent.HasValue)
            {
                ControlsBrightness = true;
                BrightnessPercent = BrightnessHelper.ClampRelativeScale(value.BrightnessPercent.Value);
                Model.BrightnessPercent = BrightnessPercent;
            }
            else
            {
                ControlsBrightness = false;
                Model.BrightnessPercent = null;
            }

            if (string.IsNullOrWhiteSpace(Label) || Label is "Transition" or "Evening Shift" ||
                MoodOptions.Any(m => m.PresetId is not null && string.Equals(m.Name, Label, StringComparison.OrdinalIgnoreCase)))
            {
                Label = value.Name;
            }
            OnPropertyChanged(nameof(StrengthDisplay));
            OnPropertyChanged(nameof(BrightnessDisplay));
        }
        finally
        {
            _syncingMood = false;
        }
        _onChanged();
    }

    partial void OnControlsBrightnessChanged(bool value)
    {
        Model.BrightnessPercent = value
            ? BrightnessHelper.ClampRelativeScale(BrightnessPercent)
            : null;
        OnPropertyChanged(nameof(BrightnessDisplay));
        if (!_syncingMood)
        {
            SwitchToCustomMoodIfDiverged();
            _onChanged();
        }
    }

    partial void OnBrightnessPercentChanged(int value)
    {
        int clamped = BrightnessHelper.ClampRelativeScale(value);
        if (clamped != value)
        {
            BrightnessPercent = clamped;
            return;
        }
        if (ControlsBrightness)
            Model.BrightnessPercent = clamped;
        OnPropertyChanged(nameof(BrightnessDisplay));
        if (!_syncingMood)
        {
            SwitchToCustomMoodIfDiverged();
            _onChanged();
        }
    }

    partial void OnLabelChanged(string value)
    {
        Model.Label = string.IsNullOrWhiteSpace(value) ? "Transition" : value.Trim();
        if (!_syncingMood) _onChanged();
    }

    partial void OnTimeTextChanged(string value)
    {
        if (TryParseTimeOfDay(value, out int minutes))
        {
            Model.MinuteOfDay = minutes;
            if (!_syncingMood)
            {
                _onTimeChanged?.Invoke();
                _onChanged();
            }
        }
    }

    partial void OnEnabledChanged(bool value)
    {
        Model.Enabled = value;
        OnPropertyChanged(nameof(StrengthDisplay));
        if (!_syncingMood)
        {
            SwitchToCustomMoodIfDiverged();
            _onChanged();
        }
    }

    partial void OnKelvinChanged(int value)
    {
        int clamped = ColorTemperature.ClampKelvin(value);
        Model.Kelvin = clamped;

        if (!_syncingMood)
        {
            // All the way to the right (6500K) means Daylight (Night Light OFF); anything warmer is ON
            bool derivedEnabled = clamped < ColorTemperature.MaxKelvin;
            if (Enabled != derivedEnabled)
            {
                _syncingMood = true;
                Enabled = derivedEnabled;
                _syncingMood = false;
            }
            Model.Enabled = derivedEnabled;
        }

        OnPropertyChanged(nameof(StrengthDisplay));
        if (!_syncingMood)
        {
            SwitchToCustomMoodIfDiverged();
            _onChanged();
        }
    }

    partial void OnTransitionMinutesChanged(int value)
    {
        int maxFade = Math.Clamp(_getMaxFadeMinutes(this), 0, 180);
        int clamped = Math.Clamp(value, 0, maxFade);
        Model.TransitionMinutes = clamped;

        if (clamped != value)
        {
            // Re-assign on the dispatcher so a LostFocus TextBox immediately updates to the clamped max value
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => TransitionMinutes = clamped);
            return;
        }

        if (!_syncingMood) _onChanged();
    }

    public void ClampFadeToAllowedRange()
    {
        int maxFade = Math.Clamp(_getMaxFadeMinutes(this), 0, 180);
        if (TransitionMinutes > maxFade)
        {
            _syncingMood = true;
            try
            {
                TransitionMinutes = maxFade;
            }
            finally
            {
                _syncingMood = false;
            }
        }
    }

    private void SwitchToCustomMoodIfDiverged()
    {
        if (SelectedMood?.PresetId is null) return;
        int? stopBright = ControlsBrightness ? BrightnessPercent : null;
        if (SelectedMood.Enabled != Enabled
            || Math.Abs(SelectedMood.Kelvin - Kelvin) > 20
            || SelectedMood.BrightnessPercent != stopBright)
        {
            _syncingMood = true;
            Model.PresetId = null;
            SelectedMood = MoodOptions.FirstOrDefault(m => m.PresetId is null);
            _syncingMood = false;
        }
    }

    private static bool TryParseTimeOfDay(string text, out int minutes)
    {
        minutes = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        if (TimeSpan.TryParse(text.Trim(), out var ts) && ts >= TimeSpan.Zero && ts < TimeSpan.FromDays(1))
        {
            minutes = (int)ts.TotalMinutes;
            return true;
        }
        return false;
    }
}

public sealed partial class DateRuleItemViewModel : ObservableObject
{
    private readonly Action _onChanged;
    public DateProfileRule Model { get; }

    public DateRuleItemViewModel(DateProfileRule model, string profileName, Action onChanged)
    {
        Model = model;
        ProfileName = profileName;
        _onChanged = onChanged;
        _enabled = model.Enabled;
    }

    public string Label => Model.Label;
    public string ProfileName { get; }
    public string DateRangeDisplay =>
        Model.StartDateIso == Model.EndDateIso
            ? Model.StartDateIso
            : $"{Model.StartDateIso}  →  {Model.EndDateIso}";

    public bool IsActiveToday => Model.AppliesTo(DateOnly.FromDateTime(DateTime.Today));

    [ObservableProperty] private bool _enabled;

    partial void OnEnabledChanged(bool value)
    {
        Model.Enabled = value;
        OnPropertyChanged(nameof(IsActiveToday));
        _onChanged();
    }
}

public sealed partial class DayPillViewModel : ObservableObject
{
    public DayOfWeek Day { get; }
    public string ShortLabel { get; }

    [ObservableProperty] private bool _isSelected;

    public DayPillViewModel(DayOfWeek day, string shortLabel, bool isSelected)
    {
        Day = day;
        ShortLabel = shortLabel;
        _isSelected = isSelected;
    }
}

public sealed record PauseHotkeyDurationOption(string Key, string Label);

public sealed partial class ExcludedAppItemViewModel : ObservableObject
{
    private readonly Action _onChanged;
    public ExcludedAppRule Model { get; }

    public ExcludedAppItemViewModel(ExcludedAppRule model, bool isCurrentlyActive, Action onChanged)
    {
        Model = model;
        _isCurrentlyActive = isCurrentlyActive;
        _enabled = model.Enabled;
        _onChanged = onChanged;
    }

    public string ProcessName => Model.ProcessName;
    public string DisplayTitle => string.IsNullOrWhiteSpace(Model.DisplayName)
        ? Model.ProcessName
        : $"{Model.DisplayName} ({Model.ProcessName})";

    [ObservableProperty] private bool _enabled;
    [ObservableProperty] private bool _isCurrentlyActive;

    partial void OnEnabledChanged(bool value)
    {
        Model.Enabled = value;
        _onChanged();
    }
}

public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private readonly NativeNightLightService _nightLightService;
    private readonly ForegroundMonitorService _foregroundMonitor;
    private readonly LaptopBrightnessService _brightnessService;
    private readonly SettingsStore _settingsStore;
    private readonly DispatcherTimer _sliderDebounceTimer;
    private readonly DispatcherTimer _brightnessDebounceTimer;
    private readonly DispatcherTimer _baselineDebounceTimer;
    private readonly DispatcherTimer _schedulerTimer;
    private readonly DispatcherTimer _fadeTimer;
    private string _lastLoggedBrightnessMethod = string.Empty;

    private bool _suppressApply;
    private bool _suppressBrightnessApply;
    private DateTime? _manualOverrideUntilLocal;
    private string? _manualOverrideReason;
    private DateTime? _brightnessOverrideUntilLocal;
    private ForegroundAppSnapshot? _currentForeground;
    private bool _wasConditionallySuppressed;
    private bool _wasQuickPaused;
    private bool _preSuppressionEnabled;
    private int _preSuppressionKelvin = ColorTemperature.DefaultWarmKelvin;
    private int? _preSuppressionBrightness;
    private int? _preManagedBrightness;
    private int? _sessionOriginalBrightness;
    private bool _hasModifiedBrightnessThisSession;
    private bool _scheduleManagingBrightness;

    // Smooth fade transition state (used by Auto-Pause when SmoothFadeAutoPause is ON)
    private DateTime _fadeStartUtc;
    private double _fadeDurationMs;
    private DateTime _lastLivePreviewUtc = DateTime.MinValue;
    private DateTime _lastFadeBrightnessUtc = DateTime.MinValue;
    private int _fadeStartKelvin;
    private int _fadeTargetKelvin;
    private bool _fadeTargetEnabled;
    private int? _fadeStartBrightness;
    private int? _fadeTargetBrightness;
    private string _fadeReason = string.Empty;

    public AppSettings Settings { get; private set; }
    public PauseState Pause { get; } = new();

    public event Action? TrayIconRefreshRequested;
    public event Action? AppExitRequested;
    public Func<bool, bool>? TryUpdatePauseHotkeyRegistration { get; set; }

    public MainViewModel(
        NativeNightLightService nightLightService,
        ForegroundMonitorService foregroundMonitor,
        LaptopBrightnessService brightnessService,
        SettingsStore settingsStore)
    {
        _nightLightService = nightLightService;
        _foregroundMonitor = foregroundMonitor;
        _brightnessService = brightnessService;
        _settingsStore = settingsStore;
        Settings = _settingsStore.Load();
        Settings.Brightness ??= new BrightnessSettings();

        _nightLightService.DryRunMode = Settings.DryRunMode;

        _sliderDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
        _sliderDebounceTimer.Tick += (_, _) =>
        {
            _sliderDebounceTimer.Stop();
            CommitSliderToWindows();
        };

        _brightnessDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(65) };
        _brightnessDebounceTimer.Tick += (_, _) =>
        {
            _brightnessDebounceTimer.Stop();
            CommitBrightnessSliderToWindows();
        };

        _baselineDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(65) };
        _baselineDebounceTimer.Tick += (_, _) =>
        {
            _baselineDebounceTimer.Stop();
            ApplyActiveBaselineChangeLive();
        };

        _schedulerTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        _schedulerTimer.Tick += (_, _) => TickScheduler();

        // Streams Windows 11's native C2-46-01 live preview at ~12.5 Hz (matching Windows Settings' slider)
        // during Auto-Pause fades, then commits a single clean 58B state write on completion.
        _fadeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(80) };
        _fadeTimer.Tick += (_, _) => TickSmoothFade();

        _nightLightService.LogAdded += entry =>
        {
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                ActivityLogs.Insert(0, entry);
                while (ActivityLogs.Count > 80) ActivityLogs.RemoveAt(ActivityLogs.Count - 1);
                RebuildActivityLogText();
            });
        };

        _nightLightService.ExternalStateChanged += snap =>
        {
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => SyncFromSnapshot(snap));
        };

        _foregroundMonitor.ForegroundChanged += fg =>
        {
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => OnForegroundChanged(fg));
        };

        _brightnessService.ExternalBrightnessChanged += level =>
        {
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => OnExternalBrightnessChanged(level));
        };

        _brightnessService.CapabilitiesChanged += caps =>
        {
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => SyncBrightnessCapabilities(caps));
        };

        InitializeWeekDayPills();
        InitializeState();
        _nightLightService.StartWatching();
        _foregroundMonitor.Start(1500);
        if (IsBrightnessUiVisible)
            _brightnessService.StartWatching();
        _schedulerTimer.Start();

        // Quietly check GitHub Releases in the background a few seconds after launch
        _ = CheckForUpdatesInBackgroundOnStartupAsync();
    }

    // Navigation
    [ObservableProperty] private NavSection _currentSection = NavSection.Control;

    // Live Night Light State
    [ObservableProperty] private bool _isNightLightEnabled;
    [ObservableProperty] private double _strengthPercent = 50.0;
    [ObservableProperty] private int _kelvin = ColorTemperature.DefaultWarmKelvin;
    [ObservableProperty] private string _warmthDescription = "Amber Evening";
    [ObservableProperty] private Color _ambientGlowColor = Color.FromRgb(255, 158, 68);
    [ObservableProperty] private SolidColorBrush _ambientGlowBrush = new(Color.FromRgb(255, 158, 68));
    [ObservableProperty] private bool _isWindowsSupported = true;
    [ObservableProperty] private string _connectionStatusText = "Native HKCU Sync · Zero GPU Hooks";

    // Schedule & Status Readouts
    [ObservableProperty] private bool _schedulerEnabled;
    [ObservableProperty] private string _activeProfileName = "Standard Week";
    [ObservableProperty] private string _activeDateRuleBadge = string.Empty;
    [ObservableProperty] private string _currentPhaseSummary = "Following Schedule";
    [ObservableProperty] private string _nextTransitionSummary = "Next shift: --";
    [ObservableProperty] private bool _isPaused;
    [ObservableProperty] private string _pauseBannerText = string.Empty;
    [ObservableProperty] private bool _hasManualOverride;
    [ObservableProperty] private string _manualOverrideBanner = string.Empty;
    [ObservableProperty] private double _currentHourOfDay = DateTime.Now.TimeOfDay.TotalHours;
    [ObservableProperty] private IReadOnlyList<CurveSamplePoint> _todayCurveSamples = Array.Empty<CurveSamplePoint>();

    // Schedule Studio (Profiles + 7-Day Editor + Date Rules)
    public ObservableCollection<ScheduleProfile> Profiles { get; } = new();
    public ObservableCollection<DayPillViewModel> WeekDayPills { get; } = new();
    [ObservableProperty] private ScheduleProfile? _selectedProfile;
    [ObservableProperty] private ScheduleProfile? _defaultActiveProfile;
    [ObservableProperty] private string _editableProfileName = string.Empty;
    [ObservableProperty] private string _editableProfileDescription = string.Empty;
    [ObservableProperty] private DayOfWeek _selectedDay = DateTime.Now.DayOfWeek;
    [ObservableProperty] private bool _multiDayEditEnabled;
    [ObservableProperty] private bool _selectedDayUseSchedule = true;
    [ObservableProperty] private bool _hasAnySelectedDays = true;
    [ObservableProperty] private bool _hasUnsavedScheduleChanges;
    [ObservableProperty] private string _scheduleEditingTargetLabel = "Editing: Monday";
    [ObservableProperty] private bool _isDeleteProfileDialogOpen;
    [ObservableProperty] private string _deleteProfileDialogTitle = string.Empty;
    [ObservableProperty] private string _deleteProfileDialogDetail = string.Empty;
    [ObservableProperty] private IReadOnlyList<CurveSamplePoint> _editorCurveSamples = Array.Empty<CurveSamplePoint>();
    public ObservableCollection<StopItemViewModel> SelectedDayStops { get; } = new();

    public bool HasNoSelectedDays => !HasAnySelectedDays;
    public bool ShowClearDaysButton => MultiDayEditEnabled && HasAnySelectedDays;

    // Date Rules Editor
    public ObservableCollection<DateRuleItemViewModel> DateRules { get; } = new();
    private DateProfileRule? _editingDateRule;
    [ObservableProperty] private bool _isEditingDateRule;
    [ObservableProperty] private string _newDateRuleLabel = "Holiday Schedule";
    [ObservableProperty] private DateTime? _newDateRuleStart = DateTime.Today;
    [ObservableProperty] private DateTime? _newDateRuleEnd = DateTime.Today.AddDays(2);
    [ObservableProperty] private ScheduleProfile? _newDateRuleProfile;

    // Presets / Moods
    public ObservableCollection<WarmthPreset> Presets { get; } = new();
    public ObservableCollection<StopMoodOption> StopMoodOptions { get; } = new();
    [ObservableProperty] private string _newPresetName = string.Empty;
    [ObservableProperty] private bool _includeBrightnessInNewPreset = true;

    // Native Laptop Internal Brightness (Auto-detected; locked off on desktops)
    [ObservableProperty] private bool _isLaptopBrightnessSupported;
    [ObservableProperty] private bool _brightnessControlEnabled;
    [ObservableProperty] private int _brightnessPercent = 70;
    [ObservableProperty] private bool _respectBatterySaver = true;
    [ObservableProperty] private int _minimumScheduleBrightness = BrightnessHelper.MinSafetyFloorPercent;
    [ObservableProperty] private int _pluggedInBaselinePercent = 80;
    [ObservableProperty] private int _onBatteryBaselinePercent = 50;
    [ObservableProperty] private int _energySaverBaselinePercent = 35;
    [ObservableProperty] private bool _isOnBattery;
    [ObservableProperty] private bool _isBatterySaverActive;
    [ObservableProperty] private string _powerStateBadgeText = "⚡ Plugged In · Balanced";
    [ObservableProperty] private string _brightnessPanelStatusText = "Checking internal laptop display...";
    [ObservableProperty] private string _brightnessHdrBadge = string.Empty;
    [ObservableProperty] private string _brightnessSyncNote = "Synced with Fn keys & Windows Quick Settings";
    [ObservableProperty] private string _brightnessToggleTooltip = "Enable native internal laptop brightness control.";

    private int? _activeMoodRelativeBrightness;
    private bool _sessionStartedOnBattery;
    private bool _sessionStartedBatterySaver;
    private int? _preHotkeyBrightness;
    private int? _preHotkeyMoodRelativeBrightness;

    public bool IsPluggedInActive => !IsOnBattery && !IsBatterySaverActive;
    public bool IsOnBatteryActive => IsOnBattery && !IsBatterySaverActive;
    public bool IsEnergySaverActive => IsBatterySaverActive;
    public int ActivePowerBaselinePercent => Settings.Brightness.GetBaselineForPower(IsOnBattery, IsBatterySaverActive);

    public bool IsBrightnessUiVisible => IsLaptopBrightnessSupported && BrightnessControlEnabled;
    public string SavePresetBrightnessLabel =>
        $"Include relative brightness ({BrightnessHelper.ToRelativeScale(BrightnessPercent, ActivePowerBaselinePercent)}% of baseline)";

    // Conditional Auto-Pause (Fullscreen & Excluded Apps)
    [ObservableProperty] private bool _suppressOnFullscreen;
    [ObservableProperty] private bool _suppressOnExcludedApps = true;
    [ObservableProperty] private bool _smoothFadeAutoPause = true;
    [ObservableProperty] private int _autoPauseFadeSeconds = 3;
    public IReadOnlyList<int> FadeDurationOptions { get; } = new[] { 1, 2, 3, 5, 8 };
    [ObservableProperty] private bool _pauseHotkeyEnabled;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PauseHotkeyHeaderText))]
    [NotifyPropertyChangedFor(nameof(PauseHotkeyHeadlineText))]
    [NotifyPropertyChangedFor(nameof(PauseHotkeySubtext))]
    [NotifyPropertyChangedFor(nameof(PauseHotkeyDurationTooltip))]
    [NotifyPropertyChangedFor(nameof(PauseHotkeyButtonLabel))]
    [NotifyPropertyChangedFor(nameof(IsCustomPauseHotkey))]
    private string _pauseHotkeyDisplayText = "Alt + End";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PauseHotkeyButtonLabel))]
    private bool _isRecordingPauseHotkey;

    public uint PauseHotkeyModifiers { get; private set; } = ConditionalPauseSettings.DefaultPauseHotkeyModifiers;
    public uint PauseHotkeyVirtualKey { get; private set; } = ConditionalPauseSettings.DefaultPauseHotkeyVirtualKey;

    public string PauseHotkeyHeaderText => $"PAUSE SHORTCUT ({PauseHotkeyDisplayText.ToUpperInvariant()})";
    public string PauseHotkeyHeadlineText => $"Press {PauseHotkeyDisplayText} anywhere to pause or resume Night Lite";
    public string PauseHotkeySubtext =>
        $"Uses a native Windows hotkey (no keyboard hooks) that works even when minimized to the system tray. Press {PauseHotkeyDisplayText} again to resume early.";
    public string PauseHotkeyDurationTooltip => $"How long {PauseHotkeyDisplayText} pauses Night Lite";
    public string PauseHotkeyButtonLabel => IsRecordingPauseHotkey ? "Press keys… (Esc)" : PauseHotkeyDisplayText;
    public bool IsCustomPauseHotkey =>
        PauseHotkeyModifiers != ConditionalPauseSettings.DefaultPauseHotkeyModifiers
        || PauseHotkeyVirtualKey != ConditionalPauseSettings.DefaultPauseHotkeyVirtualKey;

    public IReadOnlyList<PauseHotkeyDurationOption> PauseHotkeyDurationOptions { get; } = new[]
    {
        new PauseHotkeyDurationOption("30m", "30 min"),
        new PauseHotkeyDurationOption("60m", "1 hour"),
        new PauseHotkeyDurationOption("120m", "2 hours"),
        new PauseHotkeyDurationOption("next-phase", "Until Next Phase")
    };
    [ObservableProperty] private PauseHotkeyDurationOption? _selectedPauseHotkeyDuration;
    private bool _preHotkeyWasManual;
    private bool _preHotkeyEnabled;
    private int _preHotkeyKelvin = ColorTemperature.DefaultWarmKelvin;
    [ObservableProperty] private bool _isConditionallySuppressed;
    [ObservableProperty] private string _conditionalSuppressionBanner = string.Empty;
    [ObservableProperty] private string _foregroundTelemetryText = "Detecting active window...";
    public ObservableCollection<ExcludedAppItemViewModel> ExcludedApps { get; } = new();
    public ObservableCollection<RunningAppInfo> RunningApps { get; } = new();
    [ObservableProperty] private RunningAppInfo? _selectedRunningApp;
    [ObservableProperty] private string _newExcludedAppProcess = string.Empty;
    [ObservableProperty] private string _newExcludedAppLabel = string.Empty;

    // Safety & Settings
    [ObservableProperty] private bool _dryRunMode;
    [ObservableProperty] private bool _launchAtStartup;
    [ObservableProperty] private bool _minimizeToTray;
    [ObservableProperty] private bool _lowMotionUi;
    [ObservableProperty] private bool _disableWindowsBuiltInSchedule;
    [ObservableProperty] private string _backupStatusText = "Waiting for initial snapshot...";
    [ObservableProperty] private string _statusToast = string.Empty;
    [ObservableProperty] private string _activityLogText = string.Empty;
    public ObservableCollection<ActivityLogEntry> ActivityLogs { get; } = new();

    // App Version & GitHub Releases Update Check
    public string CurrentAppVersionText => $"v{UpdateCheckerService.GetCurrentVersion()}";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCheckForUpdates))]
    [NotifyPropertyChangedFor(nameof(CheckUpdatesButtonText))]
    private bool _isCheckingForUpdates;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCheckForUpdates))]
    [NotifyPropertyChangedFor(nameof(CanInstallUpdate))]
    [NotifyPropertyChangedFor(nameof(InstallUpdateButtonText))]
    private bool _isDownloadingUpdate;
    [ObservableProperty] private double _updateDownloadProgress;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(InstallUpdateButtonText))]
    private bool _isUpdateAvailable;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(InstallUpdateButtonText))]
    private string? _latestAvailableVersion;
    [ObservableProperty] private string _updateStatusText = $"Installed version: v{UpdateCheckerService.GetCurrentVersion()}";
    private string? _latestUpdateDownloadUrl;
    private string? _latestUpdateSha256Url;
    private string? _latestUpdateReleasePageUrl;

    public bool CanCheckForUpdates => !IsCheckingForUpdates && !IsDownloadingUpdate;
    public bool CanInstallUpdate => !IsDownloadingUpdate;
    public string CheckUpdatesButtonText => IsCheckingForUpdates ? "Checking..." : "Check for Updates";
    public string InstallUpdateButtonText => IsDownloadingUpdate
        ? "Updating..."
        : !string.IsNullOrWhiteSpace(LatestAvailableVersion)
            ? $"Install v{LatestAvailableVersion}"
            : "Install Update";

    private void InitializeState()
    {
        _suppressApply = true;
        try
        {
            SchedulerEnabled = Settings.SchedulerEnabled;
            DryRunMode = Settings.DryRunMode;
            LaunchAtStartup = StartupService.IsEnabled();
            MinimizeToTray = Settings.MinimizeToTray;
            LowMotionUi = Settings.LowMotionUi;
            DisableWindowsBuiltInSchedule = Settings.DisableWindowsBuiltInSchedule;
            SuppressOnFullscreen = Settings.ConditionalPause.SuppressOnFullscreen;
            SuppressOnExcludedApps = Settings.ConditionalPause.SuppressOnExcludedApps;
            SmoothFadeAutoPause = Settings.ConditionalPause.SmoothFadeTransitions;
            AutoPauseFadeSeconds = Math.Clamp(Settings.ConditionalPause.FadeDurationSeconds, 1, 10);
            PauseHotkeyEnabled = Settings.ConditionalPause.PauseHotkeyEnabled;
            uint savedMods = Settings.ConditionalPause.PauseHotkeyModifiers & 0x000F;
            uint savedVk = Settings.ConditionalPause.PauseHotkeyVirtualKey;
            if (savedVk == 0)
            {
                savedMods = ConditionalPauseSettings.DefaultPauseHotkeyModifiers;
                savedVk = ConditionalPauseSettings.DefaultPauseHotkeyVirtualKey;
                Settings.ConditionalPause.PauseHotkeyModifiers = savedMods;
                Settings.ConditionalPause.PauseHotkeyVirtualKey = savedVk;
            }
            PauseHotkeyModifiers = savedMods;
            PauseHotkeyVirtualKey = savedVk;
            PauseHotkeyDisplayText = FormatHotkey(savedMods, savedVk);
            SelectedPauseHotkeyDuration = PauseHotkeyDurationOptions.FirstOrDefault(o =>
                string.Equals(o.Key, Settings.ConditionalPause.PauseHotkeyDuration, StringComparison.OrdinalIgnoreCase))
                ?? PauseHotkeyDurationOptions[1];

            RespectBatterySaver = Settings.Brightness.RespectBatterySaver;
            MinimumScheduleBrightness = BrightnessHelper.ClampFloor(Settings.Brightness.MinimumScheduleBrightness);
            Settings.Brightness.MinimumScheduleBrightness = MinimumScheduleBrightness;
            PluggedInBaselinePercent = BrightnessHelper.ClampBaseline(Settings.Brightness.PluggedInBaselinePercent);
            Settings.Brightness.PluggedInBaselinePercent = PluggedInBaselinePercent;
            OnBatteryBaselinePercent = BrightnessHelper.ClampBaseline(Settings.Brightness.OnBatteryBaselinePercent);
            Settings.Brightness.OnBatteryBaselinePercent = OnBatteryBaselinePercent;
            EnergySaverBaselinePercent = BrightnessHelper.ClampBaseline(Settings.Brightness.EnergySaverBaselinePercent);
            Settings.Brightness.EnergySaverBaselinePercent = EnergySaverBaselinePercent;
            SyncBrightnessCapabilities(_brightnessService.Capabilities);
            BrightnessControlEnabled = IsLaptopBrightnessSupported && Settings.Brightness.Enabled;
            if (IsBrightnessUiVisible)
            {
                _sessionOriginalBrightness = _brightnessService.Capabilities.CurrentBrightness ?? BrightnessPercent;
                _sessionStartedOnBattery = _brightnessService.Capabilities.IsOnBattery;
                _sessionStartedBatterySaver = _brightnessService.Capabilities.IsBatterySaverActive;
                _nightLightService.LogExternal("Brightness",
                    $"Ready ({_brightnessService.Capabilities.PanelId}, {_brightnessService.Capabilities.CurrentBrightness ?? BrightnessPercent}%, {(_brightnessService.Capabilities.IsHdrActive ? "HDR" : "SDR")})");
            }
            else if (!IsLaptopBrightnessSupported)
            {
                _nightLightService.LogExternal("Brightness", _brightnessService.Capabilities.StatusMessage);
            }
            OnPropertyChanged(nameof(IsBrightnessUiVisible));

            ReloadCollections();
            RefreshRunningApps();
            _currentForeground = _foregroundMonitor.ProbeNow();
            UpdateForegroundTelemetry(_currentForeground);

            var snap = _nightLightService.ReadCurrent();
            SyncFromSnapshot(snap);
            RefreshBackupStatus();

            foreach (var log in _nightLightService.GetRecentLogs())
                ActivityLogs.Add(log);
            RebuildActivityLogText();
        }
        finally
        {
            _suppressApply = false;
        }

        EvaluateAndApplySchedule(forceApply: false);
    }

    private void ReloadCollections()
    {
        Profiles.Clear();
        foreach (var p in Settings.Profiles)
            Profiles.Add(p);

        DefaultActiveProfile = Profiles.FirstOrDefault(p => p.Id == Settings.ActiveDefaultProfileId) ?? Profiles.FirstOrDefault();
        SelectedProfile = DefaultActiveProfile;
        NewDateRuleProfile = Profiles.LastOrDefault() ?? DefaultActiveProfile;

        Presets.Clear();
        foreach (var preset in Settings.Presets)
            Presets.Add(preset);

        RefreshStopMoodOptions();
        RefreshDateRulesList();
        RefreshExcludedAppsList();
        RefreshSelectedDayEditor();
    }

    private void SyncFromSnapshot(NativeNightLightSnapshot snap)
    {
        _suppressApply = true;
        try
        {
            IsWindowsSupported = snap.IsSupported;
            ConnectionStatusText = DryRunMode
                ? "Dry-Run Simulation · Registry Protected"
                : snap.IsSupported
                    ? "Native HKCU Sync · Zero GPU Hooks"
                    : $"Safe Fallback: {snap.ErrorMessage}";

            IsNightLightEnabled = snap.IsEnabled;
            Kelvin = ColorTemperature.ClampKelvin(snap.Kelvin);
            StrengthPercent = ColorTemperature.KelvinToStrengthPercent(Kelvin);
            UpdateAmbientVisuals();
        }
        finally
        {
            _suppressApply = false;
        }

        TrayIconRefreshRequested?.Invoke();
    }

    private void UpdateAmbientVisuals()
    {
        WarmthDescription = ColorTemperature.DescribeWarmth(Kelvin, IsNightLightEnabled);
        Color glow;
        if (!IsNightLightEnabled)
        {
            glow = Color.FromRgb(92, 225, 230); // Cool cyan daylight
        }
        else
        {
            var (r, g, b) = ColorTemperature.KelvinToRgb(Kelvin);
            glow = Color.FromRgb(r, g, b);
        }

        AmbientGlowColor = glow;
        AmbientGlowBrush = new SolidColorBrush(glow);
    }

    partial void OnIsNightLightEnabledChanged(bool value)
    {
        UpdateAmbientVisuals();
        if (_suppressApply) return;

        CancelActiveFade();
        SetManualOverride("Manual toggle");
        _nightLightService.ApplyState(
            enabled: value,
            kelvin: Kelvin,
            disableWindowsSchedule: DisableWindowsBuiltInSchedule,
            reason: "Manual Toggle");
        TrayIconRefreshRequested?.Invoke();
    }

    partial void OnStrengthPercentChanged(double value)
    {
        int mappedKelvin = ColorTemperature.StrengthPercentToKelvin(value);
        if (Kelvin != mappedKelvin)
            Kelvin = mappedKelvin;

        UpdateAmbientVisuals();
        if (_suppressApply) return;

        CancelActiveFade();

        // Automatically turn Night Light ON when sliding warmer, or OFF when slid all the way to Daylight (0%)
        if (!IsNightLightEnabled && value >= 1.0)
        {
            _suppressApply = true;
            IsNightLightEnabled = true;
            _suppressApply = false;
            UpdateAmbientVisuals();
        }
        else if (IsNightLightEnabled && value <= 0.5)
        {
            _suppressApply = true;
            IsNightLightEnabled = false;
            _suppressApply = false;
            UpdateAmbientVisuals();
        }

        SetManualOverride("Manual slider");

        // Stream live preview updates (~15 Hz) while dragging, matching Windows Settings' own Strength slider
        if ((DateTime.UtcNow - _lastLivePreviewUtc).TotalMilliseconds >= 65)
        {
            _lastLivePreviewUtc = DateTime.UtcNow;
            _nightLightService.ApplyLivePreview(Kelvin, DisableWindowsBuiltInSchedule);
        }

        _sliderDebounceTimer.Stop();
        _sliderDebounceTimer.Start();
    }

    private void CommitSliderToWindows()
    {
        _nightLightService.ApplyState(
            enabled: IsNightLightEnabled,
            kelvin: Kelvin,
            disableWindowsSchedule: DisableWindowsBuiltInSchedule,
            reason: "Slider");
        TrayIconRefreshRequested?.Invoke();
    }

    // --- Laptop Internal Brightness Handlers ---
    private void SyncBrightnessCapabilities(LaptopBrightnessCapabilities caps)
    {
        bool powerChanged = IsOnBattery != caps.IsOnBattery || IsBatterySaverActive != caps.IsBatterySaverActive;

        _suppressBrightnessApply = true;
        try
        {
            IsLaptopBrightnessSupported = caps.IsSupported;
            IsOnBattery = caps.IsOnBattery;
            IsBatterySaverActive = caps.IsBatterySaverActive;
            BrightnessPanelStatusText = caps.StatusMessage;
            BrightnessHdrBadge = caps.IsSupported
                ? (caps.IsHdrActive ? "HDR ACTIVE" : "SDR")
                : "DESKTOP / UNAVAILABLE";
            BrightnessToggleTooltip = caps.IsSupported
                ? $"Toggle native brightness control for internal panel {caps.PanelId} ({(caps.IsHdrActive ? "HDR" : "SDR")})."
                : "No built-in laptop display detected — unavailable on desktop monitors.";

            string modeLabel = LaptopBrightnessService.FormatPowerMode(caps.PowerMode);
            string sourceLabel = caps.IsBatterySaverActive
                ? "🍃 Energy Saver"
                : caps.IsOnBattery
                    ? "🔋 On Battery"
                    : "⚡ Plugged In";
            PowerStateBadgeText = $"{sourceLabel} · {modeLabel}";

            if (caps.IsSupported && caps.CurrentBrightness.HasValue)
            {
                BrightnessPercent = caps.CurrentBrightness.Value;
            }

            if (!caps.IsSupported && BrightnessControlEnabled)
            {
                BrightnessControlEnabled = false;
                _brightnessService.StopWatching();
            }
            else if (caps.IsSupported && Settings.Brightness.Enabled && !BrightnessControlEnabled)
            {
                BrightnessControlEnabled = true;
                _brightnessService.StartWatching();
            }

            BrightnessSyncNote = caps.IsBatterySaverActive
                ? $"Energy Saver · Baseline {ActivePowerBaselinePercent}% · Never brightens"
                : caps.IsHdrActive
                    ? $"{sourceLabel} ({modeLabel}) · Baseline {ActivePowerBaselinePercent}% · HDR"
                    : $"{sourceLabel} ({modeLabel}) · Baseline {ActivePowerBaselinePercent}%";
        }
        finally
        {
            _suppressBrightnessApply = false;
        }

        NotifyPowerBaselinePropertiesChanged();
        OnPropertyChanged(nameof(IsBrightnessUiVisible));
        OnPropertyChanged(nameof(SavePresetBrightnessLabel));

        // When AC/Battery/Energy Saver changes mid-session, re-evaluate active mood or schedule brightness
        if (powerChanged && IsBrightnessUiVisible && !_suppressApply)
        {
            ReapplyActiveRelativeBrightnessForPowerChange();
        }
    }

    private void NotifyPowerBaselinePropertiesChanged()
    {
        OnPropertyChanged(nameof(IsPluggedInActive));
        OnPropertyChanged(nameof(IsOnBatteryActive));
        OnPropertyChanged(nameof(IsEnergySaverActive));
        OnPropertyChanged(nameof(ActivePowerBaselinePercent));
        OnPropertyChanged(nameof(SavePresetBrightnessLabel));
        foreach (var stop in SelectedDayStops)
            stop.RefreshBrightnessPreview();
        RefreshEditorCurve();
        RefreshTodayCurve();
    }

    private void ReapplyActiveRelativeBrightnessForPowerChange()
    {
        if (!IsBrightnessUiVisible || IsPaused || IsConditionallySuppressed) return;

        if (_activeMoodRelativeBrightness.HasValue && (!SchedulerEnabled || HasManualOverride))
        {
            int target = BrightnessHelper.ResolveAbsoluteFromRelative(
                _activeMoodRelativeBrightness.Value,
                ActivePowerBaselinePercent,
                MinimumScheduleBrightness);
            ApplyBrightnessFromSchedulerOrFade(target);
            return;
        }

        if (SchedulerEnabled && !HasManualOverride)
        {
            EvaluateAndApplySchedule(forceApply: false);
        }
    }

    private void ApplyActiveBaselineChangeLive()
    {
        if (!IsBrightnessUiVisible || IsPaused || IsConditionallySuppressed) return;

        int target;
        if (_activeMoodRelativeBrightness.HasValue && (!SchedulerEnabled || HasManualOverride))
        {
            target = BrightnessHelper.ResolveAbsoluteFromRelative(
                _activeMoodRelativeBrightness.Value,
                ActivePowerBaselinePercent,
                MinimumScheduleBrightness);
        }
        else if (SchedulerEnabled && !HasManualOverride)
        {
            var eval = ScheduleEvaluator.Evaluate(
                Settings, DateTime.Now, Pause, _currentForeground,
                ActivePowerBaselinePercent, ActivePowerBaselinePercent);
            target = eval.TargetBrightnessPercent ?? ActivePowerBaselinePercent;
        }
        else
        {
            // Normal / non-dimmed state: the active power-state baseline IS the 100% brightness target
            target = ActivePowerBaselinePercent;
        }

        _suppressBrightnessApply = true;
        try
        {
            BrightnessPercent = BrightnessHelper.ClampManual(target);
        }
        finally
        {
            _suppressBrightnessApply = false;
        }

        ApplyBrightnessHardware(target, isFromUser: true);
    }

    partial void OnPluggedInBaselinePercentChanged(int value)
    {
        int clamped = BrightnessHelper.ClampBaseline(value);
        if (clamped != value) { PluggedInBaselinePercent = clamped; return; }
        if (_suppressApply) return;
        Settings.Brightness.PluggedInBaselinePercent = clamped;
        SaveSettings();
        NotifyPowerBaselinePropertiesChanged();
        if (IsPluggedInActive && IsBrightnessUiVisible)
        {
            _baselineDebounceTimer.Stop();
            _baselineDebounceTimer.Start();
        }
    }

    partial void OnOnBatteryBaselinePercentChanged(int value)
    {
        int clamped = BrightnessHelper.ClampBaseline(value);
        if (clamped != value) { OnBatteryBaselinePercent = clamped; return; }
        if (_suppressApply) return;
        Settings.Brightness.OnBatteryBaselinePercent = clamped;
        SaveSettings();
        NotifyPowerBaselinePropertiesChanged();
        if (IsOnBatteryActive && IsBrightnessUiVisible)
        {
            _baselineDebounceTimer.Stop();
            _baselineDebounceTimer.Start();
        }
    }

    partial void OnEnergySaverBaselinePercentChanged(int value)
    {
        int clamped = BrightnessHelper.ClampBaseline(value);
        if (clamped != value) { EnergySaverBaselinePercent = clamped; return; }
        if (_suppressApply) return;
        Settings.Brightness.EnergySaverBaselinePercent = clamped;
        SaveSettings();
        NotifyPowerBaselinePropertiesChanged();
        if (IsEnergySaverActive && IsBrightnessUiVisible)
        {
            _baselineDebounceTimer.Stop();
            _baselineDebounceTimer.Start();
        }
    }

    partial void OnBrightnessControlEnabledChanged(bool value)
    {
        OnPropertyChanged(nameof(IsBrightnessUiVisible));
        if (_suppressApply || _suppressBrightnessApply) return;

        if (!IsLaptopBrightnessSupported)
        {
            _suppressBrightnessApply = true;
            BrightnessControlEnabled = false;
            _suppressBrightnessApply = false;
            OnPropertyChanged(nameof(IsBrightnessUiVisible));
            return;
        }

        Settings.Brightness.Enabled = value;
        SaveSettings();

        if (value)
        {
            var caps = _brightnessService.RefreshCapabilities();
            SyncBrightnessCapabilities(caps);
            _brightnessService.StartWatching();
            _sessionOriginalBrightness = caps.CurrentBrightness ?? BrightnessPercent;
            _sessionStartedOnBattery = caps.IsOnBattery;
            _sessionStartedBatterySaver = caps.IsBatterySaverActive;
            _hasModifiedBrightnessThisSession = false;
            _preManagedBrightness = null;
            _activeMoodRelativeBrightness = null;
            _scheduleManagingBrightness = false;
            _brightnessOverrideUntilLocal = null;
            ShowToast($"Laptop brightness control enabled ({caps.PanelId} · {BrightnessPercent}%).");
            EvaluateAndApplySchedule(forceApply: false);
        }
        else
        {
            _brightnessDebounceTimer.Stop();
            _brightnessService.StopWatching();
            _fadeStartBrightness = null;
            _fadeTargetBrightness = null;
            _sessionOriginalBrightness = null;
            _hasModifiedBrightnessThisSession = false;
            _preManagedBrightness = null;
            _activeMoodRelativeBrightness = null;
            _preSuppressionBrightness = null;
            _scheduleManagingBrightness = false;
            _brightnessOverrideUntilLocal = null;
            ShowToast("Laptop brightness control disabled — Night Lite will leave brightness untouched.");
        }
    }

    partial void OnRespectBatterySaverChanged(bool value)
    {
        Settings.Brightness.RespectBatterySaver = value;
        SaveSettings();
        if (IsBrightnessUiVisible)
            EvaluateAndApplySchedule(forceApply: false);
    }

    partial void OnMinimumScheduleBrightnessChanged(int value)
    {
        int clamped = BrightnessHelper.ClampFloor(value);
        if (clamped != value)
        {
            MinimumScheduleBrightness = clamped;
            return;
        }
        Settings.Brightness.MinimumScheduleBrightness = clamped;
        SaveSettings();
        foreach (var stop in SelectedDayStops)
            stop.RefreshBrightnessPreview();
        RefreshEditorCurve();
        RefreshTodayCurve();
    }

    partial void OnBrightnessPercentChanged(int value)
    {
        int clamped = BrightnessHelper.ClampManual(value);
        if (clamped != value)
        {
            BrightnessPercent = clamped;
            return;
        }

        OnPropertyChanged(nameof(SavePresetBrightnessLabel));
        if (_suppressBrightnessApply || !IsBrightnessUiVisible) return;

        // Manual slider interaction cancels any active brightness fade and yields schedule/mood control until next shift
        _fadeStartBrightness = null;
        _fadeTargetBrightness = null;
        _preManagedBrightness = null;
        _activeMoodRelativeBrightness = null;
        if (SchedulerEnabled && _scheduleManagingBrightness)
        {
            var eval = ScheduleEvaluator.Evaluate(Settings, DateTime.Now, Pause);
            _brightnessOverrideUntilLocal = eval.NextTransitionLocal ?? DateTime.Now.AddHours(2);
        }

        _brightnessDebounceTimer.Stop();
        _brightnessDebounceTimer.Start();
    }

    private void CommitBrightnessSliderToWindows()
    {
        if (!IsBrightnessUiVisible) return;
        int target = BrightnessPercent;
        ApplyBrightnessHardware(target, isFromUser: true);
    }

    private void OnExternalBrightnessChanged(int externalLevel)
    {
        if (!IsBrightnessUiVisible) return;

        _suppressBrightnessApply = true;
        try
        {
            BrightnessPercent = externalLevel;
        }
        finally
        {
            _suppressBrightnessApply = false;
        }

        // User pressed Fn brightness keys or dragged Windows Quick Settings: yield schedule/mood brightness until next shift
        _fadeStartBrightness = null;
        _fadeTargetBrightness = null;
        _preManagedBrightness = null;
        _activeMoodRelativeBrightness = null;
        if (!_hasModifiedBrightnessThisSession)
        {
            _sessionOriginalBrightness = externalLevel;
        }

        if (SchedulerEnabled && _scheduleManagingBrightness)
        {
            var eval = ScheduleEvaluator.Evaluate(Settings, DateTime.Now, Pause);
            _brightnessOverrideUntilLocal = eval.NextTransitionLocal ?? DateTime.Now.AddHours(2);
            BrightnessSyncNote = $"Manual Fn/Quick Settings ({externalLevel}%) · Schedule resumes at {_brightnessOverrideUntilLocal.Value:h:mm tt}";
        }
    }

    private void ApplyBrightnessHardware(int targetPercent, bool isFromUser)
    {
        if (!IsBrightnessUiVisible || DryRunMode) return;
        int clamped = BrightnessHelper.ClampManual(targetPercent);
        if (!_sessionOriginalBrightness.HasValue)
        {
            _sessionOriginalBrightness = _brightnessService.ReadCurrentBrightness() ?? BrightnessPercent;
        }
        _hasModifiedBrightnessThisSession = true;

        _ = Task.Run(() =>
        {
            bool ok = _brightnessService.TrySetBrightness(clamped, out string? error);
            if (ok)
            {
                string method = _brightnessService.ActiveControlMethod;
                if (!string.Equals(_lastLoggedBrightnessMethod, method, StringComparison.Ordinal))
                {
                    _lastLoggedBrightnessMethod = method;
                    _nightLightService.LogExternal("Brightness", $"Applied {clamped}% via {method}");
                }
            }
            else if (!string.IsNullOrWhiteSpace(error))
            {
                _nightLightService.LogExternal("Brightness", $"Failed to set {clamped}%: {error}");
                var caps = _brightnessService.RefreshCapabilities();
                System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
                {
                    SyncBrightnessCapabilities(caps);
                    if (isFromUser)
                        ShowToast(error);
                });
            }
        });
    }

    private void ApplyBrightnessFromSchedulerOrFade(int? targetBrightness)
    {
        if (!IsBrightnessUiVisible || !targetBrightness.HasValue) return;
        int clamped = BrightnessHelper.ClampManual(targetBrightness.Value);

        if (RespectBatterySaver && LaptopBrightnessService.ReadPowerState().IsBatterySaverActive && clamped > BrightnessPercent)
        {
            return; // Respect Windows Battery Saver — never brighten above current level
        }

        if (Math.Abs(BrightnessPercent - clamped) < 1) return;

        _suppressBrightnessApply = true;
        try
        {
            BrightnessPercent = clamped;
        }
        finally
        {
            _suppressBrightnessApply = false;
        }

        ApplyBrightnessHardware(clamped, isFromUser: false);
    }

    private void CapturePreManagedBrightnessIfNeeded()
    {
        if (!IsBrightnessUiVisible || _preManagedBrightness.HasValue) return;
        _preManagedBrightness = _brightnessService.ReadCurrentBrightness() ?? BrightnessPercent;
    }

    private void RestorePreManagedBrightnessIfNeeded(bool useFade, string reason)
    {
        if (!IsBrightnessUiVisible || !_preManagedBrightness.HasValue) return;
        int restoreTarget = _preManagedBrightness.Value;
        _scheduleManagingBrightness = false;

        if (useFade && AutoPauseFadeSeconds > 0 && Math.Abs(restoreTarget - BrightnessPercent) >= 2)
        {
            // Restore directly if no warmth fade is running (warmth+brightness joint fade is handled in ApplyWithOptionalFade)
            ApplyBrightnessFromSchedulerOrFade(restoreTarget);
        }
        else
        {
            ApplyBrightnessFromSchedulerOrFade(restoreTarget);
        }
    }

    partial void OnSchedulerEnabledChanged(bool value)
    {
        Settings.SchedulerEnabled = value;
        SaveSettings();
        if (value)
        {
            ClearManualOverride();
            EvaluateAndApplySchedule(forceApply: true);
        }
        else
        {
            CurrentPhaseSummary = "Scheduler Off · Manual Control";
        }
    }

    partial void OnDryRunModeChanged(bool value)
    {
        Settings.DryRunMode = value;
        _nightLightService.DryRunMode = value;
        SaveSettings();
        var snap = _nightLightService.ReadCurrent();
        SyncFromSnapshot(snap);
        ShowToast(value ? "Dry-Run Mode ON: registry writes are simulated." : "Dry-Run Mode OFF: live native sync active.");
    }

    partial void OnLaunchAtStartupChanged(bool value)
    {
        Settings.LaunchAtStartup = value;
        StartupService.SetEnabled(value);
        SaveSettings();
    }

    partial void OnMinimizeToTrayChanged(bool value)
    {
        Settings.MinimizeToTray = value;
        SaveSettings();
    }

    partial void OnLowMotionUiChanged(bool value)
    {
        Settings.LowMotionUi = value;
        SaveSettings();
    }

    partial void OnDisableWindowsBuiltInScheduleChanged(bool value)
    {
        Settings.DisableWindowsBuiltInSchedule = value;
        SaveSettings();
    }

    partial void OnSuppressOnFullscreenChanged(bool value)
    {
        Settings.ConditionalPause.SuppressOnFullscreen = value;
        SaveSettings();
        EvaluateAndApplySchedule(forceApply: false);
        ShowToast(value ? "Fullscreen auto-suppression enabled." : "Fullscreen auto-suppression disabled.");
    }

    partial void OnSuppressOnExcludedAppsChanged(bool value)
    {
        Settings.ConditionalPause.SuppressOnExcludedApps = value;
        SaveSettings();
        EvaluateAndApplySchedule(forceApply: false);
        ShowToast(value ? "Per-app auto-suppression enabled." : "Per-app auto-suppression disabled.");
    }

    partial void OnSmoothFadeAutoPauseChanged(bool value)
    {
        Settings.ConditionalPause.SmoothFadeTransitions = value;
        SaveSettings();
        ShowToast(value ? $"Smooth Auto-Pause fade enabled ({AutoPauseFadeSeconds}s)." : "Instant Auto-Pause switching enabled.");
    }

    partial void OnAutoPauseFadeSecondsChanged(int value)
    {
        Settings.ConditionalPause.FadeDurationSeconds = Math.Clamp(value, 1, 10);
        SaveSettings();
    }

    partial void OnPauseHotkeyEnabledChanged(bool value)
    {
        if (_suppressApply) return;
        Settings.ConditionalPause.PauseHotkeyEnabled = value;
        SaveSettings();

        if (value)
        {
            if (TryUpdatePauseHotkeyRegistration is not null && !TryUpdatePauseHotkeyRegistration(true))
            {
                NotifyPauseHotkeyRegistrationFailed();
                return;
            }
            ShowToast($"Pause shortcut enabled ({PauseHotkeyDisplayText} · {SelectedPauseHotkeyDuration?.Label ?? "1 hour"}).");
        }
        else
        {
            TryUpdatePauseHotkeyRegistration?.Invoke(false);
            ShowToast($"Pause shortcut ({PauseHotkeyDisplayText}) disabled.");
        }
    }

    partial void OnSelectedPauseHotkeyDurationChanged(PauseHotkeyDurationOption? value)
    {
        if (_suppressApply || value is null) return;
        Settings.ConditionalPause.PauseHotkeyDuration = value.Key;
        SaveSettings();
    }

    public void BeginRecordingPauseHotkey()
    {
        if (IsRecordingPauseHotkey) return;
        IsRecordingPauseHotkey = true;
        // Temporarily unregister while listening so pressing the current shortcut does not trigger a pause
        TryUpdatePauseHotkeyRegistration?.Invoke(false);
    }

    public void CancelRecordingPauseHotkey()
    {
        if (!IsRecordingPauseHotkey) return;
        IsRecordingPauseHotkey = false;
        if (PauseHotkeyEnabled && TryUpdatePauseHotkeyRegistration is not null && !TryUpdatePauseHotkeyRegistration(true))
        {
            NotifyPauseHotkeyRegistrationFailed();
        }
    }

    public void CommitRecordedPauseHotkey(uint modifiers, uint virtualKey)
    {
        uint cleanMods = modifiers & 0x000F;
        if (virtualKey == 0)
        {
            CancelRecordingPauseHotkey();
            return;
        }

        uint previousMods = PauseHotkeyModifiers;
        uint previousVk = PauseHotkeyVirtualKey;
        string previousDisplay = PauseHotkeyDisplayText;
        string candidateDisplay = FormatHotkey(cleanMods, virtualKey);

        IsRecordingPauseHotkey = false;
        PauseHotkeyModifiers = cleanMods;
        PauseHotkeyVirtualKey = virtualKey;

        if (PauseHotkeyEnabled && TryUpdatePauseHotkeyRegistration is not null && !TryUpdatePauseHotkeyRegistration(true))
        {
            // Conflict with another app: revert cleanly to the previous shortcut
            PauseHotkeyModifiers = previousMods;
            PauseHotkeyVirtualKey = previousVk;
            if (!TryUpdatePauseHotkeyRegistration(true))
            {
                NotifyPauseHotkeyRegistrationFailed();
                return;
            }
            ShowToast($"Could not register {candidateDisplay} — another app may already be using it. Kept {previousDisplay}.");
            return;
        }

        Settings.ConditionalPause.PauseHotkeyModifiers = cleanMods;
        Settings.ConditionalPause.PauseHotkeyVirtualKey = virtualKey;
        PauseHotkeyDisplayText = candidateDisplay;
        OnPropertyChanged(nameof(IsCustomPauseHotkey));
        SaveSettings();
        ShowToast($"Pause shortcut set to {PauseHotkeyDisplayText}.");
    }

    [RelayCommand]
    private void ResetPauseHotkeyToDefault()
    {
        if (IsRecordingPauseHotkey)
            IsRecordingPauseHotkey = false;

        CommitRecordedPauseHotkey(
            ConditionalPauseSettings.DefaultPauseHotkeyModifiers,
            ConditionalPauseSettings.DefaultPauseHotkeyVirtualKey);
    }

    public void NotifyInvalidPauseHotkeyAttempt()
    {
        ShowToast("Include Ctrl, Alt, Shift, or Win (or use F1–F12). Press Esc to cancel.");
    }

    public static string FormatHotkey(uint modifiers, uint virtualKey)
    {
        var parts = new List<string>(5);
        if ((modifiers & 0x0002) != 0) parts.Add("Ctrl");
        if ((modifiers & 0x0001) != 0) parts.Add("Alt");
        if ((modifiers & 0x0004) != 0) parts.Add("Shift");
        if ((modifiers & 0x0008) != 0) parts.Add("Win");

        Key key = KeyInterop.KeyFromVirtualKey((int)virtualKey);
        parts.Add(FormatKeyName(key));
        return string.Join(" + ", parts);
    }

    private static string FormatKeyName(Key key) => key switch
    {
        >= Key.D0 and <= Key.D9 => ((char)('0' + (key - Key.D0))).ToString(),
        >= Key.NumPad0 and <= Key.NumPad9 => $"Num {key - Key.NumPad0}",
        Key.OemPlus => "+",
        Key.OemMinus => "-",
        Key.OemComma => ",",
        Key.OemPeriod => ".",
        Key.OemQuestion => "/",
        Key.OemSemicolon => ";",
        Key.OemQuotes => "'",
        Key.OemOpenBrackets => "[",
        Key.OemCloseBrackets => "]",
        Key.OemPipe => "\\",
        Key.OemTilde => "`",
        Key.Add => "Num +",
        Key.Subtract => "Num -",
        Key.Multiply => "Num *",
        Key.Divide => "Num /",
        Key.Decimal => "Num .",
        Key.PageUp => "Page Up",
        Key.PageDown => "Page Down",
        Key.PrintScreen => "Print Screen",
        Key.Back => "Backspace",
        Key.Return => "Enter",
        Key.Space => "Space",
        Key.Insert => "Insert",
        Key.Delete => "Delete",
        Key.Home => "Home",
        Key.End => "End",
        Key.Pause => "Pause",
        _ => key.ToString()
    };

    public void NotifyPauseHotkeyRegistrationFailed()
    {
        _suppressApply = true;
        try
        {
            PauseHotkeyEnabled = false;
            Settings.ConditionalPause.PauseHotkeyEnabled = false;
            SaveSettings();
        }
        finally
        {
            _suppressApply = false;
        }
        ShowToast($"Could not register {PauseHotkeyDisplayText} — another app may already be using it.");
    }

    public void TriggerPauseHotkey()
    {
        if (!PauseHotkeyEnabled) return;

        // Pressing the pause shortcut while already paused toggles pause off immediately (matching f.lux behavior)
        if (Pause.IsActiveAt(DateTimeOffset.Now))
        {
            if (_preHotkeyWasManual)
            {
                Pause.Mode = PauseMode.None;
                Pause.PauseUntil = null;
                Pause.Label = string.Empty;
                _wasQuickPaused = false;
                IsPaused = false;
                PauseBannerText = string.Empty;
                _preHotkeyWasManual = false;
                SetManualOverride($"Resumed ({PauseHotkeyDisplayText})");

                int? resumeBrightness = null;
                if (IsBrightnessUiVisible)
                {
                    if (_preHotkeyMoodRelativeBrightness.HasValue)
                    {
                        _activeMoodRelativeBrightness = _preHotkeyMoodRelativeBrightness;
                        resumeBrightness = BrightnessHelper.ResolveAbsoluteFromRelative(
                            _preHotkeyMoodRelativeBrightness.Value,
                            ActivePowerBaselinePercent,
                            MinimumScheduleBrightness);
                    }
                    else if (_preHotkeyBrightness.HasValue)
                    {
                        resumeBrightness = _preHotkeyBrightness.Value;
                    }
                }
                _preHotkeyBrightness = null;
                _preHotkeyMoodRelativeBrightness = null;

                ApplyWithOptionalFade(
                    targetEnabled: _preHotkeyEnabled,
                    targetKelvin: _preHotkeyKelvin,
                    targetBrightness: resumeBrightness,
                    useFade: SmoothFadeAutoPause,
                    reason: "Hotkey Resume");
                TrayIconRefreshRequested?.Invoke();
                ShowToast($"Resumed Night Light ({PauseHotkeyDisplayText}).");
                return;
            }

            ResumeFromPause();
            return;
        }

        bool wasFading = _fadeTimer.IsEnabled;
        _preHotkeyWasManual = !SchedulerEnabled || HasManualOverride;
        _preHotkeyEnabled = wasFading ? _fadeTargetEnabled : IsNightLightEnabled;
        _preHotkeyKelvin = wasFading ? _fadeTargetKelvin : Kelvin;
        _preHotkeyBrightness = IsBrightnessUiVisible
            ? (wasFading && _fadeTargetBrightness.HasValue ? _fadeTargetBrightness : BrightnessPercent)
            : null;
        _preHotkeyMoodRelativeBrightness = _activeMoodRelativeBrightness;

        string key = SelectedPauseHotkeyDuration?.Key ?? Settings.ConditionalPause.PauseHotkeyDuration;
        switch (key)
        {
            case "30m":
                PauseForMinutes("30");
                break;
            case "120m":
                PauseForMinutes("120");
                break;
            case "next-phase":
                PauseUntilNextShift();
                break;
            default:
                PauseForMinutes("60");
                break;
        }
    }

    private void OnForegroundChanged(ForegroundAppSnapshot fg)
    {
        _currentForeground = fg;
        UpdateForegroundTelemetry(fg);
        RefreshExcludedAppsList();
        EvaluateAndApplySchedule(forceApply: false);
    }

    private void UpdateForegroundTelemetry(ForegroundAppSnapshot fg)
    {
        if (fg.IsDesktopOrShell || string.IsNullOrWhiteSpace(fg.ProcessName))
        {
            ForegroundTelemetryText = "Desktop / Windows Shell (always ignored)";
            return;
        }

        string mode = fg.IsFullscreen ? "Fullscreen" : "Windowed";
        ForegroundTelemetryText = $"{fg.ProcessName}  ·  {mode}";
    }

    partial void OnDefaultActiveProfileChanged(ScheduleProfile? value)
    {
        if (value is null || _suppressApply) return;
        Settings.ActiveDefaultProfileId = value.Id;
        SaveSettings();
        ClearManualOverride();
        EvaluateAndApplySchedule(forceApply: true);
    }

    partial void OnSelectedProfileChanged(ScheduleProfile? value)
    {
        if (value is null) return;
        EditableProfileName = value.Name;
        EditableProfileDescription = value.Description;
        SetSingleSelectedDay(SelectedDay);
        RefreshSelectedDayEditor();
    }

    partial void OnSelectedDayChanged(DayOfWeek value)
    {
        if (!MultiDayEditEnabled)
        {
            SetSingleSelectedDay(value);
        }
        RefreshSelectedDayEditor();
    }

    partial void OnMultiDayEditEnabledChanged(bool value)
    {
        if (!value)
        {
            SetSingleSelectedDay(SelectedDay);
            RefreshSelectedDayEditor();
        }
        else
        {
            UpdateSelectedDaySelectionFlags();
            ShowToast("Multi-day mode ON — select or clear days, then click Save to apply to all selected days.");
        }
    }

    partial void OnHasAnySelectedDaysChanged(bool value)
    {
        OnPropertyChanged(nameof(HasNoSelectedDays));
        OnPropertyChanged(nameof(ShowClearDaysButton));
    }

    partial void OnSelectedDayUseScheduleChanged(bool value)
    {
        if (SelectedProfile is null || _suppressApply) return;
        SelectedProfile.GetDay(SelectedDay).UseSchedule = value;
        HasUnsavedScheduleChanges = true;
        RefreshEditorCurve();
    }

    private void TickScheduler()
    {
        CurrentHourOfDay = DateTime.Now.TimeOfDay.TotalHours;

        if (Pause.Mode != PauseMode.None && !Pause.IsActiveAt(DateTimeOffset.Now))
        {
            Pause.Mode = PauseMode.None;
            Pause.PauseUntil = null;
            Pause.Label = string.Empty;
            ClearManualOverride();
        }

        if (_manualOverrideUntilLocal.HasValue && DateTime.Now >= _manualOverrideUntilLocal.Value)
        {
            ClearManualOverride();
        }

        if (_brightnessOverrideUntilLocal.HasValue && DateTime.Now >= _brightnessOverrideUntilLocal.Value)
        {
            _brightnessOverrideUntilLocal = null;
        }

        EvaluateAndApplySchedule(forceApply: false);
    }

    private void EvaluateAndApplySchedule(bool forceApply)
    {
        var now = DateTime.Now;
        int? brightnessBaseline = IsBrightnessUiVisible ? ActivePowerBaselinePercent : null;
        var eval = ScheduleEvaluator.Evaluate(Settings, now, Pause, _currentForeground, brightnessBaseline, ActivePowerBaselinePercent);

        ActiveProfileName = eval.ActiveProfileName;
        ActiveDateRuleBadge = eval.ActiveDateRuleLabel is not null
            ? $"Calendar Override: {eval.ActiveDateRuleLabel}"
            : string.Empty;

        IsPaused = eval.IsPaused;
        if (IsPaused && Pause.PauseUntil.HasValue)
        {
            var remaining = Pause.PauseUntil.Value - DateTimeOffset.Now;
            string remText = remaining.TotalHours >= 1
                ? $"{(int)remaining.TotalHours}h {remaining.Minutes:D2}m left"
                : $"{Math.Max(1, (int)Math.Ceiling(remaining.TotalMinutes))}m left";
            PauseBannerText = $"{Pause.Label} · Resumes {Pause.PauseUntil.Value.LocalDateTime:h:mm tt} ({remText})";
        }
        else
        {
            PauseBannerText = string.Empty;
        }

        IsConditionallySuppressed = eval.IsConditionallySuppressed;
        ConditionalSuppressionBanner = eval.IsConditionallySuppressed
            ? $"Auto-Paused · {eval.ConditionalSuppressionReason}"
            : string.Empty;

        string nextBrightTag = IsBrightnessUiVisible && eval.NextTargetBrightnessPercent.HasValue
            ? $" · ☀ {eval.NextTargetBrightnessPercent.Value}%"
            : string.Empty;
        NextTransitionSummary = eval.NextTransitionLocal.HasValue
            ? $"Next: {eval.NextPhaseLabel} ({(eval.NextTargetEnabled == true ? $"{eval.NextTargetKelvin}K" : "OFF")}{nextBrightTag}) at {eval.NextTransitionLocal.Value:h:mm tt}"
            : "No upcoming transition";

        CurrentPhaseSummary = IsPaused
            ? Pause.Label
            : IsConditionallySuppressed
                ? ConditionalSuppressionBanner
                : SchedulerEnabled
                    ? (HasManualOverride ? ManualOverrideBanner : eval.CurrentPhaseLabel)
                    : "Scheduler Paused (Manual Mode)";

        RefreshTodayCurve();

        // Conditional Auto-Pause (Fullscreen / Excluded Apps) works in BOTH Scheduled and Manual modes!
        if (eval.IsConditionallySuppressed)
        {
            if (!_wasConditionallySuppressed)
            {
                bool wasFading = _fadeTimer.IsEnabled;
                bool priorEnabled = wasFading ? _fadeTargetEnabled : IsNightLightEnabled;
                int priorKelvin = wasFading ? _fadeTargetKelvin : Kelvin;
                int? priorBrightness = IsBrightnessUiVisible
                    ? (wasFading && _fadeTargetBrightness.HasValue ? _fadeTargetBrightness : BrightnessPercent)
                    : null;

                CancelActiveFade();
                _preSuppressionEnabled = priorEnabled;
                _preSuppressionKelvin = priorKelvin;
                _preSuppressionBrightness = priorBrightness;
                _wasConditionallySuppressed = true;

                int? restoreBrightness = IsBrightnessUiVisible && (_preManagedBrightness.HasValue || _activeMoodRelativeBrightness.HasValue)
                    ? ActivePowerBaselinePercent
                    : null;
                ApplyWithOptionalFade(
                    targetEnabled: false,
                    targetKelvin: ColorTemperature.MaxKelvin,
                    targetBrightness: restoreBrightness,
                    useFade: SmoothFadeAutoPause,
                    reason: $"Auto-Pause ({eval.ConditionalSuppressionReason})");
            }
            else if (!_fadeTimer.IsEnabled)
            {
                ApplyFromScheduler(enabled: false, kelvin: Kelvin, reason: $"Auto-Pause ({eval.ConditionalSuppressionReason})");
            }

            TrayIconRefreshRequested?.Invoke();
            return;
        }

        if (_wasConditionallySuppressed)
        {
            _wasConditionallySuppressed = false;
            if (!SchedulerEnabled || HasManualOverride)
            {
                // Restore user's pre-suppression manual/mood state cleanly (with optional smooth fade)
                int? restoreBright = null;
                if (IsBrightnessUiVisible)
                {
                    restoreBright = _activeMoodRelativeBrightness.HasValue
                        ? BrightnessHelper.ResolveAbsoluteFromRelative(_activeMoodRelativeBrightness.Value, ActivePowerBaselinePercent, MinimumScheduleBrightness)
                        : _preSuppressionBrightness;
                }
                _preSuppressionBrightness = null;
                ApplyWithOptionalFade(
                    targetEnabled: _preSuppressionEnabled,
                    targetKelvin: _preSuppressionKelvin,
                    targetBrightness: restoreBright,
                    useFade: SmoothFadeAutoPause,
                    reason: "Auto-Pause Ended (Restored)");
                TrayIconRefreshRequested?.Invoke();
                return;
            }

            _preSuppressionBrightness = null;
            if (eval.HasActiveSchedule && !IsPaused)
            {
                int? targetBright = null;
                if (IsBrightnessUiVisible && eval.TargetBrightnessPercent.HasValue && !_brightnessOverrideUntilLocal.HasValue)
                {
                    CapturePreManagedBrightnessIfNeeded();
                    _scheduleManagingBrightness = true;
                    targetBright = eval.TargetBrightnessPercent.Value;
                }

                ApplyWithOptionalFade(
                    targetEnabled: eval.TargetEnabled,
                    targetKelvin: eval.TargetKelvin,
                    targetBrightness: targetBright,
                    useFade: SmoothFadeAutoPause,
                    reason: $"Auto-Pause Ended ({eval.ActiveProfileName})");
                TrayIconRefreshRequested?.Invoke();
                return;
            }
            forceApply = true;
        }

        if (_fadeTimer.IsEnabled && !forceApply) return;

        if (!SchedulerEnabled)
        {
            // Even in Manual Mode, Quick Pause can still smoothly fade to daylight & restore brightness
            if (IsPaused)
            {
                if (!_wasQuickPaused)
                {
                    _wasQuickPaused = true;
                    int? restoreBrightness = IsBrightnessUiVisible && (_preManagedBrightness.HasValue || _activeMoodRelativeBrightness.HasValue)
                        ? ActivePowerBaselinePercent
                        : null;
                    _scheduleManagingBrightness = false;
                    ApplyWithOptionalFade(
                        targetEnabled: false,
                        targetKelvin: ColorTemperature.MaxKelvin,
                        targetBrightness: restoreBrightness,
                        useFade: SmoothFadeAutoPause,
                        reason: "Pause Active");
                    TrayIconRefreshRequested?.Invoke();
                }
            }
            else
            {
                _wasQuickPaused = false;
            }
            return;
        }

        if (IsPaused)
        {
            if (!_wasQuickPaused)
            {
                _wasQuickPaused = true;
                int? restoreBrightness = IsBrightnessUiVisible && (_preManagedBrightness.HasValue || _activeMoodRelativeBrightness.HasValue)
                    ? ActivePowerBaselinePercent
                    : null;
                _scheduleManagingBrightness = false;
                ApplyWithOptionalFade(
                    targetEnabled: false,
                    targetKelvin: ColorTemperature.MaxKelvin,
                    targetBrightness: restoreBrightness,
                    useFade: SmoothFadeAutoPause,
                    reason: "Pause Active");
                TrayIconRefreshRequested?.Invoke();
            }
            else if (!_fadeTimer.IsEnabled)
            {
                ApplyFromScheduler(enabled: false, kelvin: Kelvin, reason: "Pause Active");
            }
            return;
        }

        if (_wasQuickPaused)
        {
            _wasQuickPaused = false;
            if (eval.HasActiveSchedule && !HasManualOverride)
            {
                int? targetBright = null;
                if (IsBrightnessUiVisible && eval.TargetBrightnessPercent.HasValue && !_brightnessOverrideUntilLocal.HasValue)
                {
                    CapturePreManagedBrightnessIfNeeded();
                    _scheduleManagingBrightness = true;
                    targetBright = eval.TargetBrightnessPercent.Value;
                }

                ApplyWithOptionalFade(
                    targetEnabled: eval.TargetEnabled,
                    targetKelvin: eval.TargetKelvin,
                    targetBrightness: targetBright,
                    useFade: SmoothFadeAutoPause,
                    reason: $"Pause Ended ({eval.ActiveProfileName})");
                TrayIconRefreshRequested?.Invoke();
                return;
            }
        }

        if (HasManualOverride && !forceApply) return;

        if (eval.HasActiveSchedule)
        {
            ApplyFromScheduler(eval.TargetEnabled, eval.TargetKelvin, reason: $"Schedule ({eval.ActiveProfileName})", forceCommit: forceApply);

            if (IsBrightnessUiVisible)
            {
                if (eval.TargetBrightnessPercent.HasValue)
                {
                    if (!_brightnessOverrideUntilLocal.HasValue || forceApply)
                    {
                        CapturePreManagedBrightnessIfNeeded();
                        _scheduleManagingBrightness = true;
                        ApplyBrightnessFromSchedulerOrFade(eval.TargetBrightnessPercent.Value);
                    }
                }
                else if (_scheduleManagingBrightness)
                {
                    _scheduleManagingBrightness = false;
                    if (_preManagedBrightness.HasValue && !_brightnessOverrideUntilLocal.HasValue)
                    {
                        int restore = _preManagedBrightness.Value;
                        _preManagedBrightness = null;
                        ApplyBrightnessFromSchedulerOrFade(restore);
                    }
                    else
                    {
                        _preManagedBrightness = null;
                    }
                }
            }
        }
    }

    private void ApplyWithOptionalFade(bool targetEnabled, int targetKelvin, int? targetBrightness, bool useFade, string reason)
    {
        CancelActiveFade();

        int? effectiveTargetBrightness = IsBrightnessUiVisible && targetBrightness.HasValue
            ? BrightnessHelper.ClampManual(targetBrightness.Value)
            : null;

        if (!useFade || AutoPauseFadeSeconds <= 0)
        {
            ApplyFromScheduler(targetEnabled, targetKelvin, reason);
            ApplyBrightnessFromSchedulerOrFade(effectiveTargetBrightness);
            return;
        }

        int startK = IsNightLightEnabled ? Kelvin : ColorTemperature.MaxKelvin;
        int endK = targetEnabled ? ColorTemperature.ClampKelvin(targetKelvin) : ColorTemperature.MaxKelvin;

        bool needsWarmthFade = Math.Abs(endK - startK) >= 60 || IsNightLightEnabled != targetEnabled;
        bool needsBrightnessFade = effectiveTargetBrightness.HasValue && Math.Abs(effectiveTargetBrightness.Value - BrightnessPercent) >= 2;

        if (!needsWarmthFade && !needsBrightnessFade)
        {
            ApplyFromScheduler(targetEnabled, targetKelvin, reason);
            ApplyBrightnessFromSchedulerOrFade(effectiveTargetBrightness);
            return;
        }

        _fadeStartUtc = DateTime.UtcNow;
        _fadeDurationMs = Math.Clamp(AutoPauseFadeSeconds, 1, 10) * 1000.0;
        _lastFadeBrightnessUtc = DateTime.MinValue;
        _fadeStartKelvin = startK;
        _fadeTargetKelvin = endK;
        _fadeTargetEnabled = targetEnabled;
        _fadeStartBrightness = needsBrightnessFade ? BrightnessPercent : null;
        _fadeTargetBrightness = needsBrightnessFade ? effectiveTargetBrightness : null;
        _fadeReason = reason;
        _fadeTimer.Start();
    }

    private void TickSmoothFade()
    {
        double elapsed = (DateTime.UtcNow - _fadeStartUtc).TotalMilliseconds;
        double t = Math.Clamp(elapsed / _fadeDurationMs, 0.0, 1.0);
        // Smooth ease-in-out curve for natural eye comfort
        double eased = t < 0.5 ? 2 * t * t : 1 - Math.Pow(-2 * t + 2, 2) / 2.0;

        if (t >= 1.0)
        {
            _fadeTimer.Stop();
            ApplyFromScheduler(_fadeTargetEnabled, _fadeTargetKelvin, _fadeReason, forceCommit: true);
            if (_fadeTargetBrightness.HasValue)
            {
                int finalBright = _fadeTargetBrightness.Value;
                _fadeStartBrightness = null;
                _fadeTargetBrightness = null;
                ApplyBrightnessFromSchedulerOrFade(finalBright);
            }
            return;
        }

        int stepKelvin = ColorTemperature.ClampKelvin((int)Math.Round(_fadeStartKelvin + (_fadeTargetKelvin - _fadeStartKelvin) * eased));
        bool stepEnabled = stepKelvin < ColorTemperature.MaxKelvin - 40;

        // Animate UI orb & slider smoothly alongside the hardware preview stream
        _suppressApply = true;
        try
        {
            IsNightLightEnabled = stepEnabled;
            Kelvin = stepKelvin;
            StrengthPercent = ColorTemperature.KelvinToStrengthPercent(stepKelvin);
            UpdateAmbientVisuals();
        }
        finally
        {
            _suppressApply = false;
        }

        _nightLightService.ApplyLivePreview(stepKelvin, DisableWindowsBuiltInSchedule);

        if (_fadeStartBrightness.HasValue && _fadeTargetBrightness.HasValue &&
            (DateTime.UtcNow - _lastFadeBrightnessUtc).TotalMilliseconds >= 200)
        {
            _lastFadeBrightnessUtc = DateTime.UtcNow;
            int stepBright = (int)Math.Round(_fadeStartBrightness.Value + (_fadeTargetBrightness.Value - _fadeStartBrightness.Value) * eased);
            ApplyBrightnessFromSchedulerOrFade(stepBright);
        }
    }

    private void CancelActiveFade()
    {
        if (_fadeTimer.IsEnabled)
            _fadeTimer.Stop();
        _fadeStartBrightness = null;
        _fadeTargetBrightness = null;
    }

    private void ApplyFromScheduler(bool enabled, int kelvin, string reason, bool forceCommit = false)
    {
        bool needsChange = forceCommit
                           || IsNightLightEnabled != enabled
                           || (enabled && Math.Abs(Kelvin - kelvin) >= 15);
        if (!needsChange) return;

        _suppressApply = true;
        try
        {
            IsNightLightEnabled = enabled;
            if (enabled)
            {
                Kelvin = ColorTemperature.ClampKelvin(kelvin);
                StrengthPercent = ColorTemperature.KelvinToStrengthPercent(Kelvin);
            }
            UpdateAmbientVisuals();
        }
        finally
        {
            _suppressApply = false;
        }

        _nightLightService.ApplyState(
            enabled: enabled,
            kelvin: enabled ? Kelvin : null,
            disableWindowsSchedule: DisableWindowsBuiltInSchedule,
            reason: reason);
        TrayIconRefreshRequested?.Invoke();
    }

    private void SetManualOverride(string reason)
    {
        if (!SchedulerEnabled) return;
        var eval = ScheduleEvaluator.Evaluate(Settings, DateTime.Now, Pause);
        _manualOverrideUntilLocal = eval.NextTransitionLocal ?? DateTime.Now.AddHours(2);
        _manualOverrideReason = reason;
        HasManualOverride = true;
        ManualOverrideBanner = $"{reason} · Resumes schedule at {_manualOverrideUntilLocal.Value:h:mm tt}";
    }

    [RelayCommand]
    private void ClearManualOverride()
    {
        ClearManualOverrideInternal();
        if (IsBrightnessUiVisible && _preManagedBrightness.HasValue)
        {
            // If returning from a Mood with brightness to a schedule phase without brightness, restore prior brightness
            var eval = ScheduleEvaluator.Evaluate(Settings, DateTime.Now, Pause, _currentForeground);
            if (!eval.TargetBrightnessPercent.HasValue)
            {
                int restore = _preManagedBrightness.Value;
                _preManagedBrightness = null;
                _scheduleManagingBrightness = false;
                ApplyBrightnessFromSchedulerOrFade(restore);
            }
        }
        EvaluateAndApplySchedule(forceApply: true);
    }

    // --- Pause Commands ---
    [RelayCommand]
    private void PauseForMinutes(string minutesStr)
    {
        if (!int.TryParse(minutesStr, out int mins) || mins <= 0) return;
        Pause.Mode = PauseMode.Timed;
        Pause.PauseUntil = DateTimeOffset.Now.AddMinutes(mins);
        Pause.Label = mins >= 60 ? $"Paused for {mins / 60}h" : $"Paused for {mins}m";
        ClearManualOverrideInternal();
        EvaluateAndApplySchedule(forceApply: true);
        ShowToast($"{Pause.Label} — Night Light paused safely.");
    }

    [RelayCommand]
    private void PauseUntilNextShift()
    {
        var eval = ScheduleEvaluator.Evaluate(Settings, DateTime.Now, null);
        var until = eval.NextTransitionLocal ?? DateTime.Now.AddHours(3);
        Pause.Mode = PauseMode.UntilNextTransition;
        Pause.PauseUntil = new DateTimeOffset(until);
        Pause.Label = "Paused until next shift";
        ClearManualOverrideInternal();
        EvaluateAndApplySchedule(forceApply: true);
        ShowToast($"Paused until {until:h:mm tt}.");
    }

    [RelayCommand]
    private void PauseUntilTomorrow()
    {
        var tomorrow = DateTime.Today.AddDays(1).AddHours(7);
        Pause.Mode = PauseMode.UntilTomorrow;
        Pause.PauseUntil = new DateTimeOffset(tomorrow);
        Pause.Label = "Paused until tomorrow";
        ClearManualOverrideInternal();
        EvaluateAndApplySchedule(forceApply: true);
        ShowToast("Paused until tomorrow morning.");
    }

    [RelayCommand]
    private void ResumeFromPause()
    {
        Pause.Mode = PauseMode.None;
        Pause.PauseUntil = null;
        Pause.Label = string.Empty;
        ClearManualOverrideInternal();
        EvaluateAndApplySchedule(forceApply: true);
        ShowToast("Schedule resumed.");
    }

    private void ClearManualOverrideInternal()
    {
        _manualOverrideUntilLocal = null;
        _manualOverrideReason = null;
        _brightnessOverrideUntilLocal = null;
        HasManualOverride = false;
        ManualOverrideBanner = string.Empty;
    }

    [RelayCommand]
    private void ToggleNightLight() => IsNightLightEnabled = !IsNightLightEnabled;

    // --- Navigation Commands ---
    [RelayCommand]
    private void Navigate(string sectionName)
    {
        if (Enum.TryParse<NavSection>(sectionName, out var section))
            CurrentSection = section;
    }

    // --- Profile Management Commands ---
    [RelayCommand]
    private void CreateNewProfile()
    {
        var baseProfile = SelectedProfile ?? Settings.Profiles.First();
        var created = baseProfile.Clone($"Custom Profile {Settings.Profiles.Count + 1}");
        created.Description = "Custom weekly schedule profile.";
        Settings.Profiles.Add(created);
        Profiles.Add(created);
        SelectedProfile = created;
        SaveSettings();
        ShowToast($"Created profile \"{created.Name}\".");
    }

    [RelayCommand]
    private void DuplicateSelectedProfile()
    {
        if (SelectedProfile is null) return;
        var copy = SelectedProfile.Clone($"{SelectedProfile.Name} (Copy)");
        Settings.Profiles.Add(copy);
        Profiles.Add(copy);
        SelectedProfile = copy;
        SaveSettings();
        ShowToast($"Duplicated profile as \"{copy.Name}\".");
    }

    [RelayCommand]
    private void SaveProfileDetails()
    {
        if (SelectedProfile is null) return;
        if (!string.IsNullOrWhiteSpace(EditableProfileName))
            SelectedProfile.Name = EditableProfileName.Trim();
        SelectedProfile.Description = EditableProfileDescription.Trim();

        // Refresh display bindings
        int idx = Profiles.IndexOf(SelectedProfile);
        if (idx >= 0)
        {
            var p = SelectedProfile;
            Profiles.RemoveAt(idx);
            Profiles.Insert(idx, p);
            SelectedProfile = p;
        }
        RefreshDateRulesList();
        SaveSettings();
        EvaluateAndApplySchedule(forceApply: false);
        ShowToast($"Saved \"{SelectedProfile.Name}\".");
    }

    [RelayCommand]
    private void SetSelectedAsDefaultProfile()
    {
        if (SelectedProfile is null) return;
        DefaultActiveProfile = SelectedProfile;
        Settings.ActiveDefaultProfileId = SelectedProfile.Id;
        SaveSettings();
        ClearManualOverride();
        ShowToast($"\"{SelectedProfile.Name}\" is now your default active schedule.");
    }

    [RelayCommand]
    private void RequestDeleteProfile()
    {
        if (SelectedProfile is null) return;
        if (Settings.Profiles.Count <= 1)
        {
            ShowToast("You must keep at least one schedule profile.");
            return;
        }

        int ruleCount = Settings.DateRules.Count(r => r.ProfileId == SelectedProfile.Id);
        DeleteProfileDialogTitle = $"Delete \"{SelectedProfile.Name}\"?";
        DeleteProfileDialogDetail = ruleCount > 0
            ? $"This will permanently delete \"{SelectedProfile.Name}\" along with {ruleCount} calendar date {(ruleCount == 1 ? "rule" : "rules")} assigned to it. This action cannot be undone."
            : $"This will permanently delete \"{SelectedProfile.Name}\" and its 7-day schedule. This action cannot be undone.";
        IsDeleteProfileDialogOpen = true;
    }

    [RelayCommand]
    private void CancelDeleteProfile()
    {
        IsDeleteProfileDialogOpen = false;
    }

    [RelayCommand]
    private void ConfirmDeleteProfile()
    {
        IsDeleteProfileDialogOpen = false;
        DeleteSelectedProfile();
    }

    [RelayCommand]
    private void DeleteSelectedProfile()
    {
        if (SelectedProfile is null) return;
        if (Settings.Profiles.Count <= 1)
        {
            ShowToast("You must keep at least one schedule profile.");
            return;
        }

        string name = SelectedProfile.Name;
        string id = SelectedProfile.Id;
        Settings.Profiles.Remove(SelectedProfile);
        Settings.DateRules.RemoveAll(r => r.ProfileId == id);
        if (Settings.ActiveDefaultProfileId == id)
            Settings.ActiveDefaultProfileId = Settings.Profiles[0].Id;

        SaveSettings();
        ReloadCollections();
        EvaluateAndApplySchedule(forceApply: true);
        ShowToast($"Deleted profile \"{name}\".");
    }

    // --- 7-Day Stop Editor Commands ---
    private void InitializeWeekDayPills()
    {
        WeekDayPills.Clear();
        (DayOfWeek Day, string Label)[] ordered =
        {
            (DayOfWeek.Monday, "Mon"),
            (DayOfWeek.Tuesday, "Tue"),
            (DayOfWeek.Wednesday, "Wed"),
            (DayOfWeek.Thursday, "Thu"),
            (DayOfWeek.Friday, "Fri"),
            (DayOfWeek.Saturday, "Sat"),
            (DayOfWeek.Sunday, "Sun")
        };

        foreach (var (day, label) in ordered)
        {
            WeekDayPills.Add(new DayPillViewModel(day, label, day == SelectedDay));
        }

        UpdateSelectedDaySelectionFlags();
    }

    private void SetSingleSelectedDay(DayOfWeek day)
    {
        foreach (var pill in WeekDayPills)
            pill.IsSelected = pill.Day == day;
        UpdateSelectedDaySelectionFlags();
    }

    private void UpdateSelectedDaySelectionFlags()
    {
        var active = WeekDayPills.Where(p => p.IsSelected).ToList();
        HasAnySelectedDays = active.Count > 0;
        OnPropertyChanged(nameof(ShowClearDaysButton));

        ScheduleEditingTargetLabel = active.Count switch
        {
            0 => string.Empty,
            1 => $"Editing: {active[0].Day}",
            _ => $"Saving will apply to: {string.Join(", ", active.Select(p => p.ShortLabel))}"
        };
    }

    [RelayCommand]
    private void ClearSelectedDays()
    {
        foreach (var pill in WeekDayPills)
            pill.IsSelected = false;
        SelectedDayStops.Clear();
        EditorCurveSamples = Array.Empty<CurveSamplePoint>();
        HasUnsavedScheduleChanges = false;
        UpdateSelectedDaySelectionFlags();
    }

    [RelayCommand]
    private void ClickDayPill(DayPillViewModel? pill)
    {
        if (pill is null) return;

        if (!MultiDayEditEnabled)
        {
            SetSingleSelectedDay(pill.Day);
            if (SelectedDay != pill.Day)
                SelectedDay = pill.Day;
            else
                RefreshSelectedDayEditor();
            return;
        }

        if (pill.IsSelected)
        {
            // Allow deselecting every day (down to 0) so the user can cleanly pick a fresh set of days
            pill.IsSelected = false;
            var remaining = WeekDayPills.Where(p => p.IsSelected).ToList();
            if (remaining.Count == 0)
            {
                SelectedDayStops.Clear();
                EditorCurveSamples = Array.Empty<CurveSamplePoint>();
                HasUnsavedScheduleChanges = false;
            }
            else if (SelectedDay == pill.Day)
            {
                SelectedDay = remaining[0].Day;
            }
            UpdateSelectedDaySelectionFlags();
            return;
        }

        bool wasEmpty = !WeekDayPills.Any(p => p.IsSelected);
        pill.IsSelected = true;
        UpdateSelectedDaySelectionFlags();

        if (wasEmpty)
        {
            // First day selected from empty state: load its saved schedule into the editor draft
            if (SelectedDay != pill.Day)
                SelectedDay = pill.Day;
            else
                RefreshSelectedDayEditor();
        }
        else if (SelectedProfile is not null)
        {
            // Adding another day to an existing selection does not overwrite its saved schedule
            // until the user clicks Save — mark unsaved if its saved schedule differs from the current draft.
            var target = SelectedProfile.GetDay(pill.Day);
            var draftDay = BuildDraftDaySchedule(pill.Day);
            if (!AreDaySchedulesEqual(draftDay, target))
            {
                HasUnsavedScheduleChanges = true;
            }
        }
    }

    [RelayCommand]
    private void SelectDay(string dayName)
    {
        if (Enum.TryParse<DayOfWeek>(dayName, out var day))
            SelectedDay = day;
    }

    [RelayCommand]
    private void AddStopToSelectedDay()
    {
        if (SelectedProfile is null || !HasAnySelectedDays) return;

        var stop = new ScheduleStop
        {
            Label = "Evening Shift",
            MinuteOfDay = 20 * 60,
            Enabled = true,
            Kelvin = 3000,
            TransitionMinutes = 20
        };

        var vm = CreateStopItemViewModel(stop);
        SelectedDayStops.Add(vm);
        ClampAllDraftFades();
        HasUnsavedScheduleChanges = true;
        RefreshEditorCurve();
    }

    [RelayCommand]
    private void RemoveStop(StopItemViewModel? item)
    {
        if (item is null || SelectedProfile is null || !HasAnySelectedDays) return;
        SelectedDayStops.Remove(item);
        ClampAllDraftFades();
        HasUnsavedScheduleChanges = true;
        RefreshEditorCurve();
    }

    public void ReorderStop(StopItemViewModel source, StopItemViewModel target)
    {
        if (source == target) return;
        int oldIndex = SelectedDayStops.IndexOf(source);
        int newIndex = SelectedDayStops.IndexOf(target);
        if (oldIndex < 0 || newIndex < 0 || oldIndex == newIndex) return;

        SelectedDayStops.Move(oldIndex, newIndex);
        HasUnsavedScheduleChanges = true;
    }

    private StopItemViewModel CreateStopItemViewModel(ScheduleStop draft) =>
        new(draft, StopMoodOptions, () => MinimumScheduleBrightness, () => ActivePowerBaselinePercent, GetMaxFadeMinutesForStop, OnStopEdited, ClampAllDraftFades);

    private int GetMaxFadeMinutesForStop(StopItemViewModel stop)
    {
        int stopMin = Math.Clamp(stop.Model.MinuteOfDay, 0, 1439);
        int prevMin = 0; // Start of day (00:00) if no earlier phase exists
        foreach (var other in SelectedDayStops)
        {
            if (ReferenceEquals(other, stop)) continue;
            int otherMin = Math.Clamp(other.Model.MinuteOfDay, 0, 1439);
            if (otherMin <= stopMin && otherMin > prevMin)
                prevMin = otherMin;
        }
        return Math.Clamp(stopMin - prevMin, 0, 180);
    }

    private void ClampAllDraftFades()
    {
        foreach (var s in SelectedDayStops)
            s.ClampFadeToAllowedRange();
    }

    [RelayCommand]
    private void SaveDaySchedule()
    {
        if (SelectedProfile is null) return;
        var activePills = WeekDayPills.Where(p => p.IsSelected).ToList();
        if (activePills.Count == 0) return;

        var draftDay = BuildDraftDaySchedule(SelectedDay);
        foreach (var pill in activePills)
        {
            CloneDaySchedule(draftDay, SelectedProfile.GetDay(pill.Day));
        }

        HasUnsavedScheduleChanges = false;
        SaveSettings();
        RefreshSelectedDayEditor();
        RefreshTodayCurve();

        // If today's active profile was saved (including updating Fade time mid-transition),
        // clear manual/brightness overrides and cancel any running short fade so the new schedule
        // transition progress takes effect immediately and stays active on subsequent ticks.
        var (activeTodayProfile, _) = ScheduleEvaluator.ResolveProfileForDate(Settings, DateOnly.FromDateTime(DateTime.Now));
        bool editedActiveToday = activeTodayProfile is not null
                                 && string.Equals(activeTodayProfile.Id, SelectedProfile.Id, StringComparison.OrdinalIgnoreCase)
                                 && activePills.Any(p => p.Day == DateTime.Now.DayOfWeek);
        if (editedActiveToday && SchedulerEnabled && !IsPaused && !IsConditionallySuppressed)
        {
            CancelActiveFade();
            ClearManualOverrideInternal();
        }

        EvaluateAndApplySchedule(forceApply: true);

        string daysSummary = activePills.Count == 1
            ? activePills[0].Day.ToString()
            : string.Join(", ", activePills.Select(p => p.ShortLabel));
        if (editedActiveToday && CurrentPhaseSummary.Contains("Fading", StringComparison.OrdinalIgnoreCase))
        {
            ShowToast($"Saved schedule for {daysSummary} · Active transition updated ({CurrentPhaseSummary}).");
        }
        else
        {
            ShowToast($"Saved schedule for {daysSummary}.");
        }
    }

    private DaySchedule BuildDraftDaySchedule(DayOfWeek day) => new()
    {
        Day = day,
        UseSchedule = true,
        Stops = SelectedDayStops
            .Select(s => s.Model)
            .Select(s => new ScheduleStop
            {
                Id = Guid.NewGuid().ToString("N")[..8],
                Label = s.Label,
                MinuteOfDay = s.MinuteOfDay,
                Enabled = s.Enabled,
                Kelvin = s.Kelvin,
                TransitionMinutes = s.TransitionMinutes,
                PresetId = s.PresetId,
                BrightnessPercent = s.BrightnessPercent
            })
            .ToList()
    };

    private static void CloneDaySchedule(DaySchedule src, DaySchedule dst)
    {
        dst.UseSchedule = src.UseSchedule;
        dst.Stops = src.Stops.Select(s => new ScheduleStop
        {
            Id = Guid.NewGuid().ToString("N")[..8],
            Label = s.Label,
            MinuteOfDay = s.MinuteOfDay,
            Enabled = s.Enabled,
            Kelvin = s.Kelvin,
            TransitionMinutes = s.TransitionMinutes,
            PresetId = s.PresetId,
            BrightnessPercent = s.BrightnessPercent
        }).ToList();
    }

    private static bool AreDaySchedulesEqual(DaySchedule a, DaySchedule b)
    {
        if (a.UseSchedule != b.UseSchedule) return false;
        var aStops = a.Stops.OrderBy(s => s.MinuteOfDay).ToList();
        var bStops = b.Stops.OrderBy(s => s.MinuteOfDay).ToList();
        if (aStops.Count != bStops.Count) return false;

        for (int i = 0; i < aStops.Count; i++)
        {
            var s1 = aStops[i];
            var s2 = bStops[i];
            if (s1.MinuteOfDay != s2.MinuteOfDay
                || s1.Enabled != s2.Enabled
                || s1.Kelvin != s2.Kelvin
                || s1.TransitionMinutes != s2.TransitionMinutes
                || s1.BrightnessPercent != s2.BrightnessPercent
                || !string.Equals(s1.Label, s2.Label, StringComparison.Ordinal)
                || !string.Equals(s1.PresetId, s2.PresetId, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }
        return true;
    }

    // --- Calendar Date Profile Rules Commands ---
    [RelayCommand]
    private void EditDateRule(DateRuleItemViewModel? ruleVm)
    {
        if (ruleVm is null) return;
        _editingDateRule = ruleVm.Model;
        IsEditingDateRule = true;

        NewDateRuleLabel = ruleVm.Model.Label;
        NewDateRuleProfile = Profiles.FirstOrDefault(p => p.Id == ruleVm.Model.ProfileId)
                             ?? SelectedProfile
                             ?? Profiles.FirstOrDefault();

        if (ruleVm.Model.TryGetRange(out var start, out var end))
        {
            NewDateRuleStart = start.ToDateTime(TimeOnly.MinValue);
            NewDateRuleEnd = end.ToDateTime(TimeOnly.MinValue);
        }

        ShowToast($"Editing \"{ruleVm.Label}\" — adjust details above and click Save.");
    }

    [RelayCommand]
    private void CancelEditDateRule()
    {
        _editingDateRule = null;
        IsEditingDateRule = false;
        NewDateRuleLabel = "Holiday Schedule";
        NewDateRuleStart = DateTime.Today;
        NewDateRuleEnd = DateTime.Today.AddDays(2);
        NewDateRuleProfile = SelectedProfile ?? Profiles.FirstOrDefault();
    }

    [RelayCommand]
    private void AddDateProfileRule()
    {
        var profile = NewDateRuleProfile ?? SelectedProfile ?? Settings.Profiles.FirstOrDefault();
        if (profile is null) return;

        var start = DateOnly.FromDateTime(NewDateRuleStart ?? DateTime.Today);
        var end = DateOnly.FromDateTime(NewDateRuleEnd ?? NewDateRuleStart ?? DateTime.Today);
        if (end < start) (start, end) = (end, start);

        string resolvedLabel = string.IsNullOrWhiteSpace(NewDateRuleLabel)
            ? $"{profile.Name} Dates"
            : NewDateRuleLabel.Trim();

        if (_editingDateRule is not null && Settings.DateRules.Contains(_editingDateRule))
        {
            _editingDateRule.Label = resolvedLabel;
            _editingDateRule.ProfileId = profile.Id;
            _editingDateRule.StartDateIso = start.ToString("yyyy-MM-dd");
            _editingDateRule.EndDateIso = end.ToString("yyyy-MM-dd");

            string updatedRange = $"{_editingDateRule.StartDateIso} → {_editingDateRule.EndDateIso}";
            _editingDateRule = null;
            IsEditingDateRule = false;

            SaveSettings();
            RefreshDateRulesList();
            EvaluateAndApplySchedule(forceApply: true);
            ShowToast($"Updated \"{resolvedLabel}\" ({profile.Name} · {updatedRange}).");
            return;
        }

        var rule = new DateProfileRule
        {
            Label = resolvedLabel,
            ProfileId = profile.Id,
            StartDateIso = start.ToString("yyyy-MM-dd"),
            EndDateIso = end.ToString("yyyy-MM-dd"),
            Enabled = true
        };

        Settings.DateRules.Add(rule);
        SaveSettings();
        RefreshDateRulesList();
        EvaluateAndApplySchedule(forceApply: true);
        ShowToast($"Scheduled \"{profile.Name}\" for {rule.StartDateIso} → {rule.EndDateIso}.");
    }

    [RelayCommand]
    private void RemoveDateRule(DateRuleItemViewModel? ruleVm)
    {
        if (ruleVm is null) return;
        if (_editingDateRule == ruleVm.Model)
        {
            _editingDateRule = null;
            IsEditingDateRule = false;
        }
        Settings.DateRules.Remove(ruleVm.Model);
        SaveSettings();
        RefreshDateRulesList();
        EvaluateAndApplySchedule(forceApply: true);
        ShowToast($"Removed date rule \"{ruleVm.Label}\".");
    }

    // --- Conditional Auto-Pause Commands (Excluded Apps & Running Picker) ---
    [RelayCommand]
    private void RefreshRunningApps()
    {
        RunningApps.Clear();
        foreach (var app in _foregroundMonitor.GetRunningDesktopApps())
            RunningApps.Add(app);
        SelectedRunningApp = RunningApps.FirstOrDefault();
    }

    [RelayCommand]
    private void AddSelectedRunningApp()
    {
        if (SelectedRunningApp is null) return;
        AddExcludedAppInternal(SelectedRunningApp.ProcessName, SelectedRunningApp.WindowTitle);
    }

    [RelayCommand]
    private void AddManualExcludedApp()
    {
        if (string.IsNullOrWhiteSpace(NewExcludedAppProcess))
        {
            ShowToast("Enter a program name (e.g. photoshop.exe) first.");
            return;
        }

        AddExcludedAppInternal(NewExcludedAppProcess, NewExcludedAppLabel);
        NewExcludedAppProcess = string.Empty;
        NewExcludedAppLabel = string.Empty;
    }

    [RelayCommand]
    private void BrowseExcludedAppExe()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Select Program Executable to Exclude",
            Filter = "Applications (*.exe)|*.exe|All Files (*.*)|*.*"
        };

        if (dlg.ShowDialog() == true)
        {
            string exeName = System.IO.Path.GetFileName(dlg.FileName);
            string friendly = System.IO.Path.GetFileNameWithoutExtension(dlg.FileName);
            AddExcludedAppInternal(exeName, friendly);
        }
    }

    [RelayCommand]
    private void RemoveExcludedApp(ExcludedAppItemViewModel? item)
    {
        if (item is null) return;
        Settings.ConditionalPause.ExcludedApps.Remove(item.Model);
        SaveSettings();
        RefreshExcludedAppsList();
        EvaluateAndApplySchedule(forceApply: false);
        ShowToast($"Removed {item.ProcessName} from auto-pause list.");
    }

    private void AddExcludedAppInternal(string rawProcessName, string? displayName)
    {
        string normalized = ExcludedAppRule.NormalizeProcessName(rawProcessName);
        if (string.IsNullOrWhiteSpace(normalized)) return;

        string exeFormatted = normalized + ".exe";
        bool exists = Settings.ConditionalPause.ExcludedApps
            .Any(r => ExcludedAppRule.NormalizeProcessName(r.ProcessName) == normalized);

        if (exists)
        {
            ShowToast($"{exeFormatted} is already in your auto-pause list.");
            return;
        }

        Settings.ConditionalPause.ExcludedApps.Add(new ExcludedAppRule
        {
            ProcessName = exeFormatted,
            DisplayName = string.IsNullOrWhiteSpace(displayName) ? string.Empty : displayName.Trim(),
            Enabled = true
        });

        SaveSettings();
        RefreshExcludedAppsList();
        EvaluateAndApplySchedule(forceApply: false);
        ShowToast($"Added {exeFormatted} to auto-pause list.");
    }

    private void RefreshExcludedAppsList()
    {
        ExcludedApps.Clear();
        foreach (var rule in Settings.ConditionalPause.ExcludedApps.OrderBy(r => r.ProcessName, StringComparer.OrdinalIgnoreCase))
        {
            bool activeNow = _currentForeground is not null
                             && !_currentForeground.IsDesktopOrShell
                             && Settings.ConditionalPause.SuppressOnExcludedApps
                             && rule.MatchesProcess(_currentForeground.ProcessName);

            ExcludedApps.Add(new ExcludedAppItemViewModel(rule, activeNow, () =>
            {
                SaveSettings();
                EvaluateAndApplySchedule(forceApply: false);
            }));
        }
    }

    // --- Presets / Moods Commands ---
    [RelayCommand]
    private void ApplyPreset(WarmthPreset? preset)
    {
        if (preset is null) return;

        CancelActiveFade();
        Pause.Mode = PauseMode.None;
        Pause.PauseUntil = null;
        Pause.Label = string.Empty;

        _suppressApply = true;
        try
        {
            IsNightLightEnabled = preset.Enabled;
            Kelvin = ColorTemperature.ClampKelvin(preset.Kelvin);
            StrengthPercent = ColorTemperature.KelvinToStrengthPercent(Kelvin);
            UpdateAmbientVisuals();
        }
        finally
        {
            _suppressApply = false;
        }

        SetManualOverride($"Mood: {preset.Name}");
        bool applied = _nightLightService.ApplyState(
            enabled: preset.Enabled,
            kelvin: preset.Enabled ? preset.Kelvin : null,
            disableWindowsSchedule: DisableWindowsBuiltInSchedule,
            reason: $"Mood ({preset.Name})");

        string brightnessToast = string.Empty;
        if (IsBrightnessUiVisible && preset.BrightnessPercent.HasValue)
        {
            CapturePreManagedBrightnessIfNeeded();
            int relScale = BrightnessHelper.ClampRelativeScale(preset.BrightnessPercent.Value);
            _activeMoodRelativeBrightness = relScale;
            int targetBright = BrightnessHelper.ResolveAbsoluteFromRelative(
                relScale,
                ActivePowerBaselinePercent,
                MinimumScheduleBrightness);
            _suppressBrightnessApply = true;
            try
            {
                BrightnessPercent = targetBright;
            }
            finally
            {
                _suppressBrightnessApply = false;
            }
            ApplyBrightnessHardware(targetBright, isFromUser: true);
            brightnessToast = $" · ☀ {targetBright}% ({relScale}% of {ActivePowerBaselinePercent}% baseline)";
        }
        else if (IsBrightnessUiVisible && !preset.Enabled && (_preManagedBrightness.HasValue || _activeMoodRelativeBrightness.HasValue))
        {
            int restoreBright = ActivePowerBaselinePercent;
            _preManagedBrightness = null;
            _activeMoodRelativeBrightness = null;
            _scheduleManagingBrightness = false;
            _suppressBrightnessApply = true;
            try
            {
                BrightnessPercent = restoreBright;
            }
            finally
            {
                _suppressBrightnessApply = false;
            }
            ApplyBrightnessHardware(restoreBright, isFromUser: true);
            brightnessToast = $" · ☀ {restoreBright}%";
        }
        else
        {
            _activeMoodRelativeBrightness = null;
        }

        TrayIconRefreshRequested?.Invoke();
        EvaluateAndApplySchedule(forceApply: false);
        ShowToast(applied
            ? $"Applied \"{preset.Name}\" ({(preset.Enabled ? $"{preset.Kelvin}K" : "Daylight")}{brightnessToast})."
            : $"Could not apply \"{preset.Name}\" — check Safety & Settings activity log.");
    }

    [RelayCommand]
    private void SaveCurrentAsPreset()
    {
        string name = string.IsNullOrWhiteSpace(NewPresetName)
            ? $"Custom {Kelvin}K"
            : NewPresetName.Trim();

        int? savedBrightness = IsBrightnessUiVisible && IncludeBrightnessInNewPreset
            ? BrightnessHelper.ToRelativeScale(BrightnessPercent, ActivePowerBaselinePercent)
            : null;

        string baseSub = IsNightLightEnabled
            ? $"{Kelvin}K · {ColorTemperature.KelvinToStrengthPercent(Kelvin):0}% strength"
            : "Daylight (Off)";
        if (savedBrightness.HasValue)
            baseSub += $" · ☀ {savedBrightness.Value}% of baseline";

        var preset = new WarmthPreset
        {
            Name = name,
            Subtitle = baseSub,
            Enabled = IsNightLightEnabled,
            Kelvin = Kelvin,
            BrightnessPercent = savedBrightness
        };

        Settings.Presets.Add(preset);
        Presets.Add(preset);
        RefreshStopMoodOptions();
        RefreshSelectedDayEditor();
        NewPresetName = string.Empty;
        SaveSettings();
        ShowToast($"Saved mood \"{name}\" — ready for 1-click apply and schedules.");
    }

    [RelayCommand]
    private void DeletePreset(WarmthPreset? preset)
    {
        if (preset is null || !preset.CanDelete) return;
        Settings.Presets.Remove(preset);
        Presets.Remove(preset);
        RefreshStopMoodOptions();
        RefreshSelectedDayEditor();
        SaveSettings();
    }

    private void RefreshStopMoodOptions()
    {
        StopMoodOptions.Clear();
        StopMoodOptions.Add(new StopMoodOption(null, "Custom", true, ColorTemperature.DefaultWarmKelvin, null));
        foreach (var p in Settings.Presets)
        {
            StopMoodOptions.Add(new StopMoodOption(p.Id, p.Name, p.Enabled, p.Kelvin, p.BrightnessPercent));
        }
    }

    // --- Safety & Settings Commands ---
    [RelayCommand]
    private void RestoreOriginalWindowsBackup()
    {
        var confirm = MessageBox.Show(
            "Restore Windows Night Light to the exact original state captured before Night Lite ever touched it?",
            "Restore Native Windows Backup",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (confirm != MessageBoxResult.Yes) return;

        SchedulerEnabled = false;
        if (_nightLightService.RestoreOriginalBackup())
        {
            var snap = _nightLightService.ReadCurrent();
            SyncFromSnapshot(snap);
            ShowToast("Restored original Windows Night Light state.");
        }
        else
        {
            ShowToast("Restore could not be completed (check Dry-Run Mode or logs).");
        }
    }

    [RelayCommand]
    private void ExportConfig()
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "Night Lite Config (*.json)|*.json",
            FileName = $"night-lite-config-{DateTime.Today:yyyy-MM-dd}.json"
        };
        if (dlg.ShowDialog() == true)
        {
            _settingsStore.ExportToFile(dlg.FileName, Settings);
            ShowToast("Exported schedules and profiles to JSON.");
        }
    }

    [RelayCommand]
    private void ImportConfig()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "Night Lite Config (*.json)|*.json"
        };
        if (dlg.ShowDialog() == true)
        {
            var imported = _settingsStore.ImportFromFile(dlg.FileName);
            if (imported is not null)
            {
                Settings = imported;
                SaveSettings();
                ReloadCollections();
                EvaluateAndApplySchedule(forceApply: true);
                ShowToast("Imported schedules and profiles successfully.");
            }
            else
            {
                ShowToast("Could not read that config file.");
            }
        }
    }

    private void RefreshSelectedDayEditor()
    {
        SelectedDayStops.Clear();
        if (SelectedProfile is null || !HasAnySelectedDays)
        {
            EditorCurveSamples = Array.Empty<CurveSamplePoint>();
            HasUnsavedScheduleChanges = false;
            return;
        }

        var day = SelectedProfile.GetDay(SelectedDay);
        _suppressApply = true;
        SelectedDayUseSchedule = day.UseSchedule;
        _suppressApply = false;

        // Work on cloned draft stops (preserving user's dragged visual order) so edits preview live until Save
        foreach (var stop in day.Stops)
        {
            var draft = new ScheduleStop
            {
                Id = stop.Id,
                Label = stop.Label,
                MinuteOfDay = stop.MinuteOfDay,
                Enabled = stop.Enabled,
                Kelvin = stop.Kelvin,
                TransitionMinutes = stop.TransitionMinutes,
                PresetId = stop.PresetId,
                BrightnessPercent = stop.BrightnessPercent
            };
            SelectedDayStops.Add(CreateStopItemViewModel(draft));
        }

        HasUnsavedScheduleChanges = false;
        RefreshEditorCurve();
    }

    private void OnStopEdited()
    {
        HasUnsavedScheduleChanges = true;
        RefreshEditorCurve();
    }

    private void RefreshDateRulesList()
    {
        DateRules.Clear();
        foreach (var rule in Settings.DateRules.OrderBy(r => r.StartDateIso))
        {
            string pName = Settings.Profiles.FirstOrDefault(p => p.Id == rule.ProfileId)?.Name ?? "Unknown Profile";
            DateRules.Add(new DateRuleItemViewModel(rule, pName, () =>
            {
                SaveSettings();
                EvaluateAndApplySchedule(forceApply: true);
            }));
        }
    }

    private void RefreshEditorCurve()
    {
        if (SelectedProfile is null || !HasAnySelectedDays)
        {
            EditorCurveSamples = Array.Empty<CurveSamplePoint>();
            return;
        }

        // Sample 24h curve from the live draft stops so changes preview immediately before clicking Save
        var previewProfile = SelectedProfile.Clone("Preview");
        var draftDay = BuildDraftDaySchedule(SelectedDay);
        foreach (var pill in WeekDayPills)
        {
            if (pill.IsSelected)
                CloneDaySchedule(draftDay, previewProfile.GetDay(pill.Day));
        }

        EditorCurveSamples = ScheduleEvaluator.Sample24HourCurve(Settings, previewProfile, SelectedDay, stepMinutes: 15, activeBaselinePercent: ActivePowerBaselinePercent);
    }

    private void RefreshTodayCurve()
    {
        var (profile, _) = ScheduleEvaluator.ResolveProfileForDate(Settings, DateOnly.FromDateTime(DateTime.Today));
        if (profile is null)
        {
            TodayCurveSamples = Array.Empty<CurveSamplePoint>();
            return;
        }
        TodayCurveSamples = ScheduleEvaluator.Sample24HourCurve(Settings, profile, DateTime.Now.DayOfWeek, stepMinutes: 15, activeBaselinePercent: ActivePowerBaselinePercent);
    }

    private void RefreshBackupStatus()
    {
        var ts = _nightLightService.GetBackupTimestampLocal();
        BackupStatusText = ts.HasValue
            ? $"Protected · Original Windows Night Light backed up on {ts.Value:MMM d, yyyy 'at' h:mm tt}"
            : "Backup will be created automatically on first native read.";
    }

    private void SaveSettings() => _settingsStore.Save(Settings);

    private async Task CheckForUpdatesInBackgroundOnStartupAsync()
    {
        try
        {
            await Task.Delay(3500).ConfigureAwait(false);
            var result = await UpdateCheckerService.CheckForUpdatesAsync().ConfigureAwait(false);
            if (!result.Success || !result.IsUpdateAvailable)
                return;

            System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                if (IsDownloadingUpdate) return;
                IsUpdateAvailable = true;
                LatestAvailableVersion = result.LatestVersion;
                _latestUpdateDownloadUrl = result.InstallerDownloadUrl;
                _latestUpdateSha256Url = result.Sha256SumsUrl;
                _latestUpdateReleasePageUrl = result.ReleasePageUrl;
                UpdateStatusText = result.Message;
            });
        }
        catch
        {
            // Startup check is strictly best-effort and silent when offline
        }
    }

    [RelayCommand]
    private async Task CheckForUpdatesAsync()
    {
        if (IsCheckingForUpdates || IsDownloadingUpdate) return;

        IsCheckingForUpdates = true;
        UpdateStatusText = "Checking GitHub Releases...";
        try
        {
            var result = await UpdateCheckerService.CheckForUpdatesAsync();
            IsUpdateAvailable = result.IsUpdateAvailable;
            LatestAvailableVersion = result.LatestVersion;
            _latestUpdateDownloadUrl = result.InstallerDownloadUrl;
            _latestUpdateSha256Url = result.Sha256SumsUrl;
            _latestUpdateReleasePageUrl = result.ReleasePageUrl;
            UpdateStatusText = result.Message;
            ShowToast(result.Message);
        }
        finally
        {
            IsCheckingForUpdates = false;
        }
    }

    [RelayCommand]
    private async Task InstallUpdateAsync()
    {
        if (IsDownloadingUpdate) return;

        if (string.IsNullOrWhiteSpace(_latestUpdateDownloadUrl))
        {
            OpenUrlInBrowser(_latestUpdateReleasePageUrl ?? UpdateCheckerService.ReleasesPageUrl);
            return;
        }

        string targetLabel = !string.IsNullOrWhiteSpace(LatestAvailableVersion)
            ? $"v{LatestAvailableVersion}"
            : "latest update";

        IsDownloadingUpdate = true;
        UpdateDownloadProgress = 0;
        UpdateStatusText = $"Downloading {targetLabel}...";

        try
        {
            var progress = new Progress<double>(pct =>
            {
                UpdateDownloadProgress = pct;
                UpdateStatusText = pct >= 99.5
                    ? $"Verifying {targetLabel} integrity..."
                    : $"Downloading {targetLabel}... {pct:0}%";
            });

            var download = await UpdateCheckerService.DownloadAndVerifyInstallerAsync(
                _latestUpdateDownloadUrl,
                _latestUpdateSha256Url,
                progress);

            if (!download.Success || string.IsNullOrWhiteSpace(download.LocalInstallerPath))
            {
                UpdateStatusText = download.Message;
                ShowToast(download.Message);
                return;
            }

            bool isInstalled = UpdateCheckerService.IsInstalledCopy();
            UpdateStatusText = isInstalled
                ? $"Installing {targetLabel} and restarting Night Lite..."
                : $"Launching {targetLabel} installer...";

            string args = isInstalled
                ? "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /RELAUNCH"
                : string.Empty;

            global::System.Diagnostics.Process.Start(new global::System.Diagnostics.ProcessStartInfo
            {
                FileName = download.LocalInstallerPath,
                Arguments = args,
                UseShellExecute = true
            });

            // Cleanly close Night Lite (restoring brightness & clearing tray icon) so the installer can replace files immediately
            AppExitRequested?.Invoke();
        }
        catch (Exception ex)
        {
            string msg = $"Could not start installer: {ex.Message}";
            UpdateStatusText = msg;
            ShowToast(msg);
        }
        finally
        {
            IsDownloadingUpdate = false;
        }
    }

    [RelayCommand]
    private void OpenReleasesPage()
    {
        OpenUrlInBrowser(_latestUpdateReleasePageUrl ?? UpdateCheckerService.ReleasesPageUrl);
    }

    private void OpenUrlInBrowser(string url)
    {
        try
        {
            global::System.Diagnostics.Process.Start(new global::System.Diagnostics.ProcessStartInfo(url)
            {
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            ShowToast($"Could not open browser: {ex.Message}");
        }
    }

    [RelayCommand]
    private void CopyActivityLog()
    {
        if (string.IsNullOrWhiteSpace(ActivityLogText))
        {
            ShowToast("Activity log is currently empty.");
            return;
        }
        try
        {
            System.Windows.Clipboard.SetText(ActivityLogText);
            ShowToast("Copied activity log to clipboard.");
        }
        catch
        {
            ShowToast("Could not access clipboard — select text and press Ctrl+C.");
        }
    }

    private void RebuildActivityLogText()
    {
        ActivityLogText = string.Join(
            Environment.NewLine,
            ActivityLogs.Select(e => $"[{e.Timestamp:HH:mm:ss}] [{e.Category}] {e.Message}"));
    }

    private void ShowToast(string message)
    {
        StatusToast = message;
    }

    private bool _hasRestoredOnExit;

    /// <summary>
    /// Synchronously turns Windows Night Light OFF and restores the laptop display's pre-session
    /// brightness when Night Lite exits. Stops all background timers first so nothing can race
    /// during shutdown, and runs WMI brightness restore on an MTA worker thread.
    /// </summary>
    public void RestoreOriginalBrightnessOnExit()
    {
        if (_hasRestoredOnExit)
            return;
        _hasRestoredOnExit = true;

        _sliderDebounceTimer.Stop();
        _brightnessDebounceTimer.Stop();
        _baselineDebounceTimer.Stop();
        _schedulerTimer.Stop();
        CancelActiveFade();
        _brightnessService.StopWatching();

        if (!DryRunMode)
        {
            try
            {
                _nightLightService.ApplyState(
                    enabled: false,
                    kelvin: null,
                    disableWindowsSchedule: null,
                    reason: "App Exit");
            }
            catch
            {
                // Best-effort turn-off during app exit
            }
        }

        if (!IsBrightnessUiVisible || DryRunMode || !_hasModifiedBrightnessThisSession || !_sessionOriginalBrightness.HasValue)
            return;

        // If power state changed during the session (e.g., started plugged in, now on battery),
        // restore the current power state's baseline instead of blinding the user with the old AC level.
        var powerNow = LaptopBrightnessService.ReadPowerState();
        bool powerChanged = powerNow.IsOnBattery != _sessionStartedOnBattery
                            || powerNow.IsBatterySaverActive != _sessionStartedBatterySaver;
        int restoreTarget = powerChanged
            ? Settings.Brightness.GetBaselineForPower(powerNow.IsOnBattery, powerNow.IsBatterySaverActive)
            : _sessionOriginalBrightness.Value;
        _hasModifiedBrightnessThisSession = false;

        try
        {
            Task.Run(() => _brightnessService.TrySetBrightness(restoreTarget, out _))
                .Wait(TimeSpan.FromMilliseconds(1500));
        }
        catch
        {
            // Best-effort restore during app exit
        }
    }

    public void Dispose()
    {
        _sliderDebounceTimer.Stop();
        _brightnessDebounceTimer.Stop();
        _baselineDebounceTimer.Stop();
        _schedulerTimer.Stop();
        _fadeTimer.Stop();
        _brightnessService.StopWatching();
        _foregroundMonitor.Dispose();
        _nightLightService.Dispose();
    }
}
