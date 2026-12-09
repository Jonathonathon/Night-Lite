using NightLite.Core.Models;
using NightLite.Core.Scheduling;
using NightLite.Core.Solar;
using Xunit;

namespace NightLite.Core.Tests;

public class ScheduleEvaluatorTests
{
    [Fact]
    public void Evaluate_AppliesSmoothTransitionRampAndMidnightWrapAround()
    {
        var settings = AppSettings.CreateDefaults();
        // Wednesday 2026-12-02: 19:30 Sunset Focus (3800K, 30m ramp), 22:00 Deep Wind-Down (2300K, 30m ramp)
        // Thursday 2026-12-03: 07:00 Morning Daylight (OFF, 15m ramp)

        // Mid-day Wednesday -> OFF (6500K)
        var noon = ScheduleEvaluator.Evaluate(settings, new DateTime(2026, 12, 2, 12, 0, 0));
        Assert.True(noon.HasActiveSchedule);
        Assert.False(noon.TargetEnabled);
        Assert.Equal(6500, noon.TargetKelvin);

        // Halfway through 19:30..20:00 ramp (19:45) -> midway between 6500K and 3800K = 5150K
        var midRamp = ScheduleEvaluator.Evaluate(settings, new DateTime(2026, 12, 2, 19, 45, 0));
        Assert.True(midRamp.TargetEnabled);
        Assert.Equal(5150, midRamp.TargetKelvin);
        Assert.Contains("Fading", midRamp.CurrentPhaseLabel);

        // 02:00 AM Thursday -> wraps around to Wednesday's 22:00 Deep Wind-Down (2300K)
        var lateNight = ScheduleEvaluator.Evaluate(settings, new DateTime(2026, 12, 3, 2, 0, 0));
        Assert.True(lateNight.TargetEnabled);
        Assert.Equal(2300, lateNight.TargetKelvin);
        Assert.Equal(new DateTime(2026, 12, 3, 7, 0, 0), lateNight.NextTransitionLocal);
    }

    [Fact]
    public void Evaluate_DateProfileRulesOverrideDefaultAndMostSpecificRangeWins()
    {
        var settings = AppSettings.CreateDefaults();
        var holidayProfile = settings.Profiles.First(p => p.Id == "relaxed-holiday");
        var lateProfile = settings.Profiles.First(p => p.Id == "late-crunch");

        // Broad range: Dec 20 - Dec 31 -> Holiday
        settings.DateRules.Add(new DateProfileRule
        {
            Label = "Winter Break",
            ProfileId = holidayProfile.Id,
            StartDateIso = "2026-12-20",
            EndDateIso = "2026-12-31",
            Enabled = true
        });

        // Specific single day inside range: Dec 25 -> Late Night
        settings.DateRules.Add(new DateProfileRule
        {
            Label = "Christmas Eve Gaming",
            ProfileId = lateProfile.Id,
            StartDateIso = "2026-12-25",
            EndDateIso = "2026-12-25",
            Enabled = true
        });

        var dec22 = ScheduleEvaluator.Evaluate(settings, new DateTime(2026, 12, 22, 20, 0, 0));
        Assert.Equal(holidayProfile.Name, dec22.ActiveProfileName);
        Assert.Equal("Winter Break", dec22.ActiveDateRuleLabel);

        var dec25 = ScheduleEvaluator.Evaluate(settings, new DateTime(2026, 12, 25, 20, 0, 0));
        Assert.Equal(lateProfile.Name, dec25.ActiveProfileName);
        Assert.Equal("Christmas Eve Gaming", dec25.ActiveDateRuleLabel);

        var jan05 = ScheduleEvaluator.Evaluate(settings, new DateTime(2027, 1, 5, 20, 0, 0));
        Assert.Equal("Standard Week", jan05.ActiveProfileName);
        Assert.Null(jan05.ActiveDateRuleLabel);
    }

    [Fact]
    public void Evaluate_PauseOverridesActiveNightLightUntilExpiration()
    {
        var settings = AppSettings.CreateDefaults();
        var now = new DateTime(2026, 12, 3, 23, 0, 0);
        var pause = new PauseState
        {
            Mode = PauseMode.Timed,
            PauseUntil = new DateTimeOffset(now.AddHours(1)),
            Label = "Paused for 1h"
        };

        var duringPause = ScheduleEvaluator.Evaluate(settings, now.AddMinutes(20), pause);
        Assert.True(duringPause.IsPaused);
        Assert.False(duringPause.TargetEnabled);

        var afterPause = ScheduleEvaluator.Evaluate(settings, now.AddHours(1).AddMinutes(1), pause);
        Assert.False(afterPause.IsPaused);
        Assert.True(afterPause.TargetEnabled);
    }

