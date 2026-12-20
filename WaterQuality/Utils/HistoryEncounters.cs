using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using WaterQuality.Models;
using Newtonsoft.Json.Linq;

namespace WaterQuality.Utils
{
    internal static class HistoryEncounters
    {
        internal sealed record Participant(string Name, string? AccountId = null, string? ClanTag = null,
            string? ClanId = null, Server Server = Server.AUTO)
        {
            public bool IsHuman => WoWsNumbers.IsPlayer(Name) && Name is not ("—" or "-");
        }

        internal sealed record Battle(DateTime? Time, Server Server, IEnumerable<Participant> Participants);
        internal sealed record Summary(string Name, string? ClanTag, Server Server, string? Id, DateTime?[] Times)
        {
            public int Count => Times.Length;
            public DateTime? LastSeen { get; } = Times.Max();
            public int CountSince(DateTime? cutoff) => cutoff == null ? Count : Times.Count(time => time >= cutoff);
        }
        internal sealed record Result(Summary[] Players, Summary[] Clans);
        private sealed record Appearance(Server Server, string Label, string? Id, DateTime? Time, int BattleIndex, string? ClanTag = null);

        private static Participant StoredParticipant(string[] cells) => new(ArchivedShips.PlayerName(cells[0]),
            WoWsNumbers.AccountId(cells.ElementAtOrDefault(17)), ArchivedShips.ClanTag(cells[0]),
            WoWsNumbers.AccountId(cells.ElementAtOrDefault(19)), WoWsNumbers.ReadServer(cells.ElementAtOrDefault(18)));

        internal static Participant[] StoredParticipants(string[][][] teams, string owner) =>
            teams[0].Select(StoredParticipant)
                .Where(player => !string.Equals(player.Name, owner, StringComparison.OrdinalIgnoreCase))
                .Concat(teams[1].Select(StoredParticipant)).ToArray();

        // Keep only identity fields; detailed statistics belong to the selected battle.
        internal static Participant[]? ImportedParticipants(string raw, string owner)
        {
            if (!WoWsNumbers.IsPlayer(owner)) return null;
            try
            {
                using var document = JsonDocument.Parse(raw);
                var root = document.RootElement;
                var first = root.Child("team1").Child("players");
                var second = root.Child("team2").Child("players");
                if (first.ValueKind != JsonValueKind.Array || second.ValueKind != JsonValueKind.Array) return null;
                bool IsOwner(JsonElement player) => string.Equals(player.Scalar("name"), owner, StringComparison.OrdinalIgnoreCase);
                bool ownFirst = first.EnumerateArray().Any(IsOwner);
                if (ownFirst == second.EnumerateArray().Any(IsOwner)) return null;
                var participants = new List<Participant>(first.GetArrayLength() + second.GetArrayLength());
                void ReadTeam(JsonElement team, bool allies)
                {
                    foreach (var player in team.EnumerateArray())
                    {
                        if (player.ValueKind != JsonValueKind.Object || (allies && IsOwner(player))) continue;
                        var clan = player.Child("clan");
                        var account = WoWsNumbers.ReadRecordedProfile(player.Scalar("wows_numbers_link"));
                        participants.Add(new(player.Scalar("name") ?? "", account.Id, clan.Scalar("tag"),
                            WoWsNumbers.AccountId(clan.Scalar("id") ?? clan.Scalar("clan_id")), account.Server));
                    }
                }
                ReadTeam(ownFirst ? first : second, true);
                ReadTeam(ownFirst ? second : first, false);
                return participants.ToArray();
            }
            catch (JsonException) { return ImportedParticipants(JObject.Parse(raw), owner); }
        }

        internal static Participant[]? ImportedParticipants(JObject match, string owner)
        {
            if (match["team1"]?["players"] is not JArray first || match["team2"]?["players"] is not JArray second ||
                !WoWsNumbers.IsPlayer(owner))
                return null;
            bool HasOwner(JArray team) => team.OfType<JObject>().Any(player =>
                string.Equals(ArchivedShips.Scalar(player["name"]), owner, StringComparison.OrdinalIgnoreCase));

            bool ownFirst = HasOwner(first);
            if (ownFirst == HasOwner(second)) return null;
            var allies = (ownFirst ? first : second).OfType<JObject>().Where(player =>
                !string.Equals(ArchivedShips.Scalar(player["name"]), owner, StringComparison.OrdinalIgnoreCase));
            var enemies = (ownFirst ? second : first).OfType<JObject>();
            return allies.Concat(enemies).Select(player =>
            {
                var clan = player["clan"] as JObject;
                var account = WoWsNumbers.ReadRecordedProfile(ArchivedShips.Scalar(player["wows_numbers_link"]));
                return new Participant(ArchivedShips.Scalar(player["name"]) ?? "", account.Id, ArchivedShips.Scalar(clan?["tag"]),
                    WoWsNumbers.AccountId(ArchivedShips.Scalar(clan?["id"]) ?? ArchivedShips.Scalar(clan?["clan_id"])), account.Server);
            }).ToArray();
        }

