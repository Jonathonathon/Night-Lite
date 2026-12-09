using NightLite.Core.Codec;
using NightLite.Core.Models;
using Xunit;

namespace NightLite.Core.Tests;

public class CloudStoreCodecTests
{
    // Real Windows 11 (build 26300) sample blobs captured directly from HKCU CloudStore
    // Captured right after clicking Windows Settings "Turn on now" (43 bytes, innerLen 0x15, has 10 00 + D0 0A 02)
    private static readonly byte[] RealStateOn = Convert.FromHexString(
        "434201000A0201002A06D3EBDED8062A2B0E15434201001000D00A02C614ADE2D5DA83DDE1EE0100000000");

    // Captured right after clicking Windows Settings "Turn off now" (41 bytes, innerLen 0x13, omits 10 00, keeps D0 0A 02)
    private static readonly byte[] RealStateOffWin11 = Convert.FromHexString(
        "434201000A0201002A06BCF0DED8062A2B0E1343420100D00A02C614AAFFD3D69ADDE1EE0100000000");

    private static readonly byte[] RealSettings60 = Convert.FromHexString(
        "434201000A0201002A06B4DAC8D8062A2B0E26434201000201C20A00CA140E1500CA1E0E0700CF28F033CA320E102E3000CA3C0E072E0D0000000000");

    [Fact]
    public void ParseState_DecodesRealWindows11OnAndOffBlobs()
    {
        var parsedOn = CloudStoreCodec.ParseState(RealStateOn);
        Assert.True(parsedOn.IsValid);
        Assert.True(parsedOn.IsEnabled);
        Assert.Equal(1796715987L, parsedOn.TimestampUnixSeconds);

        var parsedOff = CloudStoreCodec.ParseState(RealStateOffWin11);
        Assert.True(parsedOff.IsValid);
        Assert.False(parsedOff.IsEnabled);
        Assert.Equal(1796716604L, parsedOff.TimestampUnixSeconds);
    }

    [Fact]
    public void SetEnabled_TogglesOffAndBackOnCleanlyForWindows11()
    {
        byte[] offBlob = CloudStoreCodec.SetEnabled(RealStateOn, enabled: false, nowUnixSeconds: 1796716000L);
        Assert.Equal(41, offBlob.Length);
        Assert.Equal(0x13, offBlob[18]);
        Assert.Equal(0xD0, offBlob[23]);
        Assert.Equal(0x0A, offBlob[24]);
        Assert.Equal(0x02, offBlob[25]);

        var parsedOff = CloudStoreCodec.ParseState(offBlob);
        Assert.True(parsedOff.IsValid);
        Assert.False(parsedOff.IsEnabled);
        Assert.Equal(1796716000L, parsedOff.TimestampUnixSeconds);

        byte[] onAgain = CloudStoreCodec.SetEnabled(offBlob, enabled: true, nowUnixSeconds: 1796716100L);
        Assert.Equal(43, onAgain.Length);
        Assert.Equal(0x15, onAgain[18]);
        Assert.Equal(0x10, onAgain[23]);
        Assert.Equal(0x00, onAgain[24]);
        Assert.Equal(0xD0, onAgain[25]);
        Assert.Equal(0x0A, onAgain[26]);
        Assert.Equal(0x02, onAgain[27]);

        var parsedOn = CloudStoreCodec.ParseState(onAgain);
        Assert.True(parsedOn.IsValid);
        Assert.True(parsedOn.IsEnabled);
        Assert.Equal(1796716100L, parsedOn.TimestampUnixSeconds);

        // Turning ON from real Windows 11 41-byte OFF capture
        byte[] onFromRealOff = CloudStoreCodec.SetEnabled(RealStateOffWin11, enabled: true, nowUnixSeconds: 1796717000L);
        Assert.Equal(43, onFromRealOff.Length);
        Assert.Equal(0x15, onFromRealOff[18]);
        Assert.True(CloudStoreCodec.ParseState(onFromRealOff).IsEnabled);
    }

    [Fact]
    public void ParseSettings_DecodesRealWindows11Blob3320K()
    {
        var parsed = CloudStoreCodec.ParseSettings(RealSettings60);
        Assert.True(parsed.IsValid);
        Assert.Equal(3320, parsed.Kelvin);
        Assert.True(parsed.WindowsScheduleEnabled);
        Assert.Equal(1796353332L, parsed.TimestampUnixSeconds);
    }

    [Theory]
    [InlineData(1200)]
    [InlineData(1800)]
    [InlineData(2500)]
    [InlineData(3320)]
    [InlineData(4500)]
    [InlineData(6500)]
    public void SetTemperature_RoundTripsAcrossFullKelvinRange(int targetKelvin)
    {
        byte[] updated = CloudStoreCodec.SetTemperature(
            RealSettings60,
            targetKelvin,
            nowUnixSeconds: 1796363000L,
            disableWindowsSchedule: true);

        Assert.Equal(58, updated.Length);

        var parsed = CloudStoreCodec.ParseSettings(updated);
        Assert.True(parsed.IsValid);
        Assert.Equal(targetKelvin, parsed.Kelvin);
        Assert.False(parsed.WindowsScheduleEnabled);
        Assert.Equal(1796363000L, parsed.TimestampUnixSeconds);
    }

