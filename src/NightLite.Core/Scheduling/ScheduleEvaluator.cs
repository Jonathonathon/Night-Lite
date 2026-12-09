using NightLite.Core.Models;

namespace NightLite.Core.Scheduling;

public sealed record ConditionalPauseEvaluation(
    bool IsSuppressed,
    string? Reason,
    string? TriggeringProcessName,
    bool TriggeredByFullscreen);

public sealed record ScheduleEvaluation(
    bool HasActiveSchedule,
    bool TargetEnabled,
    int TargetKelvin,
    bool IsPaused,
    bool IsConditionallySuppressed,
    string? ConditionalSuppressionReason,
    string ActiveProfileName,
    string? ActiveDateRuleLabel,
    string CurrentPhaseLabel,
    DateTime? NextTransitionLocal,
    string? NextPhaseLabel,
    int? NextTargetKelvin,
    bool? NextTargetEnabled,
    int? TargetBrightnessPercent = null,
    int? NextTargetBrightnessPercent = null);

public sealed record CurveSamplePoint(
    double HourOfDay,
    bool Enabled,
    int Kelvin,
    double StrengthPercent,
    int? BrightnessPercent = null);

/// <summary>
/// Pure, deterministic scheduler supporting:
/// - Saved Schedule Profiles
/// - Calendar date & date-range profile overrides (most specific range wins)
/// - Unique 7-day multi-stop schedules with midnight wrap-around
/// - Smooth gradual transitions
/// - Pause overrides
/// </summary>
public static class ScheduleEvaluator
{
    public static (ScheduleProfile? Profile, DateProfileRule? MatchedDateRule) ResolveProfileForDate(
        AppSettings settings,
        DateOnly date)
    {
        if (settings.Profiles.Count == 0)
            return (null, null);

        var matchingRule = settings.DateRules
            .Where(r => r.AppliesTo(date) && settings.Profiles.Any(p => p.Id == r.ProfileId))
            .OrderBy(r => r.SpanDays)
            .FirstOrDefault();

        if (matchingRule is not null)
        {
            var ruleProfile = settings.Profiles.First(p => p.Id == matchingRule.ProfileId);
            return (ruleProfile, matchingRule);
        }

        var defaultProfile = settings.Profiles.FirstOrDefault(p => p.Id == settings.ActiveDefaultProfileId)
                             ?? settings.Profiles[0];
        return (defaultProfile, null);
    }

    public static ConditionalPauseEvaluation EvaluateConditionalPause(
        ConditionalPauseSettings? rules,
        ForegroundAppSnapshot? foreground)
    {
        if (rules is null || foreground is null || foreground.IsDesktopOrShell)
            return new ConditionalPauseEvaluation(false, null, null, false);

        if (rules.SuppressOnExcludedApps && !string.IsNullOrWhiteSpace(foreground.ProcessName))
        {
            var matched = rules.ExcludedApps.FirstOrDefault(r => r.MatchesProcess(foreground.ProcessName));
            if (matched is not null)
            {
                string label = string.IsNullOrWhiteSpace(matched.DisplayName)
                    ? foreground.ProcessName
                    : matched.DisplayName;
                return new ConditionalPauseEvaluation(
                    IsSuppressed: true,
                    Reason: $"Excluded app active ({label})",
                    TriggeringProcessName: foreground.ProcessName,
                    TriggeredByFullscreen: false);
            }
        }

        if (rules.SuppressOnFullscreen && foreground.IsFullscreen)
        {
            string proc = string.IsNullOrWhiteSpace(foreground.ProcessName) ? "Fullscreen app" : foreground.ProcessName;
            return new ConditionalPauseEvaluation(
                IsSuppressed: true,
                Reason: $"Fullscreen app active ({proc})",
                TriggeringProcessName: foreground.ProcessName,
                TriggeredByFullscreen: true);
        }

        return new ConditionalPauseEvaluation(false, null, null, false);
    }

