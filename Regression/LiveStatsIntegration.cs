using System;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using WaterQuality.Models;
using WaterQuality.Utils;

internal static partial class Program
{
    private static async Task<bool> VerifyWgDirect()
    {
        string? key = Environment.GetEnvironmentVariable("WATER_QUALITY_WG_APP_ID");
        if (string.IsNullOrWhiteSpace(key))
        {
            Console.WriteLine("WG Public API verification requires a configured WATER_QUALITY_WG_APP_ID.");
            return false;
        }

        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(50));
        using var managed = new HttpClient { Timeout = TimeSpan.FromSeconds(12), MaxResponseContentBufferSize = 8_000_000 };
        Environment.SetEnvironmentVariable("WATER_QUALITY_NATIVE_HTTP", null);
        var regions = new[] { Server.ASIA, Server.EU, Server.NA };
        var checks = await Task.WhenAll(regions.Select(async region =>
        {
            try
            {
                string root = $"https://api.{ServerExt.GetFullUrlStringByServer(region)}/wows/";
                string query = $"application_id={Uri.EscapeDataString(key)}";
                async Task<JToken?> Data(string endpoint, string suffix)
                {
                    var url = root + endpoint + "/?" + query + suffix;
                    using var csharp = await managed.GetAsync(url, deadline.Token).ConfigureAwait(false);
                    bool enabled = NativeStatsHttp.IsVerifiedRoute(new Uri(url), null, false);
                    using var native = enabled
                        ? await NativeStatsHttp.Get(url, false, false, deadline.Token).ConfigureAwait(false)
                        : null;
                    if (!enabled)
                    {
                        // Verify the original production fallback without issuing a duplicate request.
                        if (!csharp.IsSuccessStatusCode) return null;
                        var fallback = JObject.Parse(await csharp.Content.ReadAsStringAsync(deadline.Token).ConfigureAwait(false));
                        return fallback.Value<string>("status") == "ok" ? fallback["data"] : null;
                    }
                    if (native == null || csharp.StatusCode != native.StatusCode || !csharp.IsSuccessStatusCode) return null;
                    var left = JObject.Parse(await csharp.Content.ReadAsStringAsync(deadline.Token).ConfigureAwait(false));
                    var right = JObject.Parse(await native.Content.ReadAsStringAsync(deadline.Token).ConfigureAwait(false));
                    return left.Value<string>("status") == "ok" && right.Value<string>("status") == "ok" &&
                        JToken.DeepEquals(left["data"], right["data"]) ? right["data"] : null;
                }
                var list = await Data("account/list", "&search=test&type=startswith&limit=5").ConfigureAwait(false);
                if (list is not JArray accounts) return (region, false);
                string? id = accounts.OfType<JObject>().Select(row => WoWsNumbers.AccountId(row["account_id"]?.ToString()))
                    .FirstOrDefault(value => value != null);
                if (id == null) return (region, false);
                string filter = "&account_id=" + Uri.EscapeDataString(id);
                var tests = await Task.WhenAll(
                    Data("account/info", filter + "&fields=account_id,hidden_profile,statistics.pvp.battles"),
                    Data("clans/accountinfo", filter + "&fields=clan_id"),
                    Data("ships/stats", filter + "&fields=ship_id,pvp.battles")).ConfigureAwait(false);
                return (region, tests.All(result => result is JObject));
            }
            catch (Exception error) when (error is HttpRequestException or OperationCanceledException or Newtonsoft.Json.JsonException)
            {
                // Do not log exceptions or URLs containing the application ID.
                return (region, false);
            }
        })).ConfigureAwait(false);
        foreach (var (region, success) in checks)
            Console.WriteLine($"WG {region}: account search, account, clan and ship via {(region == Server.NA ? "C# fallback" : "Rust / C# comparison")} passed={success}");
        return checks.All(check => check.Item2);
    }

