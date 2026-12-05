using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace ApeRadar.Utils
{
    internal static class ReplayOutcomes
    {
        private static readonly Regex ResultField = new(
            "'(?<field>arenaUniqueID|winnerTeamId|teamId|damage|shipsKilled)':\\s*(?<value>-?[0-9]+)",
            RegexOptions.CultureInvariant);

        private static readonly object Gate = new();
        internal sealed record BattleResult(string Outcome, long? Damage, int? Frags);
        private static readonly Dictionary<string, (string Revision, Dictionary<string, BattleResult> Results)> Logs =
            new(StringComparer.OrdinalIgnoreCase);
        private static string? cachedProfile;

        public static Dictionary<(string Stamp, string Player), BattleResult> Find(
            string gamePath, HashSet<(string Stamp, string Player)> wanted)
        {
            var resolved = new Dictionary<(string Stamp, string Player), BattleResult>();
            string profile = Path.Combine(gamePath, "profile");
            string replays = Path.Combine(gamePath, "replays");
            if (string.IsNullOrWhiteSpace(gamePath) || wanted.Count == 0 || !Directory.Exists(profile) || !Directory.Exists(replays))
                return resolved;

            wanted = wanted.Select(key => HistoryResults.MatchKey(key.Stamp, key.Player)).ToHashSet();
            var outcomes = ReadResults(profile);
            foreach (var replay in ReplayCatalog.Scan(gamePath))
            {
                var key = HistoryResults.MatchKey(replay.Stamp, replay.Player);
                if (!wanted.Contains(key)) continue;
                try
                {
                    using var stream = new FileStream(replay.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    using var reader = new BinaryReader(stream);
                    if (reader.ReadUInt32() != 0x11343212 || reader.ReadUInt32() < 3) continue;
                    int length = reader.ReadInt32();
                    if (length is <= 0 or > 2_000_000) continue;
                    var arena = JObject.Parse(System.Text.Encoding.UTF8.GetString(reader.ReadBytes(length)));
                    if ((int?)arena["teamsCount"] != 2) continue;
                    int extraSize = reader.ReadInt32();
                    if (extraSize < 0 || extraSize > stream.Length - stream.Position - sizeof(int)) continue;
                    stream.Seek(extraSize, SeekOrigin.Current);
                    int idSize = reader.ReadInt32();
                    if (idSize is < 3 or > 48) continue;
                    string identifier = System.Text.Encoding.ASCII.GetString(reader.ReadBytes(idSize));
                    int dot = identifier.IndexOf('.');
                    if (dot > 0 && outcomes.TryGetValue(identifier[(dot + 1)..], out var result))
                        resolved[key] = result;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Newtonsoft.Json.JsonException or InvalidCastException or ArgumentException)
                {
                    LogUtils.WriteDebug("Could not read replay result");
                }
            }
            return resolved;
        }

        private static Dictionary<string, BattleResult> ReadResults(string profile)
        {
            lock (Gate)
            {
                if (!string.Equals(cachedProfile, profile, StringComparison.OrdinalIgnoreCase))
                {
                    Logs.Clear();
                    cachedProfile = profile;
                }

                var existing = new HashSet<string>(Directory.EnumerateFiles(profile, "python*.log"), StringComparer.OrdinalIgnoreCase);
                foreach (string file in existing)
                {
                    try
                    {
                        string revision = ReplayCatalog.Revision(new FileInfo(file));
                        if (!Logs.TryGetValue(file, out var old) || old.Revision != revision)
                            Logs[file] = (revision, ReadLog(file));
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        LogUtils.WriteDebug("Could not read battle results from a game log");
                    }
                }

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
            using var reader = new StreamReader(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
            while (reader.ReadLine() is string line)
            {
                if (!line.Contains("[SysMessagesFactory] Got message:") || !line.Contains("'winnerTeamId'")) continue;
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
                if (arena != null && team is "0" or "1" && winner is "0" or "1")
                    results[arena] = new BattleResult(winner == team ? "win" : "loss", damage, frags);
            }
            return results;
        }
    }
}
