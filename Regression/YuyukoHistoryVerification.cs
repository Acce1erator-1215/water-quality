using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using WaterQuality.Utils;
using Mode = WaterQuality.Utils.ReplayStatsClient.AccountMode;
using Ship = WaterQuality.Utils.ReplayStatsClient.ShipMode;
using Account = WaterQuality.Utils.ReplayStatsClient.AccountTotals;
using Period = WaterQuality.Utils.YuyukoHistory.Period;

internal static partial class Program
{
    private static async Task VerifyYuyuko(bool live)
    {
        var origin = new DateTimeOffset(2026, 1, 12, 10, 0, 0, TimeSpan.Zero);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var coverageHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        void Record<T>(T result)
        {
            hash.AppendData(JsonSerializer.SerializeToUtf8Bytes(result));
            hash.AppendData("\n"u8);
        }
        static bool Equal<T>(T before, T after) => JsonSerializer.SerializeToUtf8Bytes(before).AsSpan()
            .SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(after));

        static JObject Stats(int battles, int wins, long damage, long frags, int planes, int? xp = null, int paid = 1525) => new()
        {
            ["battleInfo"] = new JObject
            {
                ["battleInfo"] = new JObject { ["battle"] = battles, ["wins"] = wins, ["damageDealt"] = damage,
                    ["planesKilled"] = planes, ["basicXp"] = xp, ["xp"] = paid },
                ["fragsInfo"] = new JObject { ["frags"] = frags }
            }
        };