    [Fact]
    public void Evaluate_ConditionalPauseSuppressesExcludedAppAndRestoresOnSwitch()
    {
        var settings = AppSettings.CreateDefaults();
        settings.ConditionalPause.SuppressOnExcludedApps = true;
        settings.ConditionalPause.ExcludedApps.Add(new ExcludedAppRule
        {
            ProcessName = "Photoshop.exe",
            DisplayName = "Adobe Photoshop",
            Enabled = true
        });

        var lateEvening = new DateTime(2026, 12, 3, 23, 0, 0);

        // Foreground is photoshop (case-insensitive, with or without .exe) -> suppressed
        var inPhotoshop = ScheduleEvaluator.Evaluate(
            settings,
            lateEvening,
            foreground: new ForegroundAppSnapshot("photoshop", "Canvas.psd", IsFullscreen: false, IsDesktopOrShell: false));
        Assert.True(inPhotoshop.IsConditionallySuppressed);
        Assert.False(inPhotoshop.TargetEnabled);
        Assert.Contains("Adobe Photoshop", inPhotoshop.ConditionalSuppressionReason);

        // Switch to another app -> immediately restores Night Light
        var inBrowser = ScheduleEvaluator.Evaluate(
            settings,
            lateEvening,
            foreground: new ForegroundAppSnapshot("msedge.exe", "Docs", IsFullscreen: false, IsDesktopOrShell: false));
        Assert.False(inBrowser.IsConditionallySuppressed);
        Assert.True(inBrowser.TargetEnabled);
    }

    [Fact]
    public void Evaluate_ConditionalPauseSuppressesFullscreenButIgnoresDesktopShell()
    {
        var settings = AppSettings.CreateDefaults();
        settings.ConditionalPause.SuppressOnFullscreen = true;

        var lateEvening = new DateTime(2026, 12, 3, 23, 0, 0);

        // Fullscreen game -> suppressed
        var inGame = ScheduleEvaluator.Evaluate(
            settings,
            lateEvening,
            foreground: new ForegroundAppSnapshot("Cyberpunk2077.exe", "Cyberpunk 2077", IsFullscreen: true, IsDesktopOrShell: false));
        Assert.True(inGame.IsConditionallySuppressed);
        Assert.False(inGame.TargetEnabled);
        Assert.Contains("Fullscreen", inGame.ConditionalSuppressionReason);

        // Windows desktop / shell -> never suppressed
        var onDesktop = ScheduleEvaluator.Evaluate(
            settings,
            lateEvening,
            foreground: new ForegroundAppSnapshot("explorer.exe", "Program Manager", IsFullscreen: true, IsDesktopOrShell: true));
        Assert.False(onDesktop.IsConditionallySuppressed);
        Assert.True(onDesktop.TargetEnabled);
    }

