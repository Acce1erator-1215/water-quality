using System;
using System.Buffers;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using Newtonsoft.Json.Linq;

namespace WaterQuality.Utils;

// The host retains I/O, localization, sorting and visibility decisions.
internal static partial class NativeStatistics
{
    private const string Library = "water_replay.dll";
    private const DllImportSearchPath SearchPath = DllImportSearchPath.AssemblyDirectory
        | DllImportSearchPath.ApplicationDirectory | DllImportSearchPath.System32;
    private static bool battleUnavailable;
    private static bool ratingUnavailable;
    private static bool encountersUnavailable;
    private static bool mergeUnavailable;
    private static bool linksUnavailable;
    private static bool namesUnavailable;

    private delegate int Calculate(byte[] input, nuint length, byte[] output, nuint capacity);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(SearchPath)]
    private static extern int water_battle_stats_v1(byte[] input, nuint length, [Out] byte[] output, nuint capacity);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(SearchPath)]
    private static extern int water_personal_rating_v1(byte[] input, nuint length, [Out] byte[] output, nuint capacity);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(SearchPath)]
    private static extern int water_encounters_v1(byte[] input, nuint length, [Out] byte[] output, nuint capacity);

    internal sealed record EncounterRow(int Server, string Label, string? Id, long? Ticks, int BattleIndex, bool HasClan);
    internal sealed record EncounterGroup([property: JsonRequired] int Source, [property: JsonRequired] string? Id,
        [property: JsonRequired] int[] Times);

    internal static EncounterGroup[]? Encounters(EncounterRow[] rows) =>
        Volatile.Read(ref encountersUnavailable) || rows.Length > 16000 ? null :
            Invoke<EncounterGroup[]>(water_encounters_v1, rows, 256 * 1024, ref encountersUnavailable);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(SearchPath)]
    private static extern int water_history_merge_v1(byte[] input, nuint length, [Out] byte[] output, nuint capacity);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(SearchPath)]
    private static extern int water_history_links_v1(byte[] input, nuint length, [Out] byte[] output, nuint capacity);

    internal enum HistoryField { InferredWin, Outcome, Damage, Frags, Planes, Experience, Division, MatchGroup }

    internal sealed record HistorySource(int Key, bool ReplayOnly, bool Imported, int Present);
    internal sealed record HistoryBattle([property: JsonRequired] int First, [property: JsonRequired] int?[] Sources);
    private sealed record HistoryLinksRequest(int[] Entries, int[] Replays);
    internal sealed record HistoryLinks([property: JsonRequired] int?[] Matched, [property: JsonRequired] int[] Unmatched);

    internal static HistoryBattle[]? MergeHistory(HistorySource[] rows) =>
        Volatile.Read(ref mergeUnavailable) || rows.Length > 16000 ? null :
            Invoke<HistoryBattle[]>(water_history_merge_v1, rows, 256 * 1024, ref mergeUnavailable);

    internal static HistoryLinks? LinkHistory(int[] entries, int[] replays) =>
        Volatile.Read(ref linksUnavailable) || entries.Length > 16000 || replays.Length > 16000 ? null :
            Invoke<HistoryLinks>(water_history_links_v1, new HistoryLinksRequest(entries, replays), 256 * 1024, ref linksUnavailable);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(SearchPath)]
    private static extern int water_ship_names_v1(byte[] input, nuint length, [Out] byte[] output, nuint capacity);

    internal sealed record ShipNames(string? Local, string? Simplified, string? Full, string? Short);
    private sealed record ShipNamesRequest(bool Traditional, bool Simplified, ShipNames[] Ships);

    internal static int[][]? SelectShipNames(bool traditional, bool simplified, ShipNames[] ships) =>
        Volatile.Read(ref namesUnavailable) || ships.Length > 10000 ? null :
            Invoke<int[][]>(water_ship_names_v1, new ShipNamesRequest(traditional, simplified, ships), 128 * 1024, ref namesUnavailable);

    private sealed record Reference(double Damage, double Frags, double Wins);
    private sealed record RatingRequest(RatingRow[] Rows, long? Total);
    private sealed record RatingRow(long Battles, long Wins, double? Damage, double? Frags, Reference? Reference);
    private sealed record RatingReply([property: JsonRequired] PersonalRating.Rating? Rating);

    private sealed record BattleRequest(int OwnerTeam, int? Winner, bool Rate, BattleRow[] Players);
    private sealed record BattleRow(string Account, int Team, string Class, bool Masked, int? Experience,
        int? Damage, int? Frags, int? Spotting, long? Potential, int? MaxHealth, ReplayPostBattle.Interaction[]? Interactions,
        double? ObjectivePoints, double? AntiAirPoints, Reference? Reference);
    private sealed record BattleReply([property: JsonRequired] TeamReply Allies, [property: JsonRequired] TeamReply Enemies);
    private sealed record TeamReply([property: JsonRequired] RowReply[] Rows, [property: JsonRequired] BattlePerformance.Mean Rating,
        [property: JsonRequired] double? MedianRating, [property: JsonRequired] BattlePerformance.Mean Experience,
        [property: JsonRequired] BattlePerformance.Mean Damage, [property: JsonRequired] long? TotalDamage);
    private sealed record RowReply([property: JsonRequired] int Index, [property: JsonRequired] PersonalRating.Rating? Rating,
        [property: JsonRequired] double? Contribution);

    private static Reference? Benchmark(JObject? expected, string? id)
    {
        if (id == null || expected?[id] is not JObject reference) return null;
        return new(PersonalRating.Positive(reference["average_damage_dealt"]) ?? 0,
            PersonalRating.Positive(reference["average_frags"]) ?? 0,
            PersonalRating.Positive(reference["win_rate"]) ?? 0);
    }

    private static TReply? Invoke<TReply>(Calculate entry, object request, int capacity, ref bool unavailable)
        where TReply : class
    {
        var buffer = ArrayPool<byte>.Shared.Rent(capacity);
        try
        {
            var data = request is byte[] encoded ? encoded : JsonSerializer.SerializeToUtf8Bytes(request);
            if (data.Length > 2_000_000) return null;
            int count = entry(data, (nuint)data.Length, buffer, (nuint)capacity);
            return count > 0 && count <= capacity
                ? JsonSerializer.Deserialize<TReply>(buffer.AsSpan(0, count)) : null;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            Volatile.Write(ref unavailable, true);
            return null;
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException) { return null; }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }

    private static bool ValidRating(PersonalRating.Rating? value) =>
        value == null || double.IsFinite(value.Value) && value.Battles > 0 && value.Total >= value.Battles;

    internal static bool TryRating(IReadOnlyList<PersonalRating.ShipResult> ships, JObject expected, long? total,
        out PersonalRating.Rating? result)
    {
        result = null;
        if (Volatile.Read(ref ratingUnavailable) || ships.Count > 12000) return false;
        var rows = ships.Select(s => new RatingRow(s.Battles, s.Wins, s.Damage, s.Frags, Benchmark(expected, s.ShipId))).ToArray();
        var reply = Invoke<RatingReply>(water_personal_rating_v1, new RatingRequest(rows, total), 1024, ref ratingUnavailable);
        if (reply == null || !ValidRating(reply.Rating)) return false;
        result = reply.Rating;
        return true;
    }

    internal static bool TryBattle(ReplayPostBattle.Scoreboard board, string mode, JObject? expected,
        TestShips.Snapshot catalog, bool developerMode, out BattlePerformance.Report? report)
    {
        report = null;
        if (Volatile.Read(ref battleUnavailable) || board.OwnerTeam is not (0 or 1) || board.Players.Length > 128) return false;
        bool rate = BattlePerformance.SupportsRating(mode);
        var rows = board.Players.Select(p => catalog.Mask(p.Ship, developerMode)
            ? new BattleRow(p.Account, p.Team, "", true, null, null, null, null, null, null, null, null, null, null)
            : new BattleRow(p.Account, p.Team, rate ? ShipInfoUtils.GetShipTypeByID(p.Ship) : "", false,
                p.Experience, p.Damage, p.Frags, p.Spotting, p.Potential, p.MaxHealth, rate ? p.Interactions : null,
                p.ObjectivePoints, p.AntiAirPoints, rate ? Benchmark(expected, p.Ship) : null)).ToArray();
        var reply = Invoke<BattleReply>(water_battle_stats_v1,
            new BattleRequest(board.OwnerTeam, board.Winner, rate, rows), 128 * 1024, ref battleUnavailable);
        if (reply == null) return false;
        var allies = Group(reply.Allies, board.OwnerTeam);
        var enemies = Group(reply.Enemies, 1 - board.OwnerTeam);
        if (allies == null || enemies == null) return false;
        report = new(allies, enemies);
        return true;

        BattlePerformance.Team? Group(TeamReply? group, int side)
        {
            int[] indexes = Enumerable.Range(0, rows.Length).Where(i => rows[i].Team == side).ToArray();
            int visible = indexes.Count(i => !rows[i].Masked);
            bool ValidMean(BattlePerformance.Mean? value) =>
                value != null && value.Total == visible && value.Count >= 0 && value.Count <= visible &&
                (value.Count == 0 ? value.Value == null : value.Value is double n && double.IsFinite(n));
            if (group?.Rows == null || group.Rows.Length != indexes.Length || !ValidMean(group.Rating) ||
                !ValidMean(group.Experience) || !ValidMean(group.Damage) ||
                (group.MedianRating is double median && !double.IsFinite(median))) return null;
            var players = new BattlePerformance.Player[indexes.Length];
            for (int i = 0; i < indexes.Length; i++)
            {
                int index = indexes[i];
                var row = group.Rows[i];
                if (row == null || row.Index != index || !ValidRating(row.Rating) ||
                    (row.Contribution is double score && !double.IsFinite(score))) return null;
                var p = board.Players[index];
                players[i] = rows[index].Masked
                    ? BattlePerformance.Mask(p)
                    : new BattlePerformance.Player(p, row.Rating, row.Contribution);
            }
            return new(players.OrderByDescending(p => p.Score.Experience).ThenBy(p => p.Score.Name).ToArray(),
                group.Rating, group.MedianRating, group.Experience, group.Damage, group.TotalDamage);
        }
    }
}