    public static ScheduleEvaluation Evaluate(
        AppSettings settings,
        DateTime localNow,
        PauseState? pauseState = null,
        ForegroundAppSnapshot? foreground = null,
        int? fallbackStartBrightness = null,
        int? activeBaselinePercent = null)
    {
        var today = DateOnly.FromDateTime(localNow);
        var (profile, dateRule) = ResolveProfileForDate(settings, today);
        var conditional = EvaluateConditionalPause(settings.ConditionalPause, foreground);

        if (profile is null)
        {
            return new ScheduleEvaluation(
                false, false, ColorTemperature.MaxKelvin, false,
                conditional.IsSuppressed, conditional.Reason,
                "None", null, "No profile", null, null, null, null, null, null);
        }

        int baseline = BrightnessHelper.ClampBaseline(
            activeBaselinePercent ?? settings.Brightness?.PluggedInBaselinePercent ?? 80);

        var (hasSchedule, rawEnabled, rawKelvin, rawBrightness, phaseLabel, nextTime, nextLabel, nextKelvin, nextEnabled, nextBrightness)
            = EvaluateProfileAt(settings, profile, localNow, ignoreDateRules: false, fallbackStartBrightness: fallbackStartBrightness, activeBaselinePercent: baseline);

        var nowOffset = new DateTimeOffset(localNow);
        bool isPaused = pauseState?.IsActiveAt(nowOffset) == true;

        if (isPaused)
        {
            return new ScheduleEvaluation(
                hasSchedule,
                TargetEnabled: false,
                TargetKelvin: ColorTemperature.MaxKelvin,
                IsPaused: true,
                IsConditionallySuppressed: conditional.IsSuppressed,
                ConditionalSuppressionReason: conditional.Reason,
                ActiveProfileName: profile.Name,
                ActiveDateRuleLabel: dateRule?.Label,
                CurrentPhaseLabel: string.IsNullOrWhiteSpace(pauseState!.Label) ? "Paused" : pauseState.Label,
                NextTransitionLocal: nextTime,
                NextPhaseLabel: nextLabel,
                NextTargetKelvin: nextKelvin,
                NextTargetEnabled: nextEnabled,
                TargetBrightnessPercent: null,
                NextTargetBrightnessPercent: nextBrightness);
        }

        if (conditional.IsSuppressed)
        {
            return new ScheduleEvaluation(
                hasSchedule,
                TargetEnabled: false,
                TargetKelvin: ColorTemperature.MaxKelvin,
                IsPaused: false,
                IsConditionallySuppressed: true,
                ConditionalSuppressionReason: conditional.Reason,
                ActiveProfileName: profile.Name,
                ActiveDateRuleLabel: dateRule?.Label,
                CurrentPhaseLabel: $"Auto-Paused · {conditional.Reason}",
                NextTransitionLocal: nextTime,
                NextPhaseLabel: nextLabel,
                NextTargetKelvin: nextKelvin,
                NextTargetEnabled: nextEnabled,
                TargetBrightnessPercent: null,
                NextTargetBrightnessPercent: nextBrightness);
        }

        return new ScheduleEvaluation(
            hasSchedule,
            rawEnabled,
            rawKelvin,
            IsPaused: false,
            IsConditionallySuppressed: false,
            ConditionalSuppressionReason: null,
            ActiveProfileName: profile.Name,
            ActiveDateRuleLabel: dateRule?.Label,
            CurrentPhaseLabel: phaseLabel,
            NextTransitionLocal: nextTime,
            NextPhaseLabel: nextLabel,
            NextTargetKelvin: nextKelvin,
            NextTargetEnabled: nextEnabled,
            TargetBrightnessPercent: rawBrightness,
            NextTargetBrightnessPercent: nextBrightness);
    }

