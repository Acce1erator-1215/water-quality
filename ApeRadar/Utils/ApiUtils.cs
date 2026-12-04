using System.Threading;
using ApeRadar.Models;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Web;

namespace ApeRadar.Utils
{
    static internal class ApiUtils
    {
        internal static double CalcWeightedWinrate(double accountWinrateSolo, double accountBattlesSolo, double accountWinrateDiv2, double accountBattlesDiv2, double accountWinrateDiv3, double accountBattlesDiv3, double shipWinrate, double shipBattles)
        {
            if (accountBattlesSolo < 0 || accountBattlesDiv2 < 0 || accountBattlesDiv3 < 0 ||
                accountWinrateSolo < 0 || accountWinrateDiv2 < 0 || accountWinrateDiv3 < 0 ||
                shipBattles < 0 || shipWinrate < 0 || Properties.Settings.Default.WeightedWinrateShipBattlesAtMaxWeight <= 0)
                return -1;
            double accountSoloWeight = accountBattlesSolo * Properties.Settings.Default.WeightedWinrateAccountSoloWeightMultiplier;
            double accountDiv2Weight = accountBattlesDiv2 * Properties.Settings.Default.WeightedWinrateAccountDiv2WeightMultiplier;
            double accountDiv3Weight = accountBattlesDiv3 * Properties.Settings.Default.WeightedWinrateAccountDiv3WeightMultiplier;
            if (accountSoloWeight + accountDiv2Weight + accountDiv3Weight <= 0) return -1;
            double accountWeightedWinrate = (accountWinrateSolo * accountSoloWeight + accountWinrateDiv2 * accountDiv2Weight + accountWinrateDiv3 * accountDiv3Weight) / (accountSoloWeight + accountDiv2Weight + accountDiv3Weight);
            double shipWeight = ((shipBattles >= Properties.Settings.Default.WeightedWinrateShipBattlesAtMaxWeight) ? Properties.Settings.Default.WeightedWinrateShipMaxWeight : Properties.Settings.Default.WeightedWinrateShipMaxWeight * shipBattles / Properties.Settings.Default.WeightedWinrateShipBattlesAtMaxWeight) / 100;
            return accountWeightedWinrate * (1 - shipWeight) + shipWinrate * shipWeight;
        }