    [Fact]
    public void SetTemperature_RejectsCorruptOrUnrecognizedBlobSafely()
    {
        byte[] garbage = { 0x01, 0x02, 0x03, 0x04, 0x05 };
        Assert.False(CloudStoreCodec.ParseSettings(garbage).IsValid);
        Assert.False(CloudStoreCodec.ParseState(garbage).IsValid);
        Assert.Throws<InvalidDataException>(() => CloudStoreCodec.SetTemperature(garbage, 3000));
        Assert.Throws<InvalidDataException>(() => CloudStoreCodec.SetEnabled(garbage, true));
    }

    [Fact]
    public void SetEnabled_And_SetTemperature_WorkOnLiveCapturedDaylightState()
    {
        // Real Windows 11 (build 26300) 41-byte manual OFF blob (D0 0A 02 without 10 00)
        byte[] liveOffState = Convert.FromHexString(
            "434201000A0201002A06BCF0DED8062A2B0E1343420100D00A02C614AAFFD3D69ADDE1EE0100000000");
        byte[] live6500Settings = Convert.FromHexString(
            "434201000A0201002A06F8D6DED8062A2B0E26434201000200C20A00CA140E1700CA1E0E0700CF28C865CA320E102E3000CA3C0E072E0D0000000000");

        var parsedState = CloudStoreCodec.ParseState(liveOffState);
        Assert.True(parsedState.IsValid);
        Assert.False(parsedState.IsEnabled);

        var parsedSettings = CloudStoreCodec.ParseSettings(live6500Settings);
        Assert.True(parsedSettings.IsValid);
        Assert.Equal(6500, parsedSettings.Kelvin);

        byte[] nextSettings = CloudStoreCodec.SetTemperature(live6500Settings, 4600, disableWindowsSchedule: true);
        Assert.Equal(4600, CloudStoreCodec.ParseSettings(nextSettings).Kelvin);

        byte[] nextState = CloudStoreCodec.SetEnabled(liveOffState, enabled: true);
        Assert.Equal(43, nextState.Length);
        Assert.True(CloudStoreCodec.ParseState(nextState).IsEnabled);

        byte[] backOff = CloudStoreCodec.SetEnabled(nextState, enabled: false);
        Assert.Equal(41, backOff.Length);
        Assert.False(CloudStoreCodec.ParseState(backOff).IsEnabled);

        // Real Windows 11 (build 26300) 58-byte settings blob at 90% strength (1730K) + 13-byte Cloud mirror
        byte[] realSettings58 = Convert.FromHexString(
            "434201000A0201002A06EEEBDED8062A2B0E2443420100C20A00CA140E1700CA1E0E0700CF28841BCA320E102E3000CA3C0E072E0D0000000000");
        var parsed58 = CloudStoreCodec.ParseSettings(realSettings58);
        Assert.True(parsed58.IsValid);
        Assert.Equal(1730, parsed58.Kelvin);
        Assert.False(parsed58.WindowsScheduleEnabled);

        byte[] updated58 = CloudStoreCodec.SetTemperature(realSettings58, 3200, nowUnixSeconds: 1796716020L, disableWindowsSchedule: true);
        Assert.Equal(58, updated58.Length);
        Assert.Equal(3200, CloudStoreCodec.ParseSettings(updated58).Kelvin);

        byte[] cloudBlob = CloudStoreCodec.BuildCloudTimestampBlob(1796716014L);
        Assert.Equal("434201000A0026EEEBDED80600", Convert.ToHexString(cloudBlob));

        // Real Windows 11 (build 26300) live preview flag (C2 46 01 -> 61B, innerLen 0x27) and commit (58B, innerLen 0x24)
        byte[] preview61 = CloudStoreCodec.SetTemperature(updated58, 2500, nowUnixSeconds: 1796716030L, disableWindowsSchedule: true, preview: true);
        Assert.Equal(61, preview61.Length);
        Assert.Equal(0x27, preview61[18]);
        Assert.True(CloudStoreCodec.HasPreviewFlag(preview61));
        Assert.Equal(2500, CloudStoreCodec.ParseSettings(preview61).Kelvin);

        byte[] committed58 = CloudStoreCodec.SetTemperature(preview61, 2500, nowUnixSeconds: 1796716031L, disableWindowsSchedule: true, preview: false);
        Assert.Equal(58, committed58.Length);
        Assert.Equal(0x24, committed58[18]);
        Assert.False(CloudStoreCodec.HasPreviewFlag(committed58));
        Assert.Equal(2500, CloudStoreCodec.ParseSettings(committed58).Kelvin);
    }

    [Fact]
    public void ColorTemperature_ConvertsStrengthAndKelvinSymmetrically()
    {
        Assert.Equal(6500, ColorTemperature.StrengthPercentToKelvin(0));
        Assert.Equal(1200, ColorTemperature.StrengthPercentToKelvin(100));
        Assert.Equal(0.0, ColorTemperature.KelvinToStrengthPercent(6500));
        Assert.Equal(100.0, ColorTemperature.KelvinToStrengthPercent(1200));
    }
}
