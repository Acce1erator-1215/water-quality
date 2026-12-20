using System;
using System.Runtime.InteropServices;
using System.Text.Json.Serialization;
using static WaterQuality.Utils.ReplayStatsClient;

namespace WaterQuality.Utils;

internal static partial class NativeStatistics
{
    internal sealed record PlayerSnapshotInput(DateTimeOffset? Timestamp, bool HasTime, string Payload)
    {
        public long? Seconds => Timestamp?.ToUnixTimeSeconds();
    }
    internal sealed record PlayerSnapshotRange(DateOnly From, DateOnly LegacyFrom, long Earliest);
    internal sealed record PlayerSnapshotListing(int Index, long Battles);
    internal sealed record ImportedPlayerSnapshot(long Seconds, SharedSnapshot Totals);
    private sealed record PlayerSnapshotShip(int Index, AccountMode Stats);
    private sealed record PlayerSnapshotDelta(AccountMode[] Modes, PlayerSnapshotShip[] Ships);
    private sealed record PlayerSnapshotBaseline(int Index, bool Partial, PlayerSnapshotDelta Delta);
    private sealed record PlayerSnapshotReply<T>([property: JsonRequired] T? Result) where T : class;

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(SearchPath)]
    private static extern int water_player_snapshots_v1(byte[] input, nuint length, [Out] byte[] output, nuint capacity);

    private static PlayerSnapshotReply<T>? PlayerSnapshot<T>(object request) where T : class =>
        ReadRecentReply<PlayerSnapshotReply<T>>(water_player_snapshots_v1, request);

    internal static PlayerSnapshotRange? PlanPlayerSnapshots(DateTimeOffset now, int days, bool dateOnly)
    {
        var today = DateOnly.FromDateTime(now.LocalDateTime);
        var cutoff = days > 0 && !dateOnly ? DateOnly.FromDateTime(now.AddDays(-days).LocalDateTime) : today;
        return PlayerSnapshot<PlayerSnapshotRange>(new { Kind = "Range", Days = days,
            Today = today.DayNumber, CutoffDay = cutoff.DayNumber, Now = now.ToUnixTimeSeconds(), DateOnly = dateOnly })?.Result;
    }

    internal static PlayerSnapshotListing[]? ListPlayerSnapshots(PlayerSnapshotInput[] candidates, string account, DateTimeOffset now) =>
        PlayerSnapshot<PlayerSnapshotListing[]>(new { Kind = "List", Candidates = candidates, Account = account, Latest = now.ToUnixTimeSeconds() })?.Result;

    internal static bool TryChoosePlayerSnapshot(PlayerSnapshotInput[] candidates, AccountTotals account,
        DateTimeOffset now, long earliest, out PlayerReports.Recent? result)
    {
        result = null;
        var reply = PlayerSnapshot<PlayerSnapshotBaseline>(new { Kind = "Choose", Candidates = candidates, Account = account.Id,
            Latest = now.ToUnixTimeSeconds(), Earliest = earliest, Current = new { account.Modes, account.Ships } });
        if (reply == null) return false;
        if (reply.Result is not { } row) return true;
        if ((uint)row.Index >= (uint)candidates.Length || candidates[row.Index].Timestamp is not { } from ||
            ApplyPlayerDelta(account, row.Delta) is not { } totals) return false;
        result = new(from, now, totals, candidates[row.Index].HasTime, row.Partial);
        return true;
    }

    internal static bool TryComparePlayerSnapshot(AccountTotals account, AccountTotals previous, out AccountTotals? result)
    {
        result = null;
        var reply = PlayerSnapshot<PlayerSnapshotDelta>(new { Kind = "Delta", Current = new { account.Modes, account.Ships },
            Previous = new { previous.Modes, previous.Ships } });
        if (reply == null) return false;
        if (reply.Result is not { } delta) return true;
        result = ApplyPlayerDelta(account, delta);
        return result != null;
    }

    private static AccountTotals? ApplyPlayerDelta(AccountTotals account, PlayerSnapshotDelta delta)
    {
        var ships = new ShipMode[delta.Ships.Length];
        int previous = -1;
        for (int i = 0; i < ships.Length; i++)
        {
            var row = delta.Ships[i];
            if (row.Index <= previous || row.Index >= account.Ships.Length || row.Stats.Mode != account.Ships[row.Index].Stats.Mode)
                return null;
            previous = row.Index;
            ships[i] = account.Ships[row.Index] with { Stats = row.Stats };
        }
        return account with { Modes = delta.Modes, Ships = ships };
    }

    internal static bool TryImportPlayerSnapshots(string payload, AccountTotals account, DateTimeOffset now,
        out ImportedPlayerSnapshot[]? result)
    {
        var reply = PlayerSnapshot<ImportedPlayerSnapshot[]>(new { Kind = "Import", Payload = payload,
            account.Modes, Latest = now.ToUnixTimeSeconds() });
        result = reply?.Result;
        return reply != null;
    }

    internal static string? EncodePlayerSnapshot(AccountTotals account) => PlayerSnapshot<string>(new
    {
        Kind = "Encode", account.Id, account.Hidden, Totals = new { account.Modes, account.Ships }
    })?.Result;
}
