using System;
using System.IO;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Newtonsoft.Json.Linq;
using WaterQuality.Models;
using WaterQuality.Utils;
using Mode = WaterQuality.Utils.ReplayStatsClient.AccountMode;
using Ship = WaterQuality.Utils.ReplayStatsClient.ShipMode;
using Account = WaterQuality.Utils.ReplayStatsClient.AccountTotals;

internal static partial class Program
{
    private static async Task VerifyPlayerStatistics(bool live)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        ShipInfoUtils.ReadShipInfoFile(Path.Combine(AppContext.BaseDirectory, "Resources", "Json", "ships.json"));
        using var check = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        void Record<T>(T? native, string category) where T : class
        {
            var actual = JsonSerializer.SerializeToUtf8Bytes(native);
            Check(native != null, category);
            check.AppendData(actual);
            check.AppendData("\n"u8);
        }
        const string shipId = "4276041424";
        const string id = "123";
        JObject reference = JObject.Parse("""{"4276041424":{"average_damage_dealt":42000,"average_frags":1.4,"win_rate":49}}""");
        const int count = 144;
        for (int i = 0; i < count; i++)
        {
            Mode total = new("pvp", 90+i, 48+i/4, 4_060_000, i % 3 == 0 ? null : 89, null, 64);
            Mode solo = total with { Mode = "pvp_solo", Battles = i % 7, Wins = 0, Frags = i % 4, Xp = 2400 };
            Mode duo = solo with { Mode = "pvp_div2", Battles = i % 5, Xp = null };
            Ship first = new(shipId, total with { Xp = 84000 });
            Ship second = new(i % 3 == 0 ? "999" : "4179539152", total with { Battles = i % 3, Wins = 0, Xp = 1300, Planes = null });
            Ship[] fleet = i % 9 == 0 ? [] : [first, new(shipId, solo), second, new(shipId, duo), first with { Stats = total }];
            Mode[] modes = [total, solo, duo];
            var normalized = NativeStatistics.ProjectCareerFleet(modes, fleet);
            Record(normalized, $"Career fleet parity {i}");
            var account = new Account(id, false, normalized!.Modes, normalized.Indexes.Select(index => fleet[index]).ToArray(), null, null, null);
            var expected = i % 11 == 0 ? null : reference;
            Record(NativeStatistics.ProjectCareer(account, expected), $"Career report parity {i}");

            var vehicles = new JArray(new JObject { ["name"] = i % 2 == 0 ? "艦長" : "Captain", ["shipId"] = shipId,
                ["id"] = i % 5 == 0 ? 30 : 31, ["relation"] = i % 3 }, new JObject { ["name"] = ":bot", ["id"] = 100 },
                new JObject { ["name"] = "\u3000", ["shipId"] = shipId }, 0);
            Record(NativeStatistics.ProjectOpeningRoster(vehicles), $"Opening roster plan parity {i}");

            JObject Counters(long battles, long wins) => new() { ["battles_count"] = battles, ["wins"] = wins,
                ["damage_dealt"] = 43000 * battles, ["original_exp"] = 1200 * battles };
            var stats = new JObject { ["pvp"] = i % 10 == 0 ? new JObject() : Counters(10, i % 5),
                ["pvp_solo"] = Counters(6, i % 5), ["pvp_div2"] = Counters(2, 1), ["pvp_div3"] = Counters(2, 2),
                ["basic"] = new JObject { ["karma"] = i } };
            if (i % 17 == 0) stats["pvp_solo"]!["wins"] = null;
            var rosterAccount = new JObject { [id] = new JObject { ["hidden_profile"] = i % 13 == 0, ["statistics"] = stats } };
            JToken? ship = i % 7 == 0 ? null : new JObject { [id] = new JObject { ["statistics"] = new JObject
                { [shipId] = new JObject { ["pvp"] = Counters(i % 12, i % 6) } } } };
            JToken color = (i % 3) switch { 0 => "#72aBcD", 1 => new JArray(17, 18, 19), _ => new JValue(0x44BBEE) };
            var clan = new JObject { ["clan"] = new JObject { ["id"] = 84, ["tag"] = "Probe", ["color"] = color } };
            var weights = new NativeStatistics.OpeningWeights(i % 3, i % 7, i % 5, i % 100, i % 21);
            bool include = i % 3 != 0;
            Record(NativeStatistics.ProjectOpeningStats(rosterAccount, clan, ship, id, shipId, include, weights), $"Vortex roster parity {i}");
        }
        string fixtureHash = Convert.ToHexString(check.GetHashAndReset());
        Check(fixtureHash == "6FFDB8C50AA49DF67DE9035D91581F94E64FD9CBA54935EEC264C3FF7C707468",
            "Career and Vortex projections match the verified C# results");
        Console.WriteLine($"Career and Vortex parity: {count * 4} cases.");

