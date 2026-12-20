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
        private readonly SemaphoreSlim replayRequests = new(4);
        private readonly SemaphoreSlim careerRequests = new(3);
        private readonly Func<string, CancellationToken, Task<JObject>> getJson;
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
            if (background) await replayRequests.WaitAsync().ConfigureAwait(false);
            try
            {
                var reply = await getJson(url, CancellationToken.None).ConfigureAwait(false);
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
            finally { if (background) replayRequests.Release(); }
        }

        internal static JObject? ReadAccountSearchManaged(JArray rows, string name)
        {
            var found = rows.OfType<JObject>().FirstOrDefault(row =>
                string.Equals((string?)row["name"], name, StringComparison.OrdinalIgnoreCase));
            if (WoWsNumbers.AccountId((string?)found?["spa_id"]) is not string id) return null;
            var match = new JObject { ["id"] = id };
            if (found?["hidden"] is JValue { Value: false } && (found["statistics"] as JObject)?["pvp"] is JObject pvp)
            {
                var battles = Metric(pvp, "battles_count");
                var wins = Metric(pvp, "wins");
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
        private static readonly string[] RandomModes = ["pvp", "pvp_solo", "pvp_div2", "pvp_div3"];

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
                    var ships = await DownloadFleet(url, id).ConfigureAwait(false);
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
            NativeFleet.Parse(text, id) ?? ParseFleetManaged(text, id);

        internal static ShipMode[] ParseFleetManaged(string text, string id)
        {
            using var doc = JsonDocument.Parse(text);
            static JsonElement Field(JsonElement parent, string key) =>
                parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(key, out var value) ? value : default;
            static long? Count(JsonElement row, string key)
            {
                var value = Field(row, key);
                return value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long n) && n >= 0 ? n : null;
            }

            var status = Field(doc.RootElement, "status");
            if (status.ValueKind == JsonValueKind.String && status.ValueEquals("not_found")) return [];
            if (status.ValueKind != JsonValueKind.String || !status.ValueEquals("ok")) throw new HttpRequestException("HttpRequestFailed");
            var account = Field(Field(doc.RootElement, "data"), id);
            var stats = Field(account, "statistics");
            if (Field(account, "hidden_profile").ValueKind == JsonValueKind.True || stats.ValueKind != JsonValueKind.Object)
                return [];

            var ships = new List<ShipMode>();
            var seen = new HashSet<string>();
            foreach (var ship in stats.EnumerateObject())
            {
                string shipId = ship.Name;
                if (WoWsNumbers.UInt32Id(shipId) == null) continue;
                // As in JObject, the last occurrence of a duplicate ship key wins.
                if (!seen.Add(shipId))
                    return ReadShipModes((JObject)JObject.Parse(text)["data"]![id]!["statistics"]!).ToArray();
                foreach (var mode in RandomModes)
                {
                    var row = Field(ship.Value, mode);
                    if (Count(row, "battles_count") is not long battles || battles == 0 ||
                        Count(row, "wins") is not long wins || wins > battles) continue;
                    ships.Add(new ShipMode(shipId, new AccountMode(mode, battles, wins, Count(row, "damage_dealt"),
                        Count(row, "frags"), Count(row, "original_exp"), Count(row, "planes_killed")))
                    {
                        PremiumXp = Count(row, "premium_exp"), MaxBaseXp = Count(row, "max_exp")
                    });
                }
            }
            return ships.ToArray();
        }

        internal async Task<PersonalRating.Rating?> QueryCareerRating(Server server, string name, string? accountId,
            long? battles, JObject? expected, CancellationToken token)
        {
            if (expected == null || server == Server.AUTO || !WoWsNumbers.IsPlayer(name) || battles == 0)
                return null;
            await careerRequests.WaitAsync(token).ConfigureAwait(false);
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
            finally { careerRequests.Release(); }
        }

        internal static PersonalRating.Rating? CalculateCareerRating(IEnumerable<ShipMode> ships, JObject? expected, long? battles) =>
            PersonalRating.Calculate(ships.Where(ship => ship.Stats.Mode == "pvp")
                .Select(ship => new PersonalRating.ShipResult(ship.ShipId, ship.Stats.Battles,
                    ship.Stats.Wins, ship.Stats.Damage, ship.Stats.Frags)), expected, battles);

        internal async Task<AccountTotals?> QueryAccountTotals(Server server, string name, CancellationToken token, bool includeIdentity = true)
        {
            string root = Root(server);
            var id = await FindAccount(root, name, token, background: false).ConfigureAwait(false);
            if (id == null) return null;

            var data = await Fetch(root + id + "/", token, background: false).ConfigureAwait(false);
            if (data?[id] is not JObject account) throw new HttpRequestException("HttpRequestFailed");
            var projection = NativeStatistics.AccountTotals(account) ?? ReadAccountTotalsManaged(account);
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
            var ships = details.SelectMany(detail => detail)
                .DistinctBy(ship => (ship.ShipId, ship.Stats.Mode)).ToArray();
            var clan = (await clanTask.ConfigureAwait(false) as JObject)?["clan"] as JObject;
            return new AccountTotals(id, false, FillBaseExperience(modes, ships), ships, (string?)clan?["tag"], ClanColors.Read(clan?["color"]),
                projection.Karma, ReadEmblem(account));
        }

        internal static NativeStatistics.AccountSummary ReadAccountTotalsManaged(JObject account)
        {
            if ((bool?)account["hidden_profile"] == true) return new(true, [], null);
            if (account["statistics"] is not JObject stats) throw new HttpRequestException("HttpRequestFailed");
            var modes = ReadModes(stats).ToArray();
            if (!modes.Any(mode => mode.Mode == "pvp")) throw new HttpRequestException("HttpRequestFailed");
            return new(false, modes, stats["basic"] is JObject basic ? Counter(basic, "karma") : null);
        }

        internal static IEnumerable<ShipMode> ReadShipModes(JObject? ships) =>
            (ships?.Properties() ?? []).Where(ship => ship.Value is JObject && WoWsNumbers.UInt32Id(ship.Name) != null)
                .SelectMany(ship => ReadModes((JObject)ship.Value)
                    .Where(mode => mode.Battles > 0).Select(mode =>
                    {
                        var record = (JObject)ship.Value[mode.Mode]!;
                        return new ShipMode(ship.Name, mode)
                        {
                            PremiumXp = Counter(record, "premium_exp"), MaxBaseXp = Counter(record, "max_exp")
                        };
                    }));

        internal static AccountMode[] SumShipModes(ShipMode[] ships) => RandomModes.Select(mode =>
        {
            var rows = ships.Where(ship => ship.Stats.Mode == mode).Select(ship => ship.Stats).ToArray();
            long? Sum(Func<AccountMode, long?> metric) => rows.All(row => metric(row).HasValue)
                ? rows.Sum(row => metric(row)!.Value) : null;
            return new AccountMode(mode, rows.Sum(row => row.Battles), rows.Sum(row => row.Wins),
                Sum(row => row.Damage), Sum(row => row.Frags), Sum(row => row.Xp), Sum(row => row.Planes));
        }).ToArray();

        internal static AccountMode[] FillBaseExperience(AccountMode[] modes, ShipMode[] ships)
        {
            if (modes.All(mode => mode.Xp.HasValue || mode.Battles == 0)) return modes;
            var totals = SumShipModes(ships).ToDictionary(mode => mode.Mode);
            return modes.Select(mode => mode.Xp == null && totals.TryGetValue(mode.Mode, out var sum) &&
                sum.Battles == mode.Battles && sum.Wins == mode.Wins && sum.Xp.HasValue ? mode with { Xp = sum.Xp } : mode).ToArray();
        }

        private static string? ReadEmblem(JToken? account) =>
            WoWsNumbers.UInt32Id((string?)account?["dog_tag"]?["symbol_id"]);

        private static IEnumerable<AccountMode> ReadModes(JObject stats)
        {
            foreach (string mode in RandomModes)
            {
                if (stats[mode] is not JObject row) continue;
                if (row.Count == 0)
                {
                    yield return new AccountMode(mode, 0, 0, null, null, null, null);
                    continue;
                }
                var battles = Counter(row, "battles_count");
                var wins = Counter(row, "wins");
                if (battles == null || wins == null || wins > battles) continue;
                yield return new AccountMode(mode, battles.Value, wins.Value, Counter(row, "damage_dealt"),
                    Counter(row, "frags"), Counter(row, "original_exp"), Counter(row, "planes_killed"));
            }
        }

        private static long? Counter(JObject row, string key) =>
            row[key] is JValue { Type: JTokenType.Integer } value &&
            long.TryParse(value.ToString(CultureInfo.InvariantCulture), NumberStyles.None, CultureInfo.InvariantCulture, out long count)
                ? count : null;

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
            IProgress<(int Index, Player Player)>? progress = null)
        {
            token.ThrowIfCancellationRequested();
            var result = await Task.WhenAll(vehicles.OfType<JObject>().Select(async (vehicle, index) =>
            {
                var row = await Resolve(vehicle, index).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                progress?.Report((index, row.Player));
                return row;
            })).ConfigureAwait(false);
            return new RosterResult(result.Select(row => row.Player).ToList(), result.All(row => row.Complete));

            async Task<(Player Player, bool Complete)> Resolve(JObject vehicle, int index)
            {
                var player = RosterPlayer(vehicle, primary, secondary);
                var (name, server, shipId) = (player.Name, player.Server, player.ShipID);
                if (!WoWsNumbers.IsPlayer(name) || (int?)vehicle["id"] is <= 30) return (player, true);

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
                var account = (fields[0] as JObject)?[id] as JObject;
                var clan = (fields[1] as JObject)?["clan"] as JObject;
                var ship = (fields[2] as JObject)?[id] as JObject;
                if ((string?)clan?["tag"] is { Length: > 0 } tag)
                {
                    player.ClanTag = $"[{tag}]";
                    player.ClanID = ReadClanId(fields[1] as JObject) ?? player.ClanID;
                    player.ClanColor = ClanColors.Read(clan?["color"]);
                    // The live window already fills missing colors after the roster is displayed.
                    if (player.ClanColor == null && background)
                        player.ClanColor = await ClanColors.QueryAsync(server, tag).ConfigureAwait(false);
                }

                player.IsHidden = account?["hidden_profile"] is JValue { Value: true };
                if (player.IsHidden) return (player, complete);
                if (includeShipStats && fields[2] != null && ship?["statistics"] is not JObject) complete = false;
                var stats = account?["statistics"] as JObject;
                var shipStats = ((ship?["statistics"] as JObject)?[shipId] as JObject)?["pvp"] as JObject;
                var counters = NativeStatistics.AccountRoster(stats, shipStats) ?? ReadRosterCountersManaged(stats, shipStats);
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
                player.WeightedWinrate = ApiUtils.CalcWeightedWinrate(player.AccountWinrate_Solo, player.Battles_Solo,
                    player.AccountWinrate_Div2, player.Battles_Div2, player.AccountWinrate_Div3, player.Battles_Div3,
                    player.ShipWinrate, player.ShipBattles);
                return (player, complete && player.HasAccountStatistics);
            }
        }

        private static string Root(Server server) => $"https://vortex.{ServerExt.GetFullUrlStringByServer(server)}/api/accounts/";
        private static bool IsLookupFailure(Exception ex) => ex is HttpRequestException or TaskCanceledException or Newtonsoft.Json.JsonException or JsonException;
        internal static NativeStatistics.RosterCounters ReadRosterCountersManaged(JObject? stats, JObject? ship)
        {
            static NativeStatistics.RosterMode Read(JObject? row)
            {
                double battles = BattleCount(row);
                return new(battles, battles == 0 ? 0 : Metric(row, "wins"),
                    battles == 0 ? 0 : Metric(row, "damage_dealt"), battles == 0 ? 0 : Metric(row, "original_exp"),
                    Average(row, "wins", battles), Average(row, "damage_dealt", battles),
                    Average(row, "original_exp", battles));
            }
            return new(Metric(stats?["basic"] as JObject, "karma"), Read(stats?["pvp"] as JObject), Read(ship),
                Read(stats?["pvp_solo"] as JObject), Read(stats?["pvp_div2"] as JObject), Read(stats?["pvp_div3"] as JObject));
        }

        private static double BattleCount(JObject? row) => row is { Count: 0 } ? 0 : Metric(row, "battles_count");
        private static double Metric(JObject? row, string key) =>
            row?[key] is JValue { Type: JTokenType.Integer or JTokenType.Float } value ? value.Value<double>() : -1;
        private static double Average(JObject? stats, string key, double battles) =>
            battles == 0 ? 0 : battles > 0 && Metric(stats, key) is double count && count >= 0 ? count / battles : -1;
    }
}
