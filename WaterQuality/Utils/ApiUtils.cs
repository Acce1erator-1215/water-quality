using System.Threading;
using WaterQuality.Models;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Web;

namespace WaterQuality.Utils
{
    static internal class ApiUtils
    {
        internal static string? ConfiguredApplicationId => Environment.GetEnvironmentVariable("WATER_QUALITY_WG_APP_ID")
            ?? Environment.GetEnvironmentVariable("WATER_QUALITY_WG_APP_ID", EnvironmentVariableTarget.User);

        internal static async Task<ReplayStatsClient.ShipMode[]> QueryWgFleet(Server server, string id, CancellationToken token)
        {
            var app = Uri.EscapeDataString(ConfiguredApplicationId ?? "");
            var url = $"https://api.{ServerExt.GetFullUrlStringByServer(server)}/wows/ships/stats/?application_id={app}&account_id={id}" +
                "&fields=ship_id,pvp.battles,pvp.wins,pvp.damage_dealt,pvp.frags,pvp.planes_killed";
            var response = await NetworkUtils.GetOfficialJson(url, token).ConfigureAwait(false);
            if ((string?)response["status"] != "ok" || response["data"]?[id] is not JArray rows) return [];
            var fleet = new List<ReplayStatsClient.ShipMode>();
            foreach (var row in rows.OfType<JObject>())
            {
                if (WoWsNumbers.UInt32Id((string?)row["ship_id"]) is not string ship || row["pvp"] is not JObject stats ||
                    (long?)stats["battles"] is not long battles || battles <= 0 || (long?)stats["wins"] is not long wins ||
                    wins < 0 || wins > battles) continue;
                fleet.Add(new(ship, new("pvp", battles, wins, (long?)stats["damage_dealt"], (long?)stats["frags"], null,
                    (long?)stats["planes_killed"])));
            }
            return fleet.ToArray();
        }

        internal static async Task<ReplayStatsClient.AccountTotals?> QueryWgCareer(Server server, string name,
            CancellationToken token, bool includeIdentity, Func<string, CancellationToken, Task<JObject>> request)
        {
            string root = $"https://api.{ServerExt.GetFullUrlStringByServer(server)}/wows/";
            string app = Uri.EscapeDataString(ConfiguredApplicationId ?? "");
            const string divisions = "pvp_solo,pvp_div2,pvp_div3";
            string[] modes = ["pvp", "pvp_solo", "pvp_div2", "pvp_div3"];
            const string counters = "battles,wins,damage_dealt,frags,planes_killed";
            string Fields(string prefix) => string.Join(",", modes.SelectMany(mode =>
                counters.Split(',').Select(counter => prefix + mode + "." + counter)));
            async Task<JToken?> Fetch(string route, string args)
            {
                var response = await request(root + route + "/?application_id=" + app + "&" + args, token).ConfigureAwait(false);
                return (string?)response["status"] == "ok" ? response["data"] :
                    throw new System.Net.Http.HttpRequestException("HttpRequestFailed");
            }
            static long? Count(JToken? value) => value is JValue { Type: JTokenType.Integer } number &&
                (long?)number is >= 0 and var result ? result : null;
            IEnumerable<ReplayStatsClient.AccountMode> Modes(JToken? statistics)
            {
                foreach (string mode in modes)
                {
                    if (statistics?[mode] is not JObject row || Count(row["battles"]) is not long battles ||
                        Count(row["wins"]) is not long wins || wins > battles) continue;
                    // The public xp counter is not verified base experience.
                    yield return new(mode, battles, wins, Count(row["damage_dealt"]), Count(row["frags"]), null, Count(row["planes_killed"]));
                }
            }
            var matches = await Fetch("account/list", "type=exact&search=" + Uri.EscapeDataString(name)).ConfigureAwait(false);
            var identity = (matches as JArray)?.OfType<JObject>().FirstOrDefault(row =>
                string.Equals((string?)row["nickname"], name, StringComparison.OrdinalIgnoreCase));
            if (WoWsNumbers.AccountId((string?)identity?["account_id"]) is not string id) return null;
            string query = "account_id=" + id;
            var details = await Fetch("account/info", $"{query}&extra={Uri.EscapeDataString("statistics.pvp_solo,statistics.pvp_div2,statistics.pvp_div3")}" +
                "&fields=" + Uri.EscapeDataString("hidden_profile," + Fields("statistics."))).ConfigureAwait(false);
            if (details?[id] is not JObject account) throw new System.Net.Http.HttpRequestException("HttpRequestFailed");
            if ((bool?)account["hidden_profile"] == true) return new(id, true, [], [], null, null, null);
            var totals = Modes(account["statistics"]).ToArray();
            if (totals.All(mode => mode.Mode != "pvp")) throw new System.Net.Http.HttpRequestException("HttpRequestFailed");
            async Task<JToken?> Optional(string route, string args)
            {
                try { return await Fetch(route, args).ConfigureAwait(false); }
                catch (Exception ex) when (!token.IsCancellationRequested && ex is
                    System.Net.Http.HttpRequestException or OperationCanceledException or Newtonsoft.Json.JsonException)
                { return null; }
            }
            var fleetTask = Optional("ships/stats", $"{query}&extra={Uri.EscapeDataString(divisions)}&fields=" +
                Uri.EscapeDataString("ship_id," + Fields("")));
            var clanTask = includeIdentity ? Optional("clans/accountinfo", $"{query}&extra=clan&fields=clan.tag") : Task.FromResult<JToken?>(null);
            var fleet = await fleetTask.ConfigureAwait(false);
            var ships = fleet?[id] is JArray rows ? rows.OfType<JObject>()
                .SelectMany(row => WoWsNumbers.UInt32Id((string?)row["ship_id"]) is string ship ?
                    Modes(row).Where(mode => mode.Battles > 0).Select(mode => new ReplayStatsClient.ShipMode(ship, mode)) : []).ToArray() : [];
            var clan = await clanTask.ConfigureAwait(false);
            return new(id, false, totals, ships, (string?)clan?[id]?["clan"]?["tag"], null, null);
        }

