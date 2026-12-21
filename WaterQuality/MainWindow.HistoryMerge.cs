using System;
using System.Collections.Generic;
using System.Linq;
using WaterQuality.Utils;
using static WaterQuality.Utils.NativeStatistics;

namespace WaterQuality;

partial class MainWindow
{
    private static MatchEntry ApplyReplayLink(MatchEntry entry, ReplayCatalog.Item replay) => entry with
    {
        ShipId = replay.Ship,
        ReplayPath = replay.Path,
        ReplayRevision = replay.Revision,
        MatchGroup = replay.MatchGroup.Length == 0 ? entry.MatchGroup : replay.MatchGroup
    };

    private static MatchEntry ReplayEntry(ReplayCatalog.Item replay) =>
        new(replay.Path, 0, replay.Stamp, replay.Map, replay.Player, false, "unknown",
            ReplayOnly: true, ShipId: replay.Ship, ReplayRevision: replay.Revision, MatchGroup: replay.MatchGroup);

    private static List<MatchEntry>? TryLinkReplays(List<MatchEntry> entries, List<ReplayCatalog.Item> replays)
    {
        if (entries.Count > 16000 || replays.Count is 0 or > 16000) return null;
        var keys = new Dictionary<(string, string), int>();
        int Key(string stamp, string player)
        {
            var key = HistoryResults.MatchKey(stamp, player);
            if (keys.TryGetValue(key, out int index)) return index;
            index = keys.Count;
            keys.Add(key, index);
            return index;
        }

        var entryKeys = entries.Select(entry => Key(entry.Stamp, entry.PlayerName)).ToArray();
        var replayKeys = replays.Select(replay => Key(replay.Stamp, replay.Player)).ToArray();
        var links = LinkHistory(entryKeys, replayKeys);
        if (links?.Matched == null || links.Unmatched == null || links.Matched.Length != entries.Count) return null;
        var result = new List<MatchEntry>(entries.Count + replays.Count);
        for (int i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            if (links.Matched[i] is int index)
            {
                if ((uint)index >= replays.Count || entryKeys[i] != replayKeys[index]) return null;
                entry = ApplyReplayLink(entry, replays[index]);
            }
            result.Add(entry);
        }
        int previous = -1;
        foreach (int index in links.Unmatched)
        {
            if ((uint)index >= replays.Count || index <= previous) return null;
            result.Add(ReplayEntry(replays[index]));
            previous = index;
        }
        return result;
    }

    private static (DateTime? Stamp, string Owner, string Region, (string Path, long Id) Unidentified)
        HistoryGroupKey(MatchEntry entry)
    {
        var stamp = HistoryResults.Timestamp(entry.Stamp);
        return (stamp, entry.PlayerName.ToUpperInvariant(), entry.Region,
            stamp == null || entry.PlayerName.Length == 0 ? (entry.File, entry.Id) : ("", 0L));
    }

    private static List<MatchEntry> ConsolidateHistory(List<MatchEntry> entries)
    {
        var rows = TryConsolidateHistory(entries) ?? ConsolidateHistoryManaged(entries);
        return rows.OrderByDescending(entry => entry.Day).ThenByDescending(entry => HistoryResults.Timestamp(entry.Stamp))
            .ThenByDescending(entry => entry.Stamp, StringComparer.Ordinal).ToList();
    }

    private static MatchEntry[]? TryConsolidateHistory(List<MatchEntry> entries)
    {
        if (entries.Count is 0 or > 16000) return null;
        var keys = new Dictionary<(DateTime?, string, string, (string, long)), int>();
        var sources = new HistorySource[entries.Count];
        for (int i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            var key = HistoryGroupKey(entry);
            int group = keys.TryAdd(key, keys.Count) ? keys.Count - 1 : keys[key];
            int present = Flag(HistoryField.InferredWin, entry.InferredWin.HasValue)
                | Flag(HistoryField.Outcome, HistoryResults.IsKnown(entry.Outcome))
                | Flag(HistoryField.Damage, entry.Damage.HasValue)
                | Flag(HistoryField.Frags, entry.Frags.HasValue)
                | Flag(HistoryField.Planes, entry.Planes.HasValue)
                | Flag(HistoryField.Experience, entry.Experience.HasValue)
                | Flag(HistoryField.Division, entry.Division.HasValue)
                | Flag(HistoryField.MatchGroup, entry.MatchGroup.Length > 0);
            sources[i] = new HistorySource(group, entry.ReplayOnly, entry.Imported, present);
        }

        var groups = MergeHistory(sources);
        if (groups == null || groups.Length != keys.Count) return null;
        var result = new MatchEntry[groups.Length];
        for (int i = 0; i < groups.Length; i++)
        {
            var group = groups[i];
            if (group?.Sources is not { Length: 8 } || (uint)group.First >= sources.Length || sources[group.First].Key != i)
                return null;
            for (int field = 0; field < group.Sources.Length; field++)
                if (group.Sources[field] is int index && ((uint)index >= sources.Length
                    || sources[index].Key != i || (sources[index].Present & (1 << field)) == 0)) return null;

            MatchEntry? Pick(HistoryField field) => group.Sources[(int)field] is int index ? entries[index] : null;
            var first = entries[group.First];
            result[i] = first with
            {
                InferredWin = Pick(HistoryField.InferredWin)?.InferredWin,
                Outcome = Pick(HistoryField.Outcome)?.Outcome ?? first.Outcome,
                Damage = Pick(HistoryField.Damage)?.Damage,
                Frags = Pick(HistoryField.Frags)?.Frags,
                Planes = Pick(HistoryField.Planes)?.Planes,
                Experience = Pick(HistoryField.Experience)?.Experience,
                Division = Pick(HistoryField.Division)?.Division,
                MatchGroup = Pick(HistoryField.MatchGroup)?.MatchGroup ?? ""
            };
        }
        return result;

        static int Flag(HistoryField field, bool present) => present ? 1 << (int)field : 0;
    }

