using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using WaterQuality.Models;
using WaterQuality.Utils;
using Newtonsoft.Json.Linq;

internal static partial class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        if (RunWindowsIntegration(args)) return;
        if (args is ["--measure-match-statistics", string databaseCopies, string gameRoot])
        {
            ShipInfoUtils.ReadShipInfoFile(Path.Combine(AppContext.BaseDirectory, "Resources", "Json", "ships.json"));
            var local = WaterQuality.MainWindow.Matches(Path.Combine(databaseCopies, "matches.db"), false);
            local.AddRange(WaterQuality.MainWindow.Matches(Path.Combine(databaseCopies, "match_history.db"), true));
            var auditCatalog = WaterQuality.MainWindow.AddMissingReplays(local, gameRoot);
            var owner = auditCatalog.GroupBy(row => row.PlayerName).MaxBy(group => group.Count())!;
            var realm = owner.Select(row => WoWsNumbers.ReadServer(row.Region)).Where(server => server != Server.AUTO).Distinct().Single();
            var matches = WaterQuality.MainWindow.ConsolidateHistory(owner.Select(row => row with { Region = realm.ToString() }).ToList()).ToArray();
            var cachePath = Path.Combine(Directory.CreateTempSubdirectory("wq-rank-test-").FullName, "stats.db");
            var reader = new WaterQuality.MainWindow.MatchStatistics(cachePath);
            NativeStatistics.HistoryStatistics? previousStats = null;
            for (int round = 1; round <= 3; round++)
            {
                if (round == 3) reader = new WaterQuality.MainWindow.MatchStatistics(cachePath);
                var clock = System.Diagnostics.Stopwatch.StartNew();
                var stats = reader.Read(matches, new Progress<int>(), CancellationToken.None,
                    (_, _) => Console.WriteLine($"Roster available after {clock.Elapsed.TotalMilliseconds:F0} ms")).Stats!;
                Console.WriteLine($"Pass {round}: {clock.Elapsed.TotalMilliseconds:F0} ms, {stats.Rosters}/{stats.Matches} rosters, random {stats.Random}, ranked {stats.Ranked}.");
                Check(previousStats == null || stats.Random == previousStats.Random && stats.Ranked == previousStats.Ranked &&
                    stats.Ships.SequenceEqual(previousStats.Ships), "Cached and freshly scanned ranks and ships must match");
                previousStats = stats;
            }
            foreach (var mode in matches.Where(row => BattlePerformance.SupportsRating(row.MatchGroup)).GroupBy(row => row.MatchGroup))
            {
                var unranked = mode.Where(row => reader.Rank(row, CancellationToken.None) == null).ToArray();
                var linked = unranked.Where(row => File.Exists(row.LookupPath)).ToArray();
                var boards = linked.Select(row => ReplayPostBattle.ReadScoreboard(row.LookupPath!)).ToArray();
                Console.WriteLine($"{mode.Key}: unranked file {unranked.Length - linked.Length}, no scoreboard {boards.Count(board => board == null)}, unmatched or incomplete {boards.Count(board => board != null)}");
                foreach (var item in linked.Take(16)) Console.WriteLine($"unranked replay {item.Stamp} {item.Map}");
            }
            var sampleEntry = matches.First(row => row.LookupPath != null && row.IsRandom && reader.Rank(row, CancellationToken.None) != null);
            var withoutPath = sampleEntry with { ReplayOnly = false, ReplayPath = null, ReplayRevision = null };
            var referenceRank = reader.Rank(sampleEntry, CancellationToken.None);
            Check(reader.Rank(withoutPath, CancellationToken.None) == referenceRank, "Previously verified rank survives a missing file");
            var restored = new WaterQuality.MainWindow.MatchStatistics(cachePath + ".recovery");
            Check(restored.Recover([withoutPath with { PlayerName = "Unrelated" }], [sampleEntry.LookupPath!], CancellationToken.None) == 0 &&
                restored.Recover([withoutPath], [sampleEntry.LookupPath!], CancellationToken.None) == 1 &&
                restored.Rank(withoutPath, CancellationToken.None) == referenceRank, "Backup import checks player and recovers the same team rank");
            return;
        }
        if (args is ["--verify-archive-roster", string archiveFile])
        {
            ShipInfoUtils.ReadShipInfoFile(Path.Combine(AppContext.BaseDirectory, "Resources", "Json", "ships.json"));
            NetworkUtils.InitializeHttpClient();
            var vehiclesForCheck = (JArray)FileUtils.ReadReplayArenaInfo(archiveFile)["vehicles"]!;
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(65));
            var archiveClient = new ReplayStatsClient();
            var stats = archiveClient.QueryRoster(vehiclesForCheck, Server.ASIA, null, true, deadline.Token, background: true)
                .GetAwaiter().GetResult();
            var visible = stats.Players.Where(player => player.HasAccountStatistics && !player.IsHidden).ToArray();
            int shipsFound = visible.Count(player => player.ShipBattles >= 0);
            Console.WriteLine($"Archive roster: {stats.Players.Count} rows, {visible.Length} profiles, {shipsFound} ships, {stats.Players.Count(row => row.IsHidden)} private.");
            Check(stats.Players.Count == vehiclesForCheck.Count && visible.Any(row => row.Relation == "2") &&
                visible.Any(row => row.Relation != "2") && shipsFound > 0, "Replay recovered public statistics on both sides");
            var example = visible.First();
            var pr = archiveClient.QueryCareerRating(example.Server, example.Name, example.ID, (long)example.Battles,
                PersonalRating.LocalExpected(), deadline.Token).GetAwaiter().GetResult();
            Console.WriteLine($"Career PR available: {pr != null}");
            return;
        }
        if (args is ["--verify-account-career", string careerName])
        {
            NetworkUtils.InitializeHttpClient();
            ShipInfoUtils.ReadShipInfoFile(Path.Combine(AppContext.BaseDirectory, "Resources", "Json", "ships.json"));
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(40));
            var career = new ReplayStatsClient().QueryAccountTotals(Server.ASIA, careerName, limit.Token).GetAwaiter().GetResult();
            Check(career is { Hidden: false, Ships.Length: > 0 } &&
                NativeStatistics.ProjectCareer(career, PersonalRating.LocalExpected()) is { Classes.Length: > 0 },
                "Normal career lookup returns an account and ship statistics");
            Console.WriteLine($"ASIA career query recovered: {career!.Modes.First(mode => mode.Mode == "pvp").Battles:N0} Random battles and {career.Ships.Select(ship => ship.ShipId).Distinct().Count()} ships.");
            return;
        }
        if (args is ["--verify-history-statistics", string historySample])
        {
            var board = ReplayPostBattle.ReadScoreboard(historySample) ?? throw new InvalidDataException("No scoreboard in the sample replay.");
            var own = board.Players.Single(row => row.Account == board.OwnerAccount);
            var team = board.Players.Where(row => row.Team == board.OwnerTeam).ToArray();
            var rank = NativeStatistics.CalculateBattleRank(board) ?? throw new InvalidDataException("The sample replay has no complete team rank.");
            Check(rank.TeamSize == team.Length && rank.Place == 1 + team.Count(row => row.Experience > own.Experience) &&
                rank.Tied == (team.Count(row => row.Experience == own.Experience) > 1), "Real replay team rank matches allied base XP");
            Check(NativeStatistics.CalculateBattleRank(board with { Players = board.Players.Select(row =>
                row.Account == own.Account ? row with { Experience = null } : row).ToArray() }) == null, "Missing base XP gives no rank");
            var report = NativeStatistics.ProjectHistoryStatistics([
                new("pvp", ["101", "101", "202"], rank.Place), new("pvp", null, null),
                new("RankedBattle", ["101"], 4), new("training", ["202"], null)]);
            Check(report is { Matches: 4, Rosters: 3 } &&
                report.Ships["101"] == new NativeStatistics.ShipFrequency(2, 3) &&
                report.Random == new NativeStatistics.RankAverage(2, 1, rank.Place) &&
                report.Ranked == new NativeStatistics.RankAverage(1, 1, 4), "Appearance rate and rank coverage use their own denominators");
            Console.WriteLine($"Real replay rank {rank.Place}/{rank.TeamSize}; ship presence, repeat appearances, missing scores and separate ranked coverage passed.");
            return;
        }
        if (args is ["--verify-native-services"])
        {
            VerifyNativeServices().GetAwaiter().GetResult();
            return;
        }
        if (args is ["--verify-storage-ownership"] or ["--verify-storage-ownership", _])
        {
            VerifyStorageOwnership(args.ElementAtOrDefault(1));
            return;
        }
        if (args is ["--verify-local-history-rust"] or ["--verify-local-history-rust", _])
        {
            VerifyLocalHistoryRust(args.ElementAtOrDefault(1));
            return;
        }
        if (args is ["--verify-player-statistics" or "--verify-player-statistics-live"])
        {
            VerifyPlayerStatistics(args[0].EndsWith("-live", StringComparison.Ordinal)).GetAwaiter().GetResult();
            VerifyCareerLayout();
            return;
        }
        if (args is ["--verify-player-snapshots"] or ["--verify-player-snapshots", _])
        {
            var report = VerifyPlayerSnapshots(args.ElementAtOrDefault(1));
            VerifySnapshotReportLayout(report, tableCount: 2);
            return;
        }
        if (args is ["--verify-shared-history" or "--verify-shared-history-live"])
        {
            var report = VerifySharedRecent(args[0].EndsWith("-live", StringComparison.Ordinal)).GetAwaiter().GetResult();
            VerifySnapshotReportLayout(report);
            return;
        }
        if (args is ["--verify-yuyuko" or "--verify-yuyuko-live"])
        {
            VerifyYuyuko(args[0].EndsWith("-live", StringComparison.Ordinal)).GetAwaiter().GetResult();
            return;
        }
        if (args is ["--verify-recent-fetch"])
        {
            VerifyRecentFetch().GetAwaiter().GetResult();
            return;
        }
        if (args is ["--verify-recent-report"])
        {
            VerifyRecentReport();
            return;
        }
        if (args is ["--verify-battle-intel-parser"])
        {
            VerifyBattleIntelParser().GetAwaiter().GetResult();
            return;
        }
        if (args is ["--verify-rust-recent-enrichment"])
        {
            VerifyRustRecentEnrichment();
            return;
        }
        if (args is ["--verify-rust-replay-recent"] or ["--verify-rust-replay-recent", _])
        {
            VerifyRustRecentReplays(args.ElementAtOrDefault(1));
            return;
        }
        if (args is ["--verify-rust-recent" or "--verify-rust-recent-live"])
        {
            var recent = VerifyRustRecent(args[0].EndsWith("-live", StringComparison.Ordinal)).GetAwaiter().GetResult();
            if (recent != null) VerifyRecentReportLayout(recent);
            return;
        }
        if (args is ["--verify-analysis-window", _] or
            ["--verify-analysis-window", _, "light" or "dark"])
        {
            VerifyAnalysisWindow(args[1], args.Length == 3 ? args[2] == "dark" : null);
            return;
        }
        if (args is ["--verify-wg-direct"])
        {
            Environment.ExitCode = VerifyWgDirect().GetAwaiter().GetResult() ? 0 : 1;
            return;
        }
        if (args is ["--verify-legacy-stats"])
        {
            VerifyLegacyStats(live: true).GetAwaiter().GetResult();
            return;
        }
        if (args is ["--bench-roster", string arenaFile])
        {
            VerifyLiveRoster(FileUtils.ReadTempArenaInfoFile(arenaFile));
            return;
        }
        if (args is ["--clan-battles", string clanId])
        {
            NetworkUtils.InitializeHttpClient();
            var rows = NetworkUtils.GetJson($"https://clans.worldofwarships.asia/api/members/{uint.Parse(clanId)}/?battle_type=cvc").GetAwaiter().GetResult();
            var players = rows["items"]!.Select(m => new Player("Sample", Server.ASIA, "1", "0")
                { ID = m["id"]!.ToString(), ClanID = clanId }).ToList();
            ClanBattles.Load(players, CancellationToken.None).GetAwaiter().GetResult();
            var latest = rows["items"]!.Max(m => (int?)m["season_id"])!.Value;
            var expected = new HashSet<string>();
            foreach (var season in new[] { latest, latest - 1 })
            {
                var page = NetworkUtils.GetJson($"https://clans.worldofwarships.asia/api/members/{uint.Parse(clanId)}/?battle_type=cvc&season={season}").GetAwaiter().GetResult();
                foreach (var member in page["items"]!.Where(m => (bool?)m["is_hidden_statistics"] == false && (int?)m["battles_count"] > 0))
                    expected.Add(member["id"]!.ToString());
            }
            Check(expected.SetEquals(players.Where(p => p.PlayedClanBattles).Select(p => p.ID)), "Two-season participants");
            Console.WriteLine($"Clan Battles S{latest} + S{latest - 1}: {expected.Count}/{players.Count}");
            return;
        }
        if (args is ["--languages"])
        {
            VerifyLanguages();
            return;
        }
        if (args is ["--native-stats-http"])
        {
            VerifyNativeStatsHttp().GetAwaiter().GetResult();
            return;
        }
        if (args is ["--native-public-transport" or "--native-public-vortex"])
        {
            Environment.ExitCode = VerifyPublicStatsTransport(args[0] == "--native-public-vortex").GetAwaiter().GetResult() ? 0 : 1;
            return;
        }
        if (args is ["--native-sqlite-writes"])
        {
            VerifyNativeSqliteWrites();
            return;
        }
        if (args is ["--native-team-analysis"])
        {
            VerifyNativeTeamAnalysis();
            return;
        }
        const string cnPublicId = "4294967301";
        var cnClient = new ReplayStatsClient((_, _) => Task.FromResult(new JObject
        {
            ["status"] = "ok", ["data"] = new JArray(new JObject { ["name"] = "CN sample", ["spa_id"] = cnPublicId })
        }));
        Check(cnClient.LookupAccountId(Server.CN, "CN sample", CancellationToken.None).GetAwaiter().GetResult() == cnPublicId,
            "The original account path keeps wide CN IDs even without new native symbols");

        VerifyLegacyStats(live: false).GetAwaiter().GetResult();

        var clanSample = JObject.Parse(@"{'status':'ok','is_hidden_statistics':false,'items':[
            {'id':1,'season_id':36,'battles_count':12,'is_hidden_statistics':false},
            {'id':2,'season_id':36,'battles_count':0,'is_hidden_statistics':false},
            {'id':3,'season_id':36,'battles_count':0,'is_hidden_statistics':true},
            {'id':4,'season_id':35,'battles_count':6,'is_hidden_statistics':false},
            {'id':5,'season_id':36,'is_hidden_statistics':false}]}");
        var participants = new HashSet<string>();
        if (NativeClanSeason.Read(clanSample, 36) is { } nativeSeason)
        {
            var expectedParticipants = new HashSet<string>();
            var expectedObserved = new HashSet<string>();
            Check(ClanBattles.CollectManaged(clanSample, 36, expectedParticipants, expectedObserved) &&
                expectedParticipants.SetEquals(nativeSeason.Participants.Select(NativeClanSeason.Season.Id)) &&
                expectedObserved.SetEquals(nativeSeason.Observed.Select(NativeClanSeason.Season.Id)), "Native clan season preserves privacy and coverage");
        }
        Check(ClanBattles.Collect(clanSample, 36, participants) && participants.SetEquals(["1"]), "Clan season and privacy");
        clanSample["items"]![1]!["battles_count"] = 1;
        ClanBattles.Collect(clanSample, 36, participants);
        Check(participants.SetEquals(["1", "2"]), "Previous season only and duplicate participation");
        clanSample["is_hidden_statistics"] = true;
        Check(!ClanBattles.Collect(clanSample, 36, new()), "Hidden clan");
        VerifyClanBattleRefresh();
        VerifySettingsMigration();
        if (args is ["--bench-replays", string benchRoot])
        {
            ReplayParity.Benchmark(benchRoot);
            return;
        }
        if (args is ["--verify-history"])
        {
            VerifyHistorySnapshots();
            return;
        }
        if (args is ["--verify-saved", string savedRoot, string countText])
        {
            ReplayParity.VerifySaved(savedRoot, int.Parse(countText));
            return;
        }
        if (args is ["--native-identity-reports"])
        {
            VerifyNativeIdentityReports();
            return;
        }
        if (args is ["--native-account-history"])
        {
            VerifyNativeAccountHistory();
            return;
        }
        if (args is ["--native-continuation"])
        {
            VerifyNativeContinuation();
            return;
        }
        if (args is ["--native-windows-update"])
        {
            VerifyNativeWindowsUpdate();
            return;
        }
        if (args is ["--native-replay-policy"])
        {
            VerifyNativeReplayPolicy();
            return;
        }
        if (args is ["--native-replay-headers", string catalogGamePath])
        {
            int indexed = 0, native = 0;
            foreach (var item in ReplayCatalog.Scan(catalogGamePath))
            {
                var reference = FileUtils.ReadCatalogHeader(item.Path, out var referenceArena, useNative: false);
                var rustHeader = FileUtils.ReadCatalogHeader(item.Path, out var projectedArena);
                Check((rustHeader with { CatalogStamp = null, CatalogGroup = null }) == reference &&
                    projectedArena == referenceArena, "Catalog metadata and log key match C#");
                Check(DateTime.TryParseExact(reference.DateTime, "dd.MM.yyyy HH:mm:ss",
                    System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var stamp) &&
                    item.Stamp == stamp.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture) &&
                    item.MatchGroup == ReplayCatalog.MatchGroup(reference.MatchGroup?.Trim(), reference.GameType?.Trim(), reference.Scenario, "") &&
                    (rustHeader.CatalogStamp == null || rustHeader.CatalogStamp == item.Stamp) &&
                    (rustHeader.CatalogGroup == null || rustHeader.CatalogGroup == item.MatchGroup),
                    "Rust preserves the chronological index and battle mode");
                using var file = new BinaryReader(File.OpenRead(item.Path));
                file.BaseStream.Position = 8;
                int size = file.ReadInt32();
                Check(size is > 0 and <= FileUtils.MaxArenaBytes, "Indexed metadata size");
                if (NativeStatistics.ReplayMetadata(file.ReadBytes(size)) != null) native++;
                indexed++;
            }
            Check(indexed > 0 && native > 0, "Replay index header parity exercised the native path");
            Console.WriteLine($"Compared {indexed} indexed replay headers, Rust={native}");
            return;
        }
        if (args is ["--native-replay-metadata", string replayPathForMetadata])
        {
            VerifyNativeReplayMetadata(replayPathForMetadata);
            return;
        }
        if (args is ["--chat-parity", string replayPath])
        {
            var native = ReplayChat.Read(replayPath, default);
            var managed = ReplayChat.Read(replayPath, default, useNativeFields: false);
            Check(native.Messages.Count > 0 && native.Messages.SequenceEqual(managed.Messages), "Replay chat parity");
            Console.WriteLine($"Compared {native.Messages.Count} replay chat messages");
            return;
        }
        if (args is ["--replay-parity", string parityRoot, ..])
        {
            ReplayParity.Run(parityRoot, args.Length > 2 ? int.Parse(args[2]) : null);
            return;
        }
        if (args is ["--open-replay", string uiReplay])
        {
            VerifyReplayWindow(uiReplay);
            return;
        }
        if (args is ["--verify-replay-window", string previewPath, string previewLanguage])
        {
            VerifyReplayWindow(previewPath, previewLanguage, capture: false, cycles: 20);
            return;
        }
        if (args is ["--slow-fleet"])
        {
            VerifySlowFleet().GetAwaiter().GetResult();
            return;
        }
        if (args is ["--career-pr", string accountId, string nickname, ..] && args.Length is 3 or 5)
        {
            VerifyCareerPrRoster(accountId, nickname, args.Length == 5
                ? new Player(args[4], Server.ASIA, "2", "-1") { ID = args[3] } : null);
            return;
        }
        if (args is ["--catalog" or "--catalog-native", string gameDir, string older, string newer])
        {
            VerifyInstalledCatalog(gameDir, older, newer, verifyDiskCache: args[0] == "--catalog");
            return;
        }
        if (args is ["--test-ship-reports", string list, ..])
        {
            if (args.Length == 3) TestShips.RefreshAsync(args[2]).GetAwaiter().GetResult();
            _ = new Application();
            var language = LanguageExt.GetResourceDictionaryByLanguage(Language.ZH_TW);
            var expected = PersonalRating.LocalExpected();
            int checkedBoards = 0, maskedRows = 0;
            foreach (var path in File.ReadLines(list))
            {
                if (ReplayPostBattle.ReadScoreboard(path) is not { } board) continue;
                var mode = ReplayCatalog.MatchGroup(FileUtils.ReadReplayArenaInfo(path));
                var standardReport = BattlePerformance.Build(board, mode, expected);
                var developer = BattlePerformance.Build(board, mode, expected, developerMode: true);
                foreach (var (team, unmasked) in new[] { (standardReport.Allies, developer.Allies), (standardReport.Enemies, developer.Enemies) })
                {
                    var visible = unmasked.Players.Where(p => !TestShips.Mask(p.Score.Ship, false)).ToArray();
                    var hidden = team.Players.Where(p => p.Masked).ToArray();
                    if (hidden.Length == 0) continue;
                    Check(team.TotalDamage == visible.Sum(p => (long?)p.Score.Damage) &&
                        unmasked.TotalDamage == unmasked.Players.Sum(p => (long?)p.Score.Damage), "Independent team totals");
                    foreach (var version in new[] { team, unmasked })
                    {
                        var grid = WaterQuality.MainWindow.BattleReportGrid(version, Language.ZH_TW, key => (string)language[key]);
                        var panel = new StackPanel();
                        panel.Children.Add(grid);
                        panel.Measure(new Size(1800, double.PositiveInfinity));
                        panel.Arrange(new Rect(0, 0, 1800, panel.DesiredSize.Height));
                        panel.UpdateLayout();
                        foreach (var target in hidden)
                        {
                            int index = Array.FindIndex(version.Players, p => p.Score.Account == target.Score.Account);
                            var score = board.Players.Single(p => p.Account == target.Score.Account);
                            foreach (var (field, value) in new (string, long?)[]
                                { ("Damage", score.Damage), ("Potential", score.Potential), ("Spotting", score.Spotting), ("Planes", score.Planes) })
                            {
                                var column = grid.Columns.Single(c => c.SortMemberPath == field);
                                var cell = (TextBlock)column.GetCellContent(grid.Items[index]);
                                var label = version == team ? "NDA" : value?.ToString("N0") ?? "—";
                                Check(cell.Text == label && (version != team || cell.ToolTip == null), "Test ship grid " + field);
                            }
                        }
                    }
                    maskedRows += hidden.Length;
                }
                checkedBoards++;
            }
            Check(maskedRows > 0, "No test ship replay report could be checked");
            Console.WriteLine($"Replays with results: {checkedBoards}, test ships: {maskedRows}. Both modes and team totals verified.");
            return;
        }
        if (args is ["--battle-report", string replay])
        {
            var arena = FileUtils.ReadReplayArenaInfo(replay);
            var replayBoard = ReplayPostBattle.ReadScoreboard(replay) ?? throw new InvalidOperationException("No readable scoreboard.");
            var expected = PersonalRating.Expected().GetAwaiter().GetResult();
            ShipInfoUtils.ReadShipInfoFile(Path.Combine(AppContext.BaseDirectory, "Resources", "Json", "ships.json"));
            var report = BattlePerformance.Build(replayBoard, ReplayCatalog.MatchGroup(arena), expected);
            Console.WriteLine($"{arena["playerName"]}: {replayBoard.Players.Length} players; allies {report.Allies.TotalDamage:N0}, enemies {report.Enemies.TotalDamage:N0}");
            foreach (var team in new[] { report.Allies, report.Enemies })
            {
                Console.WriteLine($"Team mean PR {team.Rating.Label}, mean base XP {team.Experience.Label}, mean damage {team.Damage.Label}");
                foreach (var row in team.Players)
                    Console.WriteLine($"{row.Score.Name}: {row.Score.Experience:N0} base XP; {row.Rating?.Value:N0} PR; {row.Score.Damage:N0} damage; " +
                        $"{row.Score.Spotting:N0} spotting; {row.Score.Potential:N0} potential; {row.Contribution:N0} contribution");
            }
            _ = new Application();
            var language = LanguageExt.GetResourceDictionaryByLanguage(Language.ZH_TW);
            var grid = WaterQuality.MainWindow.BattleReportGrid(report.Allies, Language.ZH_TW, key => (string)language[key]);
            var panel = new StackPanel();
            panel.Children.Add(grid);
            panel.Measure(new Size(1120, double.PositiveInfinity));
            panel.Arrange(new Rect(0, 0, 1120, panel.DesiredSize.Height));
            panel.UpdateLayout();
            var owner = report.Allies.Players.Single(row => row.Score.Name == (string?)arena["playerName"]);
            Check(owner.Score.Experience.HasValue && HasVisibleCell(grid, owner.Score.Experience.Value.ToString("N0")),
                "WPF displays the recording player's replay base XP");
            return;
        }
        if (args is ["--replay-bxp", string gamePath, string name, string account])
        {
            var paths = ReplayCatalog.Scan(gamePath).Where(replay => HistoryResults.IsRandom(replay.MatchGroup) &&
                HistoryResults.Day(replay.Stamp) >= DateOnly.FromDateTime(DateTime.Today.AddDays(-27)))
                .Select(replay => replay.Path).ToArray();
            var scores = ReplayPostBattle.ReadRecentExperience(paths, account, name, CancellationToken.None);
            Console.WriteLine($"{name}: {scores.Length} replay scores; " +
                (scores.Length == 0 ? "no recorded BXP" : $"{scores.Average(score => score.Experience):0} average BXP"));
            return;
        }
        if (args.Length is 3 or 4 && args[0] == "--online-recent" &&
            int.TryParse(args[2], out int range) && range is >= 1 and <= 30)
        {
            string player = args[1];
            var lookup = new ReplayStatsClient();
            string id = lookup.LookupAccountId(Server.ASIA, player, CancellationToken.None).GetAwaiter().GetResult() ??
                throw new InvalidOperationException("Public player not found.");
            var today = DateOnly.FromDateTime(DateTime.Today);
            var history = OnlineRecent.Load(id, today, CancellationToken.None).GetAwaiter().GetResult();
            var report = OnlineRecent.Select(history, today, range) ?? throw new InvalidOperationException("No online data returned.");
            Check(report.Modes.Sum(mode => mode.Battles) > 0, "Online history contains recent Random Battles");
            Console.WriteLine($"{player}: {report.From:yyyy.MM.dd} – {report.To:yyyy.MM.dd}, " +
                string.Join(", ", report.Modes.Select(mode => $"{mode.Mode}: {mode.Battles}")) +
                $"; {report.CompleteDays}/{range} complete calendar days");
            Console.WriteLine(string.Join(", ", report.Ships.Select(ship =>
                $"{ship.ShipId} {ship.Stats.Mode}: {ship.Stats.Battles} battles, {ship.Stats.Frags?.ToString() ?? "—"} frags")));
            if (args.Length == 4)
            {
                var paths = ReplayCatalog.Scan(args[3]).Where(replay => HistoryResults.IsRandom(replay.MatchGroup) &&
                    HistoryResults.Day(replay.Stamp) >= today.AddDays(1 - range)).Select(replay => replay.Path).ToArray();
                var scores = ReplayPostBattle.ReadRecentExperience(paths, id, player, CancellationToken.None);
                foreach (var score in scores)
                    Console.WriteLine($"Replay {score.PlayedAt:yyyy.MM.dd HH:mm:ss} {score.Mode}: ship {score.ShipId}, {score.Experience} BXP");
                var labels = OnlineRecent.ReplayExperience(report, scores);
                Console.WriteLine($"Division BXP: {string.Join(", ", labels.ByMode.Select(row => $"{row.Key}: {row.Value}"))}");
                Console.WriteLine($"Ship BXP: {string.Join(", ", labels.ByShip.Select(row => $"{row.Key}: {row.Value}"))}");
                int uncovered = OnlineRecent.UncoveredReplays(report, scores);
                Console.WriteLine($"Local replays outside online coverage: {uncovered}");
                ShipInfoUtils.ReadShipInfoFile(Path.Combine(AppContext.BaseDirectory, "Resources", "Json", "ships.json"));
                var app = new WaterQuality.App();
                app.InitializeComponent();
                var panel = new StackPanel();
                WaterQuality.MainWindow.RenderOnlineRecent(panel, report, PersonalRating.LocalExpected(), range, scores);
                panel.Measure(new Size(970, double.PositiveInfinity));
                panel.Arrange(new Rect(0, 0, 970, panel.DesiredSize.Height));
                panel.UpdateLayout();
                var tables = panel.Children.OfType<Border>().Select(border => border.Child).OfType<DataGrid>().ToArray();
                var extra = OnlineRecent.Outside(report, scores);
                var measured = labels.Matched.Concat(extra).ToArray();
                static string ExpectedXp(ReplayPostBattle.ParticipantExperience[] sample, long count) =>
                    sample.LongLength == count ? sample.Average(row => row.Experience).ToString("0") :
                        ReplayPostBattle.SampleLabel(sample, count);
                Check(tables.Length == 2 && measured.GroupBy(row => row.Mode).All(group =>
                    HasVisibleCell(tables[0], ExpectedXp(group.ToArray(),
                        report.Modes.Where(row => row.Mode == group.Key).Sum(row => row.Battles) +
                        extra.Count(row => row.Mode == group.Key)))) &&
                    measured.GroupBy(row => row.ShipId).All(group =>
                    HasVisibleCell(tables[1], ExpectedXp(group.ToArray(),
                        report.Ships.Where(row => row.ShipId == group.Key).Sum(row => row.Stats.Battles) +
                        extra.Count(row => row.ShipId == group.Key)))), "Both WPF Recent tables render combined BXP with coverage");
                if (uncovered > 0)
                    Check(HasVisibleCell(panel, $"({report.Modes.Sum(mode => mode.Battles)} online + {uncovered} replay)"),
                        "Recent headline includes local battles outside the online history");
                foreach (var item in tables[1].Items)
                    Console.WriteLine($"WPF ship row: {item}");
            }
            return;
        }
        string root = Path.Combine(Path.GetTempPath(), "water-quality-regression-" + Guid.NewGuid().ToString("N"));
        var daily = HistoryResults.Count(Enumerable.Repeat("win", 13)
            .Concat(Enumerable.Repeat("loss", 14)).Concat(["unknown", ""]));
        Check(daily.Total == 29 && daily.Unknown == 2 && daily.Rate("0%") == "48%",
            "Daily history includes unknown records in its total and excludes them from win rate");
        Check(HistoryResults.Count(["win", "loss", "draw"]).Known == 3 &&
            HistoryResults.Count(["unknown"]).WinRate == null, "Draws count and missing results never become losses");
        Check(HistoryResults.MatchesFilters("pvp", "win", "pvp", "win") &&
            !HistoryResults.MatchesFilters("ranked", "win", "pvp", null) &&
            !HistoryResults.MatchesFilters("", "win", "other", null) &&
            HistoryResults.MatchesFilters("", "", "unknown", "unknown"),
            "History filters distinguish Random, other modes and unknown outcomes");
        Check(HistoryResults.MatchesSearch(["2026.12.07", "48 Trap", "Shiratsuyu", "白露"], ["12.07", "trap", "shiratsuyu"]) &&
            !HistoryResults.MatchesSearch(["48 Trap", "白露"], ["trap", "Jinan"]),
            "History search can match multiple words across date, map and ship aliases");
        Check(HistoryResults.Day("04.12.2026 21:00:00") == HistoryResults.Day("2026-12-04 21:00:00") &&
            HistoryResults.Day("") == null, "Different history date formats group by the same calendar day");
        Check(HistoryResults.DisplayStamp("04.12.2026 21:00:00") == "2026.12.04 21:00:00" &&
            HistoryResults.DisplayStamp("2026-12-04") == "2026.12.04", "Display legacy dates in year-month-day order");
        Check(HistoryResults.MatchKey("04.12.2026 21:00:00", "PlayerOne") ==
            HistoryResults.MatchKey("2026-12-04 21:00:00", "playerone"), "Match saved results by the same date and account");
        VerifyEncounterHistory();
        VerifyChatMessage();
        Check(HistoryResults.IsRandom("pvp") &&
            new[] { "", "ranked", "brawl", "cooperative", "event", "scenario", "training" }.All(mode => !HistoryResults.IsRandom(mode)),
            "Random-only reports exclude other modes and unknown records");
        Check(ReplayCatalog.MatchGroup(JObject.Parse("""{"matchGroup":"pvp","gameType":"RandomBattle","scenario":"ST_Test"}""")) == "training" &&
            ReplayCatalog.MatchGroup(JObject.Parse("""{"matchGroup":"pvp","gameType":"RandomBattle","scenario":"domination_localweather_3point"}""")) == "pvp",
            "Training replay aliases are excluded and normal weather variants still count");
        Check(ReplayCatalog.MatchGroup(JObject.Parse("""{"gameType":"RandomBattle"}""")) == "pvp" &&
            ReplayCatalog.MatchGroup(JObject.Parse("""{"matchGroup":" ","gameType":"RankedBattle"}""")) == "RankedBattle",
            "Headers without a match group still use the recorded game type");
        var onlineDay = new DateOnly(2026, 1, 2);
        var chartData = OnlineRecent.Parse("""
            <svg class="trend-chart" aria-label="Battles &#183; per day">
              <title>Played Wed 31 Dec (nightly update of 1 Jan) · Battles: 2</title>
              <title>Played Wed 31 Dec (nightly update of 1 Jan) · Total battles: 55</title></svg>
            <svg class="trend-chart" aria-label="Win rate &#183; per day">
              <title>Played Wed 31 Dec (nightly update of 1 Jan) · Win rate: 50.0%</title></svg>
            <svg class="trend-chart" aria-label="Average damage &#183; per day">
              <title>Played Wed 31 Dec (nightly update of 1 Jan) · Avg damage: 40,123</title></svg>
            """, onlineDay, false);
        var recentOnline = OnlineRecent.Select([new("pvp_solo", chartData, [])], onlineDay, 7);
        Check(recentOnline is { Partial: true } && recentOnline.From == new DateOnly(2025, 12, 31) &&
            recentOnline.Modes.Single() is { Battles: 2, Wins: 1, Damage: 80246 },
            "Online Recent parses interval values across New Year and labels partial coverage");
        var week = new OnlineRecent.Bucket(new DateOnly(2025, 12, 28), new DateOnly(2026, 1, 3), 4, 50, 50000);
        var publicStart = new DateTimeOffset(2026, 1, 2, 12, 0, 0, TimeSpan.Zero);
        var earlierOnly = OnlineRecent.EarlierHistory([new("pvp_solo", chartData, [week])], onlineDay.AddDays(2), 20, publicStart);
        Check(earlierOnly?.Modes.Single().Battles == 2 && earlierOnly.To == new DateOnly(2025, 12, 31),
            "Drop a week overlapping a public baseline but keep independent earlier days");
        var publicMode = JObject.Parse("""
            {"battleInfo":{"battleInfo":{"battle":2,"wins":1,"damageDealt":429338,"planesKilled":21,"xp":6500,"basicXp":0},
              "fragsInfo":{"frags":5}}}
            """);
        var publicRecord = new JObject {
            ["recordTime"] = publicStart.ToUnixTimeMilliseconds(),
            ["battleTypeInfoList"] = new JObject { ["PVP"] = publicMode },
            ["shipInfoBattleList"] = new JArray(new JObject {
                ["shipInfo"] = new JObject { ["shipId"] = 3539940816L },
                ["typeInfo"] = new JObject { ["PVP_SOLO"] = publicMode, ["RANK"] = publicMode } })
        };
        var publicData = new JObject {
            ["userInfo"] = new JObject { ["server"] = "asia", ["accountId"] = 123 },
            ["recentInfo"] = new JArray(publicRecord, publicRecord.DeepClone())
        };
        var dailyData = new JObject {
            ["userInfo"] = publicData["userInfo"], ["battleTypeInfo"] = publicRecord["battleTypeInfoList"],
            ["shipInfoBattleList"] = publicRecord["shipInfoBattleList"], ["recordTime"] = publicRecord["recordTime"]
        };
        Check(YuyukoHistory.Parse(dailyData, "asia", "123").Single().Ships.Single().Stats.Planes == 21 &&
            YuyukoHistory.Parse(dailyData, "na", "123").Length == 0, "Single-day fallback checks account region");
        var periods = YuyukoHistory.Parse(publicData, "asia", "123");
        Check(periods.Length == 1 && periods.Single().Ships.Single().Stats is { Planes: 21, Xp: null } &&
            YuyukoHistory.Parse(publicData, "asia", "124").Length == 0 &&
            YuyukoHistory.Parse(publicData, "eu", "123").Length == 0,
            "Public battles exclude duplicates, wrong profiles, non-random modes and premium XP");
        var totalsForShip = new ReplayStatsClient.AccountMode("pvp_solo", 2, 1, 429338, 5, 4270, 21);
        var oneGame = new ReplayStatsClient.ShipMode("123", totalsForShip with { Battles = 1, Xp = null }) { PremiumXp = 1525 };
        var careerXp = new ReplayStatsClient.ShipMode("123", totalsForShip with { Battles = 86, Xp = 141822 })
            { PremiumXp = 234042, MaxBaseXp = 3061 };
        Check(YuyukoHistory.InferSingleBxp(oneGame, careerXp) == 924 &&
            YuyukoHistory.InferSingleBxp(oneGame, careerXp with { PremiumXp = 200000 }) == null &&
            YuyukoHistory.InferSingleBxp(oneGame with { Stats = oneGame.Stats with { Battles = 2 } }, careerXp) == null &&
            YuyukoHistory.InferSingleBxp(oneGame, careerXp with { ShipId = "456" }) == null &&
            YuyukoHistory.InferSingleBxp(oneGame, careerXp with { MaxBaseXp = null }) == null,
            "Only a unique single-game bonus inversion can be marked as inferred");
        ReplayStatsClient.AccountTotals Career(ReplayStatsClient.AccountMode mode) =>
            new("123", false, [], [new("3539940816", mode)], null, null, null);
        Check(YuyukoHistory.Select(periods, onlineDay.AddDays(-1), publicStart, Career(totalsForShip))?.Ships.Single().Stats.Xp == 4270 &&
            YuyukoHistory.Select(periods, onlineDay.AddDays(-1), publicStart, Career(totalsForShip with { Planes = 20 }))?.Ships.Single().Stats.Xp == null &&
            YuyukoHistory.Select(periods, onlineDay.AddDays(2), publicStart.AddDays(3), null) == null &&
            YuyukoHistory.Select(periods, onlineDay.AddDays(-1), publicStart.AddHours(-1), null) == null,
            "Only exact ship counters in range can supply missing base XP");
        var snapshotEnd = publicStart.AddDays(1);
        var oldPeriod = new YuyukoHistory.Period(publicStart.AddHours(-1), periods.Single().Ships);
        var scoreSnapshot = new PlayerReports.Recent(publicStart.AddMinutes(-1), snapshotEnd, Career(totalsForShip), true, true);
        YuyukoHistory.Period? WithSnapshot(PlayerReports.Recent recent) => YuyukoHistory.Select(
            [oldPeriod, .. periods], onlineDay.AddDays(-1), snapshotEnd, Career(totalsForShip with { Battles = 8 }), recent);
        var combinedScores = WithSnapshot(scoreSnapshot)!;
        Check(combinedScores.Ships.Single().Stats is { Battles: 4, Xp: null } &&
            combinedScores.VerifiedScores!.Single().Stats is { Battles: 2, Xp: 4270 } &&
            WithSnapshot(scoreSnapshot with { Totals = Career(totalsForShip with { Planes = 20 }) })!.VerifiedScores!.Length == 0 &&
            WithSnapshot(scoreSnapshot with { Totals = scoreSnapshot.Totals with { Id = "124" } })!.VerifiedScores!.Length == 0,
            "Snapshot BXP covers only the matching suffix and never adds extra public battles");
        publicRecord["battleTypeInfoList"]!["PVP"]!["battleInfo"]!["battleInfo"]!["wins"] = 2;
        publicData["recentInfo"] = new JArray(publicRecord);
        Check(YuyukoHistory.Parse(publicData, "asia", "123").Length == 0, "Reject conflicting public ship totals");
        var longRecent = OnlineRecent.Select([new("pvp_solo", chartData, [week])], onlineDay.AddDays(2), 20);
        Check(longRecent?.Modes.Single().Battles == 4, "Online Recent does not count a covered day again inside a weekly bucket");
        var shipTable = OnlineRecent.ParseShips("""
            <table><tr><th>Ship</th><th>Battles</th><th>Avg Frags</th></tr>
            <tr><td><a href="/GlobalReports/Ship/123">Example</a></td><td>2</td><td>1.50</td></tr></table>
            """);
        var scoped = new OnlineRecent.Mode("pvp_solo", chartData, [], shipTable, [], [new("123", chartData, [])]);
        Check(OnlineRecent.Select([scoped], onlineDay, 7)?.Ships.Single().Stats.Frags == 3,
            "Recent uses per-ship frags when the whole source row matches the selected period");
        var earlier = chartData[0] with { From = onlineDay.AddDays(-9), To = onlineDay.AddDays(-9), Battles = 1 };
        var broader = scoped with { DailyShips = [new("123", 3, 4)], Trends = [new("123", [earlier, .. chartData], [])] };
        Check(OnlineRecent.Select([broader], onlineDay, 7)?.Ships.Single().Stats is { Battles: 2, Frags: null },
            "Recent keeps the ship and suppresses frags belonging to a broader period");
        const string monthPage = """
            <title>A · January 2026 | Battle Intel</title><tr><td><a href="/GlobalReports/Player/123/Ship/123">Test</a></td>
            <td>8</td><td>2</td><td>50.00%</td><td>0</td><td><span title="40,123">40k</span></td><td>1.50</td><td>50%</td></tr>
            """;
        var monthStart = new DateOnly(2026, 1, 1);
        var cards = OnlineRecent.ParseMonth(monthPage, "123", monthStart);
        var partialShips = OnlineRecent.Select([broader], onlineDay, 7);
        Check(OnlineRecent.FillMonthFrags(partialShips, cards)?.Ships.Single().Stats.Frags == 3 &&
            OnlineRecent.ParseMonth(monthPage, "124", monthStart).Length == 0 &&
            OnlineRecent.ParseMonth(monthPage, "123", monthStart.AddMonths(-1)).Length == 0 &&
            OnlineRecent.FillMonthFrags(partialShips, [cards.Single() with { AvgDamage = 40127 }])!.Ships.Single().Stats.Frags == null,
            "Monthly frags require matching account, month and ship counters");
        var matchStats = totalsForShip with { Damage = 80246 };
        var paired = scoreSnapshot with { From = publicStart.AddDays(-3), Totals = Career(matchStats) with {
            Ships = [new("123", matchStats)], Modes = [matchStats, matchStats with { Mode = "pvp" }] } };
        Check(OnlineRecent.FillSnapshot(partialShips, paired, "123", snapshotEnd)?.Ships.Single().Stats is
            { Battles: 2, Planes: 21, Frags: 5, Xp: 4270 } &&
            OnlineRecent.FillSnapshot(partialShips, paired, "456", snapshotEnd)?.Ships.Single().Stats.Xp == null &&
            OnlineRecent.FillSnapshot(partialShips, paired, "123", snapshotEnd,
                new YuyukoHistory.Period(publicStart, paired.Totals.Ships))?.Ships.Single().Stats.Xp == null,
            "Matching snapshot fills online aircraft, BXP and frags without doubling shared rows");
        var overlapMode = scoped with { Daily = [.. chartData, chartData[0] with { From = onlineDay, To = onlineDay }] };
        var overlap = OnlineRecent.Select([overlapMode], onlineDay, 7)!;
        var overlappingSnapshot = paired with { From = publicStart };
        Check(OnlineRecent.BeforeSnapshot([overlapMode], overlap, onlineDay, 7, overlappingSnapshot)?.Modes.Single().Battles == 2 &&
            OnlineRecent.BeforeSnapshot([overlapMode], overlap with { Modes = [matchStats with { Battles = 5 }] },
                onlineDay, 7, overlappingSnapshot) == null, "Do not drop earlier battles to attach a newer snapshot");
        var shortWeek = new OnlineRecent.Mode("pvp_solo", chartData, chartData, shipTable, shipTable,
            [new("123", chartData, chartData)]);
        Check(OnlineRecent.Select([shortWeek], onlineDay, 27)?.Ships.Single().Stats.Battles == 2,
            "A one-day weekly bucket and its daily counterpart cannot count the same ship twice");
        var withBxp = OnlineRecent.Select([scoped, scoped with { Name = "pvp_div3" }], onlineDay, 7)!;
        var playedAt = new DateTimeOffset(2026, 1, 1, 1, 30, 0, TimeSpan.Zero);
        var labelsWithBxp = OnlineRecent.ReplayExperience(withBxp,
            [new(1, "123", 1400, 1, playedAt), new(1, "123", 1400, 1, playedAt),
             new(2, "123", 1600, 3, playedAt), new(3, "123", 2000, 1, playedAt.AddHours(1)),
             new(4, "123", 2500, 2, playedAt)]);
        Check(labelsWithBxp.ByMode.Count == 2 && labelsWithBxp.ByMode["pvp_solo"] == "1400 (1/2)" &&
            labelsWithBxp.ByMode["pvp_div3"] == "1600 (1/2)" && labelsWithBxp.ByShip["123"] == "1500 (2/4)",
            "Match BXP by division and ship, deduplicate replays and respect the nightly source cutoff");
        var unmatched = OnlineRecent.ReplayExperience(withBxp,
            [new(1, "123", 1400, 1, playedAt), new(2, "123", 1300, 1, playedAt), new(3, "123", 1200, 1, playedAt)]);
        Check(unmatched.ByMode.Count == 0 && unmatched.ByShip.Count == 0,
            "Leave BXP missing when the replay sample exceeds the corresponding online battle count");
        Check(OnlineRecent.UncoveredReplays(withBxp,
            [new(1, "123", 1400, 1, playedAt), new(2, "123", 1500, 1, playedAt.AddHours(1)),
             new(2, "123", 1500, 1, playedAt.AddHours(1)), new(3, "123", 1700, 2, playedAt)]) == 2,
            "Count local battles once where the provider has no coverage for that day and division");
        Check(new[] { "pvp", "ranked", "brawl", "event", "training", "" }
                .All(mode => ReplayCatalog.RosterSecondaryServer(mode, Server.ASIA, Server.EU) == null) &&
            ReplayCatalog.RosterSecondaryServer("clan", Server.ASIA, Server.EU) == Server.EU &&
            ReplayCatalog.RosterSecondaryServer("ClanBattle", Server.ASIA, Server.ASIA) == null,
            "Only a clan battle can override the enemy realm");
        JArray ResultsRow(int account, string name, int team, int initialDivision)
        {
            var row = new JArray(Enumerable.Range(0, 550).Select(_ => new JValue(0)));
            row[0] = account; row[1] = name; row[6] = team; row[7] = 3298768880L; row[14] = initialDivision;
            row[32] = 2; row[292] = 1; row[293] = 3; row[416] = 1490; row[438] = 87000;
            return row;
        }
        var mine = ResultsRow(40, "PlayerOne", 0, 96);
        var replayResults = new JObject { ["accountDBID"] = 40, ["commonList"] = new JArray(10, 1, 0, 0),
            ["playersPublicInfo"] = new JObject { ["40"] = mine, ["41"] = ResultsRow(41, "Mate", 0, 96),
                ["42"] = ResultsRow(42, "Enemy", 1, 96) } };
        Check(ReplayPostBattle.Decode(replayResults, "PlayerOne", "3298768880") is
            { Outcome: "win", Experience: 1490, Planes: 4, Frags: 2, Division: 2, Damage: 87000 },
            "Post-battle fields are decoded from the exact player's row and team");
        Check(ReplayPostBattle.Decode(replayResults, "OtherPlayer", "3298768880") == null, "Reject another player's results");
        Check(ReplayPostBattle.DecodeParticipantExperience(replayResults, 55, "41", "Mate", "3298768880") is
            { ArenaId: 55, Experience: 1490, Division: 2, Damage: 87000, Frags: 2, Planes: 4, Won: true } &&
            ReplayPostBattle.DecodeParticipantExperience(replayResults, 55, "42", "Mate", "3298768880") == null,
            "Read an exact participant's battle results while rejecting a mismatched account");
        Check(ReplayPostBattle.DecodeParticipantExperience(replayResults, 55, "42", "Enemy", "3298768880") is
            { Won: false, Planes: 4, Experience: 1490 }, "Recent uses the queried player's team for wins");
        VerifyCatalogTransitions(root);
        ReplayParity.VerifyFixture(root, replayResults);
        var scoreboard = ReplayPostBattle.DecodeScoreboard(replayResults)!;
        Check(scoreboard is { OwnerTeam: 0, Winner: 0 } && scoreboard.Players.Length == 3 &&
            scoreboard.Players.Single(player => player.Team == 1) is { Experience: 1490, Damage: 87000, Frags: 2 },
            "The public replay results include both teams and attach BXP to the correct account");
        var boardBenchmarks = JObject.Parse("""{"3298768880":{"average_damage_dealt":87000,"average_frags":2,"win_rate":50}}""");
        var teamReport = BattlePerformance.Build(scoreboard, "pvp", boardBenchmarks);
        Check(teamReport.Allies.TotalDamage == 174000 && teamReport.Allies.Experience.Value == 1490 &&
            Math.Abs(teamReport.Allies.Rating.Value.GetValueOrDefault() - 1650) < 0.00001 &&
            Math.Abs(teamReport.Enemies.Rating.Value.GetValueOrDefault() - 1650) < 0.00001 &&
            BattlePerformance.Build(scoreboard, "cooperative", boardBenchmarks).Allies.Rating.Value == null,
            "Team PR averages player PR using Toolkit's recorder outcome convention and excludes non-rated modes");
        var testBoard = scoreboard with { Players = scoreboard.Players.Select((p, i) => p.Team != scoreboard.OwnerTeam || i == 0
            ? p with { Ship = "3550426544", Damage = 31501, Planes = 3, Spotting = 2811, Potential = 77900 } : p).ToArray() };
        var protectedReport = BattlePerformance.Build(testBoard, "pvp", boardBenchmarks);
        var fullReport = BattlePerformance.Build(testBoard, "pvp", boardBenchmarks, developerMode: true);
        Check(protectedReport.Allies.TotalDamage == 87000 && protectedReport.Allies.Damage is { Total: 1, Value: 87000 } &&
            protectedReport.Allies.Rating.Total == 1 && protectedReport.Enemies.TotalDamage == null &&
            protectedReport.Enemies.Damage.Total == 0 && protectedReport.Allies.Players.Single(p => p.Masked) is
            { Rating: null, Contribution: null, Score: { Damage: null, Spotting: null, Potential: null, Planes: null } },
            "Test ships are masked before aggregates, including an all-test team");
        Check(fullReport.Allies.TotalDamage == 118501 && fullReport.Enemies.TotalDamage == 31501 &&
            fullReport.Enemies.Players.Single() is { Masked: false, Score: { Damage: 31501, Spotting: 2811, Potential: 77900, Planes: 3 } } &&
            TestShips.Mask("4278138640", false) && !TestShips.Mask("999999999", false) && !TestShips.Mask(null, false),
            "Developer mode restores original stats without mutating the replay or guessing from unknown IDs");
        Check(ReplayChat.DivisionMembers(replayResults, new("PlayerOne", "3298768880", ReplayChat.Side.Self))
            .ToHashSet().SetEquals(["PlayerOne", "Mate"]), "Use the recording player's division across channels and exclude the enemy team");
        mine.Add(0);
        Check(ReplayPostBattle.Decode(replayResults, "PlayerOne", "3298768880") == null, "Reject an unknown results schema");
        var benchmarks = JObject.Parse("""
            {"100":{"average_damage_dealt":40000,"average_frags":0.5,"win_rate":50}}
            """);
        var rating = PersonalRating.Calculate([new("100", 2, 1, 80000, 1), new("101", 2, 2, 200000, 4)], benchmarks);
        Check(rating is { Battles: 2, Total: 4 } && Math.Abs(rating.Value - 1150) < 0.0001,
            "Personal Rating uses matched ship benchmarks and tracks how many battles contributed");
        string folder = Path.Combine(root, "replays");
        Directory.CreateDirectory(folder);
        const string valid = """
          {"dateTime":"03.12.2026 22:02:00","playerName":"PlayerOne","mapDisplayName":"Map","vehicles":[{"id":271,"shipId":3539940816,"relation":0,"name":"PlayerOne"}]}
          """;
        string normal = Path.Combine(folder, "normal.wowsreplay");
        string invalid = Path.Combine(folder, "invalid.wowsreplay");
        WriteReplay(normal, valid);
        WriteReplay(invalid, """{"dateTime":}""");
        Check(FileUtils.ReadReplayArenaInfo(normal)["playerName"]?.ToString() == "PlayerOne", "Read a legitimate binary replay");
        Reject(() => FileUtils.ReadReplayArenaInfo(invalid));
        string raw = Path.Combine(root, "arena.json");
        File.WriteAllText(raw, "  " + valid, new UTF8Encoding(true));
        Check(FileUtils.ReadTempArenaInfoFile(raw)["vehicles"]?.Count() == 1, "Accept ordinary UTF-8/BOM JSON");
        FileUtils.ValidateTempArenaInfoFile(raw); // Legacy BOM may use the managed fallback.
        FileUtils.ValidateTempArenaInfoFile(normal);
        File.WriteAllText(raw, valid.Replace("3539940816", "{}"));
        Reject(() => FileUtils.ReadTempArenaInfoFile(raw));
        Reject(() => FileUtils.ValidateTempArenaInfoFile(raw));
        File.WriteAllText(raw, valid.Replace("\"Map\"", "{}"));
        Reject(() => FileUtils.ReadTempArenaInfoFile(raw));
        using (var large = File.Create(raw)) large.SetLength(FileUtils.MaxArenaBytes + 1);
        Reject(() => FileUtils.ReadTempArenaInfoFile(raw));
        Check(ReplayCatalog.Scan(root).Count == 1, "A bad replay is isolated");
        WriteReplay(invalid, valid.Replace("22:02:00", "22:04:00"));
        Check(ReplayCatalog.Scan(root).Count == 2, "A replaced replay is reindexed");
        string arenaPath = Path.Combine(folder, "tempArenaInfo.json");
        using (var watcher = new ArenaWatcher())
        {
            watcher.SetGamePath(root);
            var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            watcher.Changed += () => changed.TrySetResult();
            Check(watcher.ScanDue(), "Initial scan arms the arena watcher");
            File.WriteAllText(arenaPath, new string(' ', valid.Length));
            Check(changed.Task.Wait(TimeSpan.FromSeconds(3)) && watcher.ScanDue(), "New arena wakes the lookup before fallback polling");
            var stamp = File.GetLastWriteTimeUtc(arenaPath);
            Check(watcher.FindLatest(onlyNew: true) == null, "An incomplete live arena is not marked as read");
            File.WriteAllText(arenaPath, valid);
            File.SetLastWriteTimeUtc(arenaPath, stamp);
            Check(watcher.FindLatest(onlyNew: true) == arenaPath && watcher.FindLatest(onlyNew: true) == null,
                "Retry an incomplete live arena even when file size and timestamp are unchanged");
        }
        VerifyArchivedReplayLog(root, valid);

        string catalog = Path.Combine(AppContext.BaseDirectory, "Resources", "Json", "ships.json");
        ShipInfoUtils.ReadShipInfoFile(catalog);
        var prefs = WaterQuality.Properties.Settings.Default;
        bool oldAliases = prefs.TraditionalShipAliases;
        prefs.TraditionalShipAliases = false;
        Check(ShipInfoUtils.GetShipNameByID("3539940816", Language.ZH_TW) == "故土", "Rodina Traditional Chinese");
        Check(ShipInfoUtils.GetShipNameByID("3298768880", Language.ZH_TW) == "新澤西 • 黑龍", "New Jersey BF uses its requested Traditional Chinese name");
        Check(ShipInfoUtils.GetShipNameByID("3539940816", Language.EN_US) == "Rodina", "Rodina original name");
        for (int i = 0; i < 50; i++)
        {
            Check(ShipInfoUtils.ToTraditionalChinese("乌特勒支") == "烏特勒支",
                "Windows conversion copies only the reported character count");
            Check(ShipInfoUtils.GetShipNameByID("4284397328", Language.ZH_TW) == "烏特勒支", "Utrecht uses only the converted characters");
            Check(ShipInfoUtils.GetShipNameByID("4284364112", Language.ZH_TW) == "七月二十日", "20 de Julio uses only the converted characters");
        }
        Check(ShipInfoUtils.FindArchivedShipId("濟南") == "4179539152", "Legacy Traditional Chinese names resolve without a replay");
        Check(ShipInfoUtils.FindArchivedShipId("藏王(Zao)") == "4259231440", "A legacy bilingual alias identifies the ship");
        Check(ShipInfoUtils.FindArchivedShipId("Lushun\u00a0B") == "3340645584", "Archive names support accents and non-breaking spaces");
        var recoveredRows = HistoryStore.Decode("""
            [[["[TAG] LocalPlayer","濟南"],["[TAG] RecoverFromReplay","Unknown Ship"]],[["Opponent","Original custom ship"]]]
            """);
        var archiveArena = JObject.Parse("""
            {"vehicles":[{"name":"RecoverFromReplay","relation":1,"shipId":3529455600},
                         {"name":"LocalPlayer","relation":2,"shipId":4284364112}]}
            """);
        ArchivedShips.Restore(recoveredRows, Language.ZH_TW, archiveArena);
        Check(HistoryRow.FromCells(recoveredRows[0][0]) is { Ship: "濟南", ShipId: "4179539152", Tier: "10", ShipType: "Cruiser" },
            "Local legacy rows recover exact name, tier and icon by alias without crossing teams");
        Check(HistoryRow.FromCells(recoveredRows[0][1]) is { ShipId: "3529455600", Tier: "10", ShipType: "Battleship" },
            "A matching replay provides the authoritative ship ID");
        Check(recoveredRows[1][0][1] == "Original custom ship", "Preserve the recorded name for unknown ships");
        prefs.TraditionalShipAliases = oldAliases;
        Check(RosterOrdering.GroupShips(new[] { ("a", "Ship1"), ("b", "Ship2"), ("c", "Ship1") }, row => row.Item2)
            .Select(row => row.Item1).SequenceEqual(new[] { "a", "c", "b" }), "Identical ships stay adjacent");
        var a = new Player("Alpha", Server.ASIA, "0", "3539940816") { AccountWinrate = 0.5, DevastatingStrikeCount = 202, Karma = -1, CurrentKarma = 44 };
        var b = new Player("Bravo", Server.ASIA, "1", "3539940816") { AccountWinrate = 0.5 };
        var analysisRoster = new[] { 0.2, 0.5, 0.6 }.Select(rate => new Player("Captain", Server.ASIA, "1", "3539940816")
            { Battles = 10, AccountWinrate = rate, WeightedWinrate = rate }).Append(b).ToArray();
        var analyzed = Battlefield.AnalyzeTeam(analysisRoster);
        Check(analyzed is { Players: 4, Rated: 3, Median: 0.5, MeanDamage: null } &&
            Math.Abs(analyzed.Mean!.Value - 1.3 / 3) < 1e-8,
            "Battle analysis distinguishes median from mean and excludes unavailable ratings");
        Check(RosterOrdering.CompareWinrate(a, b, false) == 0, "Equal statistics compare equal");
        Check(new Battlefield("history", DateTimeOffset.UtcNow, new() { a, b }, archived: true).EnemyAvgAccountWinrate == -1,
            "Empty team has a missing value");

        using (var db = LegacySqliteFixture.Open(Path.Combine(root, "regression.db"), false))
        using (var command = db.CreateCommand())
        {
            command.CommandText = "SELECT 1";
            Check((long)command.ExecuteScalar()! == 1, "SQLite provider works with the upgraded platform");
        }
        string reportDb = Path.Combine(root, "report-cache.db");
        var oldReport = new HistoryStore.CachedReport(new HistoryStore.ReportKey("2025-01-02 15:00:00", "PLAYERONE", "ASIA"),
            "large-replay:version", new ReplayPostBattle.Result("win", 84000, 1, 1510, 0, 2));
        HistoryStore.SaveReports(reportDb, [oldReport]);
        Check(HistoryStore.ReadReports(reportDb).GetValueOrDefault(oldReport.Key) == oldReport,
            "Older reports survive reopening with the full statistics and their replay revision");
        var anotherRealm = oldReport with { Key = oldReport.Key with { Region = "EU" }, Report = oldReport.Report with { Outcome = "loss" } };
        HistoryStore.SaveReports(reportDb, [anotherRealm]);
        Check(HistoryStore.ReadReports(reportDb).Count == 2, "Account regions retain separate saved battle reports");
        var emptyScan = new HistoryStore.EmptyReplay(normal, "rev1", "PlayerOne", "1");
        Check(HistoryStore.ReadEmptyReplays(reportDb).Count == 0, "Existing history needs no scan cache migration");
        HistoryStore.SaveEmptyReplays(reportDb, [emptyScan]);
        var emptyScans = HistoryStore.ReadEmptyReplays(reportDb);
        Check(emptyScans.Contains(emptyScan) && !emptyScans.Contains(emptyScan with { Revision = "rev2" }) &&
            !emptyScans.Contains(emptyScan with { Player = "Other" }) && !emptyScans.Contains(emptyScan with { Ship = "2" }),
            "Only an identical replay, revision, owner and ship can skip background decoding");
        HistoryStore.SaveEmptyReplays(reportDb, []);
        Check(HistoryStore.ReadEmptyReplays(reportDb).Count == 0 && HistoryStore.ReadReports(reportDb)[oldReport.Key] == oldReport,
            "Pruning the empty replay cache leaves confirmed reports intact");
        var missingFile = Path.Combine(folder, "missing.wowsreplay");
        Check(ReplayPostBattle.Read(missingFile, "v1", "PlayerOne", "1") == null &&
            !ReplayPostBattle.ScannedWithoutResult(missingFile, "v1", "PlayerOne", "1"),
            "A missing or inaccessible replay remains retryable");
        string playersDb = Path.Combine(root, "players.db");
        var favorite = new PlayerReports.Favorite("Example_Player", Server.ASIA);
        PlayerReports.SetFavorite(favorite, true, playersDb);
        PlayerReports.SetFavorite(favorite with { Name = "example_player" }, true, playersDb);
        PlayerReports.SetFavorite(favorite with { Region = Server.EU }, true, playersDb);
        Check(PlayerReports.Favorites(playersDb).Length == 2, "Favorites persist and deduplicate by name and realm");
        PlayerReports.SetFavorite(favorite, false, playersDb);
        Check(PlayerReports.Favorites(playersDb).Single().Region == Server.EU, "Removing a favorite preserves the other realm");
        var start = new DateOnly(2026, 12, 1);
        var before = new ReplayStatsClient.AccountMode("pvp", 4, 2, 100, 4, 40, null);
        var after = before with { Battles = 6, Wins = 3, Damage = 240, Xp = 90 };
        var savedPlayer = new ReplayStatsClient.AccountTotals("123", false, [before], [new("321", before)], null, null, null);
        var currentPlayer = savedPlayer with { Modes = [after], Ships = [new("321", after)] };
        var lookupTime = new DateTimeOffset(start.ToDateTime(TimeOnly.MinValue));
        var encounters = new List<(Server, string)>();
        var tracker = new RosterHistory((realm, id, _) =>
        {
            encounters.Add((realm,id));
            return Task.FromResult(id != "99" || encounters.Count(row => row.Item2 == id) > 1);
        }, TimeSpan.Zero);
        var encounterRoster = Enumerable.Range(1,24).Select(i => new Player($"player{i}", i <= 12 ? Server.ASIA : Server.EU,
            i == 1 ? "0" : i <= 12 ? "1" : "2", "123") { ID = i.ToString() }).ToList();
        encounterRoster.AddRange([encounterRoster[0],new Player("hidden", Server.ASIA,"1","123") { ID="777",IsHidden=true },
            new Player(":bot:",Server.EU,"2","123") { ID="778" },new Player("missing",Server.ASIA,"1","123")]);
        tracker.Record(encounterRoster,DateTimeOffset.Now.AddDays(-2)).GetAwaiter().GetResult();
        Check(encounters.Count == 0, "Old archives are not enrolled");
        tracker.Record(encounterRoster,DateTimeOffset.Now).GetAwaiter().GetResult();
        tracker.Record(encounterRoster,DateTimeOffset.Now).GetAwaiter().GetResult();
        Check(encounters.Count == 24 && encounters.Distinct().Count() == 24 &&
            encounters.Contains((Server.ASIA,"1")) && encounters.Contains((Server.EU,"24")), "Distinct players on both sides, bots and hidden profiles excluded");
        tracker.Record([new Player("retry",Server.NA,"2","123") { ID="99" }],DateTimeOffset.Now).GetAwaiter().GetResult();
        Check(encounters.Count == 26, "A failed request gets one retry");
        var cloudBaseline = new SharedHistory.Snapshot("asia", "123", lookupTime.AddHours(-8).ToUnixTimeSeconds(),
            [[0, 0, 4, 2, 100, 4, 40, 11], [321, 0, 4, 2, 100, 5, 40, 11]]);
        var withPlanes = currentPlayer with { Modes = [after with { Planes = 20 }], Ships = [new("321", after with { Planes = 20 })] };
        var cloudDelta = SharedHistory.Parse(cloudBaseline, Server.ASIA, withPlanes, lookupTime, 1)?.Report?.Totals;
        Check(cloudDelta?.Modes.Single() is { Battles: 2, Wins: 1, Damage: 140, Xp: 50, Planes: 9, Frags: 0 } &&
            cloudDelta.Ships.Single().Stats is { Xp: 50, Planes: 9, Frags: null }, "Shared snapshot computes public counters separately");
        Check(SharedHistory.Parse(cloudBaseline, Server.EU, withPlanes, lookupTime, 1) == null &&
            SharedHistory.Parse(cloudBaseline, Server.ASIA, withPlanes with { Hidden = true }, lookupTime, 1) == null &&
            SharedHistory.Parse(cloudBaseline, Server.ASIA, withPlanes with { Id = "124" }, lookupTime, 1) == null &&
            SharedHistory.Parse(cloudBaseline, Server.ASIA, withPlanes, lookupTime.AddDays(2), 1) == null &&
            SharedHistory.Parse(cloudBaseline with { rows = [..cloudBaseline.rows, cloudBaseline.rows[1]] }, Server.ASIA, withPlanes, lookupTime, 1) == null,
            "Reject unrelated, private, stale and duplicate shared counters");
        PlayerReports.Capture(Server.ASIA, savedPlayer, start, playersDb);
        PlayerReports.Capture(Server.ASIA, currentPlayer, start, playersDb);
        PlayerReports.Capture(Server.ASIA, currentPlayer, start.AddDays(1), playersDb);
        Check(NativeStatistics.TryComparePlayerSnapshot(currentPlayer, savedPlayer, out var nativeComparison) &&
            nativeComparison?.Modes.Single() is { Battles: 2, Wins: 1, Damage: 140, Xp: 50 },
            "Native recent counter comparison preserves the verified difference");
        var recentPlayer = PlayerReports.Compare(Server.ASIA, currentPlayer, start.AddDays(1), 7, playersDb);
        Check(recentPlayer?.Totals.Modes.Single() is { Battles: 2, Wins: 1, Damage: 140, Xp: 50, Planes: null } &&
            recentPlayer.Totals.Ships.Single().Stats.Battles == 2,
            "Recent computes differences from the first saved lookup and preserves missing metrics");
        Check(PlayerReports.Compare(Server.EU, currentPlayer, start.AddDays(1), 7, playersDb) == null &&
            PlayerReports.Compare(Server.ASIA, currentPlayer, start.AddDays(1), 1, playersDb) == null,
            "Recent does not borrow a baseline from a different realm or date range");
        var importedDb = Path.Combine(root, "isac-import.db");
        var importFolder = Directory.CreateDirectory(Path.Combine(root, "asia")).FullName;
        var exportPath = Path.Combine(importFolder, "123.json");
        var observed = new DateTimeOffset(2026, 12, 6, 18, 0, 0, TimeSpan.FromHours(8));
        var baseline = observed.AddHours(-23);
        File.WriteAllText(exportPath, """
            {"last_update_at":EPOCH,"last_request":{"Normal":EPOCH},
              "data":{"EPOCH":{"321":{"pvp":{
                "battles_count":4,"wins":2,"damage_dealt":100,"frags":4,"original_exp":40,"planes_killed":2
              }}}}}
            """.Replace("EPOCH", baseline.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture)));
        var livePlayer = currentPlayer with { Modes = [after with { Frags = 7, Planes = 5 }],
            Ships = [new("321", after with { Frags = 7, Planes = 5 })] };
        Check(PlayerReports.ImportIsac(exportPath, Server.ASIA, livePlayer, observed, importedDb) == 1 &&
            PlayerReports.ImportIsac(exportPath, Server.ASIA, livePlayer, observed, importedDb) == 0,
            "Native ISAC history imports once from the matching account and region folder");
        var fromIsac = PlayerReports.Compare(Server.ASIA, livePlayer, observed, 1, importedDb);
        Check(fromIsac?.From == baseline && fromIsac.Totals.Ships.Single().Stats is
            { Battles: 2, Xp: 50, Planes: 3, Frags: 3 }, "Vortex Recent compares the preceding 24 hours with imported ship counters");
        var missingXp = livePlayer with { Modes = [livePlayer.Modes[0] with { Xp = null }] };
        Check(PlayerReports.Compare(Server.ASIA, missingXp, observed, 1, importedDb)?.Totals.Modes.Single().Xp == 50 &&
            NativeStatistics.ProjectCareerFleet(missingXp.Modes, [])?.Modes.Single() is { Xp: null },
            "Recent restores missing account XP from matching ship counters only");
        bool wrongRegion = false;
        try { PlayerReports.ImportIsac(exportPath, Server.EU, livePlayer, observed, importedDb); }
        catch (InvalidDataException) { wrongRegion = true; }
        Check(wrongRegion, "A raw ISAC file cannot be imported under another realm");
        var sameDayDb = Path.Combine(root, "same-day-snapshots.db");
        var firstLookup = new DateTimeOffset(start.ToDateTime(new TimeOnly(8, 0)));
        var secondLookup = firstLookup.AddHours(1);
        PlayerReports.Capture(Server.ASIA, savedPlayer, firstLookup, sameDayDb);
        Check(PlayerReports.Compare(Server.ASIA, savedPlayer, firstLookup, 1, sameDayDb) == null,
            "A first lookup cannot act as its own starting point");
        PlayerReports.Capture(Server.ASIA, currentPlayer, secondLookup, sameDayDb);
        PlayerReports.Capture(Server.ASIA, currentPlayer with { Clan = "[NEW]", Karma = 7 }, secondLookup.AddMinutes(1), sameDayDb);
        using (var stored = LegacySqliteFixture.Open(sameDayDb, true))
        using (var query = stored.CreateCommand())
        {
            query.CommandText = "SELECT COUNT(*) FROM player_snapshots";
            Check((long)query.ExecuteScalar()! == 2, "Capture retains changed same-day counters and deduplicates identity-only changes");
        }
        var zero = PlayerReports.Compare(Server.ASIA, currentPlayer, secondLookup.AddDays(1), 1, sameDayDb);
        Check(zero is { PartialWindow: false } && zero.From == secondLookup &&
            zero.Totals.Modes.Single().Battles == 0, "A rolling comparison can verify zero new battles within an exact 24-hour window");
        var selectable = PlayerReports.SavedSnapshots(Server.ASIA, currentPlayer.Id, secondLookup.AddMinutes(5), sameDayDb);
        Check(selectable.Length == 2 && selectable[0].Timestamp == secondLookup && selectable[1].Timestamp == firstLookup &&
            selectable[1].Battles == before.Battles &&
            PlayerReports.CompareFrom(Server.ASIA, currentPlayer, secondLookup.AddMinutes(5), selectable[1], sameDayDb)
                ?.Totals.Modes.Single().Battles == 2 &&
            PlayerReports.CompareFrom(Server.ASIA, currentPlayer, secondLookup.AddMinutes(5), selectable[0], sameDayDb)
                ?.Totals.Modes.Single().Battles == 0 &&
            PlayerReports.SavedSnapshots(Server.EU, currentPlayer.Id, secondLookup.AddMinutes(5), sameDayDb).Length == 0,
            "Snapshot selection compares the exact point and isolates account regions");
        var partial = PlayerReports.Compare(Server.ASIA, currentPlayer, secondLookup.AddHours(23.5), 1, sameDayDb);
        Check(partial is { PartialWindow: true } && partial.From == secondLookup &&
            partial.Totals.Modes.Single().Battles == 0, "A later baseline marks the uncovered beginning of the period");
        Check(OnlineRecent.PreferOnline(partial, recentOnline) && !OnlineRecent.PreferOnline(zero, recentOnline) &&
            !OnlineRecent.PreferOnline(partial, null),
            "A recent online history supersedes a partial zero, while a complete zero remains authoritative");
        var resetDb = Path.Combine(root, "counter-reset.db");
        PlayerReports.Capture(Server.ASIA, savedPlayer with { Modes = [before with { Battles = 20 }] }, firstLookup, resetDb);
        PlayerReports.Capture(Server.ASIA, savedPlayer with { Modes = [before, before] }, firstLookup.AddMinutes(1), resetDb);
        using (var stored = LegacySqliteFixture.Open(resetDb, false))
        using (var query = stored.CreateCommand())
        {
            query.CommandText = "INSERT INTO reports SELECT region,id,'2026-12-01-invalid',totals FROM player_snapshots LIMIT 1";
            query.ExecuteNonQuery();
        }
        PlayerReports.Capture(Server.ASIA, savedPlayer, secondLookup, resetDb);
        var recovered = PlayerReports.Compare(Server.ASIA, currentPlayer, secondLookup.AddMinutes(20), 1, resetDb);
        Check(recovered?.From == secondLookup && recovered.Totals.Modes.Single().Battles == 2,
            "An incompatible baseline does not hide a later usable snapshot");
        Check(PlayerReports.SavedSnapshots(Server.ASIA, currentPlayer.Id, secondLookup.AddDays(5), resetDb).Length == 2,
            "Do not offer snapshots with corrupt timestamps or duplicate counters");
        var incompleteDb = Path.Combine(root, "incomplete-ship-snapshot.db");
        var incomplete = savedPlayer with { Modes = [before with { Battles = 7 }] };
        PlayerReports.Capture(Server.ASIA, incomplete, firstLookup, incompleteDb);
        var mixed = currentPlayer with
        {
            Modes = [after with { Battles = 11 }],
            Ships = [new("321", after), new("322", after with { Battles = 5 })]
        };
        var subset = PlayerReports.Compare(Server.ASIA, mixed, secondLookup, 1, incompleteDb);
        Check(subset?.Totals is { } partialTotals && partialTotals.Modes.Single().Battles == 4 &&
            partialTotals.Ships.Single() is { ShipId: "321", Stats.Battles: 2 },
            "A missing historical ship row is not treated as a new ship while a confirmed ship delta stays available");
        var newRows = new[] { new[] { HistoryRow.FromPlayer(a).Cells() }, Array.Empty<string[]>() };
        Check(HistoryStore.Decode(HistoryStore.Encode(newRows))[0][0][16] == "202", "Versioned history retains achievements");
        Check(HistoryStore.Decode("""[[["P","Ship","100","50","100","10","50","90","0"]],[]]""")[0][0][8] == "0",
            "Read old SQLite JSON row shape");
        Check(HistoryRow.FromCells(newRows[0][0]).CurrentKarma == "44", "Export projection retains supplemental karma");
        Check(HistoryStore.CsvCell("  =1").StartsWith("\"'"), "CSV formula-prefixed text is guarded");

        var profile = WoWsNumbers.Profile(Server.ASIA, "Test Player", "2012345678");
        Check(profile?.AbsoluteUri == "https://asia.wows-numbers.com/player/2012345678%2CTest%20Player/", "Open the correct regional profile");
        Check(WoWsNumbers.ReadRecordedProfile(profile?.AbsoluteUri) == (Server.ASIA, "2012345678"), "Read an imported account identity");
        Check(WoWsNumbers.ReadRecordedProfile("https://asia.wows-numbers.com.example/player/2012345678,Test/").Id == null,
            "Ignore unrelated profile links");
        a.ID = "2012345678";
        Check(HistoryRow.FromCells(HistoryStore.Decode(HistoryStore.Encode(new[] {
            new[] { HistoryRow.FromPlayer(a).Cells() }, Array.Empty<string[]>() }))[0][0])
            is { AccountId: "2012345678", AccountServer: "ASIA" }, "Keep player identity in history");

        var release = JObject.Parse("""
            {"tag_name":"v2.2.1","assets":[{"name":"water-quality-windows-x64-lite.zip","size":1024,
             "digest":"sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef",
             "browser_download_url":"https://github.com/Acce1erator-1215/water-quality/releases/download/v2.2.1/water-quality-windows-x64-lite.zip"}]}
            """);
        Check(ApplicationUpdate.Select(release, new Version(2, 2, 0), lite: true)?.Version == new Version(2, 2, 1),
            "Select the latest verified package for the installed edition");
        Check(ApplicationUpdate.Select(release, new Version(2, 2, 1), lite: true) == null, "Do not reinstall the same version");
        VerifyReleaseManifest(release);
        var issueUrl = WaterQuality.ConfigWindow.IssueReportUrl("問題描述\n\n程式版本 {0}", new Version(2, 4, 7));
        Check(issueUrl.Host == "github.com" && issueUrl.AbsolutePath == $"/{ApplicationUpdate.Repository}/issues/new" &&
            Uri.UnescapeDataString(issueUrl.Query) == "?body=問題描述\n\n程式版本 2.4.7",
            "The issue draft opens the project form with an encoded localized body and application version");
        string installation = Directory.CreateDirectory(Path.Combine(root, "installed")).FullName;
        string payload = Directory.CreateDirectory(Path.Combine(root, "payload")).FullName;
        File.WriteAllText(Path.Combine(installation, "README.txt"), "old");
        File.WriteAllText(Path.Combine(installation, "placement.config"), "user");
        File.WriteAllText(Path.Combine(payload, "README.txt"), "new");
        ApplicationUpdate.InstallFiles(payload, installation, Path.Combine(root, "backup"));
        Check(File.ReadAllText(Path.Combine(installation, "README.txt")) == "new" &&
            File.ReadAllText(Path.Combine(installation, "placement.config")) == "user", "Preserve user files when updating");

        VerifyUpdateRecovery(root, installation, payload);
        VerifyAdaptiveDownload(root);

        var fake = new ReplayStatsClient((url, _) =>
        {
            if (url.Contains("search/"))
                return Task.FromResult(JObject.Parse("""{"status":"ok","data":[{"name":"PlayerOne","spa_id":"1"}]}"""));
            if (url.Contains("/clans/"))
                return Task.FromResult(JObject.Parse("""{"status":"ok","data":{"clan":{"tag":"DEMO","id":404,"color":1024991}}}"""));
            if (url.Contains("/ships/")) throw new HttpRequestException("Simulated missing ship service");
            return Task.FromResult(JObject.Parse("""{"status":"ok","data":{"1":{"statistics":{"basic":{"karma":21},"pvp":{"battles_count":10,"wins":6,"damage_dealt":500000}}}}}"""));
        });
        var fetched = fake.QueryRoster((JArray)JObject.Parse(valid)["vehicles"]!, Server.ASIA, null, true).GetAwaiter().GetResult();
        Check(!fetched.Complete && fetched.Players.Single() is { Karma: 21, AccountWinrate: 0.6, ClanTag: "[DEMO]", ClanID: "404", ShipWinrate: -1 },
            "One unavailable endpoint preserves usable fields and marks the roster partial");
        int fleets = 0, profiles = 0;
        var fleetClient = new ReplayStatsClient((url, _) =>
        {
            if (url.Contains("search/")) return Task.FromResult(JObject.Parse("""{"status":"ok","data":[{"name":"PlayerOne","spa_id":"1"}]}"""));
            if (url.EndsWith("/ships/pvp/"))
            {
                fleets++;
                return Task.FromResult(JObject.Parse("""{"status":"ok","data":{"1":{"statistics":{"100":{"pvp":{"battles_count":2,"wins":1,"original_exp":2300,"planes_killed":3}}}}}}"""));
            }
            profiles++;
            return Task.FromResult(JObject.Parse("""{"status":"ok","data":{"1":{"statistics":{"pvp":{"battles_count":2,"wins":1}}}}}"""));
        });
        for (int i = 0; i < 2; i++)
        {
            var totals = fleetClient.QueryAccountTotals(Server.ASIA, "PlayerOne", default, false).GetAwaiter().GetResult();
            Check(totals?.Modes.Single().Xp == 2300 && totals.Ships.Single().Stats.Planes == 3,
                "Fleet projection preserves BXP and planes");
        }
        Check(fleets == 1 && profiles == 1, "Projected fleet statistics avoid repeated downloads");
        fleetClient.ClearCache();
        fleetClient.QueryAccountTotals(Server.ASIA, "PlayerOne", default, false).GetAwaiter().GetResult();
        Check(fleets == 2 && profiles == 2, "Explicit refresh clears projected statistics and account replies");
        const string fleetResponse = """
            {"status":"ok","data":{"1":{"statistics":{
              "100":{"pvp":{"battles_count":9,"wins":7,"damage_dealt":500000,"frags":3,"original_exp":11990,
                       "premium_exp":16000,"planes_killed":0,"max_exp":2345,"unused":[123]},
                     "pvp_solo":{"wins":3,"battles_count":4,"frags":-1}},
              "101":{"pvp_div2":{"battles_count":4,"wins":2},"pvp_div3":{"battles_count":1,"wins":2}},
              "102":{"pvp":{"battles_count":0,"wins":0}},
              "103":{"pvp":{"battles_count":"2","wins":1}}
            }}}}
            """;
        var classicFleet = NativeStatistics.DecodeCareerFleet(fleetResponse, "1");
        var projected = ReplayStatsClient.ParseFleet(fleetResponse, "1");
        Check(projected.Length == 3 && classicFleet != null && projected.SequenceEqual(classicFleet) &&
            ReplayStatsClient.CalculateCareerRating(classicFleet, benchmarks, 9) ==
            ReplayStatsClient.CalculateCareerRating(projected, benchmarks, 9), "Fleet projection preserves counters and PR");
        Check(ReplayStatsClient.ParseFleet(fleetResponse, "2").Length == 0 &&
            ReplayStatsClient.ParseFleet(fleetResponse.Replace("\"statistics\"", "\"hidden_profile\":true,\"statistics\""), "1").Length == 0,
            "Fleet projection respects hidden or missing accounts");
        var malformedCareer = new ReplayStatsClient((_, _) => Task.FromResult(JObject.Parse(
            """{"status":"ok","data":{"1":{"statistics":{"100":{"pvp":{"battles_count":10000000000000000000,"wins":1}}}}}}""")));
        Check(malformedCareer.QueryCareerRating(Server.ASIA, "PlayerOne", "1", 1, benchmarks, CancellationToken.None)
            .GetAwaiter().GetResult() == null, "An out-of-range counter leaves career PR unavailable without faulting the lookup");
        var twoSides = JArray.Parse("""
            [{"name":"Ally","relation":0,"shipId":"1"},{"name":"Enemy","relation":2,"shipId":"1"}]
            """);
        VerifyRosterProgress(twoSides, fleetResponse, benchmarks).GetAwaiter().GetResult();
        var splitRealm = new ReplayStatsClient((url, _) => Task.FromResult(JObject.Parse(url switch
        {
            _ when url.Contains("search/") && !url.Contains("worldofwarships.asia") => """{"status":"ok","data":[]}""",
            _ when url.EndsWith("search/Enemy") => """{"status":"ok","data":[{"name":"Enemy","spa_id":"2"}]}""",
            _ when url.EndsWith("search/Ally") => """{"status":"ok","data":[{"name":"Ally","spa_id":"1"}]}""",
            _ when url.EndsWith("/1/") => """{"status":"ok","data":{"1":{"statistics":{"pvp":{}}}}}""",
            _ when url.EndsWith("/2/") => """{"status":"ok","data":{"2":{"statistics":{"pvp":{"battles_count":10,"wins":6,"damage_dealt":500000}}}}}""",
            _ => """{"status":"not_found"}"""
        })));
        var ordinary = splitRealm.QueryRoster(twoSides, Server.ASIA,
            ReplayCatalog.RosterSecondaryServer("pvp", Server.ASIA, Server.EU), false).GetAwaiter().GetResult();
        Check(ordinary.Complete && ordinary.Players[1] is { Server: Server.ASIA, AccountWinrate: 0.6 },
            "A secondary realm setting does not break ordinary enemy statistics");
        var missing = splitRealm.QueryRoster(twoSides, Server.ASIA, Server.EU, false).GetAwaiter().GetResult();
        Check(!missing.Complete && missing.Players[1] is { Name: "Enemy", Battles: -1 },
            "An unresolved player stays visible and the roster is marked partial");
        var noBattles = new Battlefield("history", DateTimeOffset.UtcNow, ordinary.Players, archived: true);
        Check(noBattles.AllyAvgAccountWinrate == -1 && noBattles.AllyAvgDamage == -1 &&
            noBattles.EnemyAvgAccountWinrate == 0.6, "Zero-battle profiles do not skew team performance");
        bool canceled = false;
        try { fake.QueryRoster((JArray)JObject.Parse(valid)["vehicles"]!, Server.ASIA, null, true, new CancellationToken(true)).GetAwaiter().GetResult(); }
        catch (OperationCanceledException) { canceled = true; }
        Check(canceled, "An obsolete request is canceled");
        VerifyHistoryUpgrade();
        if (args.Length == 1)
        {
            int total = Directory.EnumerateFiles(Path.Combine(args[0], "replays"), "*.wowsreplay", SearchOption.AllDirectories).Count();
            var replays = ReplayCatalog.Scan(args[0]);
            Console.WriteLine($"Local game replay headers accepted: {replays.Count}/{total}");
            var results = replays.Where(replay => HistoryResults.IsRandom(replay.MatchGroup))
                .OrderByDescending(replay => replay.Stamp, StringComparer.Ordinal).Take(24)
                .Select(replay => ReplayPostBattle.Read(replay.Path, replay.Revision, replay.Player, replay.Ship))
                .OfType<ReplayPostBattle.Result>().ToArray();
            Console.WriteLine($"Local Random Battle reports decoded: {results.Length}/24, base XP: {results.Count(row => row.Experience != null)}, " +
                $"planes: {results.Count(row => row.Planes != null)}, division: {results.Count(row => row.Division != null)}");
        }
        Console.WriteLine("Regression checks passed.");
    }

    private static bool HasVisibleCell(DependencyObject parent, string value, Color? color = null)
    {
        if (parent is TextBlock cell && cell.Text == value && cell.Visibility == Visibility.Visible &&
            (color == null || cell.Foreground is SolidColorBrush ink && ink.Color == color)) return true;
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
            if (HasVisibleCell(VisualTreeHelper.GetChild(parent, index), value, color)) return true;
        return false;
    }

    // Give the server a fast first byte and a slow body, as seen with large public fleets.
    private static async Task VerifySlowFleet()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        using var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var download = NetworkUtils.GetFleet($"http://{listener.LocalEndpoint}/ships/pvp/", timeout.Token);
        using var peer = await listener.AcceptTcpClientAsync(timeout.Token);
        using var stream = peer.GetStream();
        using var reader = new StreamReader(stream);
        while (await reader.ReadLineAsync(timeout.Token) is { Length: > 0 }) { }
        const string json = """
            {"status":"ok","data":{"1":{"statistics":{"100":{"pvp":{"battles_count":8,"wins":5,"damage_dealt":320000,"frags":8}}}}}}
            """;
        await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Length: {json.Length}\r\nConnection: close\r\n\r\n{json[0]}"), timeout.Token);
        await Task.Delay(TimeSpan.FromSeconds(13), timeout.Token);
        await stream.WriteAsync(Encoding.ASCII.GetBytes(json[1..]), timeout.Token);
        var ships = ReplayStatsClient.ParseFleet(await download, "1");
        Check(ships.Length == 1 && ships[0].Stats.Battles == 8 && !listener.Pending(),
            "A slow fleet body completes on the first attempt without losing counters");
        Console.WriteLine("Slow fleet passed (13 s body, one request).");
    }

    private sealed class RosterUpdates : IProgress<(int Index, Player Player)>
    {
        public readonly System.Collections.Concurrent.ConcurrentQueue<(int Index, Player Player)> Rows = new();
        public void Report((int Index, Player Player) row) => Rows.Enqueue(row);
    }

    private static async Task VerifyRosterProgress(JArray sides, string fleetResponse, JObject benchmarks)
    {
        var slow = new TaskCompletionSource<JObject>(TaskCreationOptions.RunContinuationsAsynchronously);
        var updates = new RosterUpdates();
        var client = new ReplayStatsClient((url, _) => url.EndsWith("/1/") ? slow.Task :
            Task.FromResult(JObject.Parse(url switch
            {
                _ when url.EndsWith("search/Ally") => """{"status":"ok","data":[{"name":"Ally2","spa_id":"3"},{"name":"Ally","spa_id":"1","hidden":false,"statistics":{"pvp":{"battles_count":10,"wins":6}}}]}""",
                _ when url.EndsWith("search/Enemy") => """{"status":"ok","data":[{"name":"Enemy","spa_id":"2","hidden":true,"statistics":{"pvp":{"battles_count":20,"wins":18}}}]}""",
                _ when url.EndsWith("/2/") => """{"status":"ok","data":{"2":{"hidden_profile":true}}}""",
                _ => """{"status":"not_found"}"""
            })));
        using var obsolete = new CancellationTokenSource();
        var pending = client.QueryRoster(sides, Server.ASIA, Server.EU, true, obsolete.Token, progress: updates);
        Check(!pending.IsCompleted && updates.Rows.Count == 2 &&
            updates.Rows.First() is { Index: 0, Player: { ID: "1", Battles: 10, AccountWinrate: 0.6, AccountAvgDamage: -1 } } &&
            updates.Rows.Last() is { Index: 1, Player: { Server: Server.EU, IsHidden: true, Battles: -1 } },
            "Exact public records and hidden opponents appear independently of a slow profile");
        obsolete.Cancel();
        try { await pending; throw new InvalidOperationException("Stale lookup was committed"); }
        catch (OperationCanceledException) { }
        var fresh = client.QueryRoster(sides, Server.ASIA, Server.EU, true);
        slow.SetResult(JObject.Parse("""{"status":"ok","data":{"1":{"statistics":{"pvp":{"battles_count":11,"wins":7,"damage_dealt":550000}}}}}"""));
        var result = await fresh;
        Check(result.Players[0] is { Battles: 11, Wins: 7, AccountAvgDamage: 50000 } && updates.Rows.Count == 2 &&
            updates.Rows.First().Player.Battles == 10, "Final statistics are independent of stale previews");

        int transfers = 0;
        var fleet = new TaskCompletionSource<JObject>(TaskCreationOptions.RunContinuationsAsynchronously);
        var ratings = new ReplayStatsClient((_, _) => { transfers++; return fleet.Task; });
        using var closed = new CancellationTokenSource();
        var old = ratings.QueryCareerRating(Server.ASIA, "Ally", "1", 9, benchmarks, closed.Token);
        closed.Cancel();
        try { await old; throw new InvalidOperationException("Old rating request was not cancelled"); }
        catch (OperationCanceledException) { }
        var current = ratings.QueryCareerRating(Server.ASIA, "Ally", "1", 9, benchmarks, CancellationToken.None);
        fleet.SetResult(JObject.Parse(fleetResponse));
        Check(await current != null && transfers == 1, "A new roster shares an in-flight fleet download after cancellation");
    }

    private static void VerifyLiveRoster(JObject arena)
    {
        var vehicles = (JArray)arena["vehicles"]!;
        var app = new WaterQuality.App();
        app.InitializeComponent();
        app.Startup += (_, _) => app.Dispatcher.BeginInvoke(new Action(async () =>
        {
            var main = (WaterQuality.MainWindow)app.MainWindow;
            var settings = WaterQuality.Properties.Settings.Default;
            string original = settings.GamePath;
            settings.GamePath = "";
            try
            {
                var allies = (DataGrid)main.FindName("DataGridAlliesList");
                var enemies = (DataGrid)main.FindName("DataGridEnemiesList");
                var clock = System.Diagnostics.Stopwatch.StartNew();
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
                var query = main.QueryLiveRoster(vehicles, Server.ASIA, null, "pvp", DateTimeOffset.Now, timeout.Token);
                int milestone = 0;
                while (!query.IsCompleted)
                {
                    await Task.Delay(30);
                    if (query.IsCompleted) break;
                    var rows = allies.Items.Cast<Player>().Concat(enemies.Items.Cast<Player>()).ToArray();
                    Check(rows.Length == vehicles.Count && main.DataContext == null, "Both teams visible before commit");
                    int records = rows.Count(p => p.AccountWinrate >= 0);
                    int next = records >= rows.Length ? 4 : records >= rows.Length / 2 ? 3 : records > 0 ? 2 : 1;
                    if (next <= milestone) continue;
                    milestone = next;
                    Console.WriteLine($"Grid {clock.ElapsedMilliseconds} ms: rows={rows.Length} records={records} profiles={rows.Count(p => p.HasAccountStatistics)}");
                }
                var result = await query;
                var final = new Battlefield("pvp", DateTimeOffset.Now, result.Players);
                main.DataContext = final;
                main.UpdateLayout();
                Check(allies.Items.Cast<Player>().SequenceEqual(final.Allies) && enemies.Items.Cast<Player>().SequenceEqual(final.Enemies),
                    "Both grids inherit the final battle after lookup");
                Console.WriteLine($"Final {clock.ElapsedMilliseconds} ms: resolved={result.Players.Count(p => p.HasAccountStatistics || p.IsHidden)}/{vehicles.Count} complete={result.Complete}");
            }
            finally
            {
                settings.GamePath = original;
                app.Shutdown();
            }
        }), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        Check(app.Run() == 0, "Live roster display");
    }

    private static void VerifyCareerPrRoster(string accountId, string nickname, Player? enemy)
    {
        var app = new WaterQuality.App();
        app.InitializeComponent();
        var player = new Player(nickname, Server.ASIA, "0", "-1") { ID = accountId, AccountWinrate = .95 };
        var unknown = new Player(":Unrated:", Server.ASIA, "1", "-1") { AccountWinrate = .95 };
        var settings = WaterQuality.Properties.Settings.Default;
        int oldColorStyle = settings.ColorStyle;
        try
        {
            settings.ColorStyle = 2;
            app.Startup += (_, _) => app.Dispatcher.BeginInvoke(() =>
            {
                var window = (WaterQuality.MainWindow)app.MainWindow;
                var players = new List<Player> { player, unknown };
                if (enemy != null) players.Add(enemy);
                window.DataContext = new Battlefield("pvp", DateTimeOffset.Now, players, archived: true);
                var enemies = (DataGrid)window.FindName("DataGridEnemiesList");
                var grid = (DataGrid)window.FindName("DataGridAlliesList");
                var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
                var deadline = DateTime.UtcNow.AddSeconds(90);
                timer.Tick += (_, _) =>
                {
                    if ((enemy == null || enemy.CareerRating != null) && player.CareerRating is { } rating &&
                        grid.ItemContainerGenerator.ContainerFromItem(player) is DataGridRow { Background: SolidColorBrush ratedRow } &&
                        grid.ItemContainerGenerator.ContainerFromItem(unknown) is DataGridRow { Background: SolidColorBrush unratedRow })
                    {
                        var neutral = (SolidColorBrush)app.FindResource("Panel");
                        Console.WriteLine($"{nickname}: career PR {rating.Label}, {rating.Color}; rendered row {ratedRow.Color}");
                        timer.Stop();
                        bool valid = ratedRow.Color != neutral.Color && unratedRow.Color == neutral.Color;
                        if (enemy?.CareerRating is { } other)
                        {
                            var opponent = (enemies.ItemContainerGenerator.ContainerFromItem(enemy) as DataGridRow)?.Background as SolidColorBrush;
                            Console.WriteLine($"Enemy: career PR {other.Label}, {other.Color}; rendered row {opponent?.Color}");
                            valid &= opponent != null && opponent.Color != neutral.Color;
                        }
                        app.Shutdown(valid ? 0 : 1);
                    }
                    else if (DateTime.UtcNow >= deadline)
                    {
                        timer.Stop();
                        app.Shutdown(1);
                    }
                };
                timer.Start();
            }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Check(app.Run() == 0, "Career PR tints the real roster row while an unrated row with the same win rate stays neutral");
        }
        finally { settings.ColorStyle = oldColorStyle; }
    }

    private static void VerifyHistoryUpgrade()
    {
        var old = new WaterQuality.Properties.Settings { RecordEncounters = false, EncounterDefaultApplied = false };
        WaterQuality.MainWindow.ApplyEncounterDefault(old);
        Check(old.RecordEncounters && old.EncounterDefaultApplied, "Migrate earlier encounter default");
        old.RecordEncounters = false;
        WaterQuality.MainWindow.ApplyEncounterDefault(old);
        Check(!old.RecordEncounters, "Keep opt-out after migration");

        var before = new WaterQuality.MainWindow.ShipSnapshot(DateTime.Today, 1000, 8, 3);
        var after = new WaterQuality.MainWindow.ShipSnapshot(DateTime.Today.AddHours(1), 1002, 9, 4);
        Check(before.Infer(after) == true && before.Infer(after with { Wins = 3 }) == false &&
            before.Infer(after with { Battles = 10 }) == null && before.Infer(after with { Time = before.Time.AddMinutes(10) }) == null,
            "Only suggest a result for one settled ship battle");
        Check(WaterQuality.MainWindow.ShipSnapshot.Parse(
            """{"battles_ship":{"string":"5000"},"battles":{"string":"5100"},"win_rate_ship":{"string":"50.0"}}""",
            "2026.12.12 16:57:11") == null, "Ambiguous rounded win rates cannot imply a result");

        var common = new JArray(Enumerable.Repeat(0, 32));
        common[1] = 127500; common[4] = 32520; common[9] = 336000;
        common[15] = true; common[24] = 1.5; common[30] = 1;
        common[26] = false; common[27] = true; common[28] = false; common[29] = true;
        var mods = JObject.Parse("""{"sse":[],"base":[],"mod":[[1,1.6,true,0]]}""");
        var data = new JArray(0, 0, 0, 0, 2, 0, 0, new JArray(366311, 0, 0, 2103, 0), common, new JArray(0, 0, 0, mods, 0, 0));
        var report = new JObject { ["privateDataList"] = data };
        Check(ReplayPostBattle.ReadNetCredits(report) == 932595, "Round premium and bonuses separately");
        common[27] = false;
        Check(ReplayPostBattle.ReadNetCredits(report) == 1268595, "Only charge applied resupply costs");
        data[8] = JValue.CreateNull();
        Check(ReplayPostBattle.ReadNetCredits(report) == null, "Missing economics is not a zero balance");
    }

    private static void VerifyReplayWindow(string path, string? language = null, bool capture = true, int cycles = 1)
    {
        var arena = FileUtils.ReadReplayArenaInfo(path);
        var board = ReplayPostBattle.ReadScoreboard(path) ?? throw new InvalidOperationException("Missing real replay scoreboard.");
        var mode = ReplayCatalog.MatchGroup(arena);
        ShipInfoUtils.ReadShipInfoFile(Path.Combine(AppContext.BaseDirectory, "Resources", "Json", "ships.json"));
        var stats = BattlePerformance.Build(board, mode, PersonalRating.LocalExpected());
        var owner = stats.Allies.Players.Single(row => row.Score.Account == board.OwnerAccount);
        string[] labels = [owner.Score.Damage?.ToString("N0") ?? "—", owner.Score.Experience?.ToString("N0") ?? "—",
            owner.Rating?.Value.ToString("N0") ?? "—", board.NetCredits?.ToString("N0") ?? "—",
            owner.Score.Frags?.ToString("N0") ?? "—"];
        if (stats.Allies.TotalDamage is long allied && stats.Enemies.TotalDamage is long enemy)
            labels = [..labels, allied.ToString("N0"), enemy.ToString("N0")];
        string temporary = Path.Combine(Path.GetTempPath(), "water-quality-current-replay-" + Guid.NewGuid().ToString("N"));
        string replayFolder = Path.Combine(temporary, "replays", "archive");
        Directory.CreateDirectory(replayFolder);
        string copied = Path.Combine(replayFolder, Path.GetFileName(path));
        File.Copy(path, copied);
        string shared = Path.Combine(temporary, "shared");
        if (HistoryResults.IsRandom(mode))
        {
            Check(SharedReplays.Import([path, copied], CancellationToken.None, shared) == 2 &&
                SharedReplays.Paths(shared) is [var import] &&
                ReplayPostBattle.ReadRecentExperience([import], board.OwnerAccount, owner.Score.Name, CancellationToken.None)
                    is [{ Experience: var xp }] && xp == owner.Score.Experience,
                "Imported replay supplies exact BXP and duplicate file content is stored only once");
        }
        string? originalGamePath = null;
        if (language != null)
        {
            WaterQuality.Properties.Settings.Default.Language = language;
            WaterQuality.Properties.Settings.Default.ShipNameLanguage = language;
        }
        var app = new WaterQuality.App(isolatedPreview: true);
        app.InitializeComponent();
        bool observed = false;
        bool mainSummary = false;
        bool clicked = false;
        int grids = 0, completed = 0;
        var samples = new List<long>(cycles);
        var closedReports = new List<WeakReference<Window>>(cycles);
        long managedAfterFirst = 0, managedAfterLast = 0, privateAfterCollection = 0;
        int reportsStillAlive = 0;
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        string? mc = owner.Contribution?.ToString("N0");
        Color? summaryMcColor = null;
        TextBlock? McCard(WrapPanel panel) => panel.Children.OfType<Border>().Select(card => card.Child)
            .OfType<StackPanel>().Select(card => card.Children.OfType<TextBlock>().LastOrDefault())
            .LastOrDefault(value => value?.Text == mc);
        var deadline = System.Diagnostics.Stopwatch.StartNew();
        app.Startup += (_, _) => app.Dispatcher.BeginInvoke(() =>
        {
            var main = (WaterQuality.MainWindow)app.MainWindow;
            originalGamePath = WaterQuality.Properties.Settings.Default.GamePath;
            WaterQuality.Properties.Settings.Default.GamePath = temporary;
            main.DataContext = new Battlefield(mode, new DateTimeOffset(HistoryResults.Timestamp((string)arena["dateTime"]!)!.Value),
                [new Player(owner.Score.Name, Server.ASIA, "0", owner.Score.Ship)], archived: true);
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            timer.Tick += (_, _) =>
            {
                if (!clicked && main.FindName("CurrentReplayMetrics") is WrapPanel mainMetrics &&
                    labels.All(value => HasVisibleCell(mainMetrics, value)))
                {
                    if (capture && main.FindName("CurrentReplayBanner") is FrameworkElement header)
                        SavePreview(header, "water-quality-summary.png");
                    summaryMcColor = (McCard(mainMetrics)?.Foreground as SolidColorBrush)?.Color;
                    mainSummary = clicked = true;
                    app.Dispatcher.BeginInvoke(() =>
                    {
                        var open = (Button)main.FindName("OpenCurrentReplayButton");
                        for (int i = 0; i < cycles; i++)
                        {
                            observed = false;
                            grids = 0;
                            deadline.Restart();
                            timer.Start();
                            open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                            if (!observed || grids != board.Players.Length) break;
                            completed++;
                            process.Refresh();
                            samples.Add(process.PrivateMemorySize64);
                            if (i == 0 && cycles > 1)
                                managedAfterFirst = app.Dispatcher.Invoke(() => GC.GetTotalMemory(true),
                                    System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                        }
                        app.Dispatcher.BeginInvoke(() =>
                        {
                            if (cycles > 1)
                            {
                                managedAfterLast = GC.GetTotalMemory(true);
                                GC.WaitForPendingFinalizers();
                                managedAfterLast = GC.GetTotalMemory(true);
                                reportsStillAlive = closedReports.Count(reference => reference.TryGetTarget(out _));
                                process.Refresh();
                                privateAfterCollection = process.PrivateMemorySize64;
                            }
                            app.Shutdown(completed == cycles ? 0 : 1);
                        }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                    });
                }
                var dialog = app.Windows.OfType<Window>().FirstOrDefault(window => window.Owner == main && window.IsVisible);
                if (dialog?.Content is DockPanel content)
                {
                    var tables = content.Children.OfType<System.Windows.Controls.Primitives.UniformGrid>()
                        .SelectMany(panel => panel.Children.OfType<DockPanel>())
                        .SelectMany(panel => panel.Children.OfType<DataGrid>()).Where(grid => grid.IsVisible).ToArray();
                    observed = tables.Length == 2 && content.Children.OfType<WrapPanel>().Any(panel => labels.All(value => HasVisibleCell(panel, value)));
                    if (observed && mc != null)
                    {
                        var card = content.Children.OfType<WrapPanel>().Select(McCard).FirstOrDefault(value => value != null);
                        var neutral = (app.TryFindResource("Ink") as SolidColorBrush)?.Color;
                        observed = card?.Foreground is SolidColorBrush mcInk && mcInk.Color != neutral &&
                            mcInk.Color == summaryMcColor && tables.Any(table => HasVisibleCell(table, mc, mcInk.Color));
                    }
                    grids = tables.Sum(grid => grid.Items.Count);
                    if (capture && observed && grids == board.Players.Length)
                        SaveReportPreview(dialog);
                }
                if ((!observed || grids != board.Players.Length) && deadline.Elapsed < TimeSpan.FromSeconds(20)) return;
                timer.Stop();
                if (dialog != null)
                {
                    closedReports.Add(new WeakReference<Window>(dialog));
                    dialog.Close();
                }
                if (!clicked) app.Shutdown(1);
            };
            timer.Start();
        }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        try
        {
            int code = app.Run();
            Check(code == 0 && mainSummary, $"The main window and linked battle report both show damage, BXP, PR and all {grids} rows");
            Console.WriteLine($"Main summary and automatically linked report, {grids} rows. Damage {labels[0]}, BXP {labels[1]}, PR {labels[2]}, credits {labels[3]}, kills {labels[4]}.");
            if (mc != null) Console.WriteLine($"MC {mc} uses {summaryMcColor} in both cards and the table.");
            if (cycles > 1)
                Console.WriteLine($"Report open/close cycles={completed}; private bytes after first={samples[0]}, last={samples[^1]}, peak={samples.Max()}, after collection={privateAfterCollection}; managed after first/last={managedAfterFirst}/{managedAfterLast}; closed windows still alive={reportsStillAlive}");
        }
        finally
        {
            if (originalGamePath != null) WaterQuality.Properties.Settings.Default.GamePath = originalGamePath;
            File.Delete(copied);
            foreach (string file in SharedReplays.Paths(shared)) File.Delete(file);
            if (Directory.Exists(shared)) Directory.Delete(shared);
            Directory.Delete(replayFolder);
            Directory.Delete(Path.GetDirectoryName(replayFolder)!);
            Directory.Delete(temporary);
        }
    }

    private static void SaveReportPreview(Window window)
    {
        if (window.Content is not FrameworkElement content || content.ActualWidth < 1 || content.ActualHeight < 1) return;
        SavePreview(content, "water-quality-linked-report-preview.png");
    }

    private static void SavePreview(FrameworkElement content, string filename)
    {
        var image = new System.Windows.Media.Imaging.RenderTargetBitmap(
            (int)content.ActualWidth, (int)content.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        var visual = new DrawingVisual();
        using (var drawing = visual.RenderOpen())
            drawing.DrawRectangle(new VisualBrush(content), null, new Rect(0, 0, content.ActualWidth, content.ActualHeight));
        image.Render(visual);
        var png = new System.Windows.Media.Imaging.PngBitmapEncoder();
        png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(image));
        using var output = File.Create(Path.Combine(Path.GetTempPath(), filename));
        png.Save(output);
    }

    private static void VerifyReleaseManifest(JObject release)
    {
        int manifestRequests = 0;
        int apiRequests = 0;
        bool manifestAvailable = true;
        using var client = new HttpClient(new UpdateHttpHandler(request =>
        {
            if (request.RequestUri!.Host == "api.github.com")
            {
                apiRequests++;
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(release.ToString()) };
            }
            if (request.RequestUri.AbsolutePath.EndsWith("/releases/latest", StringComparison.Ordinal))
            {
                var response = new HttpResponseMessage(HttpStatusCode.Found);
                response.Headers.Location = new Uri($"/{ApplicationUpdate.Repository}/releases/tag/v2.2.1", UriKind.Relative);
                return response;
            }
            Check(request.RequestUri.AbsolutePath.EndsWith("/v2.2.1/water-quality-update.json", StringComparison.Ordinal),
                "Fetch only the manifest for the active public tag");
            manifestRequests++;
            return manifestAvailable
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(release.ToString()) }
                : new HttpResponseMessage(HttpStatusCode.NotFound);
        }));

        ApplicationUpdate.Release? Latest(Version current) =>
            ApplicationUpdate.Latest(client, current, lite: true, CancellationToken.None).GetAwaiter().GetResult();
        Check(Latest(new Version(2, 2, 1)) == null && manifestRequests == 0 && apiRequests == 0,
            "A current version uses the public tag without requesting a manifest or the API");
        Check(Latest(new Version(2, 2, 0))?.Version == new Version(2, 2, 1) && manifestRequests == 1 && apiRequests == 0,
            "Select the package from the public manifest without using the rate-limited API");
        manifestAvailable = false;
        Check(Latest(new Version(2, 2, 0))?.Version == new Version(2, 2, 1) && apiRequests == 1,
            "Old releases with no manifest still use the existing API");
    }

    private static void VerifyUpdateRecovery(string root, string installation, string payload)
    {
        var bytes = Enumerable.Range(0, 96_000).Select(i => (byte)i).ToArray();
        const int partialSize = 32_000;
        var release = new ApplicationUpdate.Release(new Version(2, 4, 2),
            new Uri("https://github.com/example/update.zip"), Convert.ToHexString(SHA256.HashData(bytes)), bytes.Length);
        foreach (bool supportsRange in new[] { true, false })
        {
            int requests = 0;
            using var client = new HttpClient(new UpdateHttpHandler(request =>
            {
                if (request.RequestUri!.Host == "github.com")
                {
                    var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                    redirect.Headers.Location = new Uri("https://release-assets.githubusercontent.com/test.zip");
                    return redirect;
                }
                if (++requests == 1)
                {
                    var partial = new ByteArrayContent(bytes[..partialSize]);
                    partial.Headers.ContentLength = bytes.Length;
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = partial };
                }
                Check(request.Headers.Range?.Ranges.Single().From == partialSize, "Resume from the saved offset after redirect");
                if (!supportsRange) return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
                var remainder = new ByteArrayContent(bytes[partialSize..]);
                remainder.Headers.ContentRange = new ContentRangeHeaderValue(partialSize, bytes.Length - 1, bytes.Length);
                return new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = remainder };
            }));
            var progress = new RecordedUpdateProgress();
            var file = Path.Combine(root, $"update-{supportsRange}.zip");
            ApplicationUpdate.Download(release, file, progress, CancellationToken.None, client).GetAwaiter().GetResult();
            Check(requests == 2 && File.ReadAllBytes(file).SequenceEqual(bytes), "A resumed or restarted transfer validates the complete archive");
            Check(progress.Events.Any(update => update is { Phase: UpdatePhase.Retry, Received: partialSize, Attempt: 2 }) &&
                progress.Events.Any(update => update.Phase == UpdatePhase.Download && update.Received == bytes.Length && update.BytesPerSecond > 0),
                "Retry progress retains bytes and reports a measured download speed");
        }

        int checksumAttempts = 0;
        using (var corrupt = new HttpClient(new UpdateHttpHandler(request =>
        {
            Check(request.Headers.Range == null, "A failed checksum starts a clean download");
            byte[] data = ++checksumAttempts == 1 ? new byte[bytes.Length] : bytes;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(data) };
        })))
        {
            var file = Path.Combine(root, "update-checksum.zip");
            ApplicationUpdate.Download(release, file, null, CancellationToken.None, corrupt).GetAwaiter().GetResult();
            Check(checksumAttempts == 2 && File.ReadAllBytes(file).SequenceEqual(bytes), "A corrupt download is discarded before retrying");
        }

        string locked = Path.Combine(installation, "README.txt");
        File.WriteAllText(locked, "locked");
        string backup = Path.Combine(root, "backup-after-lock");
        string identical = Path.Combine(installation, "LICENSE.txt");
        File.WriteAllText(identical, "unchanged");
        File.Copy(identical, Path.Combine(payload, "LICENSE.txt"));
        using var handle = File.Open(locked, FileMode.Open, FileAccess.Read, FileShare.Read);
        var unlock = Task.Run(async () => { await Task.Delay(1000); handle.Dispose(); });
        ApplicationUpdate.InstallFiles(payload, installation, backup);
        unlock.GetAwaiter().GetResult();
        Check(File.ReadAllText(locked) == "new" && File.ReadAllText(Path.Combine(backup, "README.txt")) == "locked",
            "Recover after another Windows process briefly locks the destination");
        Check(!File.Exists(Path.Combine(backup, "LICENSE.txt")), "Avoid replacing or backing up identical update files");
        Console.WriteLine("Update tests passed: interrupted connections, ignored resume ranges, checksum recovery and Windows file locks.");
    }

    // Opt-in verification against the local database. Never include player names in test output.
    private static void VerifyHistorySnapshots()
    {
        using var db = LegacySqliteFixture.Open(HistoryStore.LocalDb, true);
        using var query = db.CreateCommand();
        query.CommandText = "SELECT data,replay_path FROM replay_supplements";
        var hashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        static string Digest(string[][][] rows) => Convert.ToHexString(SHA256.HashData(
            Encoding.UTF8.GetBytes(Newtonsoft.Json.JsonConvert.SerializeObject(rows))));
        using var reader = query.ExecuteReader();
        int battles = 0, players = 0, nativeHits = 0;
        while (reader.Read())
        {
            var raw = reader.GetString(0);
            var token = JToken.Parse(raw);
            var original = token is JObject obj
                ? obj["Teams"]!.ToObject<HistoryRow[][]>()!.Select(team => team.Select(row => row.Cells()).ToArray()).ToArray()
                : token.ToObject<string[][][]>()!;
            var expected = original.Select(team => team.Select(row => HistoryRow.FromCells(row).Cells()).ToArray()).ToArray();
            var loaded = HistoryStore.Decode(raw);
            if (NativeHistoryRows.TryDecode(raw, out var nativeRows))
            {
                nativeHits++;
                Check(JToken.DeepEquals(JToken.FromObject(nativeRows), JToken.FromObject(HistoryStore.DecodeManaged(raw))),
                    "Native history cells changed");
            }
            Check(JToken.DeepEquals(JToken.FromObject(expected), JToken.FromObject(loaded)), "Snapshot cells changed");
            hashes.Add(reader.GetString(1), Digest(expected));
            battles++;
            players += loaded.Sum(team => team.Length);
        }
        Check(battles > 0, "Missing replay snapshots");
        var one = hashes.Keys.First();
        var selected = WaterQuality.MainWindow.ReadReplaySnapshots(new(StringComparer.OrdinalIgnoreCase) { one.ToUpperInvariant() }).Single();
        Check(selected.Path == one && selected.Snapshot != null && Digest(selected.Snapshot.Rows) == hashes[one],
            "Single replay must return its own snapshot");
        foreach (var (path, snapshot) in WaterQuality.MainWindow.ReadReplaySnapshots(hashes.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase)))
            Check(snapshot != null && hashes.Remove(path, out var expectedHash) && Digest(snapshot.Rows) == expectedHash,
                "Tracker snapshot changed");
        Check(hashes.Count == 0, "Missing tracker snapshots");
        Check(nativeHits > 0, "No native history snapshot was compared");
        Console.WriteLine($"Matched snapshots={battles} player rows={players}, Rust={nativeHits}");
    }

    private static void VerifyEncounterHistory()
    {
        var first = new DateTime(2026, 12, 4, 20, 10, 0);
        var latest = first.AddHours(27);
        var sparse = HistoryStore.Decode("""{"Version":2,"Teams":[[{"Player":"Mate","Ship":"Ship"}],[]]}""");
        Check(sparse[0][0].SequenceEqual(HistoryRow.FromCells(["Mate", "Ship"]).Cells()), "Missing snapshot fields retain legacy defaults");
        try
        {
            HistoryStore.Decode("""{"Version":2,"Teams":[[]]}""");
            throw new InvalidDataException("Invalid team count accepted");
        }
        catch (InvalidDataException ex) when (ex.Message == "Unsupported battle format") { }
        var opponent = new HistoryEncounters.Participant("OldName", "33", "TAG", "100");
        var renamed = opponent with { Name = "NewName", ClanTag = "NEWTAG" };
        var result = HistoryEncounters.Count([
            new(first, Server.ASIA, [opponent, new("SomeoneElse", "34", "TAG"), new(":Bot:", ClanTag: "TAG")]),
            new(HistoryResults.Timestamp("04.12.2026 20:10:00"), Server.ASIA, [new("oldname"), opponent]),
            new(latest, Server.ASIA, [renamed, new("Third", "35", "NEWTAG")]),
            new(latest.AddMinutes(-1), Server.EU, [new("NewName", "33", "NEWTAG", "100")]),
            new(null, Server.ASIA, [new("Undated")])
        ]);
        Check(result.Players[0] is { Name: "NewName", ClanTag: "NEWTAG", Count: 2, LastSeen: var last } && last == latest &&
            result.Players[0].CountSince(first.AddDays(1)) == 1 &&
            result.Players.Single(row => row.Name == "Undated").CountSince(first) == 0 &&
            result.Players.Count(row => row.Name == "NewName") == 2 &&
            result.Players.All(row => row.Name is not ("OldName" or ":Bot:")) &&
            result.Players.Any(row => row is { Name: "Undated", Count: 1, LastSeen: null }),
            "Player encounters merge stable IDs and compatible name-only records while keeping different realms separate");
        Check(result.Clans[0] is { Name: "NEWTAG", Count: 2, LastSeen: var clanLast } && clanLast == latest &&
            result.Clans.Length == 2, "Numerous members and duplicate histories contribute once per battle and use the latest clan label");
        var imported = JObject.Parse("""
            {"team1":{"players":[{"name":"Enemy","clan":{"tag":"SAME"}}]},"team2":{"players":[
                {"name":"Owner","clan":{"tag":"SELF"}},{"name":"Mate","clan":{"tag":"SAME"}}]}}
            """);
        var importedPlayers = HistoryEncounters.ImportedParticipants(imported, "owner");
        var projected = HistoryEncounters.ImportedParticipants(imported.ToString(), "owner");
        Check(projected != null && importedPlayers != null && projected.SequenceEqual(importedPlayers) &&
            HistoryEncounters.ImportedParticipants(imported.ToString(), "Missing") == null, "Projected participant order and identity");
        Check(ReplayCatalog.MatchGroup("""{"gameType":"RandomBattle","scenario":"ST_Test"}""", "pvp") == "training",
            "Imported training match must not count as random");
        Check(WaterQuality.MainWindow.ShipSnapshot.FromTeam("""{"team1":{"players":[{"name":"Other"},{"name":"Owner","battles_ship":{"string":"10"},"battles":{"string":"50"},"win_rate_ship":{"string":"60.0"}}]}}""",
            "Owner", "2026.12.04 20:10:00") is { Battles: 10, Wins: 6 }, "Projected owner statistics");
        Check(importedPlayers is [{ Name: "Mate", ClanTag: "SAME" }, { Name: "Enemy", ClanTag: "SAME" }] &&
            HistoryEncounters.ImportedParticipants(imported, "Missing") == null, "Imported rosters count both teams and exclude the owner");
        var replay = JObject.Parse("""
            {"vehicles":[{"name":"Owner","relation":0},{"name":"Mate","relation":1},{"name":"Enemy","relation":2}]}
            """);
        Check(HistoryEncounters.ReplayParticipants(replay) is [{ Name: "Mate", ClanTag: null }, { Name: "Enemy", ClanTag: null }],
            "Replay-only rosters count teammates and opponents without inventing clan tags");
        string[][][] snapshot = [[["[SELF] OWNER"], ["[SAME] Mate"]], [["[SAME] enemy"]]];
        var replayPlayers = HistoryEncounters.ReplayParticipants(replay, snapshot);
        Check(replayPlayers is [{ Name: "Mate", ClanTag: "SAME" }, { Name: "enemy", ClanTag: "SAME" }],
            "Saved lookup supplies clan tags on both sides");
        var storedPlayers = HistoryEncounters.StoredParticipants(snapshot, "Owner");
        var roster = HistoryEncounters.Count([
            new(first, Server.ASIA, importedPlayers!), new(first, Server.ASIA, replayPlayers),
            new(first, Server.ASIA, storedPlayers),
            new(latest, Server.ASIA, HistoryEncounters.StoredParticipants([[["Owner"]], [["[SAME] Mate"]]], "Owner"))
        ]);
        Check(roster.Players is [{ Name: "Mate", Count: 2, LastSeen: var lastMate }, { Count: 1 }] && lastMate == latest &&
            roster.Clans is [{ Name: "SAME", Count: 2 }],
            "A player counts across side changes and a clan counts only once per battle across teams and history sources");
    }

    private static void VerifyChatMessage()
    {
        byte[] body = Encoding.UTF8.GetBytes("測試聊天 ⚓");
        byte[] channel = Encoding.ASCII.GetBytes("battle_team");
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(99);
            writer.Write(152);
            writer.Write(4 + 1 + channel.Length + 1 + body.Length + 1);
            writer.Write(42);
            writer.Write((byte)channel.Length);
            writer.Write(channel);
            writer.Write((byte)body.Length);
            writer.Write(body);
            writer.Write((byte)0);
        }
        var payload = stream.ToArray();
        var names = new Dictionary<int, ReplayChat.Speaker> { [42] = new("PlayerOne", "3298768880", ReplayChat.Side.Enemy) };
        Check(ReplayChat.Decode(82.5f, payload, names) is
            { Seconds: 82.5f, Channel: ReplayChat.Channel.Team, Sender: "PlayerOne", Text: "測試聊天 ⚓",
                Source: { ShipId: "3298768880", Side: ReplayChat.Side.Enemy } },
            "Decode the clock, player, ship, side, channel and Unicode text independently");
        Check(ReplayChat.Decode(float.NaN, payload, names) == null &&
            ReplayChat.Decode(10, payload.AsSpan(..^1), names) == null, "Reject invalid timestamps and incomplete replay payloads");
        var ignored = (byte[])payload.Clone();
        ignored[17] = (byte)'x';
        if (NativeChatFields.TryRead([new(8, 82.5f, payload), new(8, float.NaN, payload),
            new(8, 10, ignored)], out var fields))
        {
            Check(fields is [{ Index: 0, Sender: 42, Channel: ReplayChat.Channel.Team } parsed] &&
                body.AsSpan().SequenceEqual(payload.AsSpan(parsed.Offset, parsed.Length)),
                "Native chat keeps the exact payload, filtering malformed messages in order");
        }
        Check(ReplayChat.Decode(10, ignored, names) == null, "Ignore unrelated replay entity messages");
    }

    private static void VerifyAdaptiveDownload(string root)
    {
        var bytes = new byte[34 * 1024 * 1024];
        new Random(42).NextBytes(bytes);
        var release = new ApplicationUpdate.Release(new Version(2, 4, 2),
            new Uri("https://github.com/example/update.zip"), Convert.ToHexString(SHA256.HashData(bytes)), bytes.Length);
        foreach (string mode in new[] { "fast", "slow", "fallback" })
        {
            var allSegmentsStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            int requests = 0;
            int boundedRequests = 0;
            long resumeOffset = 0;
            using var client = new HttpClient(new UpdateHttpHandler(async (request, token) =>
            {
                int requestNumber = Interlocked.Increment(ref requests);
                var range = request.Headers.Range?.Ranges.Single() ??
                    throw new InvalidOperationException("A large archive starts with a resumable connection");
                int start = checked((int)(range.From ?? 0));
                int end = checked((int)(range.To ?? bytes.Length - 1));
                HttpContent content;
                if (range.To != null)
                {
                    if (Interlocked.Increment(ref boundedRequests) == 3) allSegmentsStarted.SetResult();
                    await allSegmentsStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
                    if (mode == "fallback" && start > 128 * 1024)
                        return new HttpResponseMessage(HttpStatusCode.OK);
                    content = new ByteArrayContent(bytes, start, end - start + 1);
                }
                else if (requestNumber == 1 && mode != "fast")
                {
                    content = new StreamContent(new SlowStartStream(bytes));
                }
                else
                {
                    resumeOffset = start;
                    content = new ByteArrayContent(bytes, start, end - start + 1);
                }
                content.Headers.ContentRange = new ContentRangeHeaderValue(start, end, bytes.Length);
                return new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = content };
            }));
            var progress = new RecordedUpdateProgress();
            var file = Path.Combine(root, $"adaptive-{mode}.zip");
            ApplicationUpdate.Download(release, file, progress, CancellationToken.None, client).GetAwaiter().GetResult();
            Check(File.ReadAllBytes(file).SequenceEqual(bytes), $"The {mode} path produces the complete archive");
            int expectedSegments = mode == "fast" ? 0 : 3;
            Check(boundedRequests == expectedSegments &&
                progress.Events.Any(update => update.Phase == UpdatePhase.Parallel) == (expectedSegments > 0),
                $"Only a slow transfer opens three simultaneous segments ({mode})");
            if (mode == "fallback")
                Check(resumeOffset >= 128 * 1024 && resumeOffset < bytes.Length &&
                    progress.Events.Any(update => update.Phase == UpdatePhase.Resume && update.Received == resumeOffset),
                    "When segments fail, resume from the verified-length contiguous prefix");
            else
                Check(progress.Events.Any(update => update.Received == bytes.Length && update.BytesPerSecond > 0),
                    "Report speed and total bytes for both single and parallel downloads");
        }
        Console.WriteLine("Adaptive download passed: fast single connection, three concurrent ranges, and safe fallback.");
    }

    private sealed class SlowStartStream(byte[] bytes) : MemoryStream(bytes, writable: false)
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            if (Position == 0) await Task.Delay(2100, token);
            return await base.ReadAsync(buffer, token);
        }
    }

    private sealed class UpdateHttpHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler) : HttpMessageHandler
    {
        public UpdateHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> handler)
            : this((request, _) => Task.FromResult(handler(request))) { }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            handler(request, cancellationToken);
    }

    private sealed class RecordedUpdateProgress : IProgress<UpdateProgress>
    {
        public readonly List<UpdateProgress> Events = [];
        public void Report(UpdateProgress value) => Events.Add(value);
    }

    private static void VerifyArchivedReplayLog(string root, string header)
    {
        string backup = Path.Combine(root, "outside-game-folder.wowsreplay");
        var arena = JObject.Parse(header);
        arena["teamsCount"] = 2;
        using (var writer = new BinaryWriter(File.Create(backup)))
        {
            byte[] data = Encoding.UTF8.GetBytes(arena.ToString(Newtonsoft.Json.Formatting.None));
            writer.Write(0x11343212);
            writer.Write(3);
            writer.Write(data.Length);
            writer.Write(data);
            writer.Write(0);
            var tag = Encoding.ASCII.GetBytes("8.123456789");
            writer.Write(tag.Length);
            writer.Write(tag);
        }
        var profile = Directory.CreateDirectory(Path.Combine(root, "profile"));
        File.WriteAllText(Path.Combine(profile.FullName, "python.log"),
            "[SysMessagesFactory] Got message: {'arenaUniqueID': 123456789, 'winnerTeamId': -1, 'teamId': 1, 'damage': 2300, 'shipsKilled': 1}");
        var key = HistoryResults.MatchKey("03.12.2026 22:02:00", "PlayerOne");
        var matches = ReplayOutcomes.Find(root, new Dictionary<(string, string), string> { [key] = backup });
        Check(matches.GetValueOrDefault(key) is { Outcome: "draw", Damage: 2300, Frags: 1 },
            "An explicit backup replay can use the exact arena's game-log result, including draws");
        string indexed = Path.Combine(root, "replays", "indexed.wowsreplay");
        File.Copy(backup, indexed);
        string scanDb = Path.Combine(root, "replay-index.db");
        var cold = ReplayCatalog.Scan(root, scanDb);
        Check(HistoryStore.ReadScanCache<ReplayCatalog.Item[]>(scanDb, "headers")?.Length == cold.Count,
            "The startup cache contains only readable headers");
        ReplayCatalog.Scan(Path.Combine(root, "alternate")); // Reset the in-process catalog.
        var warm = ReplayCatalog.Scan(root, scanDb);
        Check(cold.OrderBy(x => x.Path).SequenceEqual(warm.OrderBy(x => x.Path)), "Disk and live headers agree");
        Check(ReplayCatalog.LogArenaId(indexed) == "123456789", "Catalog scan retains the exact game-log identifier");
        WriteReplay(indexed, header);
        Check(ReplayCatalog.LogArenaId(indexed) == null, "A replaced replay cannot reuse an older identifier");
        ReplayCatalog.Scan(Path.Combine(root, "alternate"));
        Check(ReplayCatalog.Scan(root, scanDb).Single(x => x.Path == indexed).ArenaId == null,
            "A changed file invalidates the persistent header too");
        using var database = LegacySqliteFixture.Open(scanDb, false);
        using var corrupt = database.CreateCommand();
        corrupt.CommandText = "UPDATE replay_scan_cache SET data='{' WHERE name='headers'";
        corrupt.ExecuteNonQuery();
        ReplayCatalog.Scan(Path.Combine(root, "alternate"));
        Check(ReplayCatalog.Scan(root, scanDb).Count == cold.Count, "Unreadable cache falls back to original replays");
    }

    private static void WriteReplay(string path, string header)
    {
        using var writer = new BinaryWriter(File.Create(path));
        byte[] bytes = Encoding.UTF8.GetBytes(header);
        writer.Write(0x11343212);
        writer.Write(1);
        writer.Write(bytes.Length);
        writer.Write(bytes);
    }

    private static void Reject(Action read)
    {
        try { read(); }
        catch (FileFormatException) { return; }
        throw new InvalidOperationException("Invalid input was accepted");
    }

    private static void VerifyLanguages()
    {
        Check(!typeof(WaterQuality.App).Assembly.GetManifestResourceNames().Any(n => n.StartsWith("manual.")), "online-only guide");
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var dictionaries = app.Resources.MergedDictionaries;
        dictionaries.Add(LanguageExt.GetResourceDictionaryByLanguage(Language.EN_US));
        string assembly = typeof(WaterQuality.App).Assembly.GetName().Name!;
        foreach (string theme in new[] { "Dark", "Controls" })
            dictionaries.Add(new ResourceDictionary
                { Source = new Uri($"/{assembly};component/Resources/Themes/{theme}.xaml", UriKind.Relative) });
        var baseline = dictionaries[0];
        var languages = Enum.GetValues<Language>();
        var settings = WaterQuality.Properties.Settings.Default;
        var previous = settings.Language;
        var previousShip = settings.ShipNameLanguage;
        var shortNames = settings.ShortShipNames;
        var aliases = settings.TraditionalShipAliases;
        var ids = JObject.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Resources", "Json", "ships.json")))["ships"]!.Children<JProperty>().Select(p => p.Name).ToArray();
        settings.TraditionalShipAliases = false;
        settings.ShortShipNames = false;
        settings.ShipNameLanguage = "EN_US";
        try
        {
            foreach (var language in languages)
            {
                string code = LanguageExt.GetNameByLanguage(language);
                Check(LanguageExt.GetLanguageByName(code) == language, code);
                if (language == Language.AUTO) continue;
                var culture = System.Globalization.CultureInfo.GetCultureInfo(code.Replace('_', '-'));
                Check(LanguageExt.FromCulture(culture) == language, culture.Name);
                settings.Language = code;
                var strings = LanguageExt.GetResourceDictionaryByLanguage(language);
                dictionaries[0] = strings;
                foreach (string key in baseline.Keys)
                {
                    Check(strings.Contains(key), $"{code} missing {key}");
                    if (baseline[key] is not string source || strings[key] is not string text) continue;
                    static string Slots(string value) => string.Join(",", System.Text.RegularExpressions.Regex
                        .Matches(value, @"\{\d+\}").Select(m => m.Value).Order());
                    Check(!string.IsNullOrWhiteSpace(text) && Slots(text) == Slots(source), $"{code} format {key}");
                    if (source.Contains("{0}")) _ = System.Text.CompositeFormat.Parse(text);
                }
                Check(app.TryFindResource("ReportColumnCaption") is DataTemplate, "Report header template");
                var dialog = new WaterQuality.ConfigWindow();
                var developerOption = (CheckBox)dialog.FindName("ChkBoxDeveloperMode");
                Check(developerOption.IsChecked == settings.DeveloperMode && developerOption.Content is string &&
                    developerOption.ToolTip is string && settings.Properties["DeveloperMode"].DefaultValue?.ToString() == "False",
                    code + " developer option localized and off by default");
                var starOption = (CheckBox)dialog.FindName("ChkBoxShowClanBattleStar");
                Check(starOption.IsChecked == settings.ShowClanBattleStar && starOption.Content is string, code + " star setting");
                var sample = new Player("Sample", Server.ASIA, "1", "-1");
                var star = new TextBlock { DataContext = sample, Style = (Style)app.FindResource("ClanBattleStar") };
                bool previousStar = settings.ShowClanBattleStar;
                double previousFont = settings.PlayerColumnFontSize;
                try
                {
                    settings.ShowClanBattleStar = true;
                    Check(star.Visibility == Visibility.Collapsed, "No participation");
                    sample.PlayedClanBattles = true;
                    Check(star.Visibility == Visibility.Visible && star.Text == "★" && star.ToolTip is string, code + " participant");
                    settings.ShowClanBattleStar = false;
                    Check(star.Visibility == Visibility.Collapsed, "Toggle off");
                    foreach (double size in new[] { 10d, 18d, 22d })
                    {
                        settings.PlayerColumnFontSize = size;
                        Check(star.FontSize == size && star.RenderTransform is ScaleTransform { ScaleX: 1.2, ScaleY: 1.2 },
                            code + " star follows player font");
                    }
                    settings.ShowClanBattleStar = true;
                    Check(star.Visibility == Visibility.Visible, "Toggle on");
                }
                finally { settings.ShowClanBattleStar = previousStar; settings.PlayerColumnFontSize = previousFont; }
                var combo = (ComboBox)dialog.FindName("ComboBoxInterfaceLanguage");
                Check(combo.Items.Count == languages.Length && (string)combo.SelectedValue == code, code + " selector");
                var shipCombo = (ComboBox)dialog.FindName("ComboBoxShipNameLanguage");
                var preview = (TextBlock)dialog.FindName("ShipNamePreview");
                Check(shipCombo.Items.Count == languages.Length && (string)shipCombo.SelectedValue == "EN_US"
                    && preview.Text.StartsWith("Yamato") && preview.Text.Contains("Vittorio Veneto"), code + " English override");
                shipCombo.SelectedValue = "AUTO";
                Check(preview.Text.StartsWith(ShipInfoUtils.GetShipNameByID("4276041424", Language.AUTO)), code + " follows UI");
                Check((string)combo.SelectedValue == code, code + " independent selection");
                using var stream = typeof(ShipInfoUtils).Assembly.GetManifestResourceStream($"shipnames.{code}.json")!;
                var names = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string[]>>(stream)!;
                Check(names.Count == ids.Length, code + " catalog size");
                foreach (bool abbreviated in new[] { false, true })
                {
                    settings.ShortShipNames = abbreviated;
                    foreach (var id in ids)
                    {
                        string expected = names[id][abbreviated ? 1 : 0];
                        string actual = ShipInfoUtils.GetShipNameByID(id, Language.AUTO);
                        Check(!string.IsNullOrWhiteSpace(actual) && (language == Language.ZH_TW
                            ? actual.Any(c => c is >= '一' and <= '鿿') || actual.Any(char.IsDigit)
                            : actual == expected),
                            $"{code} ship {id}");
                    }
                }
                settings.ShortShipNames = false;
                foreach (var choice in languages)
                {
                    shipCombo.SelectedValue = choice.ToString();
                    Check(preview.Text.StartsWith(ShipInfoUtils.GetShipNameByID("4276041424", choice)), $"{code} {choice}");
                }
                shipCombo.SelectedValue = "ZH_TW";
                Check(preview.Text.StartsWith("大和") &&
                    ShipInfoUtils.GetShipNameByID("4179539920", Language.ZH_TW) == "米諾陶" &&
                    ShipInfoUtils.GetShipNameByID("3539940816", Language.ZH_TW) == "故土", code + " Chinese names");
                var summary = TextUtils.GenerateGeneralStatisticsOutputText(new Battlefield("pvp", DateTimeOffset.Now, []));
                Check(summary.Contains((string)strings["CompareHigh"]) && summary.Contains((string)strings["CompareHidden"]),
                    code + " comparison language");
                dialog.ShowActivated = false;
                dialog.ShowInTaskbar = false;
                dialog.WindowStartupLocation = WindowStartupLocation.Manual;
                dialog.Left = dialog.Top = -20000;
                dialog.Width = 800;
                dialog.Height = 500;
                dialog.Show();
                var tabs = (TabControl)dialog.FindName("SettingsTabs");
                for (int i = 0; i < tabs.Items.Count; i++)
                {
                    tabs.SelectedIndex = i;
                    dialog.UpdateLayout();
                    Check(((FrameworkElement)dialog.Content).ActualWidth > 0, code + " settings layout");
                }
                string guide = culture.Name switch
                {
                    "en-US" => "README.md",
                    "zh-TW" or "zh-CN" or "pt-BR" => $"docs/README.{culture.Name}.md",
                    _ => $"docs/README.{culture.TwoLetterISOLanguageName}.md"
                };
                Check(dialog.FindName("UserGuideButton") is Button &&
                    WaterQuality.ConfigWindow.UserGuideUrl(language).AbsoluteUri ==
                    $"https://github.com/Acce1erator-1215/water-quality/blob/dev/{guide}#guide",
                    code + " README navigation");
                Console.WriteLine($"{code}: {strings.Count} resources, {combo.Text}, {strings["PersonalRecent"]}");
                dialog.Close();
            }
        }
        finally
        {
            settings.Language = previous;
            settings.ShipNameLanguage = previousShip;
            settings.ShortShipNames = shortNames;
            settings.TraditionalShipAliases = aliases;
            app.Shutdown();
        }
    }

    private static void VerifySettingsMigration()
    {
        const string prior = "<Prior.Properties.Settings><setting name='RecordEncounters' serializeAs='String'><value>False</value></setting></Prior.Properties.Settings>";
        var doc = System.Xml.Linq.XDocument.Parse($"<configuration><userSettings>{prior}</userSettings></configuration>");
        var original = doc.ToString();
        Check(WaterQuality.Properties.SettingsMigration.Migrate(doc) &&
              doc.ToString() == original.Replace("Prior.Properties.Settings", typeof(WaterQuality.Properties.Settings).FullName),
              "Preserve old user settings and explicit opt-outs");
        Check(!WaterQuality.Properties.SettingsMigration.Migrate(doc), "Settings migrate once");
        doc.Root!.Element("userSettings")!.Add(System.Xml.Linq.XElement.Parse(prior));
        Check(!WaterQuality.Properties.SettingsMigration.Migrate(doc), "Existing settings take priority");
    }

    private static void VerifyClanBattleRefresh()
    {
        var player = new Player("Example", Server.ASIA, "1", "0") { ID = "42", ClanTag = "[TEST]", ClanID = "123" };
        var restored = HistoryRow.FromCells(HistoryRow.FromPlayer(player).Cells());
        Check(restored.ClanId == "123" && restored.AccountId == "42", "Archive clan identity");
        var lookup = new ReplayStatsClient((url, _) => Task.FromResult(JObject.Parse(url.EndsWith("/clans/")
            ? "{'status':'ok','data':{'clan_id':123}}"
            : "{'status':'ok','data':[{'name':'Example2','spa_id':43},{'name':'Example','spa_id':42}]}")));
        var legacy = new Player("Example", Server.ASIA, "1", "0") { ClanTag = "[TEST]" };
        int calls = 0;
        bool participated = true, unavailable = false;
        Task<JObject> Fetch(string url, CancellationToken token)
        {
            Interlocked.Increment(ref calls);
            if (unavailable && url.EndsWith("season=35")) throw new HttpRequestException();
            var result = JObject.Parse(@"{'status':'ok','is_hidden_statistics':false,'items':[
                {'id':42,'season_id':36,'is_hidden_statistics':false,'battles_count':0}]}");
            if (participated && url.EndsWith("season=35")) result["items"]![0]!["battles_count"] = 1;
            return Task.FromResult(result);
        }
        int Load(bool refresh) => ClanBattles.Load([player, legacy], CancellationToken.None, lookup, refresh, Fetch)
            .GetAwaiter().GetResult();
        Check(Load(false) == 2 && calls == 3 && player.PlayedClanBattles && legacy.PlayedClanBattles,
            "Legacy identity lookup and one request set per clan");
        participated = false;
        Check(Load(false) == 2 && calls == 3 && player.PlayedClanBattles, "Automatic cache");
        unavailable = true;
        Check(Load(true) == 0 && calls == 6 && player.PlayedClanBattles, "Partial refresh preserves confirmed star");
        unavailable = false;
        Check(Load(true) == 2 && calls == 9 && !player.PlayedClanBattles && !legacy.PlayedClanBattles,
            "Explicit refresh bypasses cache and verifies both zero counts");
        Check(legacy.ID == "-1" && legacy.ClanID == "-1", "Legacy history remains unchanged");
    }

    private static void VerifyCatalogTransitions(string root)
    {
        var folder = Directory.CreateDirectory(Path.Combine(root, "ship-catalog")).FullName;
        File.WriteAllText(Path.Combine(folder, "game_info.xml"),
            """<game><version name="client" installed="15.10.0.123" available="15.11.0.456" /></game>""");
        Check(TestShips.Build(folder) == "123", "Preloads do not replace the installed game");
        var old = TestShips.Merge(TestShips.Bundled, "123", new()
        {
            ["101"] = new("PASB101", "demoWithoutStats", 9, "First"),
            ["102"] = new("PASB102", "demoWithoutStatsPrem", 10, "Second"),
            ["103"] = new("PASB103", "demoWithoutStats", 9, "Third")
        });
        var updated = TestShips.Merge(old, "456", new()
        {
            ["101"] = new("PASB101", "upgradeable", 9, "First"),
            ["102"] = new("PASB102", "notForBattle", 10, "Second"),
            ["104"] = new("PASB104", "demoWithoutStatsPrem", 9, "First")
        });
        Check(old.Mask("101", false) && !updated.Mask("101", false) && updated.Mask("102", false)
            && updated.Mask("103", false) && updated.Mask("104", false) && !updated.Mask("104", true),
            "Release, withdrawal, missing ID, new variant and developer mode");
        Check(ReferenceEquals(TestShips.Update(folder, updated), updated), "Missing index retains previous catalog");
        var index = Directory.CreateDirectory(Path.Combine(folder, "bin", "123", "idx")).FullName;
        File.WriteAllBytes(Path.Combine(index, "system_data.idx"), new byte[96]);
        Check(ReferenceEquals(TestShips.Update(folder, updated), updated), "Partial update retains previous catalog");
        var file = Path.Combine(folder, "cache.bin");
        var ships = Enumerable.Range(1, 800).ToDictionary(i => i.ToString(), i =>
            new GameShipCatalog.Ship("PASB104", "demoWithoutStatsPrem", 9, "First"));
        var catalog = TestShips.Merge(old, "456", ships);
        TestShips.SaveCache(file, catalog);
        Check(TestShips.ReadCache(file) is { Stamp: "456" } saved && saved.Ids.SetEquals(catalog.Ids),
            "Catalog survives a restart");
        var bytes = File.ReadAllBytes(file);
        bytes[^1] ^= 1;
        File.WriteAllBytes(file, bytes);
        Check(TestShips.ReadCache(file) == null, "Ignore corrupt catalog");
    }

    private static void VerifyInstalledCatalog(string folder, string older, string newer, bool verifyDiskCache)
    {
        var empty = TestShips.Bundled with { Ids = System.Collections.Frozen.FrozenSet<string>.Empty };
        foreach (string build in new[] { older, newer })
        {
            var managed = GameShipCatalog.ReadManaged(folder, build);
            Check(NativeShipCatalog.TryRead(folder, build, out var rust) && rust != null &&
                managed.Count == rust.Count && managed.All(row => rust.TryGetValue(row.Key, out var ship) &&
                    row.Value == (ship with { NativeDisposition = null }) &&
                    ship.NativeDisposition == TestShips.ManagedDisposition(row.Key, row.Value)),
                $"Rust and C# installed ship catalogs match for {build}");
        }
        var before = TestShips.Merge(empty, older, GameShipCatalog.Read(folder, older));
        var after = TestShips.Update(folder, before);
        Check(after.Stamp.StartsWith(newer + "-"), "Detect installed update");
        var added = after.Ids.Except(before.Ids).ToArray();
        var released = before.Ids.Except(after.Ids).ToArray();
        Console.WriteLine($"{older}: {before.Ships.Count}, {newer}: {after.Ships.Count}");
        Console.WriteLine("Added " + string.Join(", ", added.Select(id => after.Ships[id].Name)));
        Console.WriteLine("Released " + string.Join(", ", released.Select(id => after.Ships[id].Name)));
        if (older == "13533378" && newer == "13699633")
        {
            Check(added.ToHashSet().SetEquals(["3530437936", "3521034224", "3542037840", "3550426544"]) &&
                released.ToHashSet().SetEquals(["3539940816", "3518969840", "3542070992", "3529455312", "3539908432", "3543054320"]) &&
                after.Mask("3488528080", false), "15.10 to 15.11 transitions");
        }
        if (!verifyDiskCache) return;
        var timer = System.Diagnostics.Stopwatch.StartNew();
        TestShips.RefreshAsync(folder).GetAwaiter().GetResult();
        var loaded = TestShips.Current;
        Check(loaded.Stamp.StartsWith(newer + "-") && loaded.Ships.Count == after.Ships.Count &&
            added.All(id => loaded.Mask(id, false)) && released.All(id => !loaded.Mask(id, false)), "Installed game catalog");
        Console.WriteLine($"Active {loaded.Ids.Count} masked, load {timer.ElapsedMilliseconds} ms");
        timer.Restart();
        TestShips.RefreshAsync(folder).GetAwaiter().GetResult();
        Check(ReferenceEquals(loaded, TestShips.Current), "Skip unchanged build");
        Console.WriteLine($"Unchanged build {timer.Elapsed.TotalMilliseconds:F2} ms");
        TestShips.RefreshAsync("").GetAwaiter().GetResult();
        timer.Restart();
        TestShips.RefreshAsync(folder).GetAwaiter().GetResult();
        Check(loaded.Ids.SetEquals(TestShips.Current.Ids) && loaded.Stamp == TestShips.Current.Stamp, "Reload disk cache");
        Console.WriteLine($"Reload {timer.Elapsed.TotalMilliseconds:F2} ms");
    }

    private static async Task<bool> VerifyPublicStatsTransport(bool vortex)
    {
        Environment.SetEnvironmentVariable("WATER_QUALITY_NATIVE_HTTP", null);
        Check(!NativeStatsHttp.IsVerifiedPublicRoute(new Uri("https://clans.worldofwarships.asia:444/api/search/autocomplete/")) &&
            !NativeStatsHttp.IsVerifiedPublicRoute(new Uri("https://clans.worldofwarships.asia/api/other/1/")) &&
            !NativeStatsHttp.IsVerifiedPublicRoute(new Uri("https://vortex.worldofwarships.asia/api/accounts/1/private/")),
            "Other services and ports remain on the existing default transport");
        using var managed = new HttpClient { Timeout = TimeSpan.FromSeconds(12), MaxResponseContentBufferSize = 8_000_000 };
        managed.DefaultRequestHeaders.TryAddWithoutValidation("X-Requested-With", "XMLHttpRequest");
        var outcomes = await Task.WhenAll(new[] {Server.ASIA, Server.EU, Server.NA, Server.CN, Server.RU}.Select(async region =>
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(26));
            string host = ServerExt.GetFullUrlStringByServer(region);
            string url = vortex ? $"https://vortex.{host}/api/accounts/search/WQProbe91"
                : $"https://clans.{host}/api/search/autocomplete/?search=test&type=clans";
            Check(NativeStatsHttp.IsVerifiedPublicRoute(new Uri(url)), "Public regional route is enabled for direct Rust requests");
            async Task<(int? Code, JTokenType? Shape, string? Issue)> Read(bool native)
            {
                try
                {
                    using var response = native
                        ? await NativeStatsHttp.Get(url, false, true, timeout.Token)
                        : await managed.GetAsync(url, timeout.Token);
                    if (response == null) return (null, null, "managed route");
                    var shape = response.IsSuccessStatusCode
                        ? (JTokenType?)JToken.Parse(await response.Content.ReadAsStringAsync(timeout.Token)).Type : null;
                    return ((int)response.StatusCode, shape, null);
                }
                catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or Newtonsoft.Json.JsonException)
                {
                    return (null, null, ex.GetType().Name);
                }
            }
            var reference = await Read(false);
            var migrated = await Read(true);
            bool matched = reference.Code == 200 && migrated == reference && reference.Shape != null;
            return (region, reference, migrated, matched);
        }));
        foreach (var result in outcomes)
            Console.WriteLine($"{result.region}: managed={result.reference}, Rust={result.migrated}, matched={result.matched}");
        return outcomes.All(result => result.matched);
    }

    private static async Task VerifyNativeStatsHttp()
    {
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(35));
        using var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        string url = $"http://{listener.LocalEndpoint}";
        var attempts = new Dictionary<string, int>();
        var disconnected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var server = Task.Run(async () =>
        {
            while (!budget.IsCancellationRequested)
            {
                using var peer = await listener.AcceptTcpClientAsync(budget.Token);
                using var stream = peer.GetStream();
                using var reader = new StreamReader(stream);
                string? request = await reader.ReadLineAsync(budget.Token);
                if (request == null) continue;
                string path = request.Split(' ')[1];
                bool ajax = false, agent = false;
                while (await reader.ReadLineAsync(budget.Token) is { Length: > 0 } header)
                {
                    ajax |= header.Equals("X-Requested-With: XMLHttpRequest", StringComparison.OrdinalIgnoreCase);
                    agent |= header.Equals("User-Agent: WaterQuality/Test", StringComparison.OrdinalIgnoreCase);
                }
                attempts[path] = attempts.GetValueOrDefault(path) + 1;
                const string payload = "{\"message\":\"戰績\"}";
                var body = Encoding.UTF8.GetBytes(payload);
                string status, headers = "";
                switch (path)
                {
                    case "/shared":
                        status = request.StartsWith("POST ", StringComparison.Ordinal) ? "302 Found" : "405 Method Not Allowed";
                        headers = "Location: /result\r\n";
                        break;
                    case "/shared-ok":
                        status = request.StartsWith("POST ", StringComparison.Ordinal) ? "200 OK" : "405 Method Not Allowed";
                        break;
                    case "/shared-empty":
                        Check(request.StartsWith("POST ", StringComparison.Ordinal), "Shared-history watch uses POST");
                        await stream.WriteAsync("HTTP/1.1 204 No Content\r\nConnection: close\r\n\r\n"u8.ToArray(), budget.Token);
                        continue;
                    case "/intel":
                        status = agent && request.StartsWith("GET ", StringComparison.Ordinal) ? "200 OK" : "400 Bad Request";
                        break;
                    case "/cancel":
                        // The client cancels an already active transfer.
                        var probe = new byte[1];
                        Check(await stream.ReadAsync(probe, budget.Token) == 0, "Cancel closes the active request");
                        disconnected.SetResult();
                        continue;
                    case "/missing":
                        status = "404 Not Found";
                        break;
                    case "/busy" when attempts[path] == 1:
                        status = "503 Service Unavailable";
                        break;
                    case "/limit":
                        status = "429 Too Many Requests";
                        headers = "Retry-After: 31\r\n";
                        break;
                    case "/redirect":
                        status = "302 Found";
                        headers = "Location: /result\r\n";
                        break;
                    case "/handoff":
                        status = "302 Found";
                        // Same local listener, distinct origin. The managed transport owns the next hop.
                        headers = $"Location: http://localhost:{((IPEndPoint)listener.LocalEndpoint).Port}/handoff-target\r\n";
                        break;
                    case "/large":
                        await stream.WriteAsync(Encoding.ASCII.GetBytes(
                            "HTTP/1.1 200 OK\r\nContent-Length: 8000001\r\nConnection: close\r\n\r\n"), budget.Token);
                        continue;
                    default:
                        status = ajax ? "200 OK" : "400 Bad Request";
                        break;
                }
                await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\n{headers}" +
                    $"Content-Type: application/json; charset=UTF-8\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n"),
                    budget.Token);
                await stream.WriteAsync(body, budget.Token);
            }
        });
        NetworkUtils.InitializeHttpClient();
        try
        {
            Environment.SetEnvironmentVariable("WATER_QUALITY_NATIVE_HTTP", null);
            const string expected = "{\"message\":\"戰績\"}";
            Check(await NetworkUtils.HttpGet(url + "/result", budget.Token) == expected, "Managed baseline decodes UTF-8");
            Environment.SetEnvironmentVariable("WATER_QUALITY_NATIVE_HTTP", "1");
            var originalProxy = HttpClient.DefaultProxy;
            try
            {
                HttpClient.DefaultProxy = new WebProxy(url);
                Check(await NativeStatsHttp.Get("https://192.0.2.1/roster", false, true, budget.Token) == null,
                    "Proxy routes remain with the original transport before anything is sent");
            }
            finally { HttpClient.DefaultProxy = originalProxy; }
            using var native = await NativeStatsHttp.Get(url + "/result", false, true, budget.Token);
            Check(native?.StatusCode == HttpStatusCode.OK && await native.Content.ReadAsStringAsync(budget.Token) == expected,
                $"Actual native transport carries the existing AJAX header and UTF-8 response (status {native?.StatusCode})");
            Check(await NetworkUtils.HttpGet(url + "/redirect", budget.Token) == expected &&
                await NetworkUtils.HttpGet(url + "/handoff", budget.Token) == expected &&
                await NetworkUtils.HttpGet(url + "/busy", budget.Token) == expected &&
                (await NetworkUtils.GetJson(url + "/missing", budget.Token)).Value<string>("status") == "not_found",
                "Original query path preserves redirects, retry and missing-account status");
            try
            {
                await NetworkUtils.HttpGet(url + "/limit", budget.Token);
                throw new Exception("Ignored Retry-After");
            }
            catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.ServiceUnavailable) { }
            try
            {
                using var tooLarge = await NativeStatsHttp.Get(url + "/large", false, true, budget.Token);
                throw new Exception("Accepted an oversized response");
            }
            catch (HttpRequestException ex) when (ex.Message.Contains("buffer limit", StringComparison.Ordinal)) { }
            using (var shared = await NativeStatsHttp.Request(url + "/shared", NativeStatsHttp.Service.SharedHistory, "", budget.Token))
                Check(shared?.StatusCode == HttpStatusCode.Found, "Shared history POST was sent once and did not follow redirects");
            using (var shared = await NativeStatsHttp.Request(url + "/shared-ok", NativeStatsHttp.Service.SharedHistory, "", budget.Token))
                Check(shared?.StatusCode == HttpStatusCode.OK && await shared.Content.ReadAsStringAsync(budget.Token) == expected,
                    "Shared-history load preserves the POST response body");
            using (var shared = await NativeStatsHttp.Request(url + "/shared-empty", NativeStatsHttp.Service.SharedHistory, "", budget.Token))
                Check(shared?.StatusCode == HttpStatusCode.NoContent, "Shared-history watch preserves an empty successful reply");
            Check(NativeStatsHttp.IsVerifiedRoute(new Uri("https://water-quality-recent.water-quality-usage.workers.dev/v1/asia/1?days=30&watch=1"),
                NativeStatsHttp.Service.SharedHistory, false) &&
                NativeStatsHttp.IsVerifiedRoute(new Uri("https://api.battleintel.net/GlobalReports/Player/1/Month/2026-12"),
                NativeStatsHttp.Service.OnlineRecent, false), "Verified service paths are selected by default");
            using (var intel = await NativeStatsHttp.Request(url + "/intel", NativeStatsHttp.Service.OnlineRecent, "WaterQuality/Test", budget.Token))
                Check(intel?.StatusCode == HttpStatusCode.OK && await intel.Content.ReadAsStringAsync(budget.Token) == expected,
                    "Recent-history GET carries the original application user-agent");
            using var cancelled = CancellationTokenSource.CreateLinkedTokenSource(budget.Token);
            cancelled.CancelAfter(250);
            try
            {
                await NetworkUtils.HttpGet(url + "/cancel", cancelled.Token);
                throw new Exception("Ignored caller cancellation");
            }
            catch (OperationCanceledException) when (cancelled.IsCancellationRequested) { }
            await disconnected.Task.WaitAsync(TimeSpan.FromSeconds(3), budget.Token);
        }
        finally
        {
            budget.Cancel();
            try { await server; }
            catch (OperationCanceledException) when (budget.IsCancellationRequested) { }
        }
        Check(attempts.GetValueOrDefault("/limit") == 1 && attempts.GetValueOrDefault("/busy") == 2 &&
              attempts.GetValueOrDefault("/cancel") == 1 && attempts.GetValueOrDefault("/shared") == 1 &&
              attempts.GetValueOrDefault("/result") == 3 && attempts.GetValueOrDefault("/handoff") == 1 &&
              attempts.GetValueOrDefault("/handoff-target") == 1 && attempts.GetValueOrDefault("/shared-ok") == 1 &&
              attempts.GetValueOrDefault("/shared-empty") == 1, "Single request owner and expected retry count");
        await VerifySlowFleet();
        Console.WriteLine("Native HTTP passed: roster and fleet, shared-history POST, recent-history GET, redirects, failures and cancellation");
    }

    private static void VerifyNativeSqliteWrites()
    {
        var root = Directory.CreateTempSubdirectory("water-sql-write-");
        try
        {
            string file = Path.Combine(root.FullName, "test.db");
            using var db = LegacySqliteFixture.Open(file, false);
            using var command = db.CreateCommand();
            command.CommandText = "PRAGMA journal_mode=WAL; CREATE TABLE data(name TEXT PRIMARY KEY COLLATE NOCASE, count INTEGER CHECK(count>=0), note TEXT)";
            command.ExecuteNonQuery();
            using var transaction = db.BeginTransaction();
            command.Transaction = transaction;
            command.CommandText = "INSERT INTO data VALUES($name,$count,$note)";
            command.Parameters.AddWithValue("$note", "艦艇🚢\0尾端");
            command.Parameters.AddWithValue("$count", 9_007_199_254_740_993L);
            command.Parameters.AddWithValue("$name", "First");
            Check(NativeSqlite.TryWrite(command) == 1, "Rust wrote on the existing SQLite transaction");
            command.Parameters["$name"].Value = "Abort";
            command.Parameters["$count"].Value = -1L;
            try
            {
                NativeSqlite.TryWrite(command);
                throw new Exception("Rust accepted an invalid value");
            }
            catch (Microsoft.Data.Sqlite.SqliteException ex) when (ex.SqliteErrorCode == 19) { }
            transaction.Rollback();
            command.Transaction = null;
            command.Parameters.Clear();
            command.CommandText = "SELECT count(*) FROM data";
            Check((long)command.ExecuteScalar()! == 0, "Host rollback discards native writes");

            command.CommandText = "INSERT OR IGNORE INTO data VALUES($name,$count,$note)";
            command.Parameters.AddWithValue("$note", "艦艇🚢\0尾端");
            command.Parameters.AddWithValue("$count", 9_007_199_254_740_993L);
            command.Parameters.AddWithValue("$name", "First");
            Check(NativeSqlite.TryWrite(command) == 1, "Rust committed a text and integer row");
            command.Parameters["$name"].Value = "first";
            Check(NativeSqlite.TryWrite(command) == 0, "NOCASE conflict uses the existing SQLite index");
            command.Parameters["$name"].Value = "Second";
            command.Parameters["$note"].Value = DBNull.Value;
            Check(NativeSqlite.TryWrite(command) == 1, "Rust writes null as SQL NULL");
            using var read = LegacySqliteFixture.Open(file, true);
            using var query = read.CreateCommand();
            query.CommandText = "SELECT count, note FROM data ORDER BY name";
            using var reader = query.ExecuteReader();
            Check(reader.Read() && reader.GetInt64(0) == 9_007_199_254_740_993L && reader.GetString(1) == "艦艇🚢\0尾端"
                && reader.Read() && reader.IsDBNull(1) && !reader.Read(), "Existing C# reader sees identical data in WAL");
            using var readOnly = read.CreateCommand();
            readOnly.CommandText = "DELETE FROM data WHERE name=$name";
            readOnly.Parameters.AddWithValue("$name", "First");
            try
            {
                NativeSqlite.TryWrite(readOnly);
                throw new Exception("Rust ignored the read-only connection");
            }
            catch (Microsoft.Data.Sqlite.SqliteException ex) when (ex.SqliteErrorCode == 8) { }
            using var writer = LegacySqliteFixture.Open(file, false);
            using var writerLock = writer.BeginTransaction();
            Check(NativeSqlite.TryWrite(command) == null, "Contention returns to managed lock wait");
            writerLock.Rollback();

            using var full = db.CreateCommand();
            full.CommandText = "PRAGMA page_count";
            long pages = (long)full.ExecuteScalar()!;
            full.CommandText = $"PRAGMA max_page_count={pages}";
            Check((long)full.ExecuteScalar()! == pages, "Simulated disk capacity");
            command.Parameters["$name"].Value = "DiskFull";
            command.Parameters["$note"].Value = new string('x', 1_000_000);
            try
            {
                NativeSqlite.TryWrite(command);
                throw new Exception("Rust accepted a write beyond disk capacity");
            }
            catch (Microsoft.Data.Sqlite.SqliteException ex) when (ex.SqliteErrorCode == 13) { }
            full.CommandText = "SELECT count(*) FROM data";
            Check((long)full.ExecuteScalar()! == 2, "Disk full preserves committed data");
        }
        finally { root.Delete(recursive: true); }
        Console.WriteLine("Native SQLite writes: shared transaction, rollback, WAL, exact values, constraints, read-only, lock fallback and disk-full passed");
    }

    private static void VerifyNativeTeamAnalysis()
    {
        static Player Row(string name, double rate, double battles, string relation = "1") =>
            new(name, Server.ASIA, relation, "-1") { AccountWinrate = rate, WeightedWinrate = rate, Battles = battles };
        var battle = new Battlefield("history", DateTimeOffset.UtcNow,
            [Row("Boundary", 0, 4), Row("Alpha", 0.56, 10), Row("Bravo", 0.61, 11),
                Row("Unrated", 0.72, 0), Row(":bot:", 0.88, 10, "2")], archived: true);
        double[] rates = battle.Allies.Select(Battlefield.ChartWinrate).Where(rate => rate >= 0).ToArray();
        Check(rates.Length == 3 && rates.Contains(0), "Valid zero and prior chart coverage");
        const double sigma = 0.025;
        var grid = new double[100];
        for (int i = 1; i < grid.Length; i++) grid[i] = grid[i - 1] + 0.01;
        var native = new double[grid.Length];
        Check(NativeStatistics.TryWinrateDensity(rates, grid, sigma, native), "Rust density export");
        var curves = battle.GetPlayersKDEForPlot(0, 1);
        Check(curves[0].Length == grid.Length && curves[1].Length == 0, "Chart keeps missing teams empty");
        double normal = 1.0 / Math.Sqrt(2 * Math.PI * sigma * sigma);
        for (int i = 0; i < grid.Length; i++)
        {
            double expected = rates.Sum(rate =>
            {
                double delta = rate - grid[i];
                return 1.0 / rates.Length * normal * Math.Exp(-delta * delta / (2 * sigma * sigma));
            });
            Check(Math.Abs(native[i] - expected) < 1e-12 && curves[0][i].X == grid[i] &&
                curves[0][i].Y is double density && Math.Abs(density - expected) < 1e-12, "Chart density point parity");
        }
        Check(!NativeStatistics.TryWinrateDensity([double.NaN], grid, sigma, native), "Invalid rates fall back");
        Check(NativeStatistics.AnalysisTeam([0.8, 0, 0.2, 0.4], [0, 40000]) is
            { Mean: 0.35000000000000003, Median: 0.30000000000000004, MeanDamage: 20000 },
            "Rust team summary sorts rates and preserves zero damage");
        Check(NativeStatistics.AnalysisTeam([], [20]) is { Mean: null, Median: null, MeanDamage: 20 } &&
            NativeStatistics.AnalysisTeam([], []) is { Mean: null, Median: null, MeanDamage: null } &&
            NativeStatistics.AnalysisTeam([double.NaN], []) == null, "Team summary distinguishes missing and invalid values");
        Check(Battlefield.AnalyzeTeam(battle.Allies) is { Players: 4, Rated: 3, Median: 0.56, MeanDamage: null },
            "Battle summary excludes unavailable ratings through the original chart entry");
        Check(NativeStatistics.WinratePositions([1, 0, 1, 0, 1], 7, true) is { } ranked &&
            ranked.SequenceEqual([0d, -1d, 3.5d, -1d, 7d]), "Position ranked players across the host chart");
        Check(NativeStatistics.WinratePositions([0, 1, 0], 7, true) is { } single &&
            single.SequenceEqual([-1d, 3.5d, -1d]), "A single visible player stays centered");
        Check(NativeStatistics.WinratePositions([1, 0, 1], 7, false) is { } fixedSlots &&
            fixedSlots.SequenceEqual([0d, -1d, 2d]), "Class-group positions retain unavailable rows as gaps");
        Check(battle.GetPlayersForPlot(5)[0].Count == rates.Length &&
            battle.GetPlayersForPlot(3)[0].Count == battle.Allies.Count, "Existing chart entry preserves ranked and fixed slot lengths");
        Check(NativeStatistics.TrySnapshotDate("2024-02-29", out var leap) && leap == new DateOnly(2024, 2, 29) &&
            NativeStatistics.TrySnapshotDate("1900-02-29", out var invalid) && invalid == null &&
            NativeStatistics.SnapshotWindow(10, 100, 10, false) == 2 &&
            NativeStatistics.SnapshotWindow(10, 100, 10, true) == 1,
            "Legacy date and partial-window decisions use Rust");
        Console.WriteLine("Rust chart density, positions, team summaries and snapshot windows matched the managed calculations");
    }

    private static void VerifyNativeWindowsUpdate()
    {
        string releaseTag = "v2.6.0";
        string digest = "sha256:" + new string('a', 64);
        string asset = $"https://github.com/{ApplicationUpdate.Repository}/releases/download/{releaseTag}/water-quality-windows-x64.zip";
        var release = new JObject
        {
            ["tag_name"] = releaseTag,
            ["draft"] = false,
            ["assets"] = new JArray(new JObject
            {
                ["name"] = "water-quality-windows-x64.zip",
                ["digest"] = digest,
                ["size"] = 1200,
                ["browser_download_url"] = asset
            })
        };
        var projection = NativeStatistics.UpdateManifest(release.ToString());
        var current = new Version(2, 5, 18);
        Check(projection != null && ApplicationUpdate.Select(projection, current, false) is { Bytes: 1200 } &&
            ApplicationUpdate.Select(projection, current, false) == ApplicationUpdate.Select(release, current, false),
            "Native update metadata works through the original package selector");
        Check(NativeStatistics.UpdateManifest("""{"tag_name":"v2.6.0","assets":[{"size":"1200"}]}""") == null,
            "Nonstandard size tokens fall back to the existing metadata reader");
        var invalid = (JObject)projection!.DeepClone();
        ((JArray)invalid["assets"]!)[0]!["browser_download_url"] = "https://example.invalid/package.zip";
        bool rejected = false;
        try { ApplicationUpdate.Select(invalid, current, false); }
        catch (InvalidDataException) { rejected = true; }
        Check(rejected, "Package URLs still require the original validation");

        var plan = NativeStatistics.UpdateRanges(50, 351, 3);
        Check(plan != null && plan.SequenceEqual(new NativeStatistics.UpdateRange[] { new(50,149), new(150,249), new(250,350) }),
            "Uneven parallel ranges preserve both endpoints");
        long[] sizes = [100, 13, 101];
        Check(NativeStatistics.UpdatePrefix(50, 351, 100, sizes) == ApplicationUpdate.ContiguousPrefix(50, 100, sizes)
            && NativeStatistics.UpdatePrefix(50, 351, 100, [0, 100, 101]) == 50,
            "Resume only from contiguous bytes when segments finish out of order");
        foreach (bool running in new[] { false, true })
        foreach (bool seen in new[] { false, true })
        foreach (int stopped in new[] { 0, 1, 2 })
            Check(NativeWindowsStartup.Watch(running, seen, stopped) == GameStartup.DecideWatchStepManaged(running, seen, stopped),
                "Native game watcher transition matches the managed fallback");
        Check(NativeWindowsStartup.Launcher(true, false, true) == NativeWindowsStartup.ReplayLauncher.RecordedBuild &&
            NativeWindowsStartup.Launcher(true, false, false) == NativeWindowsStartup.ReplayLauncher.Root &&
            NativeWindowsStartup.Launcher(false, true, false) == NativeWindowsStartup.ReplayLauncher.MissingBuild &&
            NativeWindowsStartup.Launcher(false, false, false) == NativeWindowsStartup.ReplayLauncher.Root,
            "The replay launcher requires the recorded build when other numbered builds exist");
        Console.WriteLine("Native update manifest, segmented download plan and Windows startup policy matched");
    }

    private static void VerifyNativeReplayPolicy()
    {
        long ticks = new DateTime(2026, 12, 16, 7, 0, 0, DateTimeKind.Utc).Ticks;
        var changes = new NativeReplayPolicy.Observation[]
        {
            new(500, ticks, 500, ticks),
            new(501, ticks, 500, ticks),
            new(500, ticks + 1, 500, ticks),
            new(500, ticks, -1, -1)
        };
        var reuse = new byte[changes.Length];
        Check(NativeReplayPolicy.TryReuse(changes, changes.Length, reuse) &&
            reuse.SequenceEqual(new byte[] { 1, 0, 0, 0 }), "Native index compares lengths and ticks exactly");
        Check(NativeReplayPolicy.ParseRevision(changes[0].Revision) == (500, ticks) &&
            NativeReplayPolicy.ParseRevision(changes[0].Revision.ToLowerInvariant()) == (-1, -1),
            "Persisted revision strings retain the old canonical format");

        long normal = ticks + 45 * TimeSpan.TicksPerSecond, shortRetry = ticks + 2 * TimeSpan.TicksPerSecond;
        long? Poll(long deadline, bool changed) => NativeReplayPolicy.Arena(NativeReplayPolicy.ArenaAction.Poll, ticks, deadline, changed);
        long? Inspect(bool onlyNew, bool same) => NativeReplayPolicy.Arena(NativeReplayPolicy.ArenaAction.Inspect, 0, 0, onlyNew, same);
        long? Retry(bool onlyNew, bool same) => NativeReplayPolicy.Arena(NativeReplayPolicy.ArenaAction.Retry, ticks, 0, onlyNew, same);
        Check(Poll(normal, false) == 0 && Poll(normal, true) == normal && Poll(ticks, false) == normal,
            "Replay changes wake polling before the 45-second deadline");
        Check(Inspect(true, true) == 0 && Inspect(true, false) == 1 && Inspect(false, true) == 1 &&
            Retry(true, false) == shortRetry && Retry(true, true) == 0 && Retry(false, false) == 0,
            "Previously accepted stamps are skipped only for automatic lookup, and an incomplete write gets one short retry");
        var timestamps = Enumerable.Range(0, 520).Select(i => (long)(i * 11 % 23)).ToArray();
        foreach (int limit in new[] { 8, 64 })
            Check(NativeStatistics.ExpiringQueries(timestamps, limit) is { } expires &&
                expires.SequenceEqual(Enumerable.Range(0, timestamps.Length).OrderBy(i => timestamps[i]).Take(limit)),
                "The earliest fleet or account query deadlines preserve order when expiries tie");

        string temp = Directory.CreateTempSubdirectory("water-replay-index-").FullName;
        var replayDirectory = Directory.CreateDirectory(Path.Combine(temp, "replays"));
        string one = Path.Combine(replayDirectory.FullName, "one.wowsreplay");
        string two = Path.Combine(replayDirectory.FullName, "two.wowsreplay");
        string bad = Path.Combine(replayDirectory.FullName, "bad.wowsreplay");
        string db = Path.Combine(temp, "cache.db");
        string alternate = Directory.CreateDirectory(Path.Combine(temp, "alternate", "replays")).Parent!.FullName;
        const string header = """
            {"dateTime":"03.12.2026 22:02:00","playerName":"PlayerOne","mapDisplayName":"Map","vehicles":[{"id":271,"shipId":3539940816,"relation":0,"name":"PlayerOne"}]}
            """;
        try
        {
            WriteReplay(one, header);
            WriteReplay(two, header.Replace("PlayerOne", "PlayerTwo"));
            WriteReplay(bad, "{}");
            var baseline = ReplayCatalog.Scan(temp, db);
            Check(baseline.Count == 2 && ReplayCatalog.Scan(temp, db).SequenceEqual(baseline), "Cold and warm scans preserve replay results");
            var restored = NativeStatistics.PersistedReplayHeaders(Newtonsoft.Json.JsonConvert.SerializeObject(baseline));
            Check(restored != null && restored.SequenceEqual(baseline), "Stored replay headers round-trip through Rust");
            ReplayCatalog.Scan(alternate);
            Check(ReplayCatalog.Scan(temp, db).SequenceEqual(baseline), "SQLite cache reload works after switching replay roots");
            File.Delete(two);
            WriteReplay(one, header.Replace("\"Map\"", "\"NewMap\"", StringComparison.Ordinal));
            WriteReplay(bad, header.Replace("PlayerOne", "PlayerThree"));
            var refreshed = ReplayCatalog.Scan(temp, db);
            Check(refreshed.Count == 2 && refreshed.Any(row => row.Path == one && row.Map == "NewMap") &&
                refreshed.Any(row => row.Path == bad && row.Player == "PlayerThree") &&
                refreshed.All(row => row.Path != two), "Changed, removed and repaired replays refresh correctly");
        }
        finally { Directory.Delete(temp, recursive: true); }
        var oldSection = new NativeStatistics.SettingsSection("Legacy.Properties.Settings", true, ["RecordEncounters"]);
        Check(NativeStatistics.SelectSettingsSection([new("Unrelated.Properties.Settings", true, ["Language"]),
                oldSection with { InDefaultNamespace = false }, oldSection]) is { Index: 2 } &&
            NativeStatistics.SelectSettingsSection([oldSection, oldSection with { Name = "Other.Properties.Settings" }]) is { Index: null },
            "Native settings detection identifies one legacy section and rejects ambiguity");
        Console.WriteLine("Native replay index, arena scheduling, query expiry and settings selection matched");
    }

    private static void VerifyNativeReplayMetadata(string path)
    {
        using var file = new BinaryReader(File.OpenRead(path));
        Check(file.ReadUInt32() == 0x11343212 && file.ReadUInt32() > 0, "Replay metadata fixture framing");
        int length = file.ReadInt32();
        Check(length is > 0 and <= FileUtils.MaxArenaBytes, "Replay metadata fixture size");
        var header = NativeStatistics.ReplayMetadata(file.ReadBytes(length));
        var managed = FileUtils.ReadCatalogHeader(path, out var managedArenaId, useNative: false);
        var indexed = FileUtils.ReadCatalogHeader(path, out var indexedArenaId);
        Check(header != null && header == managed && indexed == managed && indexedArenaId == managedArenaId,
            "Native replay metadata matches the original catalog and preserves the game log lookup key");
        var vehicles = (JArray)FileUtils.ReadReplayArenaInfo(path)["vehicles"]!;
        var speakers = ReplayChat.TryReadSpeakers(vehicles);
        Check(speakers != null && speakers.SequenceEqual(ReplayChat.ReadSpeakersManaged(vehicles)), "Native speaker map matches the replay roster");

        var duplicates = JArray.Parse("""
            [{"id":100,"name":"Self","shipId":18,"relation":0},{"id":100,"name":"Duplicate","shipId":19,"relation":2},
            {"id":101,"name":"小隊","shipId":"022","relation":1},{"id":102,"name":"Unknown","relation":9},{"name":"Missing ID","relation":1}]
            """);
        Check(ReplayChat.TryReadSpeakers(duplicates) is { Count: 3 } mapped &&
            mapped.SequenceEqual(ReplayChat.ReadSpeakersManaged(duplicates)) &&
            mapped[100].Side == ReplayChat.Side.Self && mapped[102].Side == ReplayChat.Side.Unknown,
            "Native speakers preserve the first ID, relation and recorded ship ID");

        static JArray Row(string id, string name, int team, long primary, long fallback)
        {
            var fields = new JArray(Enumerable.Repeat(JValue.CreateNull(), 550));
            fields[0] = id; fields[1] = name; fields[6] = team; fields[7] = "18"; fields[8] = fallback; fields[14] = primary;
            return fields;
        }
        var platoon = new JObject
        {
            ["accountDBID"] = 10,
            ["playersPublicInfo"] = new JObject
            {
                ["10"] = Row("10", "Ålice", 0, 8, 0),
                ["11"] = Row("11", "Wing", 0, -1, 8),
                ["12"] = Row("12", "wing", 0, 8, 0),
                ["13"] = Row("13", "Enemy", 1, 8, 0),
                ["14"] = Row("14", "Solo", 0, 0, 8)
            }
        };
        var own = new ReplayChat.Speaker("ålice", "18", ReplayChat.Side.Self);
        var members = ReplayChat.TryDivisionMembers(platoon, own);
        Check(members != null && members.SequenceEqual(new[] { "Ålice", "Wing" }) &&
            members.SequenceEqual(ReplayChat.DivisionMembersManaged(platoon, own)),
            "Native platoon honors ordinal ignore-case, first group field and distinct ally names");
        ((JArray)platoon["playersPublicInfo"]!["13"]!)[6] = "0";
        Check(ReplayChat.TryDivisionMembers(platoon, own) == null &&
            ReplayChat.DivisionMembers(platoon, own).SequenceEqual(members!), "Malformed team tokens retain C# comparison");

        var transcript = ReplayChat.Read(path, default);
        var reference = ReplayChat.Read(path, default, useNativeFields: false);
        Check(transcript.Messages.Count > 0 && transcript.Messages.SequenceEqual(reference.Messages),
            "Native speaker and platoon projection preserves the full transcript");
        Console.WriteLine($"Replay header, {speakers!.Count} speakers and {transcript.Messages.Count} messages match C#");
    }

    private static void VerifyNativeIdentityReports()
    {
        var search = JArray.Parse("""
            [{"name":"Captain2","spa_id":7},
             {"name":"CAPTAIN","spa_id":"00042","hidden":false,"statistics":{"pvp":{"battles_count":15.5,"wins":6}}},
             {"name":"Captain","spa_id":"13","hidden":true}]
            """);
        Check(NativeStatistics.TryAccountSearch(search, "Captain", out var found) &&
            JToken.DeepEquals(found, ReplayStatsClient.ReadAccountSearchManaged(search, "Captain")) &&
            (string?)found?["id"] == "42" && (double?)found?["battles"] == 15.5, "Exact search selects the first case-insensitive match");
        ((JObject)search[1]!)["hidden"] = true;
        Check(NativeStatistics.TryAccountSearch(search, "Captain", out var hidden) &&
            (string?)hidden?["id"] == "42" && hidden?["battles"] == null, "Hidden search hits keep the ID and suppress the preview");
        ((JObject)search[1]!)["spa_id"] = 0;
        Check(NativeStatistics.TryAccountSearch(search, "Captain", out var noId) && noId == null,
            "The second exact row cannot override an invalid first ID");
        Check(NativeStatistics.TryAccountSearch(search, "No result", out var missing) && missing == null,
            "A valid no-hit response does not require a second lookup");
        var unicode = JArray.Parse("""[{"name":"Победа","spa_id":99}]""");
        Check(!NativeStatistics.TryAccountSearch(unicode, "ПОБЕДА", out _) &&
            (string?)ReplayStatsClient.ReadAccountSearchManaged(unicode, "ПОБЕДА")?["id"] == "99",
            "Non-ASCII identity uses the original ordinal comparison");

        var original = new NativeStatistics.ReportFields(1, 100.5, 2, 1500, null, 3);
        var saved = new NativeStatistics.ReportFields(2, 0, null, null, 7, 1);
        var unknown = saved with { Outcome = 0 };
        var requests = new NativeStatistics.ReportSource[]
        {
            new(original, saved, true, true, true),
            new(original, saved, true, true, false),
            new(original with { Outcome = 0 }, unknown, true, true, true),
            new(original, unknown, true, true, true),
            new(original, saved, true, false, false),
            new(original, null, true, true, false),
            new(original, null, false, true, false)
        };
        var outcomes = NativeStatistics.ApplyCachedReports(requests);
        Check(outcomes is { Length: 7 } && outcomes[0].Fields == new NativeStatistics.ReportFields(2, 0, 2, 1500, 7, 1) &&
            outcomes[1].Fields == outcomes[0].Fields && outcomes[2].Fields.Outcome == 0 && outcomes[3].Fields.Outcome == 1 &&
            outcomes[5].Fields == original, "Cached report projection preserves numeric and outcome precedence");
        Check(outcomes!.Select(row => row.NeedsReplay).SequenceEqual(new[] { false, true, true, false, false, true, false }),
            "Fresh, stale, missing revision and missing path use the original replay retry rules");

        string[] payloads =
        [
            """{"Outcome":"draw","Damage":0,"Frags":null,"Experience":1200,"Planes":1,"Division":2}""",
            """{"outcome":"win","Damage":"3"}""",
            """{"Outcome":"loss","Damage":3.5}""",
            """{"Outcome":"unknown"}"""
        ];
        var decoded = NativeStatistics.DecodeCachedReports(payloads);
        Check(decoded is [{ Outcome: "draw", Damage: 0, Frags: null, Experience: 1200, Planes: 1, Division: 2 },
            null, null, { Outcome: "unknown", Damage: null }] &&
            Newtonsoft.Json.JsonConvert.DeserializeObject<ReplayPostBattle.Result>(payloads[1]) is { Outcome: "win", Damage: 3 },
            "Cached report decoding preserves exact fields and defers older JSON to C#");
        const string prefix = "[SysMessagesFactory] Got message: ";
        string[] logs =
        [
            prefix + "{'arenaUniqueID': 00123, 'winnerTeamId': -1, 'teamId': 0, 'damage': 8, 'damage': -2, 'shipsKilled': 0}",
            prefix + "{'arenaUniqueID':\u00a0456, 'winnerTeamId': 0, 'teamId': 1, 'damage': 9223372036854775808, 'shipsKilled': 2}",
            prefix + "{'arenaUniqueID': 789, 'winnerTeamId': 1, 'teamId': 1, 'shipsKilled': 2147483648}",
            prefix + "{'arenaUniqueID': 42, 'winnerTeamId': 3, 'teamId': 1}",
            "another message: {'arenaUniqueID': 1, 'winnerTeamId': 1, 'teamId': 1}"
        ];
        var logRows = NativeStatistics.ReadGameLog(logs);
        Check(logRows != null && logRows.SequenceEqual(logs.Select(ReplayOutcomes.DecodeLogLineManaged)) &&
            logRows[0] is { Arena: "00123", Outcome: "draw", Damage: 8, Frags: 0 } &&
            logRows[1] is { Outcome: "loss", Damage: null, Frags: 2 } &&
            logRows[2] is { Outcome: "win", Frags: null } && logRows[3] == null && logRows[4] == null,
            "Game-log result fields match the managed parser for draws, Unicode whitespace and invalid counters");
        const string wideId = "4294967301";
        var wideSearch = new JArray(new JObject { ["name"] = "Wide", ["spa_id"] = wideId });
        Check(WoWsNumbers.UInt32Id(wideId) == null && WoWsNumbers.AccountId(wideId) == wideId &&
            WoWsNumbers.AccountId("9007199254740992") == null &&
            NativeStatistics.TryAccountSearch(wideSearch, "Wide", out var wide) && (string?)wide?["id"] == wideId,
            "Wide account identities keep exact digits without widening ship identifiers");
        var wideClan = JObject.Parse("""
            {"status":"ok","is_hidden_statistics":false,"items":[{"id":4294967301,"season_id":12,
             "is_hidden_statistics":false,"battles_count":1}]}
            """);
        Check(NativeClanSeason.Read(wideClan,12) is { } season &&
            season.Participants.Select(NativeClanSeason.Season.Id).SequenceEqual([wideId]),
            "Rust clan projection preserves wide player identities");
        Console.WriteLine("Native account identity, cached report merge, stored report and game log comparisons passed");
    }

    private static void VerifyNativeAccountHistory()
    {
        var account = JObject.Parse("""
            {"hidden_profile":false,"statistics":{"basic":{"karma":10},"pvp":{
              "battles_count":3,"wins":2,"damage_dealt":9007199254740993,"original_exp":0},
              "pvp_solo":{},"pvp_div2":{"unrecognized":5},
              "pvp_div3":{"battles_count":1,"wins":1,"damage_dealt":5.5}}}
            """);
        var native = NativeStatistics.AccountTotals(account);
        Check(native is { Hidden: false, Karma: 10, Modes: [{ Damage: 9007199254740993, Xp: 0 },
            { Mode: "pvp_solo", Battles: 0 }, { Mode: "pvp_div3", Damage: null }] },
            "Native account modes preserve integer counters and zero battles");
        Check(NativeStatistics.AccountTotals(JObject.Parse("""{"hidden_profile":true}"""))
            is { Hidden: true, Modes.Length: 0, Karma: null }, "Hidden account has no published counters");
        Check(NativeStatistics.AccountTotals(JObject.Parse("""{"hidden_profile":"true"}""")) is { Hidden: true },
            "Native account parsing respects the string form of the hidden profile flag");
        var stats = (JObject)account["statistics"]!;
        var ship = JObject.Parse("""{"battles_count":2.5,"wins":1,"damage_dealt":1800,"original_exp":null}""");
        var roster = NativeStatistics.AccountRoster(stats, ship);
        Check(roster != null &&
            roster.Solo.Battles == 0 && roster.Duo.Battles == -1 && roster.Ship.WinRate == .4 &&
            roster.Ship.MeanXp == -1, "Live roster keeps permissive counters and distinguishes empty rows from missing stats");

        var rows = new NativeStatistics.HistoryOutcomeRow[]
        {
            new(0, true, true, 0, 0, new(2, 8, 2)),
            new(0, true, false, null, null, new(2, 8, 2)),
            new(0, true, false, null, 0, new(2, 8, 2)),
            new(1, false, false, null, null, null),
            new(2, true, false, 100, 1, null),
            new(3, true, false, 100, 0, new(3, 8, 2)),
            new(4, true, false, 10.5, null, new(1, 11, 3))
        };
        var result = NativeStatistics.ResolveHistory(rows, selectLogs: true);
        Check(result != null && result.Wanted.SequenceEqual(new[] { 1, 4, 6 }),
            "Only the first eligible row for each replay key requests a log");
        Check(result!.Merged[0] is { Outcome: null, Damage: 0, Frags: 0 } &&
            result.Merged[1] is { Outcome: 2, Damage: 8, Frags: 2 } &&
            result.Merged[2] is { Outcome: 2, Damage: 8, Frags: 0 } &&
            result.Merged[3] is { Outcome: null, Damage: null, Frags: null } &&
            result.Merged[5] is { Outcome: 3, Damage: 100, Frags: 0 } &&
            result.Merged[6] is { Outcome: 1, Damage: 10.5, Frags: 3 },
            "Known outcomes, draw, existing zero, and missing counters keep their precedence");
        Check(NativeStatistics.ResolveHistory(rows, selectLogs: false) is { Wanted.Length: 0 } merged &&
            merged.Merged.SequenceEqual(result.Merged), "After log discovery, merge without a new lookup");

        long[][] snapshot =
        [
            [0, 0, 2, 1, 80, 9, 100, 0],
            [4179539152, 0, 2, 1, 80, 3, 100, 0],
            [0, 1, 1, 1, 60, 2, 90, 0],
            [4179539152, 1, 1, 1, 60, 1, 90, 0]
        ];
        var projected = NativeStatistics.ProjectSharedHistory(snapshot);
        Check(projected is { Modes: [{ Mode: "pvp", Battles: 2, Wins: 1, Damage: 80, Frags: 9, Xp: 100, Planes: 0 },
            { Mode: "pvp_solo", Battles: 1, Frags: 2 }, { Battles: 0 }, { Battles: 0 }],
            Ships: [{ ShipId: "4179539152", Stats.Frags: 3 }, { Stats.Frags: 1 }] },
            "Shared snapshot validates totals and keeps legacy account frag counts");
        Check(NativeStatistics.ProjectSharedHistory([.. snapshot, snapshot[1]]) == null,
            "Shared snapshot rejects duplicate ship/mode pairs");
        snapshot[1][4] = 81;
        Check(NativeStatistics.ProjectSharedHistory(snapshot) == null,
            "Shared snapshot rejects account/ship totals that disagree");
        string[][] csvRows = [["資料", "", "含\"雙引號", "含\n換行"], ["\r首字元", "\u00a0=1+2", " -42", "＠全形"], ["@A1", "+5", "  文字", "NDA"]];
        string expectedCsv = string.Concat(csvRows.Select(row => string.Join(",", row.Select(HistoryStore.CsvCell)) + "\r\n"));
        Check(HistoryCsvWriter.FormatNative(csvRows, "\r\n") == expectedCsv,
            "Native CSV preserves quoting, spreadsheet formula protection and Windows line endings");
        using var csvOutput = new StringWriter { NewLine = "\r\n" };
        var csv = new HistoryCsvWriter(csvOutput);
        for (int i = 0; i < 25; i++) foreach (var row in csvRows) csv.Row(row);
        csv.Flush();
        Check(csvOutput.ToString() == string.Concat(Enumerable.Repeat(expectedCsv, 25)),
            "CSV exports preserve input order across batch boundaries");
        Console.WriteLine("Native account, roster, history outcome, shared snapshot and CSV comparisons passed");
    }

    private static void VerifyNativeContinuation()
    {
        var rows = new NativeStatistics.HistorySource[]
        {
            new(0, true, false, 219),  // InferredWin, Outcome, Frags, Planes, Division, MatchGroup.
            new(1, false, true, 0),
            new(0, false, true, 14),  // Outcome, Damage, Frags.
            new(0, false, false, 36), // Damage and Experience take precedence from local row.
            new(1, false, false, 2)
        };
        var merged = NativeStatistics.MergeHistory(rows);
        Check(merged is [{ First: 3 }, { First: 4 }], "History native merge entry point");
        Check(merged![0].Sources.SequenceEqual(new int?[] { 0, 0, 3, 0, 0, 3, 0, 0 }), "History field precedence");
        Check(merged[1].Sources.SequenceEqual(new int?[] { null, 4, null, null, null, null, null, null }),
            "Distinct compound history key");
        var links = NativeStatistics.LinkHistory([0, 0, 1, 4], [2, 0, 3, 0, 2, 1]);
        Check(links != null && links.Matched.SequenceEqual(new int?[] { 1, 1, 5, null }) &&
            links.Unmatched.SequenceEqual(new[] { 0, 2 }), "First replay wins while missing replays preserve discovery order");

        const string fleet = """
            {"status":"ok","data":{"123":{"statistics":{
              "4259231440":{"pvp_div2":{"battles_count":2,"wins":2,"original_exp":8100,"premium_exp":11500,"max_exp":3700},
                            "pvp":{"battles_count":3,"wins":2,"damage_dealt":90000,"frags":1,"original_exp":"old","planes_killed":0}},
              "4179539152":{"pvp":{"battles_count":1,"wins":2}},
              "3246831056":{"pvp_solo":{"battles_count":8,"wins":0,"damage_dealt":75893}}
            }}}}
            """;
        var nativeFleet = NativeFleet.Parse(fleet, "123");
        Check(nativeFleet != null && nativeFleet.Length == 3 &&
            nativeFleet.SequenceEqual(NativeStatistics.DecodeCareerFleet(fleet, "123")!), "Native fleet field and source order parity");
        const string duplicate = """{"status":"ok","data":{"123":{"statistics":{"1":{"pvp":{"battles_count":1,"wins":1}},"1":{"pvp":{"battles_count":2,"wins":1}}}}}}""";
        Check(NativeFleet.Parse(duplicate, "123") == null && ReplayStatsClient.ParseFleet(duplicate, "123").Single().Stats.Battles == 2,
            "The complete Rust parser keeps the last duplicate ship entry");
        Check(NativeFleet.Parse("""{"status":"ok","data":{"123":{"hidden_profile":true,"statistics":{"1":{"pvp":{"battles_count":1,"wins":1}}}}}}""", "123")
            is { Length: 0 }, "The native fleet projection honors account privacy");

        string shipFile = Path.Combine(AppContext.BaseDirectory, "Resources", "Json", "ships.json");
        ShipInfoUtils.ReadShipInfoFile(shipFile);
        var ships = ((JObject)JObject.Parse(File.ReadAllText(shipFile))["ships"]!).Properties().Select(ship => ship.Name).ToArray();
        int comparisons = 0;
        foreach (var language in Enum.GetValues<Language>().Where(l => l != Language.AUTO))
        {
            Check(ShipInfoUtils.HasNativeDisplayNames(language), $"Native ship name selection for {language}");
            foreach (string ship in ships)
            foreach (bool shortName in new[] { false, true })
            {
                Check(ShipInfoUtils.DisplayName(ship, language, shortName) ==
                    ShipInfoUtils.DisplayName(ship, language, shortName, useNative: false),
                    $"Ship name selection differs for {ship} {language}");
                comparisons++;
            }
        }
        Console.WriteLine($"Native history merge/link fixtures, fleet response fixtures and {comparisons} localized ship names match");
    }

    private static void Check(bool passed, string name)
    {
        if (!passed) throw new InvalidOperationException(name);
    }
}
