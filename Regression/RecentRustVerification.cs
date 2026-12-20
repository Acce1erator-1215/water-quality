using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using WaterQuality.Utils;

internal static partial class Program
{
    private static byte[] EncodeRecent(OnlineRecent.Summary? summary) => JsonSerializer.SerializeToUtf8Bytes(summary == null ? null : new
    {
        summary.From, summary.To, summary.Partial, summary.CompleteDays, summary.Modes, summary.Ships,
        ModeCoverage = summary.ModeIntervals.Select(pair => new { Mode = pair.Key, Intervals = pair.Value }).ToArray(),
        ShipCoverage = summary.ShipIntervals.Select(pair => new { pair.Key.Mode, pair.Key.ShipId, Intervals = pair.Value }).ToArray()
    });

    private static IEnumerable<(OnlineRecent.Mode[], DateOnly, int, DateOnly?)> RecentInputs()
    {
        var today = new DateOnly(2026, 1, 10);
        string[] modes = ["pvp_solo", "pvp_div2", "pvp_div3"];
        var random = new Random(55219);
        int Battle() => random.Next(0, 14);
        double? Rate(long count) => random.Next(5) == 0 ? null :
            count == 0 ? 0 : Math.Round(100d * random.Next((int)count + 1) / count, 1);
        double? Damage() => random.Next(6) == 0 ? null : random.Next(0, 2001) / 2d;
        yield return ([], today, 7, null);
        for (int trial = 0; trial < 96; trial++)
        {
            var source = modes.Take(trial % 4).Select(name =>
            {
                var daily = Enumerable.Range(0, 45).Where(i => random.Next(5) != 0)
                    .Select(i =>
                    {
                        long battles = Battle();
                        return new OnlineRecent.Bucket(today.AddDays(-i), today.AddDays(-i), battles, Rate(battles), Damage());
                    }).ToArray();
                var weekly = Enumerable.Range(0, 6).Where(i => random.Next(3) != 0).Select(i =>
                {
                    long battles = random.Next(0, 80);
                    return new OnlineRecent.Bucket(today.AddDays(-7 * i - 9), today.AddDays(-7 * i - 3), battles, Rate(battles), Damage());
                }).ToArray();
                var trends = Enumerable.Range(0, trial % 6).Select(i =>
                {
                    OnlineRecent.Bucket[] Partial(OnlineRecent.Bucket[] rows) => rows.Where(_ => random.Next(3) == 0)
                        .Select(row =>
                        {
                            long battles = row.Battles / (i + 2);
                            return row with { Battles = battles, WinRate = Rate(battles), Damage = Damage() };
                        }).ToArray();
                    return new OnlineRecent.ShipTrend((i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture),
                        Partial(daily), Partial(weekly));
                }).ToArray();
                OnlineRecent.ShipRow[] Table(bool weeks) => trends.Select(row => new OnlineRecent.ShipRow(row.Id,
                    (weeks ? row.Weekly : row.Daily).Sum(bucket => bucket.Battles), random.Next(0, 20))).ToArray();
                return new OnlineRecent.Mode(name, daily, weekly, Table(false), Table(true), trends);
            }).ToArray();
            foreach (int duration in new[] { 0, 1, 7, 8, 30 })
            {
                yield return (source, today, duration, null);
                yield return (source, today, duration, today.AddDays(-(trial % 20)));
            }
        }
        var covered = new OnlineRecent.Bucket(today.AddDays(-6), today, 12, 50, 20000.5);
        var all = modes.Select(name => new OnlineRecent.Mode(name,[covered],[])).ToArray();
        yield return (all, today, 7, null);
    }