        internal static async Task<List<Player>?> WgPublicApiGetPlayersStatistics(int playerCount, int relationFilter,
            JObject JObjectPlayers, Server server, bool useYuyukoProxy, CancellationToken token,
            Func<string, CancellationToken, Task<JObject>>? request = null)
        {
            string? WG_PUBLIC_API_APPLICATION_ID = ConfiguredApplicationId;
            async Task<string> FetchOptional(string url)
            {
                try { return (await (request ?? NetworkUtils.GetJson)(url, token)).ToString(); }
                catch (Exception ex) when (!token.IsCancellationRequested &&
                    ex is System.Net.Http.HttpRequestException or TaskCanceledException or Newtonsoft.Json.JsonException)
                { return "{\"status\":\"error\"}"; }
            }
            const string YUYUKO_PROXY_URL = "dev-proxy.wows.shinoaki.com:7700/dev";

            LogUtils.WriteInfo("WG Public API");
            if(useYuyukoProxy)
            {
                LogUtils.WriteInfo("Yuyuko Proxy Enabled");
            }
            string yuyukoServerString = ServerExt.GetNameByServer(server).ToLower();
            string serverUrlString = ServerExt.GetFullUrlStringByServer(server);
            if (NativeStatistics.ProjectOpeningRoster((JArray)JObjectPlayers["vehicles"]!) is not { } plan) return null;
            var playerList = plan.Take(playerCount).Where(row => !row.Bot &&
                (relationFilter == 0 || int.TryParse(row.Relation, out int relation) && (relationFilter == 1 && relation <= 1 || relationFilter == 2 && relation > 1)))
                .Select(row => new Player(row.Name, server, row.Relation, row.Ship)).ToList();

            string playerNameList = "";
            string requestUrl;
            string responseBodyAsText;

            foreach (Player p in playerList)
            {
                if (WoWsNumbers.IsPlayer(p.Name))
                {
                    playerNameList = playerNameList + Uri.EscapeDataString(p.Name) + "%2C";
                }
            }

            if (playerNameList.Length == 0) return playerList;
            playerNameList = playerNameList.Remove(playerNameList.Length - 3);

            if (useYuyukoProxy)
            {
                requestUrl = $"https://{YUYUKO_PROXY_URL}/wows/search/{yuyukoServerString}/?type=exact&search={playerNameList}";
            }
            else
            {
                requestUrl = $"https://api.{serverUrlString}/wows/account/list/?application_id={WG_PUBLIC_API_APPLICATION_ID}&type=exact&search={playerNameList}";
            }

            responseBodyAsText = await FetchOptional(requestUrl);

            JObject JObjectWgPublicApiPlayersIDList = JsonUtils.Parse(responseBodyAsText);
            if ((string?)JObjectWgPublicApiPlayersIDList["status"] != "ok" ||
                JObjectWgPublicApiPlayersIDList["data"] is not JArray accounts)
                return null;
            string playerIdList = "";
            LogUtils.WriteDebug($"dataExistPlayerCount={accounts.Count}");
            foreach (var account in accounts.OfType<JObject>())
            {
                Player? p = playerList.Find(a => string.Equals(a.Name, (string?)account["nickname"], StringComparison.OrdinalIgnoreCase));
                if (p != null && WoWsNumbers.AccountId((string?)account["account_id"]) is string id)
                {
                    p.ID = id;
                    playerIdList = playerIdList + id + "%2C";
                }
            }

            if (playerIdList == "")
            {
                return playerList;
            }

            playerIdList = playerIdList.Remove(playerIdList.Length - 3);


            if (useYuyukoProxy)
            {
                requestUrl = $"https://{YUYUKO_PROXY_URL}/wows/account/info/{yuyukoServerString}/?extra=statistics.pvp_solo%2Cstatistics.pvp_div2%2Cstatistics.pvp_div3&fields=hidden_profile%2Cstatistics.pvp.damage_dealt%2Cstatistics.pvp.wins%2Cstatistics.pvp.battles%2Cstatistics.pvp_solo.wins%2Cstatistics.pvp_solo.battles%2Cstatistics.pvp_div2.wins%2Cstatistics.pvp_div2.battles%2Cstatistics.pvp_div3.wins%2Cstatistics.pvp_div3.battles&account_id={playerIdList}";
            }
            else 
            {
                requestUrl = $"https://api.{serverUrlString}/wows/account/info/?application_id={WG_PUBLIC_API_APPLICATION_ID}&extra=statistics.pvp_solo%2Cstatistics.pvp_div2%2Cstatistics.pvp_div3&fields=hidden_profile%2Cstatistics.pvp.damage_dealt%2Cstatistics.pvp.wins%2Cstatistics.pvp.battles%2Cstatistics.pvp_solo.wins%2Cstatistics.pvp_solo.battles%2Cstatistics.pvp_div2.wins%2Cstatistics.pvp_div2.battles%2Cstatistics.pvp_div3.wins%2Cstatistics.pvp_div3.battles&account_id={playerIdList}";
            }

            responseBodyAsText = await FetchOptional(requestUrl);
            JObject JObjectWgPublicApiPlayersAccountDataList = JsonUtils.Parse(responseBodyAsText);
            if ((string?)JObjectWgPublicApiPlayersAccountDataList["status"] != "ok" ||
                JObjectWgPublicApiPlayersAccountDataList["data"] is not JObject)
                return null;

            if (useYuyukoProxy)
            {
                requestUrl = $"https://{YUYUKO_PROXY_URL}/wows/clans/accountinfo/{yuyukoServerString}/?extra=clan&fields=clan_id%2Cclan.tag&account_id={playerIdList}";
            }
            else
            {
                requestUrl = $"https://api.{serverUrlString}/wows/clans/accountinfo/?application_id={WG_PUBLIC_API_APPLICATION_ID}&extra=clan&fields=clan_id%2Cclan.tag&account_id={playerIdList}";
            }
            responseBodyAsText = await FetchOptional(requestUrl);
            JObject JObjectWgPublicApiPlayersClanDataList = JsonUtils.Parse(responseBodyAsText);

            List<Task<string>> taskListWgPublicApiGetPlayersShipsData = new();

            foreach (Player p in playerList)
            {
                if (!p.Name.StartsWith(":") && p.ID != "-1")
                {
                    if (useYuyukoProxy)
                    {
                        requestUrl = $"https://{YUYUKO_PROXY_URL}/wows/ships/stats/{yuyukoServerString}/?extra=pvp_solo%2Cpvp_div2%2Cpvp_div3&fields=pvp.wins%2Cpvp.battles%2Cpvp.damage_dealt%2Cpvp_solo.wins%2Cpvp_solo.battles%2Cpvp_solo.damage_dealt%2Cpvp_div2.wins%2Cpvp_div2.battles%2Cpvp_div2.damage_dealt%2Cpvp_div3.wins%2Cpvp_div3.battles%2Cpvp_div3.damage_dealt&account_id={p.ID}&ship_id={p.ShipID}";
                    }
                    else
                    {
                        requestUrl = $"https://api.{serverUrlString}/wows/ships/stats/?application_id={WG_PUBLIC_API_APPLICATION_ID}&extra=pvp_solo%2Cpvp_div2%2Cpvp_div3&fields=pvp.wins%2Cpvp.battles%2Cpvp.damage_dealt%2Cpvp_solo.wins%2Cpvp_solo.battles%2Cpvp_solo.damage_dealt%2Cpvp_div2.wins%2Cpvp_div2.battles%2Cpvp_div2.damage_dealt%2Cpvp_div3.wins%2Cpvp_div3.battles%2Cpvp_div3.damage_dealt&account_id={p.ID}&ship_id={p.ShipID}";
                    }
                    taskListWgPublicApiGetPlayersShipsData.Add(FetchOptional(requestUrl));
                }
            }

            await Task.WhenAll(taskListWgPublicApiGetPlayersShipsData);

            foreach (Player p in playerList)
            {
                if (!p.Name.StartsWith(":") && p.ID != "-1")
                {
                    JObject JObjectWgPublicApiPlayerShipsData = JsonUtils.Parse(taskListWgPublicApiGetPlayersShipsData[0].Result);
                    taskListWgPublicApiGetPlayersShipsData.RemoveAt(0);

                    var projected = NativeStatistics.ProjectWgOpening(JObjectWgPublicApiPlayersAccountDataList,
                        JObjectWgPublicApiPlayersClanDataList, JObjectWgPublicApiPlayerShipsData, p.ID, NativeStatistics.OpeningWeights.Current);
                    if (projected == null) return null;
                    ApplyWgOpening(p, projected);
                }
            }

            return playerList;
        }

