using NightLite.Core.Models;

namespace NightLite.Core.Codec;

public sealed record NightLightStateInfo(bool IsEnabled, long TimestampUnixSeconds, bool IsValid, string? Error = null);

public sealed record NightLightSettingsInfo(int Kelvin, bool WindowsScheduleEnabled, long TimestampUnixSeconds, bool IsValid, string? Error = null);

/// <summary>
/// Safe parser and serializer for Windows 10/11 Night Light CloudStore blobs
/// (Microsoft Bond CompactBinary v1 wrapped in a CloudStore envelope).
/// Validates structure before writing so unrecognized future Windows layouts fail safely.
/// </summary>
public static class CloudStoreCodec
{
    private static readonly byte[] CloudStoreHeader = { 0x43, 0x42, 0x01, 0x00, 0x0A, 0x02, 0x01, 0x00, 0x2A, 0x06 };
    private static readonly byte[] InnerPayloadPrefix = { 0x2A, 0x2B, 0x0E };
    private static readonly byte[] InnerBondHeader = { 0x43, 0x42, 0x01, 0x00 };

    // Bond field markers inside bluelightreductionstate inner payload:
    //   10 00       : field id 0, BT_INT32 -> Night Light ON flag (present when ON [43B], omitted when OFF [41B])
    //   D0 0A 02    : field id 10, BT_INT32 = ZigZag(1) -> manual state marker (present in both Win11 manual ON & OFF)
    //   C6 14 <...> : field id 20, BT_UINT64 -> Windows FILETIME timestamp
    private static readonly byte[] EnabledFlagBytes = { 0x10, 0x00 };
    private static readonly byte[] ManualStateMarkerBytes = { 0xD0, 0x0A, 0x02 };
    private const byte FileTimeTag0 = 0xC6;
    private const byte FileTimeTag1 = 0x14;

    // Field tag for color temperature in bluelightreduction.settings:
    // 0xCF = Bond field id (>=6) + BT_INT16 (15), 0x28 = field id 40.
    // Value is ZigZag + LEB128 varint encoded Kelvin (1200..6500 -> always 2 bytes).
    private const byte TempTag0 = 0xCF;
    private const byte TempTag1 = 0x28;

    // Field tag for live preview mode in bluelightreduction.settings (verified on Win11 Build 26300):
    // 0xC2 = Bond field id (>=6) + BT_BOOL (2), 0x46 = field id 70, 0x01 = true.
    // Present (61B, innerLen 0x27) while Windows Settings drags Strength slider; omitted (58B, innerLen 0x24) on release.
    private const byte PreviewTag0 = 0xC2;
    private const byte PreviewTag1 = 0x46;

    public static NightLightStateInfo ParseState(byte[]? data)
    {
        if (!TryLocateEnvelope(data, out var env, out var error))
            return new NightLightStateInfo(false, 0, false, error);

        int afterInnerHeader = env.InnerStart + InnerBondHeader.Length;
        int innerEnd = Math.Min(data!.Length, env.InnerStart + env.InnerLength);
        if (afterInnerHeader >= innerEnd)
            return new NightLightStateInfo(false, env.Timestamp, false, "State inner payload truncated.");

        // Limit search before the FILETIME field (C6 14) so random timestamp bytes can never false-match
        int fileTimePos = FindSequence(data, afterInnerHeader, innerEnd, FileTimeTag0, FileTimeTag1);
        int fieldSearchEnd = fileTimePos >= 0 ? fileTimePos : innerEnd;

        // Verified directly on Windows 11 Build 26300:
        //   ON  (43B, innerLen 0x15): 43-42-01-00 | 10-00 | D0-0A-02 | C6-14 ...
        //   OFF (41B, innerLen 0x13): 43-42-01-00 |         D0-0A-02 | C6-14 ...
        bool hasEnabledFlag = FindSequence(data, afterInnerHeader, fieldSearchEnd, EnabledFlagBytes[0], EnabledFlagBytes[1]) >= 0;
        return new NightLightStateInfo(hasEnabledFlag, env.Timestamp, true);
    }

