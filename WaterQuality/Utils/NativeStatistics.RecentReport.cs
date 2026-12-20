using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json.Serialization;
using Newtonsoft.Json.Linq;

namespace WaterQuality.Utils;

internal static partial class NativeStatistics
{
    internal sealed record RecentMetric(long Sum, long Covered);
    internal sealed record RecentReportMetrics(long Battles, RecentMetric? Wins, RecentMetric? Damage, RecentMetric? Frags,
        RecentMetric? Planes, RecentMetric? Xp, bool Estimated, PersonalRating.Rating? Rating);
    internal sealed record RecentReportRow(string Name, RecentReportMetrics Stats);
    internal sealed record RecentReport([property: JsonRequired] RecentReportMetrics Overall,
        [property: JsonRequired] RecentReportRow[] Modes, [property: JsonRequired] RecentReportRow[] Ships, long OnlineCount,
        int OutsideCount, long ShipCoverage, RecentMetric? MeasuredXp, long MeasuredCount, int EstimatedRows,
        long SupplementCount, long LaterCount);
    internal sealed record RecentSnapshotRow(string Name, RecentReportMetrics Metrics, RecentMetric? SampledXp);
    internal sealed record RecentSnapshotReport([property: JsonRequired] RecentReportMetrics Overall,
        [property: JsonRequired] RecentSnapshotRow[] Modes, [property: JsonRequired] RecentSnapshotRow[] Ships,
        long DivisionCoverage, long ShipCoverage);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(SearchPath)]
    private static extern int water_recent_report_v1(byte[] input, nuint length, [Out] byte[] output, nuint capacity);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(SearchPath)]
    private static extern int water_recent_snapshot_report_v1(byte[] input, nuint length, [Out] byte[] output, nuint capacity);

    private static object RecentReportShips(ReplayStatsClient.ShipMode[]? rows) =>
        (rows ?? []).Select(row => new { Id = row.ShipId, row.Stats });

    private static object RecentReportReplays(ReplayPostBattle.ParticipantExperience[] rows) => rows.Select(row => new
    {
        row.ArenaId, Id = row.ShipId, row.Mode, PlayedAt = row.PlayedAt?.UtcTicks, Xp = row.Experience,
        row.Damage, row.Frags, row.Planes, row.Won
    });

    private static Dictionary<string, Reference>? RecentReportReferences(JObject? expected, IEnumerable<string> ids)
    {
        if (expected == null) return null;
        var references = new Dictionary<string, Reference>();
        foreach (var id in ids.Distinct())
            if (Benchmark(expected, id) is { } reference) references.Add(id, reference);
        return references;
    }

    internal static RecentSnapshotReport? ProjectRecentSnapshot(ReplayStatsClient.AccountTotals account, JObject? expected,
        ReplayPostBattle.ParticipantExperience[] replays) => ReadRecentReply<RecentSnapshotReport>(water_recent_snapshot_report_v1, new
    {
        account.Modes, Ships = RecentReportShips(account.Ships), Replays = RecentReportReplays(replays),
        References = RecentReportReferences(expected, account.Ships.Select(row => row.ShipId))
    });

    internal static RecentReport? ProjectRecentReport(OnlineRecent.Summary? recent, JObject? expected,
        ReplayPostBattle.ParticipantExperience[] replays, ReplayPostBattle.ParticipantExperience[]? outside,
        ReplayStatsClient.AccountTotals? account, PlayerReports.Recent? tail, YuyukoHistory.Period? supplement)
    {
        int[] matched = [];
        if (recent != null)
        {
            matched = RecentReplayMatches(recent, replays, coverageOnly: false)?.Matched ?? [];
            outside ??= OnlineRecent.Outside(recent, replays);
        }

        var known = (recent?.Ships ?? []).Concat(tail?.Totals.Ships ?? []).Concat(supplement?.Ships ?? [])
            .Select(row => row.ShipId).Concat(replays.Select(row => row.ShipId)).Concat((outside ?? []).Select(row => row.ShipId));

        var report = ReadRecentReply<RecentReport>(water_recent_report_v1, new
        {
            Online = recent?.Modes ?? [], Ships = RecentReportShips(recent?.Ships), Career = RecentReportShips(account?.Ships),
            Replays = RecentReportReplays(replays), Outside = outside == null ? null : RecentReportReplays(outside), Matched = matched,
            Tail = RecentReportShips(tail?.Totals.Ships), References = RecentReportReferences(expected, known),
            Supplement = supplement == null ? null : new
            {
                Start = supplement.Start.UtcTicks, Ships = RecentReportShips(supplement.Ships),
                Verified = RecentReportShips(supplement.VerifiedScores), Inferred = RecentReportShips(supplement.InferredScores)
            }
        });
        return report is { Overall: not null, Modes: not null, Ships: not null } ? report : null;
    }
}