        private static void ApplyWgOpening(Player player, NativeStatistics.WgOpening row)
        {
            player.IsHidden = row.Hidden;
            if (row.Clan is { } clan)
            {
                player.ClanTag = $"[{clan}]";
                player.ClanID = row.ClanId ?? player.ClanID;
            }
            var total = row.Account[0];
            (player.Battles, player.Wins, player.AccountWinrate, player.AccountAvgDamage) =
                (total.Battles, total.Wins, total.Rate, total.MeanDamage);
            var solo = row.Account[1];
            var duo = row.Account[2];
            var trio = row.Account[3];
            (player.Battles_Solo, player.Wins_Solo, player.AccountWinrate_Solo) = (solo.Battles, solo.Wins, solo.Rate);
            (player.Battles_Div2, player.Wins_Div2, player.AccountWinrate_Div2) = (duo.Battles, duo.Wins, duo.Rate);
            (player.Battles_Div3, player.Wins_Div3, player.AccountWinrate_Div3) = (trio.Battles, trio.Wins, trio.Rate);
            total = row.Ship[0];
            solo = row.Ship[1];
            duo = row.Ship[2];
            trio = row.Ship[3];
            (player.ShipBattles, player.ShipWins, player.ShipTotalDmg, player.ShipWinrate, player.ShipAvgDmgPerBattle) =
                (total.Battles, total.Wins, total.Damage, total.Rate, total.MeanDamage);
            (player.ShipBattles_Solo, player.ShipWins_Solo, player.ShipTotalDmg_Solo, player.ShipWinrate_Solo, player.ShipAvgDmgPerBattle_Solo) =
                (solo.Battles, solo.Wins, solo.Damage, solo.Rate, solo.MeanDamage);
            (player.ShipBattles_Div2, player.ShipWins_Div2, player.ShipTotalDmg_Div2, player.ShipWinrate_Div2, player.ShipAvgDmgPerBattle_Div2) =
                (duo.Battles, duo.Wins, duo.Damage, duo.Rate, duo.MeanDamage);
            (player.ShipBattles_Div3, player.ShipWins_Div3, player.ShipTotalDmg_Div3, player.ShipWinrate_Div3, player.ShipAvgDmgPerBattle_Div3) =
                (trio.Battles, trio.Wins, trio.Damage, trio.Rate, trio.MeanDamage);
            player.WeightedWinrate = row.Weighted;
        }