    private static async Task VerifyLegacyStats(bool live)
    {
        var roster = JObject.Parse("""
            {"vehicles":[{"id":31,"name":"WQProbe91","relation":1,"shipId":1}]}
            """);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        int requests = 0;
        var unavailable = await ApiUtils.WgPublicApiGetPlayersStatistics(1, 0, roster, Server.ASIA, true, timeout.Token,
            (_,_) =>
            {
                requests++;
                return Task.FromResult(JObject.Parse("""{"code":5000,"message":"No endpoint","data":null}"""));
            });
        Check(requests == 1 && unavailable == null, "Removed legacy route hands ownership to the Vortex roster");
        var empty = await ApiUtils.WgPublicApiGetPlayersStatistics(1, 0, roster, Server.ASIA, true, timeout.Token,
            (_,_) => Task.FromResult(JObject.Parse("""{"status":"ok","data":[]}""")));
        Check(empty is { Count:1 }, "An available search is allowed to contain no matching public players");
        var noAccountStats = await ApiUtils.WgPublicApiGetPlayersStatistics(1, 0, roster, Server.ASIA, true, timeout.Token,
            (url,_) => Task.FromResult(url.Contains("/search/",StringComparison.Ordinal)
                ? JObject.Parse("""{"status":"ok","data":[{"nickname":"WQProbe91","account_id":1}]}""")
                : JObject.Parse("""{"status":"error","data":null}""")));
        Check(noAccountStats == null, "Unavailable account details also hand ownership to the Vortex roster");
        if (!live) return;

        NetworkUtils.InitializeHttpClient();
        var candidates = await NetworkUtils.GetJson("https://vortex.worldofwarships.asia/api/accounts/search/test", timeout.Token);
        var sample = (candidates["data"] as JArray)?.OfType<JObject>()
            .FirstOrDefault(row => row["hidden"]?.Value<bool>() == false &&
                WoWsNumbers.AccountId((string?)row["spa_id"]) != null && WoWsNumbers.IsPlayer((string?)row["name"] ?? ""));
        Check(sample != null, "A public ASIA sample is available for the legacy continuation test");
        ((JArray)roster["vehicles"]!)[0]!["name"] = sample!["name"]!.DeepClone();
        var actual = await ApiUtils.WgPublicApiGetPlayersStatistics(1, 0, roster, Server.ASIA, true, timeout.Token);
        if (actual == null)
        {
            // Exercise the actual follow-on endpoint using an already-public sample.
            var fallback = await new ReplayStatsClient().QueryRoster((JArray)roster["vehicles"]!, Server.ASIA, null,
                includeShipStats:false, timeout.Token);
            Check(fallback.Players is [{ } player] && player.ID == WoWsNumbers.AccountId((string?)sample["spa_id"]) &&
                player.HasAccountStatistics, "The normal Vortex continuation recovered the public player's statistics");
            Console.WriteLine("Legacy Yuyuko route is unavailable; Vortex resolved the public roster and account statistics.");
        }
        else Console.WriteLine("The live optional provider returned a valid search result.");
    }

