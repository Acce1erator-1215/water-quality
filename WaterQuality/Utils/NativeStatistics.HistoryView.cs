using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Newtonsoft.Json.Linq;

namespace WaterQuality.Utils;

internal static partial class NativeStatistics
{
    internal sealed record HistoryListRow(DateOnly? Day, string Mode, string Outcome, bool SearchMatch = true);
    internal sealed record HistoryDayResult(DateOnly? Day, HistoryResults Results, int[] Indexes);
    internal sealed record HistoryImportRow(string Mode, string Arena, string Summary, string? Owner = null);
    internal sealed record HistoryImported(string Mode, string Outcome, double? Damage, int? Frags, int? Planes,
        uint[]? Ships = null, uint? OwnerShip = null);
    internal sealed record RecordedBattle(DateOnly? Day, string Mode, string Outcome, string ShipKey, string? ShipId,
        int? Division, double? Damage, int? Frags, int? Planes, int? Xp, bool Masked);
    internal sealed record RecordedSample(double Sum, int Count)
    {
        internal string Format(int battles, string format)
        {
            if (Count == 0) return "—";
            string value = (Sum / Count).ToString(format);
            return Count == battles ? value : $"{value} ({Count}/{battles})";
        }
    }
    internal sealed record RecordedMetrics(HistoryResults Results, RecordedSample Damage, RecordedSample Frags,
        RecordedSample Planes, RecordedSample Xp, PersonalRating.Rating? Rating);
    internal sealed record RecordedDivision(int? Size, RecordedMetrics Metrics);
    internal sealed record RecordedShip(int Index, RecordedMetrics Metrics);
    internal sealed record RecordedHistory(DateOnly? From, DateOnly? To, RecordedMetrics Overall,
        RecordedDivision[] Divisions, RecordedShip[] Ships);
    internal sealed record HistoryShipSnapshot(long Time, int AccountBattles, int Battles, int Wins);
    private sealed record HistoryReply<T>(T Value);
    internal sealed record BattleRank(int Place, int TeamSize, bool Tied);
    internal sealed record StatisticsMatch(string Mode, string[]? Ships, int? Rank, bool HasReplay = true);
    internal sealed record RankAverage(int Matches, int Ranked, long Sum, int MissingFile = 0);
    internal sealed record ShipFrequency(int Battles, int Appearances);
    internal sealed record HistoryStatistics(int Matches, int Rosters, Dictionary<string, ShipFrequency> Ships,
        RankAverage Random, RankAverage Ranked);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(SearchPath)]
    private static extern int water_history_view_v1(byte[] input, nuint length, [Out] byte[] output, nuint capacity);

    internal static BattleRank? CalculateBattleRank(ReplayPostBattle.Scoreboard board) =>
        ReadRecentReply<HistoryReply<BattleRank?>>(water_history_view_v1, new
        {
            Kind = "BattleRank", Owner = board.OwnerAccount, Team = board.OwnerTeam,
            Players = board.Players.Select(player => new { player.Account, player.Team, player.Experience })
        })?.Value;

    internal static HistoryStatistics? ProjectHistoryStatistics(IEnumerable<StatisticsMatch> matches) =>
        ReadRecentReply<HistoryStatistics>(water_history_view_v1, new { Kind = "HistoryStatistics", Matches = matches });

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(SearchPath)]
    private static extern int water_encounter_report_v1(byte[] input, nuint length, [Out] byte[] output, nuint capacity);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(SearchPath)]
    private static extern int water_consolidate_history_v1(byte[] input, nuint length, [Out] byte[] output, nuint capacity);

    internal sealed record HistoryConsolidationRow(string Stamp, string Owner, string Region, string Path, long Id,
        bool ReplayOnly, bool Imported, int Present);

    internal static HistoryBattle[]? ConsolidateHistoryRows(HistoryConsolidationRow[] entries) =>
        ReadRecentReply<HistoryBattle[]>(water_consolidate_history_v1, entries);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(SearchPath)]
    private static extern int water_catalog_history_links_v1(byte[] input, nuint length, [Out] byte[] output, nuint capacity);

    internal sealed record HistoryLinkRow(string Stamp, string Owner);

    internal static HistoryLinks? LinkHistoryCatalog(HistoryLinkRow[] entries, HistoryLinkRow[] replays) =>
        ReadRecentReply<HistoryLinks>(water_catalog_history_links_v1, new { Entries = entries, Replays = replays });

    internal sealed record EncounterSummary(string Name, string? ClanTag, int Server, string? Id, long?[] Times);
    internal sealed record EncounterReport(EncounterSummary[] Players, EncounterSummary[] Clans);

    internal static EncounterReport? ProjectEncounters(HistoryEncounters.Battle[] battles) =>
        ReadRecentReply<EncounterReport>(water_encounter_report_v1, battles.Select(battle => new
        {
            Time = battle.Time?.Ticks, Server = (int)battle.Server,
            Participants = battle.Participants.Select(player => new
            {
                player.Name, NameKey = player.Name.ToUpperInvariant(), player.AccountId, player.ClanTag,
                ClanKey = player.ClanTag?.Trim().ToUpperInvariant(), player.ClanId, Server = (int)player.Server
            })
        }));

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(SearchPath)]
    private static extern int water_encounter_tracking_v1(byte[] input, nuint length, [Out] byte[] output, nuint capacity);

    internal sealed record TrackingIdentity(string Name, int Server, string? Id);
    internal sealed record TrackingView(int[] Counts, int?[] Matched);

    internal static TrackingView? ProjectEncounterTracking(HistoryEncounters.Summary[] records, TrackingIdentity[] current,
        DateTime? cutoff) => ReadRecentReply<TrackingView>(water_encounter_tracking_v1, new
        {
            Records = records.Select(row => new { Name = row.Name.ToUpperInvariant(), Server = (int)row.Server, row.Id,
                Times = row.Times.Select(time => time?.Ticks) }),
            Current = current.Select(row => row with { Name = row.Name.ToUpperInvariant() }), Cutoff = cutoff?.Ticks
        });

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(SearchPath)]
    private static extern long water_history_date_v1(string input, nuint length, uint full);

    internal static long HistoryDate(string input, bool full)
    {
        if (input.Length < 10) return -1;
        try { return water_history_date_v1(input, (nuint)input.Length, full ? 1u : 0u); }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException) { return -1; }
    }

    internal static HistoryDayResult[]? ProjectHistoryDays(HistoryListRow[] rows, string? mode = null, string? outcome = null) =>
        ReadRecentReply<HistoryDayResult[]>(water_history_view_v1, new { Kind = "Days", Rows = rows, Mode = mode, Outcome = outcome });

    internal static HistoryImported[]? ProjectImportedHistory(HistoryImportRow[] rows) =>
        ReadRecentReply<HistoryImported[]>(water_history_view_v1, new { Kind = "Import", Rows = rows });

    internal static HistoryShipSnapshot? ReadHistoryShipSnapshot(string payload, string? owner, string stamp) =>
        ReadRecentReply<HistoryReply<HistoryShipSnapshot?>>(water_history_view_v1,
            new { Kind = "Snapshot", Payload = payload, Owner = owner, Stamp = stamp })?.Value;

    internal static bool? InferHistoryWin(HistoryShipSnapshot before, HistoryShipSnapshot after) =>
        ReadRecentReply<HistoryReply<bool?>>(water_history_view_v1, new { Kind = "Infer", Before = before, After = after })?.Value;

    internal static RecordedHistory? ProjectRecordedHistory(RecordedBattle[] rows, DateOnly? since, DateOnly today, JObject? expected) =>
        ReadRecentReply<RecordedHistory>(water_history_view_v1, new
        {
            Kind = "Recorded", Since = since, Today = today,
            Rows = rows.Select(row => new
            {
                row.Day, row.Mode, row.Outcome, row.ShipKey, HasShip = row.ShipId != null,
                row.Division, row.Damage, row.Frags, row.Planes, row.Xp, row.Masked, Reference = Benchmark(expected, row.ShipId)
            })
        });

    internal static RecordedHistory RecordedHistoryManaged(RecordedBattle[] rows, DateOnly? since, DateOnly today, JObject? expected)
    {
        var period = rows.Select((row, index) => (Row: row, Index: index)).Where(item => !item.Row.Masked &&
            HistoryResults.IsRandom(item.Row.Mode) && (since == null || item.Row.Day >= since && item.Row.Day <= today)).ToArray();
        var days = period.Select(item => item.Row.Day).OfType<DateOnly>().ToArray();

        static RecordedSample Sample(System.Collections.Generic.IEnumerable<double?> values)
        {
            var known = values.OfType<double>().ToArray();
            return new(known.Sum(), known.Length);
        }

        RecordedMetrics Metrics(System.Collections.Generic.IEnumerable<RecordedBattle> battles)
        {
            var list = battles.ToArray();
            return new(HistoryResults.Count(list.Select(row => row.Outcome)), Sample(list.Select(row => row.Damage)),
                Sample(list.Select(row => (double?)row.Frags)), Sample(list.Select(row => (double?)row.Planes)),
                Sample(list.Select(row => (double?)row.Xp)),
                PersonalRating.CalculateManaged(list.Select(row => new PersonalRating.ShipResult(row.ShipId, 1,
                    row.Outcome switch { "win" => 1, "loss" or "draw" => 0, _ => -1 }, row.Damage, row.Frags)), expected, list.Length));
        }

        return new(days.Length == 0 ? null : days.Min(), days.Length == 0 ? null : days.Max(),
            Metrics(period.Select(item => item.Row)),
            period.GroupBy(item => item.Row.Division).OrderBy(group => group.Key ?? 4)
                .Select(group => new RecordedDivision(group.Key, Metrics(group.Select(item => item.Row)))).ToArray(),
            period.GroupBy(item => item.Row.ShipKey).Select(group =>
            {
                var sample = group.FirstOrDefault(item => item.Row.ShipId != null);
                return new RecordedShip(sample.Row != null ? sample.Index : group.First().Index, Metrics(group.Select(item => item.Row)));
            }).ToArray());
    }
}
