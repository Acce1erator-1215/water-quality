using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using WaterQuality.Models;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using ShipMode = WaterQuality.Utils.ReplayStatsClient.ShipMode;
using AccountMode = WaterQuality.Utils.ReplayStatsClient.AccountMode;

namespace WaterQuality.Utils
{
    internal static class YuyukoHistory
    {
        internal sealed record Period(DateTimeOffset Start, ShipMode[] Ships, ShipMode[]? VerifiedScores = null, ShipMode[]? InferredScores = null);
        private static readonly HttpClient Client = new()
        {
            Timeout = TimeSpan.FromSeconds(12),
            MaxResponseContentBufferSize = 8_000_000
        };

        internal static async Task<Period[]> Load(Server server, string id, CancellationToken token)
        {
            if (!WoWsNumbers.IsSupported(server) || WoWsNumbers.AccountId(id) != id) return [];
            var region = server.ToString().ToLowerInvariant();
            const string root = "https://v3-api.wows.shinoaki.com/public/wows/account/day/";
            foreach (string endpoint in new[] { "list/info", "info" })
            {
                try
                {
                    var url = $"{root}{endpoint}?server={region}&accountId={id}";
                    var response = JObject.Parse(await Client.GetStringAsync(url, token).ConfigureAwait(false));
                    if ((int?)response["code"] != 200 || response["data"] is not JObject data) continue;
                    var records = Parse(data, region, id);
                    // The last interval is also present in the list. Never concatenate the two feeds.
                    if (records.Length != 0) return records;
                }
                catch (Exception ex) when (!token.IsCancellationRequested && ex is HttpRequestException or
                    OperationCanceledException or JsonException or InvalidCastException or FormatException or
                    ArgumentException or InvalidOperationException or OverflowException)
                { /* The day endpoint may still have a complete interval. */ }
            }
            return [];
        }

        internal static Period[] Parse(JObject data, string region, string id)
        {
            if (data["userInfo"] is not JObject user || (string?)user["accountId"] != id ||
                (string?)user["server"] != region) return [];
            var records = data["recentInfo"] as JArray;
            if (records == null && data["battleTypeInfo"] is JObject day && data["shipInfoBattleList"] is JArray dayShips)
                records = new JArray(new JObject { ["recordTime"] = data["recordTime"],
                    ["battleTypeInfoList"] = day, ["shipInfoBattleList"] = dayShips });
            if (records == null) return [];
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
                        if (Read(modes, mode) is { } stats)
                            rows.Add(new ShipMode(shipId, stats)
                            {
                                PremiumXp = Value(modes[mode.ToUpperInvariant()]?["battleInfo"]?["battleInfo"]?["xp"])
                            });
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

        // A one-battle public XP value may include standard, WG Premium or Warships Premium.
        // Keep these inferences separate from original_exp. Mixed multi-battle bonuses are ambiguous.
        internal static long? InferSingleBxp(ShipMode game, ShipMode? career)
        {
            if (game.Stats is not { Battles: 1, Xp: null } || game.PremiumXp is not long paid ||
                paid is <= 0 or > 100000 || career == null || game.ShipId != career.ShipId ||
                game.Stats.Mode != career.Stats.Mode || career.Stats.Xp is not long total ||
                career.PremiumXp is not long premium || career.MaxBaseXp is not long max ||
                career.Stats.Battles is not (> 0 and <= 1000000) || total is <= 0 or > 100000000000 ||
                premium < total || premium < paid || premium > 2 * total || max is <= 0 or > 100000) return null;
            long? result = null;
            long others = career.Stats.Battles - 1;
            foreach (long rate in new long[] { 100, 150, 165 })
            {
                long raw = paid * 100 / rate;
                if (raw <= 0 || raw > max || (raw * rate + 99) / 100 != paid) continue;
                long left = total - raw, rest = premium - paid;
                // Remaining battles cannot earn more than 165% plus rounding per battle.
                if (left < 0 || left > others * max || rest < left || rest * 100 > 165 * left + 99 * others ||
                    raw < max && left < max) continue;
                if (result.HasValue && result != raw) return null;
                result = raw;
            }
            return result;
        }

        internal static Period? Select(Period[] periods, DateOnly first, DateTimeOffset now,
            ReplayStatsClient.AccountTotals? account, PlayerReports.Recent? snapshot = null)
        {
            var selected = periods.Where(row => row.Start <= now && DateOnly.FromDateTime(row.Start.LocalDateTime) >= first).ToArray();
            if (selected.Length == 0) return null;
            // The latest set of battles in a player snapshot may be shorter than the public history.
            // Attach its BXP to an exact suffix, never add its battles a second time.
            var scores = new List<ShipMode>();
            var inferred = new List<ShipMode>();
            var start = selected.Min(row => row.Start);
            var delta = snapshot is { HasTime: true } && snapshot.To == now && snapshot.From < now &&
                snapshot.Totals.Id == account?.Id ? snapshot.Totals.Ships.ToLookup(row => (row.ShipId, row.Stats.Mode)) : null;
            var lifetime = account?.Ships.ToDictionary(ship => (ship.ShipId, ship.Stats.Mode));
            var ships = selected.OrderByDescending(row => row.Start).SelectMany(row => row.Ships).GroupBy(row => (row.ShipId, row.Stats.Mode)).Select(group =>
            {
                var sum = Sum(group.Key.Mode, group);
                var career = lifetime?.GetValueOrDefault(group.Key);
                int skip = 0;
                // Only an exact match of every non-XP counter proves the same ship/mode sample.
                if (career?.Stats is { Xp: > 0 } all && (all with { Xp = null }) == sum)
                    sum = all;
                else if (group.All(row => row.Stats.Xp.HasValue))
                    sum = sum with { Xp = group.Sum(row => row.Stats.Xp) };
                else if (delta?[group.Key].FirstOrDefault() is { Stats: { Xp: > 0 } } saved &&
                    saved.Stats.Battles <= sum.Battles && (snapshot!.From >= start || saved.Stats.Battles == sum.Battles))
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
                        else { scores.Add(saved); skip = suffix.Count; }
                    }
                }
                if (!sum.Xp.HasValue && career != null && career.Stats.Battles >= sum.Battles)
                {
                    foreach (var row in group.Skip(skip))
                    {
                        if (row.Stats.Xp.HasValue) scores.Add(row);
                        else if (InferSingleBxp(row, career) is long estimate)
                            inferred.Add(row with { Stats = row.Stats with { Xp = estimate } });
                    }
                }
                return new ShipMode(group.Key.ShipId, sum);
            }).ToArray();
            return new(start, ships, scores.ToArray(), inferred.ToArray());
        }
    }
}