    public static byte[] SetEnabled(byte[] existing, bool enabled, long? nowUnixSeconds = null, long? nowFileTimeUtc = null)
    {
        if (!TryLocateEnvelope(existing, out var env, out var error))
            throw new InvalidDataException($"Cannot modify Night Light state blob: {error}");

        int afterInnerHeader = env.InnerStart + InnerBondHeader.Length;
        int innerEnd = Math.Min(existing.Length, env.InnerStart + env.InnerLength);
        int fileTimePos = FindSequence(existing, afterInnerHeader, innerEnd, FileTimeTag0, FileTimeTag1);

        if (fileTimePos < 0)
            throw new InvalidDataException("State blob missing expected FILETIME marker (C6 14).");

        // Locate end of existing FILETIME varint (right after C6 14)
        if (!TryDecodeUnsignedVarint(existing, fileTimePos + 2, out long existingFt, out int existingFtLen))
            throw new InvalidDataException("State blob has invalid FILETIME varint.");

        int afterFileTime = fileTimePos + 2 + existingFtLen;
        long nextFileTime = Math.Max(existingFt + 1, nowFileTimeUtc ?? DateTime.UtcNow.ToFileTimeUtc());
        byte[] ftBytes = EncodeUnsignedVarint(nextFileTime);

        long nextTimestamp = ComputeNextTimestamp(env.Timestamp, nowUnixSeconds);
        byte[] tsBytes = EncodeUnsignedVarint(nextTimestamp);

        // Build clean inner payload matching Windows 11 Build 26300 bit-for-bit:
        //   ON  (43B): 43 42 01 00 | 10 00 | D0 0A 02 | C6 14 <ft> | 00 00 00 00
        //   OFF (41B): 43 42 01 00 |         D0 0A 02 | C6 14 <ft> | 00 00 00 00
        using var innerMs = new MemoryStream(32);
        innerMs.Write(InnerBondHeader, 0, InnerBondHeader.Length);
        if (enabled)
        {
            innerMs.Write(EnabledFlagBytes, 0, EnabledFlagBytes.Length);
        }
        innerMs.Write(ManualStateMarkerBytes, 0, ManualStateMarkerBytes.Length);
        innerMs.WriteByte(FileTimeTag0);
        innerMs.WriteByte(FileTimeTag1);
        innerMs.Write(ftBytes, 0, ftBytes.Length);

        // Preserve exact trailing bytes after the FILETIME varint (inner BT_STOP 0x00 + 3 outer 0x00 bytes)
        int trailingCount = existing.Length - afterFileTime;
        if (trailingCount < 4)
            throw new InvalidDataException("State blob trailing stop markers unexpectedly short.");

        innerMs.Write(existing, afterFileTime, trailingCount);
        byte[] innerAndTrailing = innerMs.ToArray();

        // Inner payload length excludes the 3 outer CloudStore stop bytes at the end
        int newInnerLength = innerAndTrailing.Length - 3;
        if (newInnerLength is < 8 or > 250)
            throw new InvalidDataException($"Computed state inner length ({newInnerLength}) is out of safe bounds.");

        using var ms = new MemoryStream(existing.Length + 8);
        ms.Write(existing, 0, env.TimestampStart);
        ms.Write(tsBytes, 0, tsBytes.Length);
        ms.Write(InnerPayloadPrefix, 0, InnerPayloadPrefix.Length);
        ms.WriteByte((byte)newInnerLength);
        ms.Write(innerAndTrailing, 0, innerAndTrailing.Length);

        byte[] result = ms.ToArray();
        var verify = ParseState(result);
        if (!verify.IsValid || verify.IsEnabled != enabled)
            throw new InvalidDataException("Round-trip validation failed for Night Light state blob.");

        return result;
    }