    private static async Task<OnlineRecent.Summary?> VerifyRustRecent(bool live)
    {
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        int compared = 0;
        void Compare(OnlineRecent.Mode[] source, DateOnly today, int days, DateOnly? before)
        {
            Check(NativeStatistics.TryOnlineRecent(source,today,days,before,out var summary), "Rust recent projection was exercised");
            var actual = EncodeRecent(summary);
            Check(EncodeRecent(OnlineRecent.Select(source,today,days,before)).AsSpan().SequenceEqual(actual),
                "The production recent report uses the same projection");
            digest.AppendData(actual);
            digest.AppendData("\n"u8);
            compared++;
        }
        foreach (var (source,today,days,before) in RecentInputs())
            Compare(source,today,days,before);
        string fixtureHash = Convert.ToHexString(digest.GetHashAndReset());
        Check(compared == 962 && fixtureHash == "ACEBB8EA738FFFA769A73E9EB4773199D0A5D3654001173CF70CF4CBE452AE90",
            "Rust recent fixtures match the results recorded from the v2.5.19 C# projection");
        Console.WriteLine($"Recent projection fixtures={compared}; v2.5.19 result digest matched.");

        if (!live) return null;

        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(100));
        NetworkUtils.InitializeHttpClient();
        string id = await PublicBattleIntelFixture(deadline.Token);
        var date = DateOnly.FromDateTime(DateTime.Today);
        var pages = await OnlineRecent.Load(id!, date, deadline.Token, includeShips: false);
        Check(pages.SelectMany(mode => mode.Daily.Concat(mode.Weekly)).Any(row => row.Battles > 0),
            "Live Battle Intel history has positive samples");
        var limited = pages.Select(mode => mode with
        {
            DailyShips = mode.DailyShips?.Take(2).ToArray(),
            WeeklyShips = mode.WeeklyShips?.Take(2).ToArray()
        }).ToArray();
        var real = await OnlineRecent.LoadShips(id!, limited, date, deadline.Token);
        Check(real.SelectMany(mode => mode.Trends ?? []).Any(row => row.Daily.Length > 0 || row.Weekly.Length > 0),
            "Live Battle Intel ships have trend samples");
        int synthetic = compared;
        foreach (int duration in new[] { 0, 1, 7, 8, 30, 90 })
        {
            Compare(real,date,duration,null);
            Compare(real,date,duration,date.AddDays(-3));
        }
        var summary = OnlineRecent.Select(real,date,0);
        Check(summary != null && summary.Modes.Any(mode => mode.Battles > 0),
            "The production report contains projected live battles");
        var cards = await OnlineRecent.LoadMonths(id!, pages, deadline.Token);
        Check(cards.Length > 0 && summary!.Ships.Length > 0, "Real monthly and ship history is available for enrichment");
        var monthResult = NativeStatistics.RecentMonthFrags(summary!, cards);
        Check(monthResult != null && EncodeRecent(monthResult).AsSpan().SequenceEqual(
            EncodeRecent(OnlineRecent.FillMonthFrags(summary,cards))), "The production report uses Rust for the live monthly cards");
        Console.WriteLine($"Public Battle Intel account and ship history: {compared - synthetic} live selections, {cards.Length} monthly ship rows checked.");
        return monthResult;
    }

    private static void VerifyRecentReportLayout(OnlineRecent.Summary summary)
    {
        ShipInfoUtils.ReadShipInfoFile(Path.Combine(AppContext.BaseDirectory, "Resources", "Json", "ships.json"));
        var app = new WaterQuality.App(isolatedPreview: true);
        app.InitializeComponent();
        var panel = new StackPanel();
        WaterQuality.MainWindow.RenderOnlineRecent(panel, summary, PersonalRating.LocalExpected(), 30, []);
        panel.Measure(new Size(970, double.PositiveInfinity));
        panel.Arrange(new Rect(0, 0, 970, panel.DesiredSize.Height));
        panel.UpdateLayout();

        var count = summary.Modes.Sum(mode => mode.Battles).ToString();
        var tables = panel.Children.OfType<Border>().Select(border => border.Child).OfType<DataGrid>().ToArray();
        Check(tables.Length == 2 && tables.All(table => table.Items.Count > 0 && table.ActualWidth > 0),
            "WPF Recent lays out both populated division and ship tables");
        Check(HasVisibleCell(panel, count), "WPF Recent displays the battle count from Rust");
        app.Shutdown();
        Console.WriteLine("The existing WPF Recent report rendered the live Rust results.");
    }
}