    public static List<CurveSamplePoint> Sample24HourCurve(
        AppSettings settings,
        ScheduleProfile profile,
        DayOfWeek day,
        int stepMinutes = 15,
        int? activeBaselinePercent = null)
    {
        // Build a synthetic reference date matching the requested DayOfWeek
        var refDate = new DateTime(2026, 1, 4, 0, 0, 0); // Sunday
        int delta = ((int)day - (int)refDate.DayOfWeek + 7) % 7;
        var baseDay = refDate.AddDays(delta);
        int baseline = BrightnessHelper.ClampBaseline(
            activeBaselinePercent ?? settings.Brightness?.PluggedInBaselinePercent ?? 80);

        var points = new List<CurveSamplePoint>();
        for (int m = 0; m <= 1440; m += Math.Max(5, stepMinutes))
        {
            var sampleTime = m == 1440 ? baseDay.AddMinutes(1439.9) : baseDay.AddMinutes(m);
            var (_, enabled, kelvin, brightness, _, _, _, _, _, _) =
                EvaluateProfileAt(settings, profile, sampleTime, ignoreDateRules: true, activeBaselinePercent: baseline);
            int effectiveKelvin = enabled ? kelvin : ColorTemperature.MaxKelvin;
            points.Add(new CurveSamplePoint(
                HourOfDay: m / 60.0,
                Enabled: enabled,
                Kelvin: effectiveKelvin,
                StrengthPercent: enabled ? ColorTemperature.KelvinToStrengthPercent(kelvin) : 0.0,
                BrightnessPercent: brightness));
        }

        return points;
    }

    private sealed record TimedStop(DateTime Timestamp, ScheduleStop Stop);