        var wgRoster = JObject.Parse("""{"vehicles":[{"id":31,"name":"WQProbe","relation":1,"shipId":4276041424}]}""");
        using var wgHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        for (int i = 0; i < 24; i++)
        {
            JObject WgCounters(long battles) => new() { ["battles"] = battles, ["wins"] = battles / 2, ["damage_dealt"] = 32000*battles };
            JObject Modes(int size) => new() { ["pvp"] = WgCounters(size), ["pvp_solo"] = WgCounters(size / 2),
                ["pvp_div2"] = WgCounters(size / 4), ["pvp_div3"] = WgCounters(size / 4) };
            JObject Request(string url)
            {
                if (url.Contains("/search/", StringComparison.Ordinal))
                    return JObject.Parse("""{"status":"ok","data":[{"nickname":"WQProbe","account_id":123}]}""");
                if (url.Contains("/clans/", StringComparison.Ordinal))
                    return JObject.Parse("""{"status":"ok","data":{"123":{"clan_id":84,"clan":{"tag":"Probe"}}}}""");
                if (url.Contains("/ships/", StringComparison.Ordinal))
                    return new JObject { ["status"] = i % 7 == 0 ? "error" : "ok", ["data"] = new JObject
                        { [id] = i % 3 == 0 ? new JArray() : new JArray(Modes(i)) } };
                return new JObject { ["status"] = "ok", ["data"] = new JObject { [id] = new JObject
                    { ["hidden_profile"] = i % 8 == 0, ["statistics"] = Modes(i+8) } } };
            }
            var native = await ApiUtils.WgPublicApiGetPlayersStatistics(1, 0, wgRoster, Server.ASIA, true, deadline.Token,
                (url, _) => Task.FromResult(Request(url)));
            Check(native is { Count: 1 }, $"WG fixture {i}");
            wgHash.AppendData(JsonSerializer.SerializeToUtf8Bytes(native![0].ToString()));
        }
        Check(Convert.ToHexString(wgHash.GetHashAndReset()) == "F9D274B1281A0BDD9ADBBDD8341BA7CB986DA55E149B1DA97795F65AECF2F21F",
            "WG opening projections match the verified C# results");
        Console.WriteLine("24 WG public API roster fixtures matched.");

        if (!live) return;
        NetworkUtils.InitializeHttpClient();
        var search = await NetworkUtils.GetJson("https://vortex.worldofwarships.asia/api/accounts/search/test", deadline.Token);
        var candidates = (search["data"] as JArray)?.OfType<JObject>().Where(row => row["hidden"]?.Value<bool>() == false)
            .Select(row => (string?)row["name"]).OfType<string>().Take(6) ?? [];
        var client = new ReplayStatsClient();
        string name = "";
        Account? career = null;
        foreach (string candidate in candidates)
        {
            try { career = await client.QueryAccountTotals(Server.ASIA, candidate, deadline.Token); }
            catch (System.Net.Http.HttpRequestException) { continue; }
            if (career is { Hidden: false, Ships.Length: > 0 }) { name = candidate; break; }
        }
        var region = Server.ASIA;
        if (name.Length == 0)
        {
            region = Server.EU;
            var clans = await NetworkUtils.GetJson("https://clans.worldofwarships.eu/api/search/clans/?search=&limit=2&battle_type=pvp&offset=0", deadline.Token);
            var clan = WoWsNumbers.AccountId((string?)clans["clans"]?[0]?["id"]);
            var members = await NetworkUtils.GetJson($"https://clans.worldofwarships.eu/api/members/{clan}/?battle_type=cvc", deadline.Token);
            foreach (string candidate in (members["items"] as JArray)?.OfType<JObject>()
                .Where(row => row["is_hidden_statistics"]?.Value<bool>() == false).Select(row => (string?)row["name"]).OfType<string>().Take(6) ?? [])
            {
                try { career = await client.QueryAccountTotals(region, candidate, deadline.Token); }
                catch (System.Net.Http.HttpRequestException) { continue; }
                if (career is { Hidden: false, Ships.Length: > 0 }) { name = candidate; break; }
            }
        }
        Check(career is { Hidden: false, Ships.Length: > 0 }, "The career normal entry retrieves a real fleet");
        var projection = NativeStatistics.ProjectCareer(career!, PersonalRating.LocalExpected());
        Check(projection is { Classes.Length: > 0, Tiers.Length: >= 11 } && projection.Overall.Stats.Battles > 0, "Live career projection");
        var roster = await client.QueryRoster(new JArray(new JObject { ["id"] = 31, ["name"] = name, ["relation"] = 1,
            ["shipId"] = career!.Ships.First().ShipId }), region, null, includeShipStats: true, token: deadline.Token);
        Check(roster.Players.Single().HasAccountStatistics, "Opening roster normal entry returns live account statistics");
        Console.WriteLine($"Live {region} opening roster and career fleet returned account and ship data.");
    }

    private static void VerifyCareerLayout()
    {
        var app = new WaterQuality.App(isolatedPreview: true);
        app.InitializeComponent();
        var main = new WaterQuality.MainWindow(isolatedPreview: true);
        var panel = new StackPanel();
        var total = new Mode("pvp", 12, 8, 700_000, 14, 23000, 6);
        var solo = total with { Mode = "pvp_solo" };
        var fixture = new Account("123", false, [total, solo], [new("4276041424", total), new("4276041424", solo)], null, null, null);
        main.RenderOverall(panel, "Career fixture", Server.ASIA, fixture, PersonalRating.LocalExpected(), null);
        panel.Measure(new Size(870, double.PositiveInfinity));
        panel.Arrange(new Rect(0, 0, 870, panel.DesiredSize.Height));
        panel.UpdateLayout();
        Check(HasVisibleCell(panel, "12") && panel.Children.OfType<LiveChartsCore.SkiaSharpView.WPF.CartesianChart>().Single().ActualHeight > 0 &&
            panel.Children.OfType<Grid>().Any(grid => grid.Children.OfType<LiveChartsCore.SkiaSharpView.WPF.PieChart>().Any()),
            "Original career panel renders the career battles, class chart and tier chart");
        main.Close();
        app.Shutdown();
        Console.WriteLine("Original WPF career layout rendered totals, class and tier charts.");
    }
}
