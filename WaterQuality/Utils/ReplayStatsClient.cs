using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Text.Json;
using WaterQuality.Models;
using Newtonsoft.Json.Linq;

namespace WaterQuality.Utils
{
    internal sealed class ReplayStatsClient
    {
        internal sealed record RosterResult(List<Player> Players, bool Complete);
        private sealed record Cached(DateTimeOffset Until, Lazy<Task<JToken?>> Value);
        private readonly ConcurrentDictionary<string, Cached> cache = new();
        private readonly ConcurrentDictionary<string, (DateTimeOffset Until, ShipMode[] Ships)> fleets = new();
        private readonly ConcurrentDictionary<string, Lazy<Task<ShipMode[]>>> fleetDownloads = new();
        private readonly Lazy<NativeQueryControl.Queue> replayRequests = new(() => new(4));
        private readonly Lazy<NativeQueryControl.Queue> careerRequests = new(() => new(3));
        private readonly Func<string, CancellationToken, Task<JObject>> getJson;
        private readonly ConcurrentDictionary<string, DateTimeOffset> unavailableUntil = new();

        private bool VortexBlocked(string root) =>
            unavailableUntil.TryGetValue(root, out var until) && until > DateTimeOffset.UtcNow;

        private bool CanUseOfficial(Server server) => getJson == NetworkUtils.GetJson &&
            WoWsNumbers.IsSupported(server) && !string.IsNullOrWhiteSpace(ApiUtils.ConfiguredApplicationId);
        public ReplayStatsClient() : this(NetworkUtils.GetJson) { }
        internal ReplayStatsClient(Func<string, CancellationToken, Task<JObject>> getJson) => this.getJson = getJson;

        public void ClearCache()
        {
            cache.Clear();
            fleets.Clear();
            fleetDownloads.Clear();
        }

        private static void PruneCache<T>(ConcurrentDictionary<string, T> cache, Func<T, DateTimeOffset> deadline, int limit)
            where T : notnull
        {
            var snapshot = cache.ToArray();
            var expires = NativeStatistics.ExpiringQueries(snapshot.Select(entry => deadline(entry.Value).UtcTicks).ToArray(), limit);
            var evictions = expires != null
                ? expires.Select(i => snapshot[i])
                : snapshot.OrderBy(entry => deadline(entry.Value)).Take(limit);
            foreach (var entry in evictions)
                cache.TryRemove(entry);
        }

        private async Task<JToken?> Fetch(string url, CancellationToken token, bool background, bool retain = true, string? searchName = null)
        {
            token.ThrowIfCancellationRequested();
            var now = DateTimeOffset.UtcNow;
            if (cache.Count >= 512) PruneCache(cache, entry => entry.Until, 64);
            var next = new Cached(now.AddMinutes(5), new Lazy<Task<JToken?>>(() => Download(url, background, searchName)));
            var cached = cache.AddOrUpdate(url, next, (_, old) => old.Until > now ? old : next);
            try
            {
                var data = await cached.Value.Value.WaitAsync(token).ConfigureAwait(false);
                if (!retain || data is null or JArray { Count: 0 }) cache.TryRemove(new KeyValuePair<string, Cached>(url, cached));
                return data;
            }
            catch
            {
                if (!retain || !token.IsCancellationRequested) cache.TryRemove(new KeyValuePair<string, Cached>(url, cached));
                throw;
            }
        }

