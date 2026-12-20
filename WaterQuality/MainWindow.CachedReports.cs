using System;
using System.Collections.Generic;
using WaterQuality.Utils;
using static WaterQuality.Utils.NativeStatistics;

namespace WaterQuality;

partial class MainWindow
{
    private static ReportSource CreateReportSource(MatchEntry entry, ReplayPostBattle.Result? report, bool revisionMatches) =>
        new(new ReportFields(ReportFields.OutcomeCode(entry.Outcome), entry.Damage, entry.Frags, entry.Experience,
            entry.Planes, entry.Division),
            report == null ? null : new ReportFields(ReportFields.OutcomeCode(report.Outcome), report.Damage, report.Frags,
                report.Experience, report.Planes, report.Division),
            entry.LookupPath != null, entry.ReplayRevision != null, revisionMatches);

    private static MatchEntry ApplyReportFields(MatchEntry entry, ReportFields fields) => entry with
    {
        Outcome = fields.OutcomeText(entry.Outcome),
        Damage = fields.Damage,
        Frags = fields.Frags,
        Experience = fields.Experience,
        Planes = fields.Planes,
        Division = fields.Division
    };

    private static MatchEntry ApplyCachedBattleReport(MatchEntry entry, ReplayPostBattle.Result report)
    {
        var reply = ApplyCachedReports([CreateReportSource(entry, report, revisionMatches: true)]);
        return reply is [{ Fields: { Outcome: <= 3 } fields }]
            ? ApplyReportFields(entry, fields) : ApplyBattleReport(entry, report);
    }

    private static void ApplyReportSources(List<MatchEntry> entries,
        Func<MatchEntry, (ReplayPostBattle.Result? Report, bool RevisionMatches)> lookup, List<int>? pending = null)
    {
        for (int start = 0; start < entries.Count; start += CachedReportBatchSize)
        {
            int length = Math.Min(CachedReportBatchSize, entries.Count - start);
            var sources = new ReportSource[length];
            var saved = new ReplayPostBattle.Result?[length];
            bool hasReport = false;
            for (int i = 0; i < length; i++)
            {
                var entry = entries[start + i];
                var (report, matches) = lookup(entry);
                saved[i] = report;
                if (report != null) hasReport = true;
                sources[i] = CreateReportSource(entry, report, matches);
            }
            var reply = hasReport ? ApplyCachedReports(sources) : null;
            bool valid = reply?.Length == length;
            if (valid)
                foreach (var row in reply!)
                    if (row?.Fields is not { Outcome: <= 3 }) { valid = false; break; }

            for (int i = 0; i < length; i++)
            {
                int index = start + i;
                var entry = entries[index];
                var source = sources[i];
                bool needsReplay;
                if (valid)
                {
                    var row = reply![i];
                    if (saved[i] != null) entries[index] = ApplyReportFields(entry, row.Fields);
                    needsReplay = row.NeedsReplay;
                }
                else
                {
                    if (saved[i] is { } report) entries[index] = ApplyBattleReport(entry, report);
                    needsReplay = source.HasPath && source.HasRevision
                        && !(saved[i] != null && source.RevisionMatches && HistoryResults.IsKnown(entries[index].Outcome));
                }
                if (pending != null && needsReplay && ShipId(entry) != null)
                    pending.Add(index);
            }
        }
    }
}