    public static NightLightSettingsInfo ParseSettings(byte[]? data)
    {
        if (!TryLocateEnvelope(data, out var env, out var error))
            return new NightLightSettingsInfo(ColorTemperature.DefaultWarmKelvin, false, 0, false, error);

        int afterInnerHeader = env.InnerStart + InnerBondHeader.Length;
        int innerEnd = Math.Min(data!.Length, env.InnerStart + env.InnerLength);

        bool winScheduleEnabled = afterInnerHeader + 2 <= innerEnd
            && data[afterInnerHeader] == 0x02
            && data[afterInnerHeader + 1] == 0x01;

        int tempTagIndex = FindTemperatureTag(data, afterInnerHeader, innerEnd);
        if (tempTagIndex >= 0 && tempTagIndex + 3 < data.Length)
        {
            int kelvin = DecodeKelvinBytes(data[tempTagIndex + 2], data[tempTagIndex + 3]);
            if (kelvin is >= 1000 and <= 7500)
                return new NightLightSettingsInfo(ColorTemperature.ClampKelvin(kelvin), winScheduleEnabled, env.Timestamp, true);
        }

        // Valid blob, temperature tag not yet explicitly set -> Windows uses default ~3400K
        return new NightLightSettingsInfo(ColorTemperature.DefaultWarmKelvin, winScheduleEnabled, env.Timestamp, true);
    }

    public static bool HasPreviewFlag(byte[]? data)
    {
        if (!TryLocateEnvelope(data, out var env, out _))
            return false;

        int afterInnerHeader = env.InnerStart + InnerBondHeader.Length;
        int innerEnd = Math.Min(data!.Length, env.InnerStart + env.InnerLength);
        int pos = FindSequence(data, afterInnerHeader, innerEnd, PreviewTag0, PreviewTag1);
        return pos >= 0 && pos + 2 < innerEnd && data[pos + 2] == 0x01;
    }

