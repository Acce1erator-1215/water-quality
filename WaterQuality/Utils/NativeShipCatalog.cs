using System;
using System.Buffers;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace WaterQuality.Utils;

internal static class NativeShipCatalog
{
    [DllImport("water_replay.dll", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory |
        DllImportSearchPath.ApplicationDirectory | DllImportSearchPath.System32)]
    private static extern int water_ship_catalog_v1([MarshalAs(UnmanagedType.LPWStr)] string folder,
        nuint length, uint build, [Out] byte[] output, nuint capacity);

    private static volatile bool unavailable;
    private sealed record NativeShip(string Code, string Group, int Tier, string Name, GameShipCatalog.Disposition? Disposition);

    internal static bool TryRead(string folder, string build,
        [NotNullWhen(true)] out Dictionary<string, GameShipCatalog.Ship>? ships)
    {
        ships = null;
        if (unavailable || folder.Contains('\0') ||
            !uint.TryParse(build, NumberStyles.None, CultureInfo.InvariantCulture, out uint number) ||
            number == 0 || number.ToString(CultureInfo.InvariantCulture) != build) return false;

        const int capacity = 2_000_000;
        byte[] buffer = ArrayPool<byte>.Shared.Rent(capacity);
        try
        {
            int count = water_ship_catalog_v1(folder, (nuint)folder.Length, number, buffer, capacity);
            if (count <= 0 || count > capacity) return false;
            var result = JsonSerializer.Deserialize<Dictionary<string, NativeShip>>(buffer.AsSpan(0, count));
            if (result is not { Count: >= 700 and <= 10000 } ||
                result.Any(row =>
                    !uint.TryParse(row.Key, NumberStyles.None, CultureInfo.InvariantCulture, out uint id) ||
                    id == 0 || row.Value is not { Code.Length: 7, Name: not null, Group: not null, Tier: >= 1 and <= 11 } ||
                    row.Value.Disposition is < GameShipCatalog.Disposition.Keep or > GameShipCatalog.Disposition.Released))
                return false;
            ships = result.ToDictionary(row => row.Key, row => new GameShipCatalog.Ship(
                row.Value.Code, row.Value.Group, row.Value.Tier, row.Value.Name) { NativeDisposition = row.Value.Disposition });
            return true;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            unavailable = true;
            return false;
        }
        catch (JsonException) { return false; }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }
}
