using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using WaterQuality.Models;
using WaterQuality.Utils;
using Account = WaterQuality.Utils.ReplayStatsClient.AccountTotals;
using Mode = WaterQuality.Utils.ReplayStatsClient.AccountMode;
using Ship = WaterQuality.Utils.ReplayStatsClient.ShipMode;
using Snapshot = WaterQuality.Utils.SharedHistory.Snapshot;

internal static partial class Program
{
    private static async Task<PlayerReports.Recent> VerifySharedRecent(bool live)
    {
        var observed = new DateTimeOffset(2026, 1, 6, 7, 0, 0, TimeSpan.FromHours(8)).AddTicks(1);
        var at = observed.ToUnixTimeSeconds();
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var localHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        int localCases = 0;
        int deltas = 0, noDelta = 0, rejected = 0, preferred = 0;
        const int cases = 512;
        bool Equal<T>(T before, T actual) => JsonSerializer.SerializeToUtf8Bytes(before).AsSpan().SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(actual));
        void Record(SharedHistory.Result? result)
        {
            var report = result?.Report;
            hash.AppendData(JsonSerializer.SerializeToUtf8Bytes(new
            {
                From = result?.Baseline.UtcTicks, To = report?.To.UtcTicks, Totals = report?.Totals,
                HasTime = report?.HasTime, PartialWindow = report?.PartialWindow
            }));
            hash.AppendData("\n"u8);
        }

        for (int i = 0; i < cases; i++)
        {
            long n = i % 7 + 3, gain = i % 4 + 1;
            string id = "123";
            const string vessel = "4276041424";
            Mode overall = new("pvp", n + gain, n, n * 8000 + gain * 3000, n * 2, null, n + gain);
            Mode solo = overall with { Mode = "pvp_solo", Battles = n + (i % 6 == 0 ? 2 * gain : gain), Wins = n };
            if (i % 4 != 0) overall = overall with { Xp = 4_000 + n * 2_000 };
            if (i % 37 == 0) overall = overall with { Battles = n - 1 };
            var scored = new Ship(vessel, overall with { Frags = n + gain, Xp = 4000 + n * 2000 }) { MaxBaseXp = 2235, PremiumXp = 20000 };
            var division = new Ship(vessel, solo with { Xp = 4000 + n * 2000 });
            var extra = new Ship("4023334864", overall with { Battles = gain, Wins = 1, Xp = 3300 });
            var account = new Account(id, i % 71 == 0, i % 3 == 0 ? [overall] : [overall, solo],
                i % 5 == 0 ? [extra, scored, division] : [scored, division], "Clan", "#102030", 12, "101");
            long[][] rows = [[0, 0, n, n - 1, n * 8000, n + 1, n * 1800, n],
                [4276041424, 0, n, n - 1, n * 8000, n, n * 1800, n],
                [0, 1, n, n - 1, n * 8000, n + 1, n * 1800, n],
                [4276041424, 1, n, n - 1, n * 8000, n, n * 1800, n]];
            if (i % 17 == 0) rows[0][4]++;
            if (i % 23 == 0) rows = [..rows, rows[1]];
            int days = i % 6 == 0 ? 0 : 7;
            long cutoff = at - (days == 0 ? 30 : days) * 86400;
            long? captured = (i % 13) switch
            {
                0 => cutoff - 1, 1 => cutoff, 2 => cutoff + 1, 3 => at,
                4 => at + 1, 5 => at + 120, 6 => at + 121, 7 => null, _ => at - 30
            };
            var snapshot = new Snapshot(i % 47 == 0 ? "na" : "asia", i % 53 == 0 ? "124" : id, captured, rows);
            var clock = i % 11 == 0 ? observed.AddTicks(-1) : observed;
            if (i % 41 == 0) days = 31;
            byte[] payload = JsonSerializer.SerializeToUtf8Bytes(snapshot);
            Check(NativeStatistics.TryReadSharedRecent(payload, Server.ASIA, account, clock, days, out var native) &&
                Equal(native, SharedHistory.ReadPayload(payload, Server.ASIA, account, clock, days)),
                $"Shared History projection parity {i}");
            if (native?.Report != null) deltas++;
            else if (native != null) noDelta++;
            else rejected++;
            Record(native);

            var cloud = new PlayerReports.Recent(observed.AddDays(-1), observed, account with { Modes = [overall] }, true, true);
            var local = i % 13 == 0 ? null : cloud with { From = cloud.From.AddHours(i % 5 - 2),
                Totals = cloud.Totals with { Modes = [overall with { Battles = overall.Battles + i % 3 - 1 }] } };
            var choose = NativeStatistics.RecentPreferCloud(cloud, local);
            Check(choose.HasValue && choose == SharedHistory.PreferCloud(cloud, local),
                "Cloud preference matches previous timestamp and battle-count rules");
            if (choose == true) preferred++;
            hash.AppendData([(byte)(choose == true ? 1 : 0)]);
            if (NativeStatistics.ProjectSharedHistory(rows) is { } before)
            {
                var previous = account with { Modes = before.Modes, Ships = before.Ships };
                Check(NativeStatistics.TryComparePlayerSnapshot(account, previous, out var delta), "Local Rust base experience projection");
                localHash.AppendData(JsonSerializer.SerializeToUtf8Bytes(delta));
                localHash.AppendData("\n"u8);
                localCases++;
            }
        }
        Check(deltas > 50 && noDelta > 50 && rejected > 50 && preferred > 50 && preferred < cases, "All shared outcomes exercised");
        Check(Convert.ToHexString(hash.GetHashAndReset()) == "6D61EDBABC238CDD3CA2C55F9D406D8927A923AC2F9F595C3DE43FBC12F76684",
            "Shared History matches verified C# interval and delta results");
        Check(localCases == 460 && Convert.ToHexString(localHash.GetHashAndReset()) == "62C94AC4544B112AE5F1F4E2B2D41ADE9FA055A7AAA7B01580539DDD406FDBE1",
            "Local snapshot base experience matches the verified C# output");
        Console.WriteLine($"Shared History matched {cases * 2} verified C# results; local snapshot experience matched {localCases}.");

