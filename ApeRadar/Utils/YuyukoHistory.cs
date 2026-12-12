using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using ApeRadar.Models;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using ShipMode = ApeRadar.Utils.ReplayStatsClient.ShipMode;
using AccountMode = ApeRadar.Utils.ReplayStatsClient.AccountMode;

namespace ApeRadar.Utils
{
    internal static class YuyukoHistory
    {
        internal sealed record Period(DateTimeOffset Start, ShipMode[] Ships, ShipMode[]? VerifiedScores = null);
        private static readonly HttpClient Client = new()
        {
            Timeout = TimeSpan.FromSeconds(12),
            MaxResponseContentBufferSize = 8_000_000
        };

        internal static async Task<Period[]> Load(Server server, string id, CancellationToken token)
        {
            if (!WoWsNumbers.IsSupported(server) || WoWsNumbers.AccountId(id) != id) return [];
            var region = server.ToString().ToLowerInvariant();
            string url = $"https://v3-api.wows.shinoaki.com/public/wows/account/day/list/info?server={region}&accountId={id}";
            for (int attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    if (attempt > 0) await Task.Delay(1800, token).ConfigureAwait(false);
                    var response = JObject.Parse(await Client.GetStringAsync(url, token).ConfigureAwait(false));
                    if ((int?)response["code"] == 502) continue;
                    if ((int?)response["code"] != 200 || response["data"] is not JObject data) return [];
                    return Parse(data, region, id);
                }
                catch (Exception ex) when (!token.IsCancellationRequested && ex is HttpRequestException or
                    OperationCanceledException or JsonException or InvalidCastException or FormatException or
                    ArgumentException or InvalidOperationException or OverflowException)
                {
                    if (ex is not HttpRequestException) return [];
                }
            }
            return [];
        }

        internal static Period[] Parse(JObject data, string region, string id)
        {
            if (data["userInfo"] is not JObject user || (string?)user["accountId"] != id ||
                (string?)user["server"] != region || data["recentInfo"] is not JArray records) return [];
            var result = new List<Period>();
            var seen = new HashSet<long>();
            foreach (var record in records.OfType<JObject>())
            {
                if (Value(record["recordTime"]) is not long stamp || stamp is 0 or > 253402300799999 ||
                    record["shipInfoBattleList"] is not JArray ships || record["battleTypeInfoList"] is not JObject totals ||
                    Read(totals, "pvp") is not { } total || !seen.Add(stamp)) continue;
                var rows = new List<ShipMode>();
                foreach (var entry in ships.OfType<JObject>())
                {
                    if (entry["shipInfo"] is not JObject info || entry["typeInfo"] is not JObject modes ||
                        WoWsNumbers.AccountId((string?)info["shipId"]) is not string shipId) continue;
                    foreach (string mode in new[] { "pvp_solo", "pvp_div2", "pvp_div3" })
                        if (Read(modes, mode) is { } stats) rows.Add(new ShipMode(shipId, stats));
                }
                if (rows.Count == 0 || rows.DistinctBy(row => (row.ShipId, row.Stats.Mode)).Count() != rows.Count ||
                    Sum("pvp", rows) != (total with { Xp = null })) continue;
                result.Add(new(DateTimeOffset.FromUnixTimeMilliseconds(stamp), rows.ToArray()));
            }
            return result.OrderBy(row => row.Start).ToArray();
        }

        private static long? Value(JToken? field) =>
            field?.Type == JTokenType.Integer && long.TryParse((string?)field, out long number) && number >= 0 ? number : null;

        private static AccountMode? Read(JObject modes, string mode)
        {
            if (modes[mode.ToUpperInvariant()] is not JObject entry || entry["battleInfo"] is not JObject stats ||
                stats["battleInfo"] is not JObject counters || stats["fragsInfo"] is not JObject frags ||
                Value(counters["battle"]) is not long battles || battles is 0 or > 100000 ||
                Value(counters["wins"]) is not long wins || wins > battles ||
                Value(counters["damageDealt"]) is not long damage || damage > battles * 10000000 ||
                Value(frags["frags"]) is not long kills || kills > battles * 100 ||
                Value(counters["planesKilled"]) is not long planes || planes > battles * 10000) return null;
            // Zero basicXp can be a placeholder. xp includes bonuses and cannot substitute for it.
            var xp = Value(counters["basicXp"]);
            return new(mode, battles, wins, damage, kills, xp is > 0 && xp <= battles * 100000 ? xp : null, planes);
        }

        private static AccountMode Sum(string mode, IEnumerable<ShipMode> rows) =>
            new(mode, rows.Sum(row => row.Stats.Battles), rows.Sum(row => row.Stats.Wins),
                rows.Sum(row => row.Stats.Damage), rows.Sum(row => row.Stats.Frags), null, rows.Sum(row => row.Stats.Planes));

        internal static Period? Select(Period[] periods, DateOnly first, DateTimeOffset now,
            ReplayStatsClient.AccountTotals? account, PlayerReports.Recent? snapshot = null)
        {
            var selected = periods.Where(row => row.Start <= now && DateOnly.FromDateTime(row.Start.LocalDateTime) >= first).ToArray();
            if (selected.Length == 0) return null;
            // The latest set of battles in a player snapshot may be shorter than the public history.
            // Attach its BXP to an exact suffix, never add its battles a second time.
            var scores = new List<ShipMode>();
            var start = selected.Min(row => row.Start);
            var delta = snapshot is { HasTime: true } && snapshot.From >= start && snapshot.To == now &&
                snapshot.Totals.Id == account?.Id ? snapshot.Totals.Ships.ToLookup(row => (row.ShipId, row.Stats.Mode)) : null;
            var lifetime = account?.Ships.ToDictionary(ship => (ship.ShipId, ship.Stats.Mode), ship => ship.Stats);
            var ships = selected.OrderByDescending(row => row.Start).SelectMany(row => row.Ships).GroupBy(row => (row.ShipId, row.Stats.Mode)).Select(group =>
            {
                var sum = Sum(group.Key.Mode, group);
                // Only an exact match of every non-XP counter proves the same ship/mode sample.
                if (lifetime?.GetValueOrDefault(group.Key) is { Xp: > 0 } all && (all with { Xp = null }) == sum)
                    sum = all;
                else if (group.All(row => row.Stats.Xp.HasValue))
                    sum = sum with { Xp = group.Sum(row => row.Stats.Xp) };
                else if (delta?[group.Key].FirstOrDefault() is { Stats: { Xp: > 0 } } saved &&
                    saved.Stats.Battles <= sum.Battles)
                {
                    var suffix = new List<ShipMode>();
                    long count = 0;
                    foreach (var ship in group)
                    {
                        suffix.Add(ship);
                        count += ship.Stats.Battles;
                        if (count >= saved.Stats.Battles) break;
                    }
                    if (Sum(group.Key.Mode, suffix) == (saved.Stats with { Xp = null }))
                    {
                        if (count == sum.Battles) sum = saved.Stats;
                        else scores.Add(saved);
                    }
                }
                return new ShipMode(group.Key.ShipId, sum);
            }).ToArray();
            return new(start, ships, scores.ToArray());
        }
    }
}
