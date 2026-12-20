using System;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using WaterQuality.Utils;

internal static partial class Program
{
    private static async Task VerifyBattleIntelParser()
    {
        var today = new DateOnly(2026,1,5);
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var month = new DateOnly(2026,1,1);
        int compared = 0;
        void Chart(string html, DateOnly date, bool weekly)
        {
            var native = NativeStatistics.BattleIntelChart(html,date,weekly);
            Check(native != null &&
                native.SequenceEqual(OnlineRecent.Parse(html,date,weekly)), $"Battle Intel chart parity {compared}");
            Add(native!);
        }
        void Ships(string html)
        {
            var native = NativeStatistics.BattleIntelShipRows(html);
            Check(native != null &&
                native.SequenceEqual(OnlineRecent.ParseShips(html)), $"Battle Intel ship table parity {compared}");
            Add(native!);
        }
        void Month(string html, string id, DateOnly date)
        {
            var native = NativeStatistics.BattleIntelMonth(html,id,date);
            Check(native != null &&
                native.SequenceEqual(OnlineRecent.ParseMonth(html,id,date)), $"Battle Intel monthly table parity {compared}");
            Add(native!);
        }
        void Add<T>(T parsed)
        {
            digest.AppendData(JsonSerializer.SerializeToUtf8Bytes(parsed));
            digest.AppendData("\n"u8);
            compared++;
        }

        for (int i=0; i<60;i++)
        {
            int count=i+1;
            string dot=i%2 == 0 ? "&middot;" : "&#183;";
            string title=i%3 == 0 ? "Played Wed 31 Dec (nightly update of 1 Jan)" : "Played Fri 2 Jan (nightly update of 3 Jan)";
            string weekTitle=i%3 == 0 ? "Week of 5 Jan: nightly updates 29 Dec&ndash;4 Jan" :
                "Week of 5 Jan: nightly updates 2 Jan-4 Jan";
            string dayChart = $"""
                <svg class="trend-chart" aria-label="Battles {dot} per day">
                <title>{title} {dot} Battles: 7</title><title>unrelated lifetime metric</title>
                <title>{title} {dot} Battles: {count}</title></svg>
                <svg class="trend-chart" aria-label="Average damage {dot} per day">
                <title>{title} {dot} Avg damage: 10,123.5</title></svg>
                <svg class="trend-chart" aria-label="Win rate {dot} per day">
                <title>{title} {dot} Win rate: 50.00%</title></svg>
                """;
            string weekChart=$"""
                <svg class="trend-chart" aria-label="Battles {dot} per week">
                <title>{weekTitle} {dot} Battles: {count}</title></svg>
                """;
            string shipTable=$"""
                <table><tr><th>Ship</th><th>Battles</th><th>Avg Frags</th></tr>
                <tr><td><a href="/GlobalReports/Ship/0101">Reject</a></td><td>{count}</td><td>1.5</td></tr>
                <tr><td><a href="/GlobalReports/Ship/101">Ship</a></td><td><b>{count}</b></td><td>1.50</td></tr>
                <tr><td><a href="/GlobalReports/Ship/101">Duplicate</a></td><td>{count+1}</td><td>0.50</td></tr>
                </table>
                """;
            string monthTable=$"""
                <title>Fixture {dot} January 2026 | Battle Intel</title>
                <tr><td><a href="/GlobalReports/Player/99/Ship/101">Ignore</a>
                <a href="/GlobalReports/Player/123/Ship/101">Ship</a></td>
                <td>8</td><td>{count}</td><td>50.00%</td><td>0</td><td><span title="50,123">50k</span></td><td>1.50</td><td>50%</td></tr>
                """;
            Chart(dayChart,today,false);
            Chart(weekChart,today,true);
            Ships(shipTable);
            Month(monthTable,"123",i%7 == 0 ? month.AddMonths(-1) : month);
        }
        string fixtureHash = Convert.ToHexString(digest.GetHashAndReset());
        Check(compared == 240 && fixtureHash == "67F26C981140107EFE1B6553602E963D9F29DD65F97C68E7193F192FD5D0A52A",
            "Battle Intel decoded fixtures match the verified v2.5.19 parser output");
        Console.WriteLine($"Battle Intel decoding fixtures={compared}; SHA256={fixtureHash}");

        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(75));
        NetworkUtils.InitializeHttpClient();
        var id = await PublicBattleIntelFixture(deadline.Token).ConfigureAwait(false);
        string root = $"https://api.battleintel.net/GlobalReports/Player/{id}";
        var actualMonth = new DateOnly(DateTime.Today.Year,DateTime.Today.Month,1);
        var live = await Task.WhenAll(OnlineRecent.ReadPage(root + "?mode=pvp_solo&period=day",deadline.Token),
            OnlineRecent.ReadPage(root + "?mode=pvp_solo&period=week",deadline.Token),
            OnlineRecent.ReadPage(root + "/Month/" + actualMonth.ToString("yyyy-MM",System.Globalization.CultureInfo.InvariantCulture),deadline.Token));
        var current = DateOnly.FromDateTime(DateTime.Today);
        Check(live.All(html => html.Length > 0), "Live chart pages returned");
        int dayBuckets = NativeStatistics.BattleIntelChart(live[0],current,false)?.Length ?? 0;
        int weekBuckets = NativeStatistics.BattleIntelChart(live[1],current,true)?.Length ?? 0;
        int shipRows = NativeStatistics.BattleIntelShipRows(live[0])?.Length ?? 0;
        int monthRows = NativeStatistics.BattleIntelMonth(live[2],id,actualMonth)?.Length ?? 0;
        Check(dayBuckets > 0 && weekBuckets > 0 && shipRows > 0 && monthRows > 0,
            "The live parser exercised all chart, ship and month projections");
        Chart(live[0],current,false);
        Chart(live[1],current,true);
        Ships(live[0]);
        Month(live[2],id,actualMonth);
        Console.WriteLine($"Public Battle Intel decoding returned {dayBuckets} daily, {weekBuckets} weekly, {shipRows} ship and {monthRows} monthly rows.");
    }

    private static async Task<string> PublicBattleIntelFixture(CancellationToken token)
    {
        var clans = await NetworkUtils.GetJson("https://clans.worldofwarships.eu/api/search/clans/?search=&limit=2&battle_type=pvp&offset=0",token)
            .ConfigureAwait(false);
        var clan = WoWsNumbers.AccountId((string?)clans["clans"]?[0]?["id"]);
        var members = await NetworkUtils.GetJson("https://clans.worldofwarships.eu/api/members/" + clan + "/?battle_type=cvc",token)
            .ConfigureAwait(false);
        var id = (members["items"] as JArray)?.OfType<JObject>()
            .Where(p => p["is_hidden_statistics"]?.Value<bool?>() == false)
            .OrderByDescending(p => p["battles_count"]?.Value<long?>() ?? 0)
            .Select(p => WoWsNumbers.AccountId((string?)p["id"])).FirstOrDefault(value => value != null);
        return id ?? throw new InvalidOperationException("No public EU player fixture is available.");
    }
}