        internal static Participant[][] Identities(string[][][] snapshot) =>
            snapshot.Select(team => team.Select(StoredParticipant).ToArray()).ToArray();

        internal static Participant[] ReplayParticipants(JObject arena, string[][][]? snapshot = null) =>
            WithIdentities(arena, snapshot == null ? null : Identities(snapshot));

        internal static Participant[] WithIdentities(JObject arena, Participant[][]? snapshot)
        {
            if (arena["vehicles"] is not JArray vehicles) return [];
            var details = snapshot?.Select(team =>
                team.ToLookup(player => player.Name, StringComparer.OrdinalIgnoreCase)).ToArray();
            var participants = new List<Participant>();
            foreach (var vehicle in vehicles.OfType<JObject>())
            {
                string? relation = ArchivedShips.Scalar(vehicle["relation"]);
                if (relation is not ("1" or "2")) continue;
                string name = ArchivedShips.Scalar(vehicle["name"]) ?? "";
                int team = relation == "1" ? 0 : 1;
                var candidates = details?[team][name];
                participants.Add(candidates != null && candidates.Count() == 1 ? candidates.First() : new Participant(name));
            }
            return participants.ToArray();
        }

        internal static Result Count(IEnumerable<Battle> battles)
        {
            var players = new List<Appearance>();
            var clans = new List<Appearance>();
            int index = 0;
            foreach (var battle in battles)
            {
                foreach (var player in battle.Participants.Where(player => player.IsHuman))
                {
                    var server = player.Server != Server.AUTO ? player.Server : battle.Server;
                    players.Add(new(server, player.Name, player.AccountId, battle.Time, index, player.ClanTag));
                    if (player.ClanTag?.Trim() is { Length: > 0 } tag)
                        clans.Add(new(server, tag, player.ClanId, battle.Time, index));
                }
                index++;
            }
            return new(Summarize(players), Summarize(clans));
        }

        private static Summary[] Summarize(List<Appearance> appearances)
        {
            if (appearances.Count is > 0 and <= 16000)
            {
                var rows = appearances.Select(a => new NativeStatistics.EncounterRow((int)a.Server,
                    a.Label.ToUpperInvariant(), a.Id, a.Time?.Ticks, a.BattleIndex,
                    !string.IsNullOrWhiteSpace(a.ClanTag))).ToArray();
                var groups = NativeStatistics.Encounters(rows);
                if (groups is { Length: > 0 } && groups.Length <= rows.Length && groups.All(g => g != null &&
                    (uint)g.Source < rows.Length && g.Times is { Length: > 0 } && g.Times.Length <= rows.Length &&
                    g.Times.All(i => (uint)i < rows.Length && rows[i].Server == rows[g.Source].Server)))
                {
                    return Sort(groups.Select(g =>
                    {
                        var a = appearances[g.Source];
                        return new Summary(a.Label, a.ClanTag, a.Server, g.Id,
                            g.Times.Select(i => appearances[i].Time).ToArray());
                    }));
                }
            }
            return SummarizeManaged(appearances);
        }

        private static Summary[] SummarizeManaged(List<Appearance> appearances)
        {
            var knownIds = appearances.Where(appearance => appearance.Id != null)
                .GroupBy(appearance => (appearance.Server, appearance.Label.ToUpperInvariant()), appearance => appearance.Id)
                .ToDictionary(group => group.Key, group => group.Distinct().Take(2).ToArray() is [var unique] ? unique : null);
            return Sort(appearances.GroupBy(appearance =>
                {
                    var label = appearance.Label.ToUpperInvariant();
                    string? id = appearance.Id ?? knownIds.GetValueOrDefault((appearance.Server, label));
                    return (appearance.Server, Id: id, FallbackLabel: id == null ? label : "");
                })
                .Select(group =>
                {
                    if (group.Count() == 1)
                    {
                        var single = group.First();
                        return new Summary(single.Label, single.ClanTag, group.Key.Server, group.Key.Id, [single.Time]);
                    }
                    var latest = group.OrderByDescending(appearance => appearance.Time)
                        .ThenByDescending(appearance => !string.IsNullOrWhiteSpace(appearance.ClanTag)).First();
                    // Imported records, local rows, and replays can refer to the same battle.
                    var times = group.DistinctBy(appearance => (appearance.Time,
                        UndatedIndex: appearance.Time == null ? appearance.BattleIndex : 0)).Select(appearance => appearance.Time).ToArray();
                    return new Summary(latest.Label, latest.ClanTag, group.Key.Server, group.Key.Id, times);
                }));
        }

        private static Summary[] Sort(IEnumerable<Summary> summaries) => summaries
            .OrderByDescending(row => row.Count).ThenByDescending(row => row.LastSeen)
            .ThenBy(row => row.Name, StringComparer.OrdinalIgnoreCase).ToArray();
    }
}