        private async Task<JToken?> Download(string url, bool background, string? searchName)
        {
            using var slot = background ? await replayRequests.Value.Enter(CancellationToken.None).ConfigureAwait(false) : null;
            var root = new Uri(url).GetLeftPart(UriPartial.Authority) + "/api/accounts/";
            if (VortexBlocked(root)) throw new HttpRequestException("Vortex unavailable", null, System.Net.HttpStatusCode.Forbidden);
            JObject reply;
            try { reply = await getJson(url, CancellationToken.None).ConfigureAwait(false); }
            catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.Forbidden)
            {
                unavailableUntil[root] = DateTimeOffset.UtcNow.AddMinutes(2);
                throw;
            }
            var data = (string?)reply["status"] switch
            {
                "ok" => reply["data"],
                "not_found" => null,
                _ => throw new HttpRequestException("HttpRequestFailed")
            };
            if (searchName == null) return data;
            // Keep a detached summary, so the cache never pins the full result page.
            if (data is not JArray rows) return null;
            return NativeStatistics.TryAccountSearch(rows, searchName, out var match)
                ? match : ReadAccountSearchManaged(rows, searchName);

        }

        internal static JObject? ReadAccountSearchManaged(JArray rows, string name)
        {
            var found = rows.OfType<JObject>().FirstOrDefault(row =>
                string.Equals((string?)row["name"], name, StringComparison.OrdinalIgnoreCase));
            if (WoWsNumbers.AccountId((string?)found?["spa_id"]) is not string id) return null;
            var match = new JObject { ["id"] = id };
            if (found?["hidden"] is JValue { Value: false } && (found["statistics"] as JObject)?["pvp"] is JObject pvp)
            {
                static double Counter(JToken? value) =>
                    value is JValue { Type: JTokenType.Integer or JTokenType.Float } number ? number.Value<double>() : -1;
                var battles = Counter(pvp["battles_count"]);
                var wins = Counter(pvp["wins"]);
                if (battles > 0 && wins >= 0 && wins <= battles)
                {
                    match["battles"] = battles;
                    match["wins"] = wins;
                }
            }
            return match;
        }

        public Task<string?> LookupAccountId(Server server, string name, CancellationToken token) =>
            FindAccount(Root(server), name, token, background: false);

        internal async Task<string?> LookupClanId(Server server, string accountId, CancellationToken token)
        {
            var data = await Fetch(Root(server) + accountId + "/clans/", token, background: false).ConfigureAwait(false) as JObject;
            return ReadClanId(data);
        }

        private static string? ReadClanId(JObject? data)
        {
            var clan = data?["clan"] as JObject;
            return WoWsNumbers.AccountId(ArchivedShips.Scalar(data?["clan_id"])) ??
                WoWsNumbers.AccountId(ArchivedShips.Scalar(clan?["id"]) ?? ArchivedShips.Scalar(clan?["clan_id"]));
        }

        internal async Task<(string? Tag, string? Color, string? Emblem)> QueryClanIdentity(Server server, string name, CancellationToken token)
        {
            string root = Root(server);
            try
            {
                var id = await FindAccount(root, name, token, background: false).ConfigureAwait(false);
                if (id == null) return default;
                var clanTask = Fetch(root + id + "/clans/", token, background: false);
                var accountTask = Fetch(root + id + "/", token, background: false);
                await Task.WhenAll(clanTask, accountTask).ConfigureAwait(false);
                var clan = (await clanTask.ConfigureAwait(false) as JObject)?["clan"];
                return ((string?)clan?["tag"], ClanColors.Read(clan?["color"]),
                    ReadEmblem((await accountTask.ConfigureAwait(false) as JObject)?[id]));
            }
            catch (Exception ex) when (IsLookupFailure(ex)) { return default; }
        }

        internal sealed record AccountTotals(string Id, bool Hidden, AccountMode[] Modes, ShipMode[] Ships,
            string? Clan, string? ClanColor, long? Karma, string? Emblem = null);
        internal sealed record AccountMode(string Mode, long Battles, long Wins, long? Damage, long? Frags, long? Xp, long? Planes);
        internal sealed record ShipMode(string ShipId, AccountMode Stats)
        {
            // Live constraints only. Persisted snapshots contain original_exp exclusively.
            [Newtonsoft.Json.JsonIgnore] public long? PremiumXp { get; init; }
            [Newtonsoft.Json.JsonIgnore] public long? MaxBaseXp { get; init; }
        }