    private static (bool HasSchedule, bool Enabled, int Kelvin, int? BrightnessPercent, string PhaseLabel,
        DateTime? NextTime, string? NextLabel, int? NextKelvin, bool? NextEnabled, int? NextBrightnessPercent)
        EvaluateProfileAt(
            AppSettings settings,
            ScheduleProfile todayProfile,
            DateTime localNow,
            bool ignoreDateRules = false,
            int? fallbackStartBrightness = null,
            int activeBaselinePercent = 80)
    {
        var todayDate = localNow.Date;
        var timeline = new List<TimedStop>();
        int minFloor = BrightnessHelper.ClampFloor(settings.Brightness?.MinimumScheduleBrightness ?? BrightnessHelper.MinSafetyFloorPercent);
        int baseline = BrightnessHelper.ClampBaseline(activeBaselinePercent);

        // Collect stops from yesterday, today, and tomorrow for seamless midnight wrap-around
        for (int offsetDays = -1; offsetDays <= 1; offsetDays++)
        {
            var d = todayDate.AddDays(offsetDays);
            var profileForDay = ignoreDateRules
                ? todayProfile
                : (ResolveProfileForDate(settings, DateOnly.FromDateTime(d)).Profile ?? todayProfile);

            var daySched = profileForDay.GetDay(d.DayOfWeek);
            if (!daySched.UseSchedule || daySched.Stops.Count == 0)
                continue;

            foreach (var stop in daySched.Stops.OrderBy(s => s.MinuteOfDay))
            {
                timeline.Add(new TimedStop(d.AddMinutes(Math.Clamp(stop.MinuteOfDay, 0, 1439)), stop));
            }
        }

        if (timeline.Count == 0)
        {
            return (false, false, ColorTemperature.MaxKelvin, null, "No scheduled stops", null, null, null, null, null);
        }

        timeline.Sort((a, b) => a.Timestamp.CompareTo(b.Timestamp));

        // Find active stop (latest stop <= localNow) and previous stop (for smooth transition interpolation)
        int activeIdx = -1;
        for (int i = 0; i < timeline.Count; i++)
        {
            if (timeline[i].Timestamp <= localNow)
                activeIdx = i;
            else
                break;
        }

        TimedStop? next = activeIdx + 1 < timeline.Count ? timeline[activeIdx + 1] : null;
        int? nextBrightness = next?.Stop.BrightnessPercent.HasValue == true
            ? BrightnessHelper.ResolveAbsoluteFromRelative(next.Stop.BrightnessPercent.Value, baseline, minFloor)
            : null;

        if (activeIdx < 0)
        {
            // Before any stop in the 3-day window
            var first = timeline[0];
            int? firstBrightness = first.Stop.BrightnessPercent.HasValue
                ? BrightnessHelper.ResolveAbsoluteFromRelative(first.Stop.BrightnessPercent.Value, baseline, minFloor)
                : null;
            return (true, false, ColorTemperature.MaxKelvin, null, "Daylight",
                first.Timestamp, first.Stop.Label, first.Stop.Kelvin, first.Stop.Enabled, firstBrightness);
        }

        var current = timeline[activeIdx];
        var previous = activeIdx > 0 ? timeline[activeIdx - 1] : null;

        int targetKelvin = current.Stop.Enabled
            ? ColorTemperature.ClampKelvin(current.Stop.Kelvin)
            : ColorTemperature.MaxKelvin;
        bool targetEnabled = current.Stop.Enabled;
        int? targetBrightness = current.Stop.BrightnessPercent.HasValue
            ? BrightnessHelper.ResolveAbsoluteFromRelative(current.Stop.BrightnessPercent.Value, baseline, minFloor)
            : null;
        string phaseLabel = current.Stop.Label;

        // Apply smooth ramp transition over current.Stop.TransitionMinutes
        int transitionMinutes = Math.Clamp(current.Stop.TransitionMinutes, 0, 180);
        if (transitionMinutes > 0 && previous is not null)
        {
            double elapsedMinutes = (localNow - current.Timestamp).TotalMinutes;
            if (elapsedMinutes >= 0 && elapsedMinutes < transitionMinutes)
            {
                double t = Math.Clamp(elapsedMinutes / transitionMinutes, 0.0, 1.0);
                int prevKelvin = previous.Stop.Enabled
                    ? ColorTemperature.ClampKelvin(previous.Stop.Kelvin)
                    : ColorTemperature.MaxKelvin;
                int endKelvin = current.Stop.Enabled
                    ? ColorTemperature.ClampKelvin(current.Stop.Kelvin)
                    : ColorTemperature.MaxKelvin;

                int blendedKelvin = ColorTemperature.ClampKelvin((int)Math.Round(prevKelvin + (endKelvin - prevKelvin) * t));
                targetKelvin = blendedKelvin;

                // Keep Night Light ON while noticeably warmer than daylight
                targetEnabled = blendedKelvin < ColorTemperature.MaxKelvin - 40;
                phaseLabel = $"{current.Stop.Label} (Fading {(int)Math.Round(t * 100)}%)";

                // Smoothly interpolate optional brightness target when active stop controls brightness
                if (targetBrightness.HasValue)
                {
                    int? startBrightness = previous.Stop.BrightnessPercent.HasValue
                        ? BrightnessHelper.ResolveAbsoluteFromRelative(previous.Stop.BrightnessPercent.Value, baseline, minFloor)
                        : fallbackStartBrightness.HasValue
                            ? BrightnessHelper.ClampManual(fallbackStartBrightness.Value)
                            : baseline;

                    if (startBrightness.HasValue)
                    {
                        int blendedBrightness = (int)Math.Round(startBrightness.Value + (targetBrightness.Value - startBrightness.Value) * t);
                        targetBrightness = BrightnessHelper.ClampSchedule(blendedBrightness, minFloor);
                    }
                }
            }
        }

        return (
            HasSchedule: true,
            Enabled: targetEnabled,
            Kelvin: targetKelvin,
            BrightnessPercent: targetBrightness,
            PhaseLabel: phaseLabel,
            NextTime: next?.Timestamp,
            NextLabel: next?.Stop.Label,
            NextKelvin: next?.Stop.Kelvin,
            NextEnabled: next?.Stop.Enabled,
            NextBrightnessPercent: nextBrightness
        );
    }
}
