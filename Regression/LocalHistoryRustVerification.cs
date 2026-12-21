using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Newtonsoft.Json.Linq;
using WaterQuality;
using WaterQuality.Models;
using WaterQuality.Utils;

internal static partial class Program
{
    private static void VerifyLocalHistoryRust(string? databaseCopies)
    {
        var now = new DateOnly(2026, 12, 12);
        var culture = CultureInfo.InvariantCulture;
        var stamps = Enumerable.Range(0, 95).SelectMany(i =>
        {
            var time = now.AddDays(-i).ToDateTime(new TimeOnly(i % 24, i % 60, i % 60));
            return new[] { time.ToString("yyyy-MM-dd HH:mm:ss", culture), time.ToString("dd.MM.yyyy HH:mm:ss", culture),
                time.ToString("yyyy.MM.dd HH:mm:ss", culture), time.ToString("yyyy-MM-dd'T'HH:mm:ss", culture) };
        }).Concat(["0001-01-01", "2024-02-29 23:59:59", "1900-02-29 11:00:00", "2026.12.13 25:00:00",
            "2026.12.13T10:00:00", "2026-01-02 foo", "2026-01-02 00:00:00.9", ""]);
        foreach (var stamp in stamps)
        {
            DateTime? time = DateTime.TryParseExact(stamp, ["yyyy-MM-dd HH:mm:ss", "dd.MM.yyyy HH:mm:ss", "yyyy-MM-dd'T'HH:mm:ss", "yyyy.MM.dd HH:mm:ss"],
                culture, DateTimeStyles.None, out var parsed) ? parsed : null;
            int split = stamp.IndexOfAny([' ', 'T']);
            DateOnly? day = DateOnly.TryParseExact(split == -1 ? stamp : stamp[..split], ["yyyy-MM-dd", "dd.MM.yyyy", "yyyy.MM.dd"],
                culture, DateTimeStyles.None, out var date) ? date : null;
            Check(HistoryResults.Day(stamp) == day && HistoryResults.Timestamp(stamp) == time, "Native history date and stamp match the .NET contract");
        }

        string[] outcomes = ["win", "loss", "draw", "unknown", "", "pending"];
        string[] modes = ["pvp", "PVP", "training", "", "ranked", "\u3000"];
        var rows = Enumerable.Range(0, 157).Select(i => new NativeStatistics.HistoryListRow(
            i % 9 == 0 ? null : now.AddDays(-i % 8), modes[i % 6], outcomes[i / 3 % 6], i % 7 != 0)).ToArray();
        int dayCases = 0;
        foreach (var mode in new string?[] { null, "pvp", "unknown", "other" })
        foreach (var outcome in new string?[] { null, "win", "loss", "draw", "unknown" })
        {
            var expected = rows.Select((row, index) => (row, index)).Where(item => item.row.SearchMatch &&
                HistoryResults.MatchesFilters(item.row.Mode, item.row.Outcome, mode, outcome)).GroupBy(item => item.row.Day).ToArray();
            var actual = NativeStatistics.ProjectHistoryDays(rows, mode, outcome);
            Check(actual?.Length == expected.Length, "Native filters preserve the group count");
            for (int i = 0; i < expected.Length; i++)
            {
                var group = expected[i];
                var result = actual![i];
                var stats = HistoryResults.Count(rows.Where(row => row.Day == group.Key && HistoryResults.IsRandom(row.Mode)).Select(row => row.Outcome));
                Check(result.Day == group.Key && result.Results == stats && result.Indexes.SequenceEqual(group.Select(item => item.index)),
                    "Filtered groups keep original indexes and the full day's random battle totals");
            }
            dayCases++;
        }

        var input = Enumerable.Range(0, 167).Select(i => new NativeStatistics.RecordedBattle(rows[i % rows.Length].Day,
            modes[(i / 9) % modes.Length], outcomes[(i / 11) % outcomes.Length], (i % 5).ToString(culture),
            i % 5 == 0 && i % 2 == 0 ? null : "123", i % 3 == 0 ? null : i % 4,
            i % 4 == 0 ? null : i * 123.25, i % 3 == 0 ? null : i % 4, i % 5 == 0 ? null : i,
            i % 7 == 0 ? null : 1000 + i, i % 11 == 0)).ToArray();
        var expectedPr = JObject.Parse("""{"123":{"average_damage_dealt":12000,"average_frags":1.5,"win_rate":52}}""");
        foreach (var since in new DateOnly?[] { null, now, now.AddDays(-1), now.AddDays(-6) })
        {
            var report = NativeStatistics.ProjectRecordedHistory(input, since, now, expectedPr);
            Check(report != null, "Recorded history projection available");
            var taken = input.Select((battle, index) => (battle, index)).Where(row => !row.battle.Masked &&
                HistoryResults.IsRandom(row.battle.Mode) && (since == null || row.battle.Day >= since && row.battle.Day <= now)).ToArray();
            void Metrics(NativeStatistics.RecordedMetrics actual, IEnumerable<NativeStatistics.RecordedBattle> subset)
            {
                var list = subset.ToArray();
                Check(actual.Results == HistoryResults.Count(list.Select(row => row.Outcome)), "Recorded outcomes preserve unknown battles");
                void Sample(NativeStatistics.RecordedSample sample, IEnumerable<double?> values)
                {
                    var numbers = values.OfType<double>().ToArray();
                    Check(numbers.Length == sample.Count && Math.Abs(numbers.Sum() - sample.Sum) < 1e-8, "Recorded counters preserve coverage");
                }
                Sample(actual.Damage, list.Select(row => row.Damage));
                Sample(actual.Frags, list.Select(row => (double?)row.Frags));
                Sample(actual.Planes, list.Select(row => (double?)row.Planes));
                Sample(actual.Xp, list.Select(row => (double?)row.Xp));
                var expected = PersonalRating.CalculateManaged(list.Select(row => new PersonalRating.ShipResult(row.ShipId, 1,
                    row.Outcome == "win" ? 1 : row.Outcome is "loss" or "draw" ? 0 : -1, row.Damage, row.Frags)), expectedPr, list.Length);
                Check(actual.Rating == expected, "Recorded PR uses the same benchmark coverage");
            }
            Metrics(report!.Overall, taken.Select(row => row.battle));
            var divisions = taken.GroupBy(row => row.battle.Division).OrderBy(group => group.Key ?? 4).ToArray();
            var ships = taken.GroupBy(row => row.battle.ShipKey).ToArray();
            Check(report.Divisions.Length == divisions.Length && report.Ships.Length == ships.Length, "Recorded division and ship group counts");
            for (int i = 0; i < divisions.Length; i++)
            {
                Check(report.Divisions[i].Size == divisions[i].Key, "Recorded division order");
                Metrics(report.Divisions[i].Metrics, divisions[i].Select(row => row.battle));
            }
            for (int i = 0; i < ships.Length; i++)
            {
                var sample = ships[i].FirstOrDefault(row => row.battle.ShipId != null);
                Check(report.Ships[i].Index == (sample.battle != null ? sample.index : ships[i].First().index), "Known ship identity is preferred");
                Metrics(report.Ships[i].Metrics, ships[i].Select(row => row.battle));
            }
        }

        var matches = Enumerable.Range(0, 240).Select(i => new MainWindow.MatchEntry(i % 2 == 0 ? "a" : "b", i,
            i % 17 == 0 ? "broken" : now.AddDays(i % 8).ToDateTime(new TimeOnly(i % 3, 10)).ToString(i % 5 == 0 ? "dd.MM.yyyy HH:mm:ss" : "yyyy-MM-dd HH:mm:ss", culture),
            "map", i % 4 == 0 ? "名" : i % 2 == 0 ? "Player" : "player", i % 7 == 0, outcomes[i % 6], ReplayOnly: i % 3 == 0,
            Region: i % 2 == 0 ? "ASIA" : "", Damage: i % 3 == 0 ? null : i, Experience: i % 3 == 0 ? i : null,
            InferredWin: i % 9 == 0 ? true : null, MatchGroup: modes[i % 6])).ToList();
        var merged = MainWindow.ConsolidateHistory(matches);
        var mergedOld = matches.GroupBy(row =>
        {
            var time = HistoryResults.Timestamp(row.Stamp);
            return (time, row.PlayerName.ToUpperInvariant(), row.Region, time == null || row.PlayerName.Length == 0 ? (row.File, row.Id) : ("", 0L));
        }).Select(group =>
        {
            var first = group.OrderBy(row => row.ReplayOnly).ThenBy(row => row.Imported).First();
            return first with
            {
                Outcome = HistoryResults.IsKnown(first.Outcome) ? first.Outcome :
                    group.FirstOrDefault(row => HistoryResults.IsKnown(row.Outcome))?.Outcome ?? first.Outcome,
                InferredWin = group.Select(row => row.InferredWin).FirstOrDefault(value => value.HasValue),
                Damage = first.Damage ?? group.Select(row => row.Damage).FirstOrDefault(value => value.HasValue),
                Experience = first.Experience ?? group.Select(row => row.Experience).FirstOrDefault(value => value.HasValue),
                MatchGroup = group.Select(row => row.MatchGroup).FirstOrDefault(mode => mode.Length > 0) ?? ""
            };
        }).OrderByDescending(row => row.Day).ThenByDescending(row => HistoryResults.Timestamp(row.Stamp))
            .ThenByDescending(row => row.Stamp, StringComparer.Ordinal).ToArray();
        Check(merged.SequenceEqual(mergedOld), "History consolidation preserves precedence and chronological order");
        const int replayCount = 16500;
        var replayRows = Enumerable.Range(0, replayCount).Select(i => new NativeStatistics.HistoryLinkRow(
            now.AddDays(-i / 1440).ToDateTime(TimeOnly.MinValue).AddMinutes(i % 1440).ToString("dd.MM.yyyy HH:mm:ss", culture), "艦長")).ToArray();
        var links = NativeStatistics.LinkHistoryCatalog([
            new("2026-12-12T00:00:00", "艦長"), new("2026.12.12 00:00:00", "艦長"), new("2026-12-12 00:00:00", "OTHER")
        ], [.. replayRows, replayRows[1]]);
        Check(links is { Matched: [0, 0, null] } && links.Unmatched.SequenceEqual(Enumerable.Range(1, replayCount - 1)),
            "Large replay catalog links all historical timestamp forms with stable deduplication");

        var encounters = Enumerable.Range(0, 2710).Select(i => new HistoryEncounters.Battle(
            i % 17 == 0 ? null : now.AddDays(-i % 15).ToDateTime(new TimeOnly(i % 7, i % 13)),
            i % 3 == 0 ? Server.EU : Server.ASIA,
            Enumerable.Range(0, 7).Select(j => new HistoryEncounters.Participant(j == 0 ? ":Bot" : j % 2 == 0 ? "同名" : "Player" + j,
                i % 3 == 0 ? null : $"{210+j%5}", i % 5 == 0 ? " β " : j % 5 == 0 ? "[N]" : null,
                j % 2 == 0 ? "33" : null, i % 5 == 0 ? Server.NA : Server.AUTO)).ToArray())).ToArray();
        var native = HistoryEncounters.Count(encounters);
        var encounterBytes = JsonSerializer.SerializeToUtf8Bytes(native);
        Check(Convert.ToHexString(SHA256.HashData(encounterBytes)) == "800495D940157D11639D1471D5E8B18BAC99A04B2B856D3FBE178E994CE5BD8A",
            "Large encounter aggregation matches the checked legacy aliases and deduplication");
        var dateCutoff = now.AddDays(-3).ToDateTime(TimeOnly.MinValue);
        var people = native.Players.Select(row => new NativeStatistics.TrackingIdentity(row.Name.ToLowerInvariant(), (int)row.Server, row.Id)).ToArray();
        var tracked = NativeStatistics.ProjectEncounterTracking(native.Players, people, dateCutoff);
        Check(tracked?.Counts.SequenceEqual(native.Players.Select(row => row.Times.Count(time => time >= dateCutoff))) == true,
            "Tracked periods restrict the occurrence counts to the selected time range");
        for (int i = 0; i < people.Length; i++)
        {
            var player = people[i];
            var match = native.Players.Select((row, index) => (row, index)).Where(item => (item.row.Server == Server.AUTO ||
                (int)item.row.Server == player.Server) && (player.Id != null && item.row.Id != null ? player.Id == item.row.Id :
                string.Equals(player.Name, item.row.Name, StringComparison.OrdinalIgnoreCase))).Take(2).ToArray();
            Check(tracked!.Matched[i] == (match.Length == 1 ? match[0].index : null), "Ambiguous player aliases do not gain a tracked identity");
        }
        Console.WriteLine($"History dates, {dayCases} list filters, recorded PR, 240 consolidation rows and {replayCount} replay links matched. Player and clan tracking matched the prior output.");

        if (databaseCopies != null)
        {
            string imported = Path.Combine(databaseCopies, "imported.db");
            string local = Path.Combine(databaseCopies, "matches.db");
            if (File.Exists(local))
                Console.WriteLine($"Read-only local SQLite copy: {MainWindow.Matches(local, imported: false).Count} records loaded.");
            if (File.Exists(imported)) VerifyImportedCopy(imported);
        }
        VerifyRecordedHistoryLayout(now);
    }