        // Keep only projected counters, never a fleet's full JSON tree. Career lookups have
        // their own semaphore so an old replay queue cannot stall the current match.
        private async Task<ShipMode[]> FetchFleet(string root, string id, string mode, CancellationToken token)
        {
            string url = $"{root}{id}/ships/{mode}/";
            var now = DateTimeOffset.UtcNow;
            if (fleets.TryGetValue(url, out var cached) && cached.Until > now) return cached.Ships;
            // A cancelled window stops waiting, but the transfer may still serve a new battle.
            // Only the transfer itself should evict the shared request.
            Lazy<Task<ShipMode[]>> next = null!;
            next = new(DownloadAndCache);
            var request = fleetDownloads.GetOrAdd(url, next);
            return await request.Value.WaitAsync(token).ConfigureAwait(false);

            async Task<ShipMode[]> DownloadAndCache()
            {
                try
                {
                    ShipMode[] ships;
                    try
                    {
                        if (VortexBlocked(root)) throw new HttpRequestException("Vortex unavailable");
                        ships = await DownloadFleet(url, id).ConfigureAwait(false);
                    }
                    catch (Exception error) when (mode == "pvp" && IsLookupFailure(error) && getJson == NetworkUtils.GetJson &&
                        !string.IsNullOrWhiteSpace(ApiUtils.ConfiguredApplicationId))
                    {
                        var region = new[] { Server.ASIA, Server.NA, Server.EU }.FirstOrDefault(server => Root(server) == root);
                        if (!WoWsNumbers.IsSupported(region)) throw;
                        ships = await ApiUtils.QueryWgFleet(region, id, CancellationToken.None).ConfigureAwait(false);
                    }
                    if (ships.Length > 0 && fleetDownloads.TryGetValue(url, out var current) && current == next)
                    {
                        if (fleets.Count >= 48) PruneCache(fleets, entry => entry.Until, 8);
                        fleets[url] = (DateTimeOffset.UtcNow.AddMinutes(5), ships);
                    }
                    return ships;
                }
                finally { fleetDownloads.TryRemove(new KeyValuePair<string, Lazy<Task<ShipMode[]>>>(url, next)); }
            }
        }

        private async Task<ShipMode[]> DownloadFleet(string url, string id)
        {
            string text = getJson == NetworkUtils.GetJson
                ? await NetworkUtils.GetFleet(url).ConfigureAwait(false)
                : (await getJson(url, CancellationToken.None).ConfigureAwait(false)).ToString(Newtonsoft.Json.Formatting.None);
            return ParseFleet(text, id);
        }

        // A fleet may contain hundreds of ships. Avoid allocating a JToken for each unused field.
        internal static ShipMode[] ParseFleet(string text, string id) =>
            NativeFleet.Parse(text, id) ?? NativeStatistics.DecodeCareerFleet(text, id) ??
            throw new HttpRequestException("HttpRequestFailed");

        internal async Task<PersonalRating.Rating?> QueryCareerRating(Server server, string name, string? accountId,
            long? battles, JObject? expected, CancellationToken token)
        {
            if (expected == null || server == Server.AUTO || !WoWsNumbers.IsPlayer(name) || battles == 0)
                return null;
            using var slot = await careerRequests.Value.Enter(token).ConfigureAwait(false);
            try
            {
                string root = Root(server);
                string? id = WoWsNumbers.AccountId(accountId) ??
                    await FindAccount(root, name, token, background: false).ConfigureAwait(false);
                if (id == null) return null;
                var ships = await FetchFleet(root, id, "pvp", token).ConfigureAwait(false);
                return ships.Length == 0 ? null : CalculateCareerRating(ships, expected, battles);
            }
            catch (Exception ex) when (!token.IsCancellationRequested && IsLookupFailure(ex)) { return null; }
        }

