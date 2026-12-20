using System;
using System.Buffers;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace WaterQuality.Utils;

internal static class NativeFleet
{
    private const int InputLimit = 4_000_000;
    private const int OutputLimit = 1_048_576;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static volatile bool unavailable;
    private static volatile bool wideUnavailable;

    [DllImport("water_replay.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.ApplicationDirectory | DllImportSearchPath.System32)]
    private static extern int water_fleet_projection_v1(byte[] input, nuint length, uint account, [Out] byte[] output, nuint capacity);

    [DllImport("water_replay.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.ApplicationDirectory | DllImportSearchPath.System32)]
    private static extern int water_fleet_projection_v2(byte[] input, nuint length, ulong account, [Out] byte[] output, nuint capacity);

    internal static ReplayStatsClient.ShipMode[]? Parse(string text, string id)
    {
        if (unavailable || text.Length > InputLimit || !ulong.TryParse(id, NumberStyles.None,
            CultureInfo.InvariantCulture, out var account) || account is 0 or > WoWsNumbers.MaxAccountId ||
            id != account.ToString(CultureInfo.InvariantCulture)) return null;
        bool wide = account > uint.MaxValue;
        if (wide && wideUnavailable) return null;
        byte[]? input = null, output = null;
        try
        {
            int length = Utf8.GetByteCount(text);
            if (length is 0 or > InputLimit) return null;
            int capacity = Math.Clamp(length, 4096, OutputLimit);
            input = ArrayPool<byte>.Shared.Rent(length);
            output = ArrayPool<byte>.Shared.Rent(capacity);
            Utf8.GetBytes(text.AsSpan(), input);
            int count = wide ? water_fleet_projection_v2(input, (nuint)length, account, output, (nuint)capacity)
                : water_fleet_projection_v1(input, (nuint)length, (uint)account, output, (nuint)capacity);
            return count is > 0 && count <= capacity
                ? JsonSerializer.Deserialize<ReplayStatsClient.ShipMode[]>(output.AsSpan(0, count))
                : null;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            if (wide && e is EntryPointNotFoundException) wideUnavailable = true;
            else unavailable = true;
            return null;
        }
        catch (Exception e) when (e is JsonException or EncoderFallbackException) { return null; }
        finally
        {
            if (input != null) ArrayPool<byte>.Shared.Return(input, clearArray: true);
            if (output != null) ArrayPool<byte>.Shared.Return(output, clearArray: true);
        }
    }
}