    private static void VerifyRecordedHistoryLayout(DateOnly day)
    {
        var app = new WaterQuality.App(isolatedPreview: true);
        app.InitializeComponent();
        ShipInfoUtils.ReadShipInfoFile(Path.Combine(AppContext.BaseDirectory, "Resources", "Json", "ships.json"));
        var main = new MainWindow(isolatedPreview: true);
        var panel = new StackPanel();
        var sample = new NativeStatistics.RecordedBattle(day, "pvp", "win", "4276041424", "4276041424", 1, 42000, 2, 0, 750, false);
        NativeStatistics.RecordedBattle[] rows = [sample, sample with { Outcome = "loss" }, sample with { Outcome = "unknown", Damage = null }];
        var matches = rows.Select((row, i) => new MainWindow.MatchEntry("fixture", i, "2026-12-12 00:00:00", "map", "Owner", false, row.Outcome)).ToArray();
        main.RenderRecordedHistory(panel, NativeStatistics.ProjectRecordedHistory(rows, day, day, PersonalRating.LocalExpected()), matches, rows);
        panel.Measure(new Size(870, double.PositiveInfinity));
        panel.Arrange(new Rect(0, 0, 870, panel.DesiredSize.Height));
        panel.UpdateLayout();
        Check(HasVisibleCell(panel, "3") && HasVisibleCell(panel, "(2/3)") && panel.Children.OfType<Border>()
            .Count(border => border.Child is DataGrid { Items.Count: 1 }) == 2,
            "The original WPF history renders recorded battle totals, coverage, divisions and ships");
        main.Close();
        app.Shutdown();
        Console.WriteLine("Original local-history WPF report rendered totals, recorded coverage and both tables.");
    }