    private static IEnumerable<MatchEntry> ConsolidateHistoryManaged(List<MatchEntry> entries) =>
        entries.GroupBy(HistoryGroupKey).Select(group =>
        {
            var first = group.OrderBy(entry => entry.ReplayOnly).ThenBy(entry => entry.Imported).First();
            var known = group.FirstOrDefault(entry => HistoryResults.IsKnown(entry.Outcome));
            return first with
            {
                InferredWin = group.Select(entry => entry.InferredWin).FirstOrDefault(value => value.HasValue),
                Outcome = HistoryResults.IsKnown(first.Outcome) ? first.Outcome : known?.Outcome ?? first.Outcome,
                Region = group.Select(entry => entry.Region).FirstOrDefault(region => region.Length > 0) ?? first.Region,
                Damage = first.Damage ?? group.Select(entry => entry.Damage).FirstOrDefault(value => value.HasValue),
                Frags = first.Frags ?? group.Select(entry => entry.Frags).FirstOrDefault(value => value.HasValue),
                Planes = first.Planes ?? group.Select(entry => entry.Planes).FirstOrDefault(value => value.HasValue),
                Experience = first.Experience ?? group.Select(entry => entry.Experience).FirstOrDefault(value => value.HasValue),
                Division = first.Division ?? group.Select(entry => entry.Division).FirstOrDefault(value => value.HasValue),
                MatchGroup = group.Select(entry => entry.MatchGroup).FirstOrDefault(mode => mode.Length > 0) ?? ""
            };
        });

    private static HistoryOutcomes? BuildHistoryOutcomes(List<MatchEntry> entries,
        (string Stamp, string Player)[] keys, Dictionary<(string Stamp, string Player), ReplayOutcomes.BattleResult> saved,
        bool selectLogs)
    {
        if (entries.Count is 0 or > 16000) return null;
        var index = new Dictionary<(string, string), int>();
        var rows = new HistoryOutcomeRow[entries.Count];
        for (int i = 0; i < rows.Length; i++)
        {
            var entry = entries[i];
            var key = keys[i];
            int normalized = index.TryAdd(key, index.Count) ? index.Count - 1 : index[key];
            saved.TryGetValue(key, out var stored);
            var confirmed = stored == null ? null : new ConfirmedOutcome(stored.Outcome switch
            {
                "win" => 1, "loss" => 2, "draw" => 3, _ => 0
            }, stored.Damage, stored.Frags);
            rows[i] = new HistoryOutcomeRow(normalized, entry.LookupPath != null, HistoryResults.IsKnown(entry.Outcome),
                entry.Damage, entry.Frags, confirmed);
        }

        var reply = ResolveHistory(rows, selectLogs);
        if (reply?.Merged == null || reply.Wanted == null || reply.Merged.Length != entries.Count) return null;
        var searched = new HashSet<int>();
        int previous = -1;
        foreach (int i in reply.Wanted)
        {
            if (i <= previous || (uint)i >= rows.Length || !rows[i].CanSearch || !searched.Add(rows[i].Key))
                return null;
            previous = i;
        }
        for (int i = 0; i < rows.Length; i++)
        {
            if (reply.Merged[i] == null || reply.Merged[i].Outcome is < 1 or > 3 ||
                rows[i].OutcomeKnown && reply.Merged[i].Outcome.HasValue) return null;
        }
        return reply;
    }

    private static List<MatchEntry> ApplyHistoryOutcomes(List<MatchEntry> entries,
        (string Stamp, string Player)[] keys, Dictionary<(string Stamp, string Player), ReplayOutcomes.BattleResult> saved,
        HistoryOutcomes? native)
    {
        var result = new List<MatchEntry>(entries.Count);
        for (int i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            if (native != null)
            {
                var row = native.Merged[i];
                result.Add(entry with
                {
                    Outcome = row.Outcome switch { 1 => "win", 2 => "loss", 3 => "draw", _ => entry.Outcome },
                    Damage = row.Damage,
                    Frags = row.Frags
                });
            }
            else
            {
                saved.TryGetValue(keys[i], out var found);
                result.Add(entry with
                {
                    Outcome = !HistoryResults.IsKnown(entry.Outcome) && found != null ? found.Outcome : entry.Outcome,
                    Damage = entry.Damage ?? found?.Damage,
                    Frags = entry.Frags ?? found?.Frags
                });
            }
        }
        return result;
    }
}
