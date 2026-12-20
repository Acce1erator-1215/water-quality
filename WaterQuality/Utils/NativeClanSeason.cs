using System;
using System.Buffers;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Newtonsoft.Json.Linq;

namespace WaterQuality.Utils;

internal static class NativeClanSeason
{
    internal sealed record Season([property: JsonRequired] ulong[] Participants, [property: JsonRequired] ulong[] Observed)
    {
        public static string Id(ulong id) => id.ToString(CultureInfo.InvariantCulture);
    }

    private static volatile bool unavailable;
    private static volatile bool wideUnavailable;

    [DllImport("water_replay.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.ApplicationDirectory | DllImportSearchPath.System32)]
    private static extern int water_clan_season_v1(byte[] input, nuint length, int latest, [Out] byte[] output, nuint capacity);

    [DllImport("water_replay.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.ApplicationDirectory | DllImportSearchPath.System32)]
    private static extern int water_clan_season_v2(byte[] input, nuint length, int latest, [Out] byte[] output, nuint capacity);

    internal static Season? Read(JObject data, int latest)
    {
        bool wide = (data["items"] as JArray)?.OfType<JObject>().Any(member =>
            ulong.TryParse(member["id"]?.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out ulong id) &&
            id > uint.MaxValue) == true;
        if (unavailable || wide && wideUnavailable) return null;
        var input = Encoding.UTF8.GetBytes(data.ToString(Newtonsoft.Json.Formatting.None));
        if (input.Length > 512 * 1024) return null;
        const int capacity = 65536;
        var output = ArrayPool<byte>.Shared.Rent(capacity);
        try
        {
            int count = wide ? water_clan_season_v2(input, (nuint)input.Length, latest, output, capacity)
                : water_clan_season_v1(input, (nuint)input.Length, latest, output, capacity);
            if (count <= 0 || count > capacity) return null;
            var reply = JsonSerializer.Deserialize<Season>(output.AsSpan(0, count));
            return reply is { Participants: not null, Observed: not null } &&
                reply.Observed.All(id => id is > 0 and <= WoWsNumbers.MaxAccountId) && !reply.Participants.Except(reply.Observed).Any() ? reply : null;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            if (wide && e is EntryPointNotFoundException) wideUnavailable = true;
            else unavailable = true;
            return null;
        }
        catch (JsonException) { return null; }
        finally { ArrayPool<byte>.Shared.Return(output); }
    }
}