    public static byte[] SetTemperature(
        byte[] existing,
        int kelvin,
        long? nowUnixSeconds = null,
        bool? disableWindowsSchedule = null,
        bool preview = false)
    {
        if (!TryLocateEnvelope(existing, out var env, out var error))
            throw new InvalidDataException($"Cannot modify Night Light settings blob: {error}");

        int clampedKelvin = ColorTemperature.ClampKelvin(kelvin);
        (byte tempLo, byte tempHi) = EncodeKelvinBytes(clampedKelvin);

        long nextTimestamp = ComputeNextTimestamp(env.Timestamp, nowUnixSeconds);
        byte[] tsBytes = EncodeUnsignedVarint(nextTimestamp);

        // Copy inner payload (from env.InnerStart to end of buffer) so we can patch safely
        var tail = existing[env.InnerStart..].ToList();
        int relInnerLength = env.InnerLength;

        // Optionally disable Windows' built-in schedule flag:
        // Windows 11 omits field 0 (02 01) completely when schedule is off (58-byte blob).
        if (disableWindowsSchedule == true && tail.Count >= 6 && tail[4] == 0x02 && (tail[5] == 0x01 || tail[5] == 0x00))
        {
            tail.RemoveRange(4, 2);
            relInnerLength -= 2;
        }
        else if (disableWindowsSchedule == false && tail.Count >= 6)
        {
            if (tail[4] == 0x02 && tail[5] == 0x00)
            {
                tail[5] = 0x01;
            }
            else if (tail[4] != 0x02)
            {
                tail.InsertRange(4, new byte[] { 0x02, 0x01 });
                relInnerLength += 2;
            }
        }

        int relTempTag = FindTemperatureTag(tail.ToArray(), InnerBondHeader.Length, Math.Min(tail.Count, relInnerLength));
        if (relTempTag >= 0 && relTempTag + 3 < tail.Count)
        {
            tail[relTempTag + 2] = tempLo;
            tail[relTempTag + 3] = tempHi;
        }
        else
        {
            // Insert CF 28 <lo> <hi> right before the inner payload terminator (0x00 at relInnerLength - 1)
            int insertPos = Math.Clamp(relInnerLength - 1, InnerBondHeader.Length, tail.Count);
            tail.InsertRange(insertPos, new[] { TempTag0, TempTag1, tempLo, tempHi });
            relInnerLength += 4;
        }

        // Toggle field 70 (C2 46 01) for zero-flash live temperature preview on Windows 11
        int relPreviewTag = FindSequence(tail.ToArray(), InnerBondHeader.Length, Math.Min(tail.Count, relInnerLength), PreviewTag0, PreviewTag1);
        if (preview)
        {
            if (relPreviewTag >= 0 && relPreviewTag + 2 < tail.Count)
            {
                tail[relPreviewTag + 2] = 0x01;
            }
            else
            {
                int insertPos = Math.Clamp(relInnerLength - 1, InnerBondHeader.Length, tail.Count);
                tail.InsertRange(insertPos, new byte[] { PreviewTag0, PreviewTag1, 0x01 });
                relInnerLength += 3;
            }
        }
        else if (relPreviewTag >= 0 && relPreviewTag + 2 < tail.Count)
        {
            tail.RemoveRange(relPreviewTag, 3);
            relInnerLength -= 3;
        }

        if (relInnerLength is < 8 or > 250)
            throw new InvalidDataException($"Computed settings inner length ({relInnerLength}) is out of safe bounds.");

        using var ms = new MemoryStream(existing.Length + 8);
        ms.Write(existing, 0, env.TimestampStart);
        ms.Write(tsBytes, 0, tsBytes.Length);
        ms.Write(InnerPayloadPrefix, 0, InnerPayloadPrefix.Length);
        ms.WriteByte((byte)relInnerLength);
        ms.Write(tail.ToArray(), 0, tail.Count);

        byte[] result = ms.ToArray();
        var verify = ParseSettings(result);
        if (!verify.IsValid || Math.Abs(verify.Kelvin - clampedKelvin) > 1)
            throw new InvalidDataException("Round-trip validation failed for Night Light settings blob.");

        return result;
    }

    /// <summary>
    /// Builds the paired 13-byte CloudStore Cloud metadata blob (43-42-01-00-0A-00-26-&lt;ts&gt;-00)
    /// that Windows 11 updates alongside Current\... blobs.
    /// </summary>
    public static byte[] BuildCloudTimestampBlob(long timestampUnixSeconds)
    {
        byte[] tsBytes = EncodeUnsignedVarint(timestampUnixSeconds);
        using var ms = new MemoryStream(8 + tsBytes.Length);
        ms.Write(new byte[] { 0x43, 0x42, 0x01, 0x00, 0x0A, 0x00, 0x26 }, 0, 7);
        ms.Write(tsBytes, 0, tsBytes.Length);
        ms.WriteByte(0x00);
        return ms.ToArray();
    }

    /// <summary>
    /// Encodes Kelvin (1200–6500) into the 2-byte Bond CompactBinary v1 ZigZag + LEB128 representation.
    /// </summary>
    public static (byte Lo, byte Hi) EncodeKelvinBytes(int kelvin)
    {
        int clamped = ColorTemperature.ClampKelvin(kelvin);
        uint zigZag = (uint)(clamped << 1);
        byte lo = (byte)((zigZag & 0x7Fu) | 0x80u);
        byte hi = (byte)(zigZag >> 7);
        return (lo, hi);
    }

    /// <summary>
    /// Decodes the 2-byte Bond CompactBinary v1 ZigZag + LEB128 Kelvin representation.
    /// </summary>
    public static int DecodeKelvinBytes(byte lo, byte hi)
    {
        uint zigZag = (uint)(lo & 0x7F) | ((uint)hi << 7);
        return (int)(zigZag >> 1);
    }

