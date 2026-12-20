using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Newtonsoft.Json.Linq;
using WaterQuality.Utils;

internal static partial class Program
{
    private static void VerifyRecentReport()
    {
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
        WaterQuality.Properties.Settings.Default.Language = "EN_US";
        WaterQuality.Properties.Settings.Default.ShipNameLanguage = "EN_US";
        ShipInfoUtils.ReadShipInfoFile(Path.Combine(AppContext.BaseDirectory, "Resources", "Json", "ships.json"));
        var app = new WaterQuality.App(isolatedPreview: true);
        app.InitializeComponent();
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var snapshotHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        string[] ids = ["4276041424", "4184782800", "102"];
        JObject benchmarks = new();
        foreach (var id in ids.Take(2)) benchmarks[id] = new JObject
        {
            ["average_damage_dealt"] = 10_000, ["average_frags"] = 1.25, ["win_rate"] = 54.15
        };
        var date = new DateOnly(2026, 1, 10);
        var local = new DateTime(2026, 1, 11, 4, 0, 0);
        var today = new DateTimeOffset(local, TimeZoneInfo.Local.GetUtcOffset(local));
        for (int i = 0; i < 300; i++)
        {
            int division = i % 3 + 1;
            string mode = division == 1 ? "pvp_solo" : $"pvp_div{division}";
            var row = new ReplayStatsClient.AccountMode(mode, 2 + i % 4, i % 5 == 0 ? -1 : 1, i % 7 == 0 ? null : 40_000 + i,
                i % 8 == 0 ? 2 : null, i % 11 == 0 ? 2000 : null, i % 9 == 0 ? 0 : null);
            var second = new ReplayStatsClient.ShipMode(ids[1], row with { Mode = "pvp_solo", Battles = 2, Xp = null, Frags = null });
            var ship = new ReplayStatsClient.ShipMode(ids[0], row);
            var coverage = new OnlineRecent.Bucket(date.AddDays(-3), date, row.Battles, null, null);
            var history = i % 4 == 0 ? null : new OnlineRecent.Summary(date.AddDays(-3), date,
                mode == "pvp_solo" ? [row with { Battles = row.Battles + 2 }] : [row, second.Stats], i % 2 == 0,
                i % 10 == 0 ? [ship] : [ship, second], 4,
                new Dictionary<string, OnlineRecent.Bucket[]> { [mode] = [coverage] },
                new Dictionary<(string, string), OnlineRecent.Bucket[]> { [(mode, ship.ShipId)] = [coverage] });
            ReplayPostBattle.ParticipantExperience[] replays = Enumerable.Range(0, i % 9).Select(j =>
                new ReplayPostBattle.ParticipantExperience(j % 6, ids[j % 3], 1020 + j, j % 7 == 0 ? null : division,
                    today.AddDays(-(j % 6)), j % 4 == 0 ? null : 16_000, j % 2, j % 3, j % 3 != 0)).ToArray();
            ReplayPostBattle.ParticipantExperience[]? outside = i % 8 == 0 ? replays.Take(2).ToArray() : null;
            if (i == 299) outside = [];
            var lifetime = i % 5 == 0 ? new ReplayStatsClient.AccountTotals("1", false, [],
                [ship with { Stats = row with { Frags = row.Frags ?? 2, Planes = 0, Xp = 2200 } }], null, null, null) : null;
            var tail = i % 6 == 0 ? new PlayerReports.Recent(today.AddDays(-3), today,
                new ReplayStatsClient.AccountTotals("1", false, [], [second, second with { Stats = second.Stats with { Mode = "pvp" } }], null, null, null),
                false, false) : null;
            var supplement = i % 3 == 0 ? new YuyukoHistory.Period(today.AddDays(-1),
                [second], i % 2 == 0 ? [second with { Stats = second.Stats with { Battles = 1, Xp = 1100 } }] : [],
                [second with { Stats = second.Stats with { Battles = 1, Xp = 1400 } }]) : null;
            var expected = i % 7 == 0 ? null : benchmarks;
            var native = new StackPanel();
            WaterQuality.MainWindow.RenderOnlineRecent(native, history, expected, 7, replays, outside, lifetime, tail, supplement);
            hash.AppendData(JsonSerializer.SerializeToUtf8Bytes(CaptureRecent(native).ToArray()));
            hash.AppendData("\n"u8);

            var total = row with { Mode = "pvp", Battles = i % 37 == 0 ? 0 : row.Battles + 2 };
            var random = ship with { Stats = (i % 2 == 0 ? row : second.Stats) with { Mode = "pvp" } };
            ReplayStatsClient.ShipMode[] recorded = i % 7 == 0 ? [] : [random, ship,
                second with { Stats = second.Stats with { Mode = "pvp" } }];
            var snapshot = new PlayerReports.Recent(today.AddDays(-7), today,
                new("1", false, i % 13 == 0 ? [total] : [total, row], recorded, null, null, null), true, i % 2 == 0);
            var snapshotText = RenderSnapshot(snapshot, expected, replays);
            snapshotHash.AppendData(JsonSerializer.SerializeToUtf8Bytes(snapshotText));
            snapshotHash.AppendData("\n"u8);
        }

        const string game = "C:/Games/World_of_Warships";
        if (Directory.Exists(Path.Combine(game, "replays")))
        {
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var entries = ReplayCatalog.Scan(game).Where(item => HistoryResults.IsRandom(item.MatchGroup))
                .OrderByDescending(item => item.Stamp).Take(36).ToArray();
            var owner = entries.Select(item => (Entry: item, Board: ReplayPostBattle.ReadScoreboard(item.Path, stop.Token)))
                .First(item => item.Board != null);
            var samples = ReplayPostBattle.ReadRecentExperience(entries.Select(row => row.Path).ToArray(),
                owner.Board!.OwnerAccount, owner.Entry.Player, stop.Token);
            Check(samples.Length > 0, "Snapshot verification has real replay experience samples");
            static ReplayStatsClient.AccountMode Counters(string mode, ReplayPostBattle.ParticipantExperience[] set) =>
                new(mode, set.Length, set.LongCount(s => s.Won == true), set.Sum(s => (long)(s.Damage ?? 0)),
                    set.Sum(s => (long)(s.Frags ?? 0)), null, set.Sum(s => (long)(s.Planes ?? 0)));
            var overall = Counters("pvp", samples);
            var modes = samples.Where(row => row.Mode != null).GroupBy(row => row.Mode!).Select(group => Counters(group.Key, group.ToArray()));
            var ships = samples.GroupBy(row => row.ShipId).Select(group =>
                new ReplayStatsClient.ShipMode(group.Key, Counters("pvp", group.ToArray()))).ToArray();
            var fixture = new PlayerReports.Recent(today.AddDays(-7), today,
                new("1", false, [overall, .. modes], ships, null, null, null), true, false);
            var firstShip = samples.Where(row => row.ShipId == ships[0].ShipId).ToArray();
            string experience = ReplayPostBattle.SampleLabel(firstShip, ships[0].Stats.Battles);
            Check(RenderSnapshot(fixture, PersonalRating.LocalExpected(), samples)
                .Any(value => value.Contains(experience, StringComparison.Ordinal)),
                "Snapshot shows replay sample coverage");
            Console.WriteLine($"Snapshot WPF report also verified with {samples.Length} real local replay samples.");
        }
        app.Shutdown();
        Check(Convert.ToHexString(hash.GetHashAndReset()) == "9D44CE336023114D4B4A68242E6179A371834CEFCE59E0DEF5A7FD1CAA75CE31",
            "300 WPF Recent reports match the verified C# display");
        Console.WriteLine("300 WPF Recent reports match the verified C# display.");
        Check(Convert.ToHexString(snapshotHash.GetHashAndReset()) == "2AAA6A6C6F832F5DD43A8F7D7F005774EA42F47DBD5958D3665BF21555B30CBD",
            "300 WPF snapshot reports match the verified C# display");
        Console.WriteLine("300 WPF snapshot reports match the verified C# display.");
    }

    private static string[] RenderSnapshot(PlayerReports.Recent snapshot, JObject? expected,
        ReplayPostBattle.ParticipantExperience[] replays)
    {
        var panel = new StackPanel();
        WaterQuality.MainWindow.RenderPlayerRecent(panel, snapshot, expected, replays);
        return CaptureRecent(panel).ToArray();
    }

    private static IEnumerable<string> CaptureRecent(DependencyObject element)
    {
        if (element is TextBlock label)
            yield return label.Text + (label.Foreground is SolidColorBrush brush ? " " + brush.Color : "");
        if (element is DataGrid grid)
        {
            foreach (var column in grid.Columns) yield return column.Header?.ToString() ?? "";
            foreach (var item in grid.Items) yield return item?.ToString() ?? "";
        }
        else if (element is Panel panel)
        {
            foreach (UIElement child in panel.Children)
                foreach (string value in CaptureRecent(child)) yield return value;
        }
        else if (element is Border { Child: { } child })
        {
            foreach (string value in CaptureRecent(child)) yield return value;
        }
    }
}
