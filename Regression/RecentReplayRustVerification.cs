using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using WaterQuality.Utils;

internal static partial class Program
{
    private static OnlineRecent.Summary ReplaySummary(ReplayPostBattle.ParticipantExperience[] samples)
    {
        var dated = samples.Where(row => row.Mode != null && row.PlayedAt.HasValue)
            .DistinctBy(row => row.ArenaId).ToArray();
        var modes = new List<ReplayStatsClient.AccountMode>();
        var ships = new List<ReplayStatsClient.ShipMode>();
        var modeWindows = new Dictionary<string, OnlineRecent.Bucket[]>();
        var shipWindows = new Dictionary<(string, string), OnlineRecent.Bucket[]>();
        OnlineRecent.Bucket[] Windows(IEnumerable<ReplayPostBattle.ParticipantExperience> rows) =>
            rows.GroupBy(row => OnlineRecent.PlayedDay(row.PlayedAt!.Value))
                .Select(day => new OnlineRecent.Bucket(day.Key, day.Key, day.Count(), null, null)).ToArray();
        static ReplayStatsClient.AccountMode Counters(string mode, long count) => new(mode,count,0,null,null,null,null);
        foreach (var mode in dated.GroupBy(row => row.Mode!))
        {
            modes.Add(Counters(mode.Key, mode.LongCount()));
            modeWindows[mode.Key] = Windows(mode);
            foreach (var ship in mode.GroupBy(row => row.ShipId))
            {
                ships.Add(new(ship.Key, Counters(mode.Key, ship.LongCount())));
                shipWindows[(mode.Key, ship.Key)] = Windows(ship);
            }
        }
        var from = modeWindows.Values.SelectMany(rows => rows).Select(row => row.From).DefaultIfEmpty().Min();
        var to = modeWindows.Values.SelectMany(rows => rows).Select(row => row.To).DefaultIfEmpty().Max();
        return new(from,to,modes.ToArray(),false,ships.ToArray(),0,modeWindows,shipWindows);
    }

    private static void VerifyRustRecentReplays(string? gamePath)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        int count = 0;
        void Compare(OnlineRecent.Summary summary, ReplayPostBattle.ParticipantExperience[] rows)
        {
            var matches = NativeStatistics.RecentReplayMatches(summary,rows,coverageOnly:false);
            var coverage = NativeStatistics.RecentReplayMatches(summary,rows,coverageOnly:true);
            Check(matches != null && coverage != null, "Native replay reconciliation was exercised");
            var actual = OnlineRecent.ReplayExperience(summary, rows);
            var outside = OnlineRecent.Outside(summary, rows);
            Check(outside.SequenceEqual(coverage!.Outside.Select(index => rows[index])) &&
                actual.Matched.SequenceEqual(matches!.Matched.Select(index => rows[index])),
                "The real report routes both replay calculations through Rust");
            digest.AppendData(JsonSerializer.SerializeToUtf8Bytes(new
            {
                actual.ByMode, actual.ByShip, actual.Matched, Outside = outside
            }));
            digest.AppendData("\n"u8);
            count++;
        }
        var seed = new Random(80821);
        var at = new DateTimeOffset(2026, 9, 20, 0, 45, 0, TimeSpan.Zero);
        for (int trial = 0; trial < 240; trial++)
        {
            var samples = Enumerable.Range(0,trial % 40).Select(i =>
            {
                int division = seed.Next(-1,4);
                return new ReplayPostBattle.ParticipantExperience(seed.Next(-10,100),
                    seed.Next(1,5).ToString(CultureInfo.InvariantCulture), seed.Next(500,2500),
                    division < 1 ? null : division, i % 7 == 0 ? null : at.AddHours(seed.Next(0,70)));
            }).ToArray();
            var summary = ReplaySummary(samples);
            if (trial % 3 == 0)
            {
                // Introduce an overfull time bucket and a repeated interval, with zero-game and unknown modes in the input.
                var expanded = summary.ModeIntervals.ToDictionary(pair => pair.Key,
                    pair => pair.Value.Select((period,i) => i == 0 ? period with { Battles = 1 } : period).ToArray());
                foreach (var name in expanded.Keys.ToArray())
                    if (expanded[name].Length > 0)
                        expanded[name] = [..expanded[name], expanded[name][0], expanded[name][0] with { Battles = 0 }];
                summary = summary with { ModeIntervals = expanded };
            }
            if (trial % 5 == 0 && summary.Ships.Length > 0)
            {
                var omit = summary.Ships[^1];
                var revised = summary.ShipIntervals.ToDictionary(pair => pair.Key, pair => pair.Value);
                revised.Remove((omit.Stats.Mode,omit.ShipId));
                summary = summary with { Ships = summary.Ships[..^1], ShipIntervals = revised };
            }
            Compare(summary, samples);
        }
        string fixtureHash = Convert.ToHexString(digest.GetHashAndReset());
        Check(count == 240 && fixtureHash == "C310A3075A3BE825D8CC8664D6724F1A908F00DAFFFB1CDA0BF5B76869DFFAE8",
            "Rust replay reconciliation matches the digest recorded from the v2.5.19 C# results");
        Console.WriteLine($"Recent replay reconciliation fixtures={count}; v2.5.19 result digest matched.");
        if (gamePath == null) return;

        var batch = ReplayCatalog.Scan(gamePath).Where(item => HistoryResults.IsRandom(item.MatchGroup))
            .OrderByDescending(item => item.Stamp).Take(36).ToArray();
        using var token = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var boarding = batch.Select(item => (Entry: item, Board: ReplayPostBattle.ReadScoreboard(item.Path,token.Token)))
            .First(item => item.Board != null);
        var found = ReplayPostBattle.ReadRecentExperience(batch.Select(row => row.Path).ToArray(),
            boarding.Board!.OwnerAccount,boarding.Entry.Player,token.Token);
        Check(found.Count(row => row.PlayedAt.HasValue && row.Mode != null) >= 4,
            "Real replays provide dated samples with division coverage");
        Compare(ReplaySummary(found), found);
        Console.WriteLine($"Recent replay reconciliation also verified against {found.Length} real local replay samples.");
    }
}