    private readonly record struct CloudStoreEnvelope(int TimestampStart, int TimestampLength, long Timestamp, int LengthByteIndex, int InnerLength, int InnerStart);

    private static bool TryLocateEnvelope(byte[]? data, out CloudStoreEnvelope envelope, out string? error)
    {
        envelope = default;
        error = null;

        if (data is null || data.Length < 28)
        {
            error = "Registry blob is missing or too short.";
            return false;
        }

        for (int i = 0; i < CloudStoreHeader.Length; i++)
        {
            if (data[i] != CloudStoreHeader[i])
            {
                error = $"Unexpected CloudStore header byte at index {i} (got 0x{data[i]:X2}, expected 0x{CloudStoreHeader[i]:X2}).";
                return false;
            }
        }

        int tsStart = CloudStoreHeader.Length; // 10
        if (!TryDecodeUnsignedVarint(data, tsStart, out long ts, out int tsLen))
        {
            error = "Failed to decode CloudStore LEB128 timestamp.";
            return false;
        }

        int prefixPos = tsStart + tsLen;
        if (prefixPos + InnerPayloadPrefix.Length + 1 + InnerBondHeader.Length >= data.Length)
        {
            error = "CloudStore blob truncated before inner Bond payload.";
            return false;
        }

        for (int i = 0; i < InnerPayloadPrefix.Length; i++)
        {
            if (data[prefixPos + i] != InnerPayloadPrefix[i])
            {
                error = $"Unexpected inner payload prefix at index {prefixPos + i}.";
                return false;
            }
        }

        int lengthByteIndex = prefixPos + InnerPayloadPrefix.Length;
        int innerLength = data[lengthByteIndex];
        int innerStart = lengthByteIndex + 1;

        for (int i = 0; i < InnerBondHeader.Length; i++)
        {
            if (data[innerStart + i] != InnerBondHeader[i])
            {
                error = $"Unexpected inner Bond header at index {innerStart + i}.";
                return false;
            }
        }

        envelope = new CloudStoreEnvelope(tsStart, tsLen, ts, lengthByteIndex, innerLength, innerStart);
        return true;
    }

    private static int FindTemperatureTag(byte[] data, int start, int end) =>
        FindSequence(data, start, end - 2, TempTag0, TempTag1);

    private static int FindSequence(byte[] data, int start, int end, byte b0, byte b1)
    {
        int limit = Math.Min(end, data.Length) - 1;
        for (int i = Math.Max(0, start); i < limit; i++)
        {
            if (data[i] == b0 && data[i + 1] == b1)
                return i;
        }
        return -1;
    }

    private static int FindSequence3(byte[] data, int start, int end, byte b0, byte b1, byte b2)
    {
        int limit = Math.Min(end, data.Length) - 2;
        for (int i = Math.Max(0, start); i < limit; i++)
        {
            if (data[i] == b0 && data[i + 1] == b1 && data[i + 2] == b2)
                return i;
        }
        return -1;
    }

    private static long ComputeNextTimestamp(long existing, long? nowUnixSeconds)
    {
        long now = nowUnixSeconds ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        return Math.Max(existing + 1, now);
    }

    public static bool TryDecodeUnsignedVarint(byte[] data, int offset, out long value, out int bytesRead)
    {
        value = 0;
        bytesRead = 0;
        int shift = 0;

        for (int i = offset; i < data.Length && bytesRead < 10; i++)
        {
            byte b = data[i];
            bytesRead++;
            value |= (long)(b & 0x7F) << shift;
            if ((b & 0x80) == 0)
                return true;
            shift += 7;
        }

        return false;
    }

    public static byte[] EncodeUnsignedVarint(long value)
    {
        ulong v = (ulong)Math.Max(0, value);
        var bytes = new List<byte>(10);
        do
        {
            byte b = (byte)(v & 0x7Ful);
            v >>= 7;
            if (v != 0) b |= 0x80;
            bytes.Add(b);
        } while (v != 0);

        return bytes.ToArray();
    }
}