    private static void VerifyImportedCopy(string path)
    {
        var actual = MainWindow.Matches(path, imported: true);
        using var db = LegacySqliteFixture.Open(path, true);
        using var query = db.CreateCommand();
        query.CommandText = "SELECT Id, Date, ReplaySummary, MatchGroup, ArenaInfo FROM matches ORDER BY Date,Id";
        using var rows = query.ExecuteReader();
        int index = 0, recorded = 0;
        while (rows.Read())
        {
            var entry = actual[index++];
            Check(entry.Id == rows.GetInt64(0) && entry.Stamp == rows[1].ToString(), "Imported SQL order survives Rust projection");
            var expectedOutcome = "unknown";
            double? damage = null;
            int? frags = null, planes = null;
            if (rows[2].ToString() is { Length: > 0 } summary)
            {
                try
                {
                    var doc = JObject.Parse(summary);
                    expectedOutcome = (string?)doc["outcome"] ?? "unknown";
                    var ribbons = doc["ribbons"] as JObject;
                    bool evidence = HistoryResults.IsKnown(expectedOutcome) || ribbons?.HasValues == true ||
                        new[] { "damage_dealt", "damage_taken", "damage_spotting", "damage_potential" }.Any(key => doc[key] is JValue
                            { Type: JTokenType.Integer or JTokenType.Float } v && v.Value<double>() > 0);
                    if (evidence && doc["damage_dealt"] is JValue { Type: JTokenType.Integer or JTokenType.Float } number &&
                        number.Value<double>() is double value && value >= 0 && double.IsFinite(value)) damage = value;
                    if (evidence && ribbons != null)
                    {
                        int? Count(string key) => !ribbons.TryGetValue(key, out var value) ? 0 :
                            value.Type == JTokenType.Integer && value.Value<long>() is >= 0 and <= int.MaxValue ? value.Value<int>() : null;
                        frags = Count("Destroyed");
                        planes = Count("PlaneShotDown");
                    }
                }
                catch (Newtonsoft.Json.JsonException) { }
            }
            string mode = rows[3].ToString() ?? "";
            if (HistoryResults.IsRandom(mode) && rows[4].ToString() is { Length: > 0 } arena)
            {
                try { mode = ReplayCatalog.MatchGroup(arena, mode); }
                catch (Newtonsoft.Json.JsonException) { }
            }
            Check(entry.Outcome == expectedOutcome && entry.Damage == damage && entry.Frags == frags && entry.Planes == planes && entry.MatchGroup == mode,
                $"Imported record {index} matches its legacy outcome, ribbons and mode");
            if (damage.HasValue) recorded++;
        }
        Check(index == actual.Count && recorded > 0, "The imported SQLite copy exercised the real storage adapter");
        Console.WriteLine($"Read-only imported database copy: {index} records matched, including {recorded} with recorded damage.");
    }
}