        Mode total = new("pvp", 10, 6, 95000, 9, null, 5);
        var shipNow = new Ship("4276041424", total with { Xp = 9800 }) { MaxBaseXp = 2200 };
        var profile = new Account("123", false, [total], [shipNow], null, null, null);
        byte[] body = JsonSerializer.SerializeToUtf8Bytes(new Snapshot("asia", profile.Id, at - 3600,
            [[0, 0, 6, 3, 50000, 7, 6000, 2], [4276041424, 0, 6, 3, 50000, 5, 6000, 2]]));
        using var token = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var client = new HttpClient();
        var task = SharedHistory.Load(Server.ASIA, profile, observed, 1, (url, stop) =>
        {
            Check(new Uri(url).PathAndQuery == "/v1/asia/123?days=1", "Shared History requests the correct profile and interval");
            return client.PostAsync($"http://{listener.LocalEndpoint}{new Uri(url).PathAndQuery}", null, stop);
        }, token.Token);
        using (var connection = await listener.AcceptTcpClientAsync(token.Token))
        using (var stream = connection.GetStream())
        using (var reader = new StreamReader(stream))
        {
            Check(await reader.ReadLineAsync(token.Token) == "POST /v1/asia/123?days=1 HTTP/1.1", "Cloud snapshot uses the original POST contract");
            while (await reader.ReadLineAsync(token.Token) is { Length: > 0 }) { }
            await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n"), token.Token);
            await stream.WriteAsync(body, token.Token);
        }
        var loaded = (await task)?.Report;
        Check(loaded?.Totals.Modes.Single() is { Battles: 4, Wins: 3, Xp: 3800, Frags: 2, Planes: 3 } &&
            loaded.Totals.Ships.Single() is { Stats.Frags: 4, MaxBaseXp: 2200 }, "Cloud response retains difference, base XP and ship metadata");
        Check(SharedHistory.ReadPayload("{\"region\":\"asia\",\"id\":\"123\",\"captured\":not-json}"u8.ToArray(),
            Server.ASIA, profile, observed, 1) == null, "Invalid response does not produce a cloud report");
        const int fleetSize = 17_000;
        long[][] fleet = [[0, 0, fleetSize, fleetSize, 0, 0, 0, 0],
            .. Enumerable.Range(1, fleetSize).Select(id => new long[] { id, 0, 1, 1, 0, 0, 0, 0 })];
        var largeProfile = profile with { Modes = [new("pvp", fleetSize + 1, fleetSize + 1, 1, 1, null, 0)],
            Ships = [new("17001", new("pvp", 1, 1, 1, 1, 1200, 0))] };
        var largeSnapshot = new Snapshot("asia", profile.Id, at - 3600, fleet);
        Check(NativeStatistics.TryReadSharedRecent(JsonSerializer.SerializeToUtf8Bytes(largeSnapshot), Server.ASIA, largeProfile, observed, 1, out var large) &&
            large?.Report?.Totals is { Modes: [{ Battles: 1, Xp: 1200 }], Ships: [{ ShipId: "17001" }] },
            "A complete cloud fleet above the old counter ABI limit can still prove a new ship and its recorded base XP");
        Console.WriteLine("Shared History POST loaded an HTTP fixture through the production report path.");
        if (live)
        {
            using var coverage = await client.GetAsync("https://water-quality-recent.water-quality-usage.workers.dev/v1/coverage", token.Token);
            Check(coverage.StatusCode == HttpStatusCode.OK, "Shared History public coverage endpoint is online");
            Console.WriteLine("Shared History production coverage returned HTTP 200 via read-only GET.");
        }
        return loaded!;
    }

    private static void VerifySnapshotReportLayout(PlayerReports.Recent report, int tableCount = 1)
    {
        ShipInfoUtils.ReadShipInfoFile(Path.Combine(AppContext.BaseDirectory, "Resources", "Json", "ships.json"));
        var app = new WaterQuality.App(isolatedPreview: true);
        app.InitializeComponent();
        var panel = new StackPanel();
        WaterQuality.MainWindow.RenderPlayerRecent(panel, report, PersonalRating.LocalExpected(), []);
        panel.Measure(new Size(970, double.PositiveInfinity));
        panel.Arrange(new Rect(0, 0, 970, panel.DesiredSize.Height));
        panel.UpdateLayout();
        var tables = panel.Children.OfType<Border>().Select(border => border.Child).OfType<DataGrid>().ToArray();
        Check(HasVisibleCell(panel, "4") && tables.Length == tableCount && tables.Last().Items.Count == 1,
            "Existing WPF Recent renderer displays the snapshot battle difference and ship row");
        app.Shutdown();
        Console.WriteLine("The existing WPF Recent report rendered the snapshot delta.");
    }
}