    [Fact]
    public void Evaluate_BrightnessStopsInterpolateRespectSafetyFloorAndLeaveUnsetStopsNull()
    {
        var settings = AppSettings.CreateDefaults();
        settings.Brightness.Enabled = true;
        settings.Brightness.MinimumScheduleBrightness = 20;
        settings.Brightness.PluggedInBaselinePercent = 80;
        settings.Brightness.OnBatteryBaselinePercent = 50;
        settings.Brightness.EnergySaverBaselinePercent = 35;

        var profile = settings.Profiles.First(p => p.Id == settings.ActiveDefaultProfileId);
        var wed = profile.GetDay(DayOfWeek.Wednesday);
        // Morning Daylight (07:00) -> Brightness = null (unchanged)
        // Sunset Focus (19:30, 30m ramp) -> 75% relative (80 * 0.75 = 60% AC, 50 * 0.75 = 38% Battery)
        // Deep Wind-Down (22:00, 30m ramp) -> 20% relative (80 * 0.20 = 16% -> clamped to 20% floor; 50 * 0.20 = 10% -> clamped to 20% floor)
        wed.Stops[0].BrightnessPercent = null;
        wed.Stops[1].BrightnessPercent = 75;
        wed.Stops[2].BrightnessPercent = 20;

        // Noon -> stop has no brightness override -> null
        var noon = ScheduleEvaluator.Evaluate(settings, new DateTime(2026, 12, 2, 12, 0, 0), activeBaselinePercent: 80);
        Assert.Null(noon.TargetBrightnessPercent);

        // Halfway into 19:30 ramp from AC baseline 80% -> 60% = 70%
        var midSunset = ScheduleEvaluator.Evaluate(settings, new DateTime(2026, 12, 2, 19, 45, 0), fallbackStartBrightness: 80, activeBaselinePercent: 80);
        Assert.Equal(70, midSunset.TargetBrightnessPercent);

        // Halfway into 22:00 ramp on AC from 60% -> 20% = 40%
        var midSleepAc = ScheduleEvaluator.Evaluate(settings, new DateTime(2026, 12, 2, 22, 15, 0), activeBaselinePercent: 80);
        Assert.Equal(40, midSleepAc.TargetBrightnessPercent);

        // After 22:30 on AC -> 80 * 20% = 16%, clamped safely to 20% total brightness floor
        var lateNightAc = ScheduleEvaluator.Evaluate(settings, new DateTime(2026, 12, 2, 23, 0, 0), activeBaselinePercent: 80);
        Assert.Equal(20, lateNightAc.TargetBrightnessPercent);

        // After 22:30 on Battery (50% baseline) -> 50 * 20% = 10%, clamped safely to 20% total brightness floor
        var lateNightBattery = ScheduleEvaluator.Evaluate(settings, new DateTime(2026, 12, 2, 23, 0, 0), activeBaselinePercent: 50);
        Assert.Equal(20, lateNightBattery.TargetBrightnessPercent);

        // Falling Asleep preset defaults to 85% relative (68% AC, 42% Battery, 30% Energy Saver)
        var fallingAsleep = settings.Presets.Single(p => p.Id == "p-asleep");
        Assert.Equal(85, fallingAsleep.BrightnessPercent);
        Assert.Equal(68, BrightnessHelper.ResolveAbsoluteFromRelative(85, 80, 20));
        Assert.Equal(42, BrightnessHelper.ResolveAbsoluteFromRelative(85, 50, 20));
        Assert.Equal(30, BrightnessHelper.ResolveAbsoluteFromRelative(85, 35, 20));
        // Even if an older floor (15) is passed, relative brightness never resolves below 20%
        Assert.Equal(20, BrightnessHelper.ResolveAbsoluteFromRelative(20, 35, 15));

        // Cloned profile preserves relative BrightnessPercent
        var cloned = profile.Clone("Clone");
        Assert.Equal(75, cloned.GetDay(DayOfWeek.Wednesday).Stops[1].BrightnessPercent);
    }

    [Fact]
    public void EnsureBuiltInPresets_RestoresMissingDefaultsAndProtectsThemFromDeletion()
    {
        var settings = AppSettings.CreateDefaults();
        // Simulate an older config with retired Deep Sleep, missing Falling Asleep, plus a custom user mood
        settings.Presets.RemoveAll(p => p.Id is "p-asleep");
        settings.Presets.Add(new WarmthPreset
        {
            Id = "p-sleep",
            Name = "Deep Sleep",
            Enabled = true,
            Kelvin = 1800,
            IsBuiltIn = true
        });
        settings.Presets.Add(new WarmthPreset
        {
            Id = "user-custom-1",
            Name = "My Reading Glow",
            Enabled = true,
            Kelvin = 2900,
            BrightnessPercent = 35
        });

        bool changed = settings.EnsureBuiltInPresets();
        Assert.True(changed);
        Assert.Equal(6, settings.Presets.Count);
        Assert.DoesNotContain(settings.Presets, p => p.Id == "p-sleep");
        Assert.Contains(settings.Presets, p => p.Id == "p-asleep" && !p.CanDelete);

        var custom = settings.Presets.Single(p => p.Id == "user-custom-1");
        Assert.True(custom.CanDelete);
    }

    [Fact]
    public void SolarCalculator_ReturnsReasonableSunriseAndSunset()
    {
        // Chicago in winter (Dec 3)
        var solar = SolarCalculator.Calculate(new DateOnly(2026, 12, 3), 41.8781, -87.6298, TimeSpan.FromHours(-6));
        Assert.NotNull(solar);
        Assert.InRange(solar!.Sunrise.TotalHours, 6.5, 7.5);
        Assert.InRange(solar.Sunset.TotalHours, 16.0, 17.0);
    }
}