        public async static Task<List<Player>> WgPublicApiGetPlayersStatistics(int playerCount, int relationFilter, JObject JObjectPlayers, Server server, bool useYuyukoProxy, CancellationToken token)
        {
            string? WG_PUBLIC_API_APPLICATION_ID = Environment.GetEnvironmentVariable("WATER_QUALITY_WG_APP_ID");
            async Task<string> FetchOptional(string url)
            {
                try { return (await NetworkUtils.GetJson(url, token)).ToString(); }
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
            List<Player> playerList = new();

            for (int i = 0; i < playerCount; i++)
            {
                if (JObjectPlayers["vehicles"]![i]!["id"]?.Value<int?>() is null or > 30) //exclude bots in operation and convoy mode
                {
                    int relation = JObjectPlayers["vehicles"]![i]!["relation"]!.Value<int>();
                    if (relationFilter == 0 || relationFilter == 1 && relation <= 1 || relationFilter == 2 && relation > 1)
                    {
                        playerList.Add(new Player(JObjectPlayers["vehicles"]![i]!["name"]!.Value<string>()!, server, JObjectPlayers["vehicles"]![i]!["relation"]!.Value<string>()!, JObjectPlayers["vehicles"]![i]!["shipId"]!.Value<string>()!));
                    }
                }
            }

            string playerNameList = "";
            string requestUrl;
            string responseBodyAsText;

            foreach (Player p in playerList)
            {
                if (!p.Name.StartsWith(":"))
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

            responseBodyAsText = await NetworkUtils.HttpGet(requestUrl, token);

            JObject JObjectWgPublicApiPlayersIDList = JsonUtils.Parse(responseBodyAsText);
            if (JObjectWgPublicApiPlayersIDList["status"]!.Value<string>() != "ok")
            {
                return new List<Player>();
            }
            int dataExistPlayerCount = Convert.ToInt32(JObjectWgPublicApiPlayersIDList["meta"]!["count"]!);
            string playerIdList = "";
            LogUtils.WriteDebug($"dataExistPlayerCount={dataExistPlayerCount}");
            for (int i = 0; i < dataExistPlayerCount; i++)
            {
                Player? p = playerList.Find(a => a.Name == JObjectWgPublicApiPlayersIDList["data"]![i]!["nickname"]!.Value<string>()!);
                if (p != null)
                {
                    p.ID = JObjectWgPublicApiPlayersIDList["data"]![i]!["account_id"]!.Value<string>()!;
                    playerIdList = playerIdList + JObjectWgPublicApiPlayersIDList["data"]![i]!["account_id"]!.Value<string>() + "%2C";
                }
            }

            if (playerIdList == "")
            {
                return new List<Player>();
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

            responseBodyAsText = await NetworkUtils.HttpGet(requestUrl, token);
            JObject JObjectWgPublicApiPlayersAccountDataList = JsonUtils.Parse(responseBodyAsText);

            if (useYuyukoProxy)
            {
                requestUrl = $"https://{YUYUKO_PROXY_URL}/wows/clans/accountinfo/{yuyukoServerString}/?extra=clan&fields=clan_id%2Cclan.tag&account_id={playerIdList}";
            }
            else
            {
                requestUrl = $"https://api.{serverUrlString}/wows/clans/accountinfo/?application_id={WG_PUBLIC_API_APPLICATION_ID}&extra=clan&fields=clan_id%2Cclan.tag&account_id={playerIdList}";
            }
            responseBodyAsText = await NetworkUtils.HttpGet(requestUrl, token);
            JObject JObjectWgPublicApiPlayersClanDataList = JsonUtils.Parse(responseBodyAsText);

            foreach (Player p in playerList)
            {

                if (!p.Name.StartsWith(":") && p.ID != "-1")
                {
                    if (JObjectWgPublicApiPlayersAccountDataList["data"]![p.ID]!.HasValues && JObjectWgPublicApiPlayersAccountDataList["data"]![p.ID]!["hidden_profile"]!.Value<string>() != "true" && JObjectWgPublicApiPlayersAccountDataList["data"]![p.ID]!["statistics"]!.HasValues)
                    {
                        if (JObjectWgPublicApiPlayersAccountDataList["data"]![p.ID]!["statistics"]!["pvp"]!.HasValues)
                        {
                            p.Wins = JObjectWgPublicApiPlayersAccountDataList["data"]![p.ID]!["statistics"]!["pvp"]!["wins"]!.Value<double>();
                            p.Battles = JObjectWgPublicApiPlayersAccountDataList["data"]![p.ID]!["statistics"]!["pvp"]!["battles"]!.Value<double>();
                            double? damage = (double?)JObjectWgPublicApiPlayersAccountDataList["data"]![p.ID]!["statistics"]!["pvp"]!["damage_dealt"];
                            if (p.Battles > 0 && damage.HasValue) p.AccountAvgDamage = damage.Value / p.Battles;
                            if (p.Battles == 0)
                            {
                                p.AccountWinrate = 0;
                            }
                            else
                            {
                                p.AccountWinrate = p.Wins / p.Battles;
                            }
                        }
                        else
                        {
                            p.Wins = 0;
                            p.Battles = 0;
                            p.AccountWinrate = 0;
                        }

                        if (JObjectWgPublicApiPlayersAccountDataList["data"]![p.ID]!["statistics"]!["pvp_solo"]!.HasValues)
                        {
                            p.Wins_Solo = JObjectWgPublicApiPlayersAccountDataList["data"]![p.ID]!["statistics"]!["pvp_solo"]!["wins"]!.Value<double>();
                            p.Battles_Solo = JObjectWgPublicApiPlayersAccountDataList["data"]![p.ID]!["statistics"]!["pvp_solo"]!["battles"]!.Value<double>();

                            if (p.Battles_Solo == 0)
                            {
                                p.AccountWinrate_Solo = 0;
                            }
                            else
                            {
                                p.AccountWinrate_Solo = p.Wins_Solo / p.Battles_Solo;
                            }
                        }
                        else
                        {
                            p.Wins_Solo = 0;
                            p.Battles_Solo = 0;
                            p.AccountWinrate_Solo = 0;
                        }


                        if (JObjectWgPublicApiPlayersAccountDataList["data"]![p.ID]!["statistics"]!["pvp_div2"]!.HasValues)
                        {
                            p.Wins_Div2 = JObjectWgPublicApiPlayersAccountDataList["data"]![p.ID]!["statistics"]!["pvp_div2"]!["wins"]!.Value<double>();
                            p.Battles_Div2 = JObjectWgPublicApiPlayersAccountDataList["data"]![p.ID]!["statistics"]!["pvp_div2"]!["battles"]!.Value<double>();

                            if (p.Battles_Div2 == 0)
                            {
                                p.AccountWinrate_Div2 = 0;
                            }
                            else
                            {
                                p.AccountWinrate_Div2 = p.Wins_Div2 / p.Battles_Div2;
                            }
                        }
                        else
                        {
                            p.Wins_Div2 = 0;
                            p.Battles_Div2 = 0;
                            p.AccountWinrate_Div2 = 0;
                        }

                        if (JObjectWgPublicApiPlayersAccountDataList["data"]![p.ID]!["statistics"]!["pvp_div3"]!.HasValues)
                        {
                            p.Wins_Div3 = JObjectWgPublicApiPlayersAccountDataList["data"]![p.ID]!["statistics"]!["pvp_div3"]!["wins"]!.Value<double>();
                            p.Battles_Div3 = JObjectWgPublicApiPlayersAccountDataList["data"]![p.ID]!["statistics"]!["pvp_div3"]!["battles"]!.Value<double>();

                            if (p.Battles_Div3 == 0)
                            {
                                p.AccountWinrate_Div3 = 0;
                            }
                            else
                            {
                                p.AccountWinrate_Div3 = p.Wins_Div3 / p.Battles_Div3;
                            }

                        }
                        else
                        {
                            p.Wins_Div3 = 0;
                            p.Battles_Div3 = 0;
                            p.AccountWinrate_Div3 = 0;
                        }
                    }
                    else
                    {
                        p.IsHidden = true;
                    }

                    if (JObjectWgPublicApiPlayersClanDataList["data"]![p.ID]!.HasValues && JObjectWgPublicApiPlayersClanDataList["data"]![p.ID]!["clan"]!.HasValues)
                    {
                        p.ClanID = JObjectWgPublicApiPlayersClanDataList["data"]![p.ID]!["clan_id"]!.Value<string>()!;
                        p.ClanTag = $"[{JObjectWgPublicApiPlayersClanDataList["data"]![p.ID]!["clan"]!["tag"]!.Value<string>()}]";
                    }
                }
            }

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

                    if (JObjectWgPublicApiPlayerShipsData["status"]!.Value<string>() == "ok" && JObjectWgPublicApiPlayerShipsData["meta"]!["count"]!.Value<string>() == "1" && JObjectWgPublicApiPlayerShipsData["data"]![p.ID]!.HasValues)
                    {
                        p.ShipWins = JObjectWgPublicApiPlayerShipsData!["data"]![p.ID]![0]!["pvp"]!["wins"]!.Value<double>();
                        p.ShipBattles = JObjectWgPublicApiPlayerShipsData["data"]![p.ID]![0]!["pvp"]!["battles"]!.Value<double>();
                        p.ShipTotalDmg = JObjectWgPublicApiPlayerShipsData["data"]![p.ID]![0]!["pvp"]!["damage_dealt"]!.Value<double>();
                        if (p.ShipBattles == 0)
                        {
                            p.ShipWinrate = 0;
                            p.ShipAvgDmgPerBattle = 0;
                            p.WeightedWinrate = CalcWeightedWinrate(p.AccountWinrate_Solo, p.Battles_Solo, p.AccountWinrate_Div2, p.Battles_Div2, p.AccountWinrate_Div3, p.Battles_Div3, p.ShipWinrate, p.ShipBattles);
                        }
                        else
                        {
                            p.ShipWinrate = p.ShipWins / p.ShipBattles;
                            p.ShipAvgDmgPerBattle = p.ShipTotalDmg / p.ShipBattles;
                            p.WeightedWinrate = CalcWeightedWinrate(p.AccountWinrate_Solo, p.Battles_Solo, p.AccountWinrate_Div2, p.Battles_Div2, p.AccountWinrate_Div3, p.Battles_Div3, p.ShipWinrate, p.ShipBattles);
                        }

                        p.ShipWins_Solo = JObjectWgPublicApiPlayerShipsData["data"]![p.ID]![0]!["pvp_solo"]!["wins"]!.Value<double>();
                        p.ShipBattles_Solo = JObjectWgPublicApiPlayerShipsData["data"]![p.ID]![0]!["pvp_solo"]!["battles"]!.Value<double>();
                        p.ShipTotalDmg_Solo = JObjectWgPublicApiPlayerShipsData["data"]![p.ID]![0]!["pvp_solo"]!["damage_dealt"]!.Value<double>();
                        if (p.ShipBattles_Solo == 0)
                        {
                            p.ShipWinrate_Solo = 0;
                            p.ShipAvgDmgPerBattle_Solo = 0;
                        }
                        else
                        {
                            p.ShipWinrate_Solo = p.ShipWins_Solo / p.ShipBattles_Solo;
                            p.ShipAvgDmgPerBattle_Solo = p.ShipTotalDmg_Solo / p.ShipBattles_Solo;
                        }

                        p.ShipWins_Div2 = JObjectWgPublicApiPlayerShipsData["data"]![p.ID]![0]!["pvp_div2"]!["wins"]!.Value<double>();
                        p.ShipBattles_Div2 = JObjectWgPublicApiPlayerShipsData["data"]![p.ID]![0]!["pvp_div2"]!["battles"]!.Value<double>();
                        p.ShipTotalDmg_Div2 = JObjectWgPublicApiPlayerShipsData["data"]![p.ID]![0]!["pvp_div2"]!["damage_dealt"]!.Value<double>();
                        if (p.ShipBattles_Div2 == 0)
                        {
                            p.ShipWinrate_Div2 = 0;
                            p.ShipAvgDmgPerBattle_Div2 = 0;
                        }
                        else
                        {
                            p.ShipWinrate_Div2 = p.ShipWins_Div2 / p.ShipBattles_Div2;
                            p.ShipAvgDmgPerBattle_Div2 = p.ShipTotalDmg_Div2 / p.ShipBattles_Div2;
                        }

                        p.ShipWins_Div3 = JObjectWgPublicApiPlayerShipsData["data"]![p.ID]![0]!["pvp_div3"]!["wins"]!.Value<double>();
                        p.ShipBattles_Div3 = JObjectWgPublicApiPlayerShipsData["data"]![p.ID]![0]!["pvp_div3"]!["battles"]!.Value<double>();
                        p.ShipTotalDmg_Div3 = JObjectWgPublicApiPlayerShipsData["data"]![p.ID]![0]!["pvp_div3"]!["damage_dealt"]!.Value<double>();
                        if (p.ShipBattles_Div3 == 0)
                        {
                            p.ShipWinrate_Div3 = 0;
                            p.ShipAvgDmgPerBattle_Div3 = 0;
                        }
                        else
                        {
                            p.ShipWinrate_Div3 = p.ShipWins_Div3 / p.ShipBattles_Div3;
                            p.ShipAvgDmgPerBattle_Div3 = p.ShipTotalDmg_Div3 / p.ShipBattles_Div3;
                        }
                    }
                    else
                    {
                        if (!p.IsHidden && (string?)JObjectWgPublicApiPlayerShipsData["status"] == "ok")
                        {
                            p.ShipWins = 0;
                            p.ShipBattles = 0;
                            p.ShipTotalDmg = 0;
                            p.ShipAvgDmgPerBattle = 0;
                            p.ShipWinrate = 0;
                            p.WeightedWinrate = p.AccountWinrate;
                        }
                    }
                }
            }

            return playerList;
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
