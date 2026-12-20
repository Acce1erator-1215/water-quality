using System;
using System.Buffers;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using static WaterQuality.Utils.ReplayStatsClient;

namespace WaterQuality.Utils;

// Export no account or clan metadata. The output uses the same row indexes as the request.
internal static class NativeCounterDelta
{
    private const int MaxRows = 16_384;
    private const uint Present = 1 << 4;
    private static volatile bool unavailable;

    [StructLayout(LayoutKind.Sequential)]
    private struct Row
    {
        public long Battles, Wins, Damage, Frags, Xp, Planes;
        public uint Ship, Mode, Flags, Reserved;

        public readonly AccountMode ToStats(string mode) => new(mode, Battles, Wins,
            (Flags & 1) != 0 ? Damage : null, (Flags & 2) != 0 ? Frags : null,
            (Flags & 4) != 0 ? Xp : null, (Flags & 8) != 0 ? Planes : null);
    }

    [DllImport("water_replay.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory |
        DllImportSearchPath.ApplicationDirectory | DllImportSearchPath.System32)]
    private static extern int water_counter_delta_v1([In] Row[] current, nuint currentCount,
        [In] Row[] previous, nuint previousCount, [Out] Row[] output);

    private static bool Pack(Row[] output, AccountMode[] modes, ShipMode[] ships)
    {
        for (int i = 0; i < modes.Length; i++)
            if (!Write(i, 0, modes[i])) return false;
        for (int i = 0; i < ships.Length; i++)
        {
            if (ships[i]?.ShipId is not { Length: > 0 } id ||
                id[0] == '0' || id.AsSpan().IndexOfAnyExceptInRange('0', '9') >= 0 ||
                !uint.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out uint ship) ||
                !Write(modes.Length + i, ship, ships[i].Stats)) return false;
        }
        return true;

        bool Write(int index, uint ship, AccountMode? row)
        {
            int mode = row?.Mode switch { "pvp" => 0, "pvp_solo" => 1, "pvp_div2" => 2, "pvp_div3" => 3, _ => -1 };
            if (mode < 0 || row == null) return false;
            output[index] = new Row
            {
                Ship = ship, Mode = (uint)mode, Battles = row.Battles, Wins = row.Wins,
                Damage = row.Damage.GetValueOrDefault(), Frags = row.Frags.GetValueOrDefault(),
                Xp = row.Xp.GetValueOrDefault(), Planes = row.Planes.GetValueOrDefault(),
                Flags = (row.Damage.HasValue ? 1u : 0u) | (row.Frags.HasValue ? 2u : 0u) |
                    (row.Xp.HasValue ? 4u : 0u) | (row.Planes.HasValue ? 8u : 0u)
            };
            return true;
        }
    }

    internal static bool TryCompare(AccountTotals account, AccountTotals previous, out AccountTotals? result)
    {
        result = null;
        if (unavailable || account.Modes is not { Length: > 0 } || previous.Modes is not { Length: > 0 } ||
            account.Ships == null || previous.Ships == null ||
            account.Modes.Length > MaxRows - account.Ships.Length ||
            previous.Modes.Length > MaxRows - previous.Ships.Length) return false;
        var currentModes = FillBaseExperience(account.Modes, account.Ships);
        var previousModes = FillBaseExperience(previous.Modes, previous.Ships);
        int currentCount = currentModes.Length + account.Ships.Length;
        int previousCount = previousModes.Length + previous.Ships.Length;
        var pool = ArrayPool<Row>.Shared;
        var current = pool.Rent(currentCount);
        var before = pool.Rent(previousCount);
        var output = pool.Rent(currentCount);
        try
        {
            if (!Pack(current, currentModes, account.Ships) || !Pack(before, previousModes, previous.Ships))
                return false;
            int status = water_counter_delta_v1(current, (nuint)currentCount, before, (nuint)previousCount, output);
            if (status == 0) return true;
            if (status != 1) return false;

            var modes = new List<AccountMode>(currentModes.Length);
            var ships = new List<ShipMode>(account.Ships.Length);
            for (int i = 0; i < currentCount; i++)
            {
                var row = output[i];
                if (row.Flags == 0) continue;
                if ((row.Flags & Present) == 0 || row.Flags > 31 || row.Reserved != 0 ||
                    row.Mode != current[i].Mode || row.Ship != current[i].Ship) return false;
                if (i < currentModes.Length)
                    modes.Add(row.ToStats(currentModes[i].Mode));
                else
                {
                    var original = account.Ships[i - currentModes.Length];
                    ships.Add(original with { Stats = row.ToStats(original.Stats.Mode) });
                }
            }
            var selectedShips = ships.ToArray();
            result = account with { Modes = FillBaseExperience(modes.ToArray(), selectedShips), Ships = selectedShips };
            return true;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            unavailable = true;
            return false;
        }
        finally
        {
            pool.Return(current);
            pool.Return(before);
            pool.Return(output);
        }
    }
}