        internal static PersonalRating.Rating? CalculateCareerRating(IEnumerable<ShipMode> ships, JObject? expected, long? battles) =>
            PersonalRating.Calculate(ships.Where(ship => ship.Stats.Mode == "pvp")
                .Select(ship => new PersonalRating.ShipResult(ship.ShipId, ship.Stats.Battles,
                    ship.Stats.Wins, ship.Stats.Damage, ship.Stats.Frags)), expected, battles);

        internal async Task<AccountTotals?> QueryAccountTotals(Server server, string name, CancellationToken token, bool includeIdentity = true)
        {
            try { return await QueryVortexTotals(server, name, token, includeIdentity).ConfigureAwait(false); }
            catch (Exception error) when (!token.IsCancellationRequested && IsLookupFailure(error) &&
                server is Server.ASIA or Server.EU or Server.NA && !string.IsNullOrWhiteSpace(ApiUtils.ConfiguredApplicationId))
            {
                return await ApiUtils.QueryWgCareer(server, name, token, includeIdentity, getJson).ConfigureAwait(false);
            }
        }

        private async Task<AccountTotals?> QueryVortexTotals(Server server, string name, CancellationToken token, bool includeIdentity)
        {
            string root = Root(server);
            var id = await FindAccount(root, name, token, background: false).ConfigureAwait(false);
            if (id == null) return null;

            var data = await Fetch(root + id + "/", token, background: false).ConfigureAwait(false);
            if (data?[id] is not JObject account) throw new HttpRequestException("HttpRequestFailed");
            var projection = NativeStatistics.AccountTotals(account) ?? throw new HttpRequestException("HttpRequestFailed");
            if (projection.Hidden) return new AccountTotals(id, true, [], [], null, null, null);
            var modes = projection.Modes;
            async Task<JToken?> Clan()
            {
                if (!includeIdentity) return null;
                try { return await Fetch(root + id + "/clans/", token, background: false).ConfigureAwait(false); }
                catch (Exception ex) when (!token.IsCancellationRequested && IsLookupFailure(ex)) { return null; }
            }
            var clanTask = Clan();
            async Task<ShipMode[]> ShipDetails(AccountMode mode)
            {
                try { return await FetchFleet(root, id, mode.Mode, token).ConfigureAwait(false); }
                catch (Exception ex) when (!token.IsCancellationRequested && IsLookupFailure(ex)) { return []; }
            }
            var details = await Task.WhenAll(modes.Where(mode => mode.Battles > 0).Select(ShipDetails)).ConfigureAwait(false);
            var fleet = details.SelectMany(detail => detail).ToArray();
            var normalized = NativeStatistics.ProjectCareerFleet(modes, fleet) ?? throw new HttpRequestException("HttpRequestFailed");
            var ships = normalized.Indexes.Select(index => fleet[index]).ToArray();
            var clan = (await clanTask.ConfigureAwait(false) as JObject)?["clan"] as JObject;
            return new AccountTotals(id, false, normalized.Modes, ships, (string?)clan?["tag"], ClanColors.Read(clan?["color"]),
                projection.Karma, ReadEmblem(account));
        }

        private static string? ReadEmblem(JToken? account) =>
            WoWsNumbers.UInt32Id((string?)account?["dog_tag"]?["symbol_id"]);

        private async Task<string?> FindAccount(string root, string name, CancellationToken token, bool background,
            Action<string, double, double>? preview = null)
        {
            var match = await Fetch(root + "search/" + Uri.EscapeDataString(name), token, background,
                searchName: name).ConfigureAwait(false);
            if ((string?)match?["id"] is not string id) return null;
            token.ThrowIfCancellationRequested();
            if (match!["battles"] != null)
                preview?.Invoke(id, (double)match["battles"]!, (double)match["wins"]!);
            return id;
        }