        Period[] Decode(JObject data, string region, string account)
        {
            using var json = JsonDocument.Parse(data.ToString(Newtonsoft.Json.Formatting.None));
            var native = NativeStatistics.ReadYuyuko(json.RootElement, region, account);
            Check(native != null && Equal(native, YuyukoHistory.Parse(data, region, account)),
                "Yuyuko production route uses the native parser");
            return native!;
        }
        const int cases = 288;
        string? successfulPayload = null;
        for (int i = 0; i < cases; i++)
        {
            long stamp = origin.AddMinutes(i).ToUnixTimeMilliseconds();
            var solo = Stats(1, 1, 42_000, 2, 1, i % 2 == 0 ? 900 : null);
            var duo = Stats(1, 0, 33_000, 1, 0);
            var total = Stats(2, i % 5 == 0 ? 2 : 1, 75_000, 3, 1);
            if (i % 17 == 0) solo["battleInfo"]!["battleInfo"]!["wins"] = "1";
            var types = new JObject { ["PVP_SOLO"] = solo, ["PVP_DIV2"] = duo, ["RANK"] = solo };
            var ship = new JObject { ["shipInfo"] = new JObject { ["shipId"] = i % 7 == 0 ? "000101" : new JValue(101) }, ["typeInfo"] = types };
            var ships = i % 13 == 0 ? new JArray(ship, ship.DeepClone()) : new JArray(ship);
            var record = new JObject { ["recordTime"] = stamp, ["battleTypeInfoList"] = new JObject { ["PVP"] = total }, ["shipInfoBattleList"] = ships };
            var data = new JObject { ["userInfo"] = new JObject { ["accountId"] = new JValue(100), ["server"] = "asia" } };
            if (i % 3 == 0)
            {
                data["recordTime"] = stamp;
                data["battleTypeInfo"] = record["battleTypeInfoList"];
                data["shipInfoBattleList"] = ships;
            }
            else
            {
                var olderRecord = (JObject)record.DeepClone();
                olderRecord["recordTime"] = stamp - 2000;
                data["recentInfo"] = new JArray(record, record.DeepClone(), olderRecord, 0);
            }
            Record(Decode(data, i % 23 == 0 ? "na" : "asia", i % 19 == 0 ? "200" : "100"));
            if (i == 1) successfulPayload = new JObject { ["code"] = 200, ["data"] = data }.ToString(Newtonsoft.Json.Formatting.None);

            string mode = i % 2 == 0 ? "pvp_solo" : "pvp_div2";
            var sample = new Mode(mode, 1, 1, 42_000, 2, null, 1);
            var game = new Ship("101", sample) { PremiumXp = i % 4 == 0 ? 1525 : i * 13 + 1 };
            var known = game with { Stats = sample with { Xp = 1100 } };
            var career = new Ship("101", sample with { Battles = i % 11 == 0 ? 2 : 86,
                Wins = i % 11 == 0 ? 2 : 50, Xp = i % 11 == 0 ? 2200 : 141822, Damage = i % 11 == 0 ? 84_000 : 300_000,
                Frags = 4, Planes = 2 }) { PremiumXp = i % 17 == 0 ? 200_000 : 234_042, MaxBaseXp = 3061 };
            var inferred = NativeStatistics.InferYuyuko(game, career);
            Check(inferred != null && inferred.Xp == YuyukoHistory.InferSingleBxp(game, career), "Single-battle inference uses Rust");
            Record(inferred);
            var account = new Account("100", false, [], [career], null, null, null);
            var before = new Period(origin.AddDays(-1), [i % 2 == 0 ? known : game]);
            var later = new Period(origin, [i % 7 == 0 ? known : game, new("202", sample with { Mode = "pvp_div3" })]);
            var fixture = i % 6 == 0 ? new[] { later, before } : new[] { before, later };
            var saved = new PlayerReports.Recent(origin.AddHours(-1), origin.AddHours(1),
                account with { Id = i % 9 == 0 ? "101" : "100", Ships = [known with { Stats = known.Stats with { Planes = i % 4 == 0 ? 0 : 1 } }] },
                i % 13 != 0, false);
            var now = i % 29 == 0 ? origin.AddDays(-2) : origin.AddHours(1);
            var startDay = i % 8 == 0 ? DateOnly.FromDateTime(now.LocalDateTime).AddDays(1) : DateOnly.MinValue;
            var profile = i % 17 == 0 ? null : account;
            Check(NativeStatistics.TrySelectYuyuko(fixture, startDay, now, profile, saved, out var selected) &&
                Equal(selected, YuyukoHistory.Select(fixture, startDay, now, profile, saved)), "Yuyuko interval selection parity");
            Record(selected);

            OnlineRecent.Summary Summary(params Mode[] modes) => new(DateOnly.MinValue, DateOnly.MinValue, modes, false, [],
                0, new Dictionary<string, OnlineRecent.Bucket[]>(), new Dictionary<(string, string), OnlineRecent.Bucket[]>());
            var remote = i % 11 == 0 ? null : Summary(sample with { Battles = i % 12 }, sample with { Mode = "pvp_div3", Battles = i % 5 });
            var earlier = i % 8 == 0 ? null : Summary(sample with { Battles = i % 8 });
            var supplement = new Period(origin, [new("101", sample with { Battles = i % 6 }),
                new("202", sample with { Mode = "pvp_div3", Battles = i % 4 })]);
            var replays = Enumerable.Range(0, i % 9).Select(j => new ReplayPostBattle.ParticipantExperience(j, j % 5 == 0 ? "202" : "101",
                1100, j % 7 == 0 ? null : i % 2 + 1, origin.AddHours(j - i % 5))).ToArray();
            var existing = i % 5 == 0 ? Summary(sample with { Battles = i % 10 }) : remote;
            var coverage = NativeStatistics.RecentAcceptSupplement(remote, earlier, existing, i % 3 == 0, i % 10, supplement, replays);
            Check(coverage.HasValue && WaterQuality.MainWindow.AcceptRecentSupplement(remote, earlier, existing, i % 3 == 0, i % 10, supplement, replays) == coverage,
                "Yuyuko supplement preserves mode and local replay coverage");
            coverageHash.AppendData([(byte)(coverage == true ? 1 : 0)]);
        }
        Check(Convert.ToHexString(hash.GetHashAndReset()) == "2C84AF296E00EB423E6C03AB808C79FF0E59FE939D3E32BD515A1B25BD1F04C7",
            "Parser, inferred BXP and merge match the verified C# output");
        Check(Convert.ToHexString(coverageHash.GetHashAndReset()) == "4B7527D13CE478C39815FE0CD738C8AD454AE56CD588A114F01C85CF74AA6784",
            "Supplement coverage matches the verified C# output");
        Console.WriteLine($"Yuyuko matched {cases * 4} verified C# results for parsing, inference, interval merge and supplement coverage.");
        Check(successfulPayload != null, "Successful Yuyuko response fixture built");
        using var fixtureClient = new HttpClient(new YuyukoFixtureHandler(successfulPayload!));
        var loaded = await YuyukoHistory.Load(WaterQuality.Models.Server.ASIA, "100", fixtureClient.GetStringAsync, CancellationToken.None);
        Check(loaded.Length == 2 && loaded[0].Start < loaded[1].Start &&
            loaded.All(row => row.Ships.Length == 2 && row.Ships.Sum(ship => ship.Stats.Damage) == 75_000),
            "Production loading skips the first unavailable endpoint and returns the successful second response only");
        Console.WriteLine("Yuyuko loading verified both HTTP endpoints with a successful fixture response.");
        if (!live) return;

        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(65));
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        string id = await PublicBattleIntelFixture(deadline.Token);
        int received = 0;
        foreach (string endpoint in new[] { "list/info", "info" })
        {
            using var response = await client.GetAsync($"https://v3-api.wows.shinoaki.com/public/wows/account/day/{endpoint}?server=eu&accountId={id}", deadline.Token);
            string payload = await response.Content.ReadAsStringAsync(deadline.Token);
            var body = JObject.Parse(payload);
            var data = body["data"] as JObject;
            int count = response.IsSuccessStatusCode && (int?)body["code"] == 200 && data != null ? Decode(data, "eu", id).Length : 0;
            var parsed = NativeStatistics.ReadYuyukoResponse(payload, "eu", id);
            Check(parsed != null && parsed.Length == count, "Rust handles the live Yuyuko response envelope");
            received += count;
            Console.WriteLine($"Yuyuko {endpoint}: HTTP {(int)response.StatusCode}, API {body["code"]}, verified periods {count}");
        }
        Console.WriteLine($"Yuyuko production periods verified: {received}.");
    }

    private sealed class YuyukoFixtureHandler(string payload) : HttpMessageHandler
    {
        private int requests;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            string endpoint = ++requests == 1 ? "/public/wows/account/day/list/info" : "/public/wows/account/day/info";
            Check(requests <= 2 && request.RequestUri?.AbsolutePath == endpoint && request.RequestUri.Query == "?server=asia&accountId=100",
                "Yuyuko request order and identity are preserved");
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent(requests == 1 ? "{\"code\":412}" : payload)
            });
        }
    }
}