    private static async Task<bool> VerifyLiveStats()
    {
        Environment.SetEnvironmentVariable("WATER_QUALITY_NATIVE_HTTP", null);
        using var managed = new HttpClient {Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = 8_000_000};
        managed.DefaultRequestHeaders.TryAddWithoutValidation("X-Requested-With", "XMLHttpRequest");
        managed.DefaultRequestHeaders.UserAgent.ParseAdd("WaterQuality/" + ApplicationUpdate.Current);
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));

        async Task<JObject?> Json(string url, string label, bool fleet = false)
        {
            // Never log player names, account IDs or the full request URL.
            try
            {
                using var first = await managed.GetAsync(url, timeout.Token);
                using var second = await NativeStatsHttp.Get(url, fleet, true, timeout.Token);
                if (first.StatusCode == System.Net.HttpStatusCode.NotFound && second?.StatusCode == first.StatusCode)
                {
                    Console.WriteLine($"{label}: both preserve 404");
                    return new JObject { ["status"] = "not_found" };
                }
                if (second == null || first.StatusCode != second.StatusCode || !first.IsSuccessStatusCode)
                {
                    Console.WriteLine($"{label}: C#={(int)first.StatusCode}, Rust={second?.StatusCode}");
                    return null;
                }
                var left = JObject.Parse(await first.Content.ReadAsStringAsync(timeout.Token));
                var right = JObject.Parse(await second.Content.ReadAsStringAsync(timeout.Token));
                var payloadLeft = left["data"] ?? left["items"] ?? left["clans"] ?? left;
                var payloadRight = right["data"] ?? right["items"] ?? right["clans"] ?? right;
                bool same = left["status"]?.ToString() == right["status"]?.ToString() &&
                    (label.EndsWith("clan battles", StringComparison.Ordinal)
                        ? SameClanActivity(left,right) : JToken.DeepEquals(payloadLeft,payloadRight));
                if (!same)
                {
                    Console.WriteLine($"{label}: provider responses differ; not promoted by this test");
                    return null;
                }
                Console.WriteLine($"{label}: equivalent public result (HTTP {(int)first.StatusCode})");
                return right;
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or Newtonsoft.Json.JsonException)
            {
                Console.WriteLine($"{label}: {ex.GetType().Name}");
                return null;
            }
        }

        async Task<(Server Region, string? Id, int Passed)> Region(Server region)
        {
            string host = ServerExt.GetFullUrlStringByServer(region);
            string root = $"https://vortex.{host}/api/accounts/";
            var search = await Json(root + "search/test", $"{region} search");
            var users = (search?["data"] as JArray)?.OfType<JObject>().Where(item =>
                item["hidden"]?.Value<bool>() == false && Numeric(item["spa_id"]))
                .OrderByDescending(item => item["statistics"]?["pvp"]?["battles_count"]?.Value<long?>() ?? 0).ToArray();
            string? id = users?.FirstOrDefault()?["spa_id"]?.ToString();
            JObject? clanIndex = await Json($"https://clans.{host}/api/search/clans/?search=&limit=2&battle_type=pvp&offset=0",
                $"{region} clan list");
            string? clanId = (clanIndex?["clans"] as JArray)?.FirstOrDefault(item => Numeric(item["id"]))?["id"]?.ToString();
            if (clanId != null)
            {
                var members = await Json($"https://clans.{host}/api/members/{clanId}/?battle_type=cvc", $"{region} clan battles");
                var member = (members?["items"] as JArray)?.OfType<JObject>()
                    .Where(item => Numeric(item["id"]) && item["is_hidden_statistics"]?.Value<bool?>() == false)
                    .OrderByDescending(item => item["battles_count"]?.Value<long?>() ?? 0).FirstOrDefault();
                if (member != null) id = member["id"]!.ToString();
            }
            if (id == null)
            {
                Console.WriteLine($"{region}: no public sample available for account and fleet");
                return (region,null,0);
            }
            var request = await Task.WhenAll(Json(root + id + "/", $"{region} account"),
                Json(root + id + "/clans/", $"{region} clan identity"), Json(root + id + "/ships/pvp/", $"{region} fleet", fleet: true));
            if (request[2]?["status"]?.ToString() == "ok")
            {
                string raw = request[2]!.ToString(Newtonsoft.Json.Formatting.None);
                var native = NativeFleet.Parse(raw,id);
                Check(native != null && native.SequenceEqual(NativeStatistics.DecodeCareerFleet(raw,id)!),
                    "Live fleet must use Rust without losing any per-ship record");
            }
            var ships = request[2]?["data"]?[id]?["statistics"] as JObject;
            var ship = ships?.Properties().FirstOrDefault(entry => uint.TryParse(entry.Name, out _))?.Name;
            var single = ship == null ? null : await Json(root + id + "/ships/" + ship + "/pvp/", $"{region} single ship");
            return (region,id,request.Count(res=>res != null) + (single == null ? 0 : 1));
        }

        static bool Numeric(JToken? value) => WoWsNumbers.AccountId(value?.ToString()) != null;

        static bool SameClanActivity(JObject original, JObject migrated)
        {
            int? latest = (original["items"] as JArray)?.OfType<JObject>()
                .Select(row => row["season_id"]?.Value<int?>() ?? 0).DefaultIfEmpty().Max();
            if (latest is not > 0) return JToken.DeepEquals(original["items"],migrated["items"]);
            var participants = new System.Collections.Generic.HashSet<string>();
            var observed = new System.Collections.Generic.HashSet<string>();
            bool valid = ClanBattles.CollectManaged(original, latest.Value, participants, observed);
            var native = NativeClanSeason.Read(migrated,latest.Value);
            return native != null && valid == (native.Observed.Length > 0) &&
                participants.SetEquals(native.Participants.Select(NativeClanSeason.Season.Id)) &&
                observed.SetEquals(native.Observed.Select(NativeClanSeason.Season.Id));
        }

        var results = await Task.WhenAll(new[] {Server.ASIA,Server.EU,Server.NA,Server.CN,Server.RU}.Select(Region));
        bool recent = false;
        foreach (var sample in results.Where(row => row.Id != null).OrderByDescending(row => row.Region == Server.EU))
        {
            try
            {
                var url = $"https://api.battleintel.net/GlobalReports/Player/{sample.Id}?mode=pvp_solo&period=day";
                using var first = await managed.GetAsync(url,timeout.Token);
                using var second = await NativeStatsHttp.Request(url,NativeStatsHttp.Service.OnlineRecent,
                    managed.DefaultRequestHeaders.UserAgent.ToString(),timeout.Token);
                if (first.IsSuccessStatusCode && second?.StatusCode == first.StatusCode)
                {
                    string reference = await first.Content.ReadAsStringAsync(timeout.Token);
                    string projected = await second.Content.ReadAsStringAsync(timeout.Token);
                    var today = DateOnly.FromDateTime(DateTime.Today);
                    var expected = OnlineRecent.Parse(reference,today,weekly:false);
                    var actual = OnlineRecent.Parse(projected,today,weekly:false);
                    recent = expected.Length > 0 && expected.SequenceEqual(actual) &&
                        OnlineRecent.ParseShips(reference).SequenceEqual(OnlineRecent.ParseShips(projected));
                }
                Console.WriteLine($"Online recent {sample.Region}: C#={(int)first.StatusCode}, Rust={second?.StatusCode}; same parsed history={recent}");
                if (recent) break;
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
            { Console.WriteLine($"Online recent: {ex.GetType().Name}"); }
        }
        // A real POST may enqueue a public account in production. Verify only the
        // public health route here; both POST modes are exercised in the TCP fixture.
        try
        {
            using var coverage = await managed.GetAsync("https://water-quality-recent.water-quality-usage.workers.dev/v1/coverage",timeout.Token);
            Console.WriteLine($"Shared history host (coverage GET): {(int)coverage.StatusCode}");
            // The malformed route cannot enroll an account, but exercises the real TLS POST.
            const string rejectedRoute = "https://water-quality-recent.water-quality-usage.workers.dev/v1/";
            Environment.SetEnvironmentVariable("WATER_QUALITY_NATIVE_HTTP", "1");
            try
            {
                using var rejected = await NativeStatsHttp.Request(rejectedRoute, NativeStatsHttp.Service.SharedHistory, "", timeout.Token);
                Check(rejected?.StatusCode == System.Net.HttpStatusCode.BadRequest, "Live shared-history POST reaches the host without enrolling an account");
                Console.WriteLine("Shared history host (non-enrolling POST): expected HTTP 400");
            }
            finally { Environment.SetEnvironmentVariable("WATER_QUALITY_NATIVE_HTTP", null); }
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
        { Console.WriteLine($"Shared history host: {ex.GetType().Name}"); }
        Console.WriteLine($"Matched account/clan identity/fleet/ship: {string.Join(", ",results.Select(row=>$"{row.Region} {row.Passed}/4"))}");
        return results.All(row=>row.Passed==4) && recent;
    }
}