        public async Task<int?> QueryDevastatingStrikes(Player player, Server server, CancellationToken token = default, bool background = false)
        {
            const string achievementId = "4282573744";
            string root = Root(server);
            try
            {
                string? id = player.ID == "-1" ? await FindAccount(root, player.Name, token, background).ConfigureAwait(false) : player.ID;
                if (id == null) return null;
                var data = await Fetch($"{root}{id}/achievements/", token, background, retain: false).ConfigureAwait(false);
                var achievements = (data as JObject)?[id]?.SelectToken("statistics.achievements") as JObject;
                if (achievements == null) return null;
                return achievements.TryGetValue(achievementId, out var entry) ? (int?)entry["count"] : 0;
            }
            catch (OperationCanceledException) { return null; }
            catch (Exception ex) when (IsLookupFailure(ex)) { return null; }
        }

        internal static Player RosterPlayer(JObject vehicle, Server primary, Server? secondary)
        {
            string relation = (string?)vehicle["relation"] ?? "2";
            Server server = relation == "2" && secondary.HasValue ? secondary.Value : primary;
            return new Player((string?)vehicle["name"] ?? "", server, relation, (string?)vehicle["shipId"] ?? "-1");
        }

        public async Task<RosterResult> QueryRoster(JArray vehicles, Server primary, Server? secondary,
            bool includeShipStats, CancellationToken token = default, bool background = false,
            IProgress<(int Index, Player Player)>? progress = null, bool interactive = true)
        {
            token.ThrowIfCancellationRequested();
            var plan = NativeStatistics.ProjectOpeningRoster(vehicles) ?? throw new HttpRequestException("HttpRequestFailed");
            var weights = NativeStatistics.OpeningWeights.Current;
            var result = await Task.WhenAll(plan.Select(async (vehicle, index) =>
            {
                var row = await Resolve(vehicle, index).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                progress?.Report((index, row.Player));
                return row;
            })).ConfigureAwait(false);
            // Keep the original positions, bots and successful rows, including private profiles.
            var missing = Enumerable.Range(0, result.Length).Where(i => plan[i].Lookup && !result[i].Complete &&
                !result[i].Player.IsHidden && (!result[i].Player.HasAccountStatistics ||
                    includeShipStats && result[i].Player.ShipBattles < 0)).GroupBy(i => result[i].Player.Server);
            foreach (var group in missing)
            {
                if (!CanUseOfficial(group.Key)) continue;
                // A blocked region should not trigger thousands of automatic WG ship queries.
                if (!interactive && VortexBlocked(Root(group.Key)))
                    throw new HttpRequestException("Vortex unavailable", null, System.Net.HttpStatusCode.Forbidden);
                var indexes = group.ToArray();
                var subset = new JArray(indexes.Select(i => new JObject
                {
                    ["name"] = plan[i].Name, ["shipId"] = plan[i].Ship, ["relation"] = plan[i].Relation
                }));
                var rows = await ApiUtils.WgPublicApiGetPlayersStatistics(indexes.Length, 0, new JObject { ["vehicles"] = subset },
                    group.Key, false, token, NetworkUtils.GetOfficialJson).ConfigureAwait(false);
                if (rows == null || rows.Count != indexes.Length) continue;
                for (int i = 0; i < indexes.Length; i++)
                {
                    int index = indexes[i];
                    var replacement = rows[i];
                    if (!replacement.IsHidden && !replacement.HasAccountStatistics) continue;
                    var original = result[index].Player;
                    if (!replacement.IsHidden && original.HasAccountStatistics && replacement.ShipBattles < 0) continue;
                    if (!replacement.IsHidden && original.Karma >= 0 && original.ID == replacement.ID)
                        replacement.Karma = original.Karma;
                    result[index] = (replacement, replacement.IsHidden || !includeShipStats || replacement.ShipBattles >= 0);
                    progress?.Report((index, replacement));
                }
            }
            return new RosterResult(result.Select(row => row.Player).ToList(), result.All(row => row.Complete));

            async Task<(Player Player, bool Complete)> Resolve(NativeStatistics.OpeningRow vehicle, int index)
            {
                var player = new Player(vehicle.Name, vehicle.Secondary ? secondary ?? primary : primary, vehicle.Relation, vehicle.Ship);
                var (name, server, shipId) = (player.Name, player.Server, player.ShipID);
                if (!vehicle.Lookup) return (player, true);

                bool complete = true;
                async Task<JToken?> Optional(string url)
                {
                    // Archive scans traverse hundreds of distinct accounts. Share requests in flight
                    // but do not pin the full account, clan and ship JSON trees after projection.
                    try { return await Fetch(url, token, background, retain: !background).ConfigureAwait(false); }
                    catch (Exception ex) when (!token.IsCancellationRequested && IsLookupFailure(ex))
                    {
                        complete = false;
                        return null;
                    }
                }

                string root = Root(server);
                string? id;
                // The exact public search hit already contains the PvP record. Keep this
                // temporary row separate so only the full profile ever reaches history.
                void ShowRecord(string accountId, double battles, double wins)
                {
                    progress?.Report((index, new Player(name, server, player.Relation, shipId)
                    {
                        ID = accountId, Battles = battles, Wins = wins, AccountWinrate = wins / battles
                    }));
                }
                try { id = await FindAccount(root, name, token, background, progress == null ? null : ShowRecord).ConfigureAwait(false); }
                catch (Exception ex) when (!token.IsCancellationRequested && IsLookupFailure(ex)) { return (player, false); }
                if (id == null) return (player, false);
                player.ID = id;
                var fields = await Task.WhenAll(Optional($"{root}{id}/"), Optional($"{root}{id}/clans/"),
                    includeShipStats ? Optional($"{root}{id}/ships/{shipId}/pvp/") : Task.FromResult<JToken?>(null)).ConfigureAwait(false);
                var projected = NativeStatistics.ProjectOpeningStats(fields[0], fields[1], fields[2], id, shipId, includeShipStats, weights);
                if (projected == null) return (player, false);
                if (projected.Clan is { } tag)
                {
                    player.ClanTag = $"[{tag}]";
                    player.ClanID = projected.ClanId ?? player.ClanID;
                    player.ClanColor = projected.Color;
                    // The live window already fills missing colors after the roster is displayed.
                    if (player.ClanColor == null && background)
                        player.ClanColor = await ClanColors.QueryAsync(server, tag).ConfigureAwait(false);
                }

                player.IsHidden = projected.Hidden;
                if (player.IsHidden) return (player, complete);
                if (projected.Counters is not { } counters) return (player, false);
                player.Karma = counters.Karma;
                player.Battles = counters.Overall.Battles;
                player.Wins = counters.Overall.Wins;
                player.TotalExp = counters.Overall.Xp;
                player.AvgExpPerBattle = counters.Overall.MeanXp;
                player.AccountWinrate = counters.Overall.WinRate;
                player.AccountAvgDamage = counters.Overall.MeanDamage;
                player.ShipBattles = counters.Ship.Battles;
                player.ShipWins = counters.Ship.Wins;
                player.ShipTotalDmg = counters.Ship.Damage;
                player.ShipTotalExp = counters.Ship.Xp;
                player.ShipAvgExpPerBattle = counters.Ship.MeanXp;
                player.ShipWinrate = counters.Ship.WinRate;
                player.ShipAvgDmgPerBattle = counters.Ship.MeanDamage;
                player.Battles_Solo = counters.Solo.Battles;
                player.Battles_Div2 = counters.Duo.Battles;
                player.Battles_Div3 = counters.Trio.Battles;
                player.AccountWinrate_Solo = counters.Solo.WinRate;
                player.AccountWinrate_Div2 = counters.Duo.WinRate;
                player.AccountWinrate_Div3 = counters.Trio.WinRate;
                player.WeightedWinrate = projected.Weighted;
                return (player, complete && projected.Complete);
            }
        }

        private static string Root(Server server) => $"https://vortex.{ServerExt.GetFullUrlStringByServer(server)}/api/accounts/";
        private static bool IsLookupFailure(Exception ex) => ex is HttpRequestException or TaskCanceledException or Newtonsoft.Json.JsonException or JsonException;
    }
}
