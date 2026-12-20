using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;

namespace WaterQuality.Utils
{
    internal static class ReplayOutcomes
    {
        private static readonly Regex ResultField = new(
            "'(?<field>arenaUniqueID|winnerTeamId|teamId|damage|shipsKilled)':\\s*(?<value>-?[0-9]+)",
            RegexOptions.CultureInvariant);

        private static readonly object Gate = new();
        internal sealed record BattleResult(string Outcome, long? Damage, int? Frags);
        private sealed record LogData(string Revision, Dictionary<string, BattleResult> Results);
        private static readonly Dictionary<string, LogData> Logs =
            new(StringComparer.OrdinalIgnoreCase);
        private static string? cachedProfile;

        public static Dictionary<(string Stamp, string Player), BattleResult> Find(
            string gamePath, IReadOnlyDictionary<(string Stamp, string Player), string> wanted, string? cacheDb = null)
        {
            var resolved = new Dictionary<(string Stamp, string Player), BattleResult>();
            string profile = Path.Combine(gamePath, "profile");
            if (string.IsNullOrWhiteSpace(gamePath) || wanted.Count == 0 || !Directory.Exists(profile))
                return resolved;

            var outcomes = ReadResults(profile, cacheDb);
            if (outcomes.Count == 0) return resolved;
            foreach (var (key, path) in wanted)
            {
                try
                {
                    if (ReplayCatalog.LogArenaId(path) is string id && outcomes.TryGetValue(id, out var result))
                        resolved[key] = result;
                }
                catch (Exception ex) when (ex is IOException or FileFormatException or UnauthorizedAccessException or Newtonsoft.Json.JsonException or InvalidCastException or ArgumentException)
                {
                    LogUtils.WriteDebug("Could not read replay result");
                }
            }
            return resolved;
        }

        private static Dictionary<string, BattleResult> ReadResults(string profile, string? cacheDb)
        {
            lock (Gate)
            {
                if (!string.Equals(cachedProfile, profile, StringComparison.OrdinalIgnoreCase))
                {
                    Logs.Clear();
                    cachedProfile = profile;
                }

                if (cacheDb != null && Logs.Count == 0)
                {
                    var saved = HistoryStore.ReadScanCache<Dictionary<string, LogData>>(cacheDb, "logs");
                    if (saved != null)
                        foreach (var pair in saved)
                            if (pair.Value is { Results: not null }) Logs[pair.Key] = pair.Value;
                }
                bool changed = false;
                var existing = new HashSet<string>(Directory.EnumerateFiles(profile, "python*.log"), StringComparer.OrdinalIgnoreCase);
                foreach (string oldPath in new List<string>(Logs.Keys))
                    if (!existing.Contains(oldPath)) changed |= Logs.Remove(oldPath);
                foreach (string file in existing)
                {
                    try
                    {
                        string revision = ReplayCatalog.Revision(new FileInfo(file));
                        if (!Logs.TryGetValue(file, out var old) || old.Revision != revision)
                        {
                            Logs[file] = new(revision, ReadLog(file));
                            changed = true;
                        }
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        changed |= Logs.Remove(file);
                        LogUtils.WriteDebug("Could not read battle results from a game log");
                    }
                }

                if (changed && cacheDb != null) HistoryStore.SaveScanCache(cacheDb, "logs", Logs);
                var results = new Dictionary<string, BattleResult>();
                foreach (string file in existing)
                    if (Logs.TryGetValue(file, out var cached))
                        foreach (var item in cached.Results)
                            results[item.Key] = item.Value;
                return results;
            }
        }

        private static Dictionary<string, BattleResult> ReadLog(string file)
        {
            var results = new Dictionary<string, BattleResult>();
            var lines = new List<string>(64);
            using var reader = new StreamReader(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));

            void Flush()
            {
                if (lines.Count == 0) return;
                var native = NativeStatistics.ReadGameLog(lines.ToArray());
                for (int i = 0; i < lines.Count; i++)
                {
                    var row = native == null ? DecodeLogLineManaged(lines[i]) : native[i];
                    if (row != null) results[row.Arena] = new BattleResult(row.Outcome, row.Damage, row.Frags);
                }
                lines.Clear();
            }

            while (reader.ReadLine() is string line)
            {
                if (!IsResultLine(line)) continue;
                lines.Add(line);
                if (lines.Count == 64) Flush();
            }
            Flush();
            return results;
        }

        private static bool IsResultLine(string line) =>
            line.Contains("[SysMessagesFactory] Got message:", StringComparison.Ordinal) &&
            line.Contains("'winnerTeamId'", StringComparison.Ordinal);

        internal static NativeStatistics.LogResult? DecodeLogLineManaged(string line)
        {
            if (!IsResultLine(line)) return null;
            string? arena = null, winner = null, team = null;
            long? damage = null;
            int? frags = null;
            foreach (Match match in ResultField.Matches(line))
            {
                string value = match.Groups["value"].Value;
                switch (match.Groups["field"].Value)
                {
                    case "arenaUniqueID": arena = value; break;
                    case "winnerTeamId": winner = value; break;
                    case "teamId": team = value; break;
                    case "damage" when long.TryParse(value, out long dealt) && dealt >= 0: damage = dealt; break;
                    case "shipsKilled" when int.TryParse(value, out int killed) && killed >= 0: frags = killed; break;
                }
            }
            return arena != null && team is "0" or "1" && winner is "-1" or "0" or "1"
                ? new(arena, winner == "-1" ? "draw" : winner == team ? "win" : "loss", damage, frags)
                : null;
        }
    }
}
