using System;
using System.Collections.Generic;
using System.Linq;
using ApeRadar.Models;
using Newtonsoft.Json.Linq;

namespace ApeRadar.Utils
{
    internal static class HistoryEncounters
    {
        internal sealed record Opponent(string Name, string? AccountId = null, string? ClanTag = null,
            string? ClanId = null, Server Server = Server.AUTO)
        {
            public bool IsHuman => WoWsNumbers.IsPlayer(Name) && Name is not ("—" or "-");
        }

        internal sealed record Battle(DateTime? Time, Server Server, IEnumerable<Opponent> Opponents);
        internal sealed record Summary(string Name, int Count, DateTime? LastSeen);
        internal sealed record Result(Summary[] Players, Summary[] Clans);
        private sealed record Appearance(Server Server, string Label, string? Id, DateTime? Time, int BattleIndex);

        internal static Opponent StoredOpponent(string[] cells) => new(ArchivedShips.PlayerName(cells[0]),
            WoWsNumbers.AccountId(cells.ElementAtOrDefault(17)), ArchivedShips.ClanTag(cells[0]),
            WoWsNumbers.AccountId(cells.ElementAtOrDefault(19)), WoWsNumbers.ReadServer(cells.ElementAtOrDefault(18)));

        internal static Opponent[]? ImportedOpponents(JObject match, string owner)
        {
            if (match["team1"]?["players"] is not JArray first || match["team2"]?["players"] is not JArray second ||
                !WoWsNumbers.IsPlayer(owner))
                return null;
            bool HasOwner(JArray team) => team.OfType<JObject>().Any(player =>
                string.Equals(ArchivedShips.Scalar(player["name"]), owner, StringComparison.OrdinalIgnoreCase));

            bool ownFirst = HasOwner(first);
            if (ownFirst == HasOwner(second)) return null;
            return (ownFirst ? second : first).OfType<JObject>().Select(player =>
            {
                var clan = player["clan"] as JObject;
                var account = WoWsNumbers.ReadRecordedProfile(ArchivedShips.Scalar(player["wows_numbers_link"]));
                return new Opponent(ArchivedShips.Scalar(player["name"]) ?? "", account.Id, ArchivedShips.Scalar(clan?["tag"]),
                    WoWsNumbers.AccountId(ArchivedShips.Scalar(clan?["id"]) ?? ArchivedShips.Scalar(clan?["clan_id"])), account.Server);
            }).ToArray();
        }

        internal static Opponent[] ReplayOpponents(JObject arena, string[][]? snapshot = null)
        {
            if (arena["vehicles"] is not JArray vehicles) return [];
            var details = snapshot?.Select(StoredOpponent).ToLookup(player => player.Name, StringComparer.OrdinalIgnoreCase);
            return vehicles.OfType<JObject>().Where(vehicle => ArchivedShips.Scalar(vehicle["relation"]) == "2")
                .Select(vehicle =>
                {
                    string name = ArchivedShips.Scalar(vehicle["name"]) ?? "";
                    return details?[name].Take(2).ToArray() is [var found] ? found : new Opponent(name);
                }).ToArray();
        }

        internal static Result Count(IEnumerable<Battle> battles)
        {
            var players = new List<Appearance>();
            var clans = new List<Appearance>();
            int index = 0;
            foreach (var battle in battles)
            {
                foreach (var opponent in battle.Opponents.Where(opponent => opponent.IsHuman))
                {
                    var server = battle.Server != Server.AUTO ? battle.Server : opponent.Server;
                    players.Add(new(server, opponent.Name, opponent.AccountId, battle.Time, index));
                    if (opponent.ClanTag?.Trim() is { Length: > 0 } tag)
                        clans.Add(new(server, tag, opponent.ClanId, battle.Time, index));
                }
                index++;
            }
            return new(Summarize(players), Summarize(clans));
        }

        private static Summary[] Summarize(List<Appearance> appearances)
        {
            var knownIds = appearances.Where(appearance => appearance.Id != null)
                .GroupBy(appearance => (appearance.Server, appearance.Label.ToUpperInvariant()), appearance => appearance.Id)
                .ToDictionary(group => group.Key, group => group.Distinct().Take(2).ToArray() is [var unique] ? unique : null);
            return appearances.GroupBy(appearance =>
                {
                    var label = appearance.Label.ToUpperInvariant();
                    string? id = appearance.Id ?? knownIds.GetValueOrDefault((appearance.Server, label));
                    return (appearance.Server, Id: id, FallbackLabel: id == null ? label : "");
                })
                .Select(group =>
                {
                    var latest = group.MaxBy(appearance => appearance.Time)!;
                    // Imported records, local rows, and replays can refer to the same battle.
                    int count = group.DistinctBy(appearance => (appearance.Time,
                        UndatedIndex: appearance.Time == null ? appearance.BattleIndex : 0)).Count();
                    return new Summary(latest.Label, count, latest.Time);
                })
                .OrderByDescending(row => row.Count).ThenByDescending(row => row.LastSeen)
                .ThenBy(row => row.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        }
    }
}