        private static readonly System.Net.Http.HttpClient ClanColorClient = new()
        {
            Timeout = TimeSpan.FromSeconds(3)
        };

        internal static async Task<Dictionary<string, double>> GetCurrentKarma(IEnumerable<Player> players, Server server)
        {
            if (server == Server.AUTO) return new Dictionary<string, double>();
            string endpoint = $"https://vortex.{ServerExt.GetFullUrlStringByServer(server)}/api/accounts/";
            using var slots = new System.Threading.SemaphoreSlim(5);
            var roster = players.GroupBy(player => player.Name).Select(group => group.First()).ToArray();

            async Task<JObject?> Fetch(string url)
            {
                try { return await NetworkUtils.GetJson(url); }
                catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or TaskCanceledException or Newtonsoft.Json.JsonException)
                {
                    return null;
                }
            }

            var results = await Task.WhenAll(roster.Select(async player =>
            {
                await slots.WaitAsync();
                try
                {
                    var search = await Fetch($"{endpoint}search/{Uri.EscapeDataString(player.Name)}");
                    var match = (search?["data"] as JArray)?.FirstOrDefault(entry =>
                        string.Equals((string?)entry["name"], player.Name, StringComparison.OrdinalIgnoreCase));
                    if (!long.TryParse((string?)match?["spa_id"], out long accountId) || accountId <= 0)
                        return -1d;

                    var account = await Fetch($"{endpoint}{accountId}/");
                    return (double?)account?.SelectToken($"data.{accountId}.statistics.basic.karma") ?? -1;
                }
                finally
                {
                    slots.Release();
                }
            }));
            return roster.Select((player, index) => (player.Name, Data: results[index]))
                .Where(result => result.Data >= 0)
                .ToDictionary(result => result.Name, result => result.Data);
        }

    }
}
