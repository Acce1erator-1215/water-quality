using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using WaterQuality.Utils;

internal static partial class Program
{
    private static void VerifyRustRecentEnrichment()
    {
        var month = new DateOnly(2026, 1, 1);
        var now = new DateTimeOffset(2026, 2, 2, 16, 30, 0, TimeSpan.Zero);
        var baseline = new DateTimeOffset(2026, 1, 12, 4, 0, 0, TimeSpan.Zero);
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        const int cases = 384;
        for (int i = 0; i < cases; i++)
        {
            var stats = new ReplayStatsClient.AccountMode("pvp_solo", 3, 2, 30_000,
                i % 3 == 0 ? 5 : null, i % 7 == 0 ? 1700 : null, i % 11 == 0 ? 0 : null);
            var sameShip = new ReplayStatsClient.ShipMode("101",stats);
            var secondShip = new ReplayStatsClient.ShipMode("202",stats with { Mode = "pvp_div2", Damage = null });
            var when = i % 13 == 0 ? month.AddDays(30) : month.AddDays(i % 29);
            var periods = new Dictionary<(string, string), OnlineRecent.Bucket[]>
            {
                [("pvp_solo","101")] = [new(when, when, 3, 66.7, 10000)]
            };
            var summary = new OnlineRecent.Summary(month,month.AddDays(30),[stats],true,[sameShip,secondShip],
                1,new Dictionary<string, OnlineRecent.Bucket[]>(),periods);
            var card = new OnlineRecent.MonthlyShip("101", i % 5 == 0 ? month.AddMonths(-1) : month, 3,
                i % 17 == 0 ? 1 : 2, i % 8 == 0 ? 10001 : i % 14 == 0 ? 10002 : 10000, 6);
            OnlineRecent.MonthlyShip[] cards = i % 19 == 0 ? [card, card] : [card];
            var nativeMonth = NativeStatistics.RecentMonthFrags(summary, cards);
            Check(nativeMonth != null, $"Rust monthly coverage ran in case {i}");
            Check(EncodeRecent(nativeMonth).AsSpan().SequenceEqual(EncodeRecent(OnlineRecent.FillMonthFrags(summary,cards))),
                "Production monthly coverage uses Rust");
            digest.AppendData(EncodeRecent(nativeMonth));

            var saved = sameShip with { Stats = stats with { Battles = i % 23 == 0 ? 4 : 3,
                Wins = i % 31 == 0 ? 1 : 2, Damage = 30_000 + i % 5, Frags = i % 29 == 0 ? 5 : 6,
                Xp = 2800, Planes = 4 } };
            var account = new ReplayStatsClient.AccountTotals("100",false,[],[saved],null,null,null);
            var snapshot = new PlayerReports.Recent(baseline, now, account, true, false);
            var excluded = i % 17 == 0 ? new YuyukoHistory.Period(now,[sameShip]) : null;
            var nativeSnapshot = NativeStatistics.RecentSavedCounters(summary, account.Ships, excluded?.Ships,
                OnlineRecent.PlayedDay(baseline));
            Check(nativeSnapshot != null, $"Rust snapshot coverage ran in case {i}");
            Check(EncodeRecent(nativeSnapshot).AsSpan().SequenceEqual(
                EncodeRecent(OnlineRecent.FillSnapshot(summary,snapshot,"100",now,excluded))),
                "Production saved-counter pairing uses Rust");
            digest.AppendData(EncodeRecent(nativeSnapshot));
            digest.AppendData("\n"u8);
        }
        string fixtureHash = Convert.ToHexString(digest.GetHashAndReset());
        Check(fixtureHash == "68AFECA2B3378B612E97A10E2E245943A40723C93283111D0373376452F7F529",
            "Rust monthly and snapshot enrichment matches the digest recorded from the v2.5.19 C# results");
        Console.WriteLine($"Recent enrichment fixtures={cases * 2}; v2.5.19 result digest matched.");
        for (int i = 0; i < cases; i++)
        {
            long solo = i % 8, duo = i % 5;
            var soloRow = new ReplayStatsClient.AccountMode("pvp_solo",solo,0,0,null,null,null);
            var duoRow = soloRow with {Mode = "pvp_div2", Battles = duo};
            var combined = soloRow with {Mode = "pvp", Battles = solo + duo + (i % 3 == 0 ? 1 : 0)};
            var totals = new ReplayStatsClient.AccountTotals("1",false,[combined,soloRow,duoRow],
                [new("1",soloRow),new("2",duoRow with {Battles = duo + (i % 7 == 0 ? 1 : 0)})],null,null,null);
            var snapshot = new PlayerReports.Recent(baseline, baseline.AddHours(i % 240), totals, true, i % 2 == 0);
            var complete = new OnlineRecent.Summary(month, month.AddDays(30), [soloRow with {Battles = solo + i % 19}, duoRow],
                false, [], i % 24, new Dictionary<string, OnlineRecent.Bucket[]>(),
                new Dictionary<(string,string), OnlineRecent.Bucket[]>());
            var earlier = complete with { Modes = [soloRow, duoRow] };
            bool? append = NativeStatistics.RecentCanAppend(totals);
            bool? keep = NativeStatistics.RecentKeepsEarlier(complete,earlier,snapshot);
            bool? preferred = NativeStatistics.RecentPreferOnline(snapshot,complete);
            Check(append.HasValue && keep.HasValue && preferred.HasValue, $"Rust composition policy ran in case {i}");
            digest.AppendData([(byte)(append == true ? 1 : 0),(byte)(keep == true ? 1 : 0),(byte)(preferred == true ? 1 : 0)]);
        }
        string policyHash = Convert.ToHexString(digest.GetHashAndReset());
        Check(policyHash == "A781BC17C9AC55797F6070BEE143435B6C4D09469EFE8D9ACC3C6E6A45C9313E",
            "Rust source composition matches the digest recorded from the v2.5.19 C# results");
        Console.WriteLine($"Recent composition fixtures={cases * 3}; v2.5.19 result digest matched.");
    }
}
