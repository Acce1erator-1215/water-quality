using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using ApeRadar.Models;
using ApeRadar.Utils;
using Newtonsoft.Json.Linq;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        string root = Path.Combine(Path.GetTempPath(), "water-quality-regression-" + Guid.NewGuid().ToString("N"));
        var daily = HistoryResults.Count(Enumerable.Repeat("win", 13)
            .Concat(Enumerable.Repeat("loss", 14)).Concat(["unknown", ""]));
        Check(daily.Total == 29 && daily.Unknown == 2 && daily.Rate("0%") == "48%",
            "Daily history includes unknown records in its total and excludes them from win rate");
        Check(HistoryResults.Count(["win", "loss", "draw"]).Known == 3 &&
            HistoryResults.Count(["unknown"]).WinRate == null, "Draws count and missing results never become losses");
        Check(HistoryResults.Day("04.12.2026 21:00:00") == HistoryResults.Day("2026-12-04 21:00:00") &&
            HistoryResults.Day("") == null, "Different history date formats group by the same calendar day");
        Check(HistoryResults.IsRandom("pvp") &&
            new[] { "", "ranked", "brawl", "cooperative", "event", "scenario", "training" }.All(mode => !HistoryResults.IsRandom(mode)),
            "Random-only reports exclude other modes and unknown records");
        Check(ReplayCatalog.MatchGroup(JObject.Parse("""{"matchGroup":"pvp","gameType":"RandomBattle","scenario":"ST_Test"}""")) == "training" &&
            ReplayCatalog.MatchGroup(JObject.Parse("""{"matchGroup":"pvp","gameType":"RandomBattle","scenario":"domination_localweather_3point"}""")) == "pvp",
            "Training replay aliases are excluded and normal weather variants still count");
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
        File.WriteAllText(raw, valid.Replace("3539940816", "{}"));
        Reject(() => FileUtils.ReadTempArenaInfoFile(raw));
        using (var large = File.Create(raw)) large.SetLength(FileUtils.MaxArenaBytes + 1);
        Reject(() => FileUtils.ReadTempArenaInfoFile(raw));
        Check(ReplayCatalog.Scan(root).Count == 1, "A bad replay is isolated");
        WriteReplay(invalid, valid.Replace("22:02:00", "22:04:00"));
        Check(ReplayCatalog.Scan(root).Count == 2, "A replaced replay is reindexed");

        string catalog = Path.Combine(AppContext.BaseDirectory, "Resources", "Json", "ships.json");
        ShipInfoUtils.ReadShipInfoFile(catalog);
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
        Check(RosterOrdering.GroupShips(new[] { ("a", "Ship1"), ("b", "Ship2"), ("c", "Ship1") }, row => row.Item2)
            .Select(row => row.Item1).SequenceEqual(new[] { "a", "c", "b" }), "Identical ships stay adjacent");
        var a = new Player("Alpha", Server.ASIA, "0", "3539940816") { AccountWinrate = 0.5, DevastatingStrikeCount = 202, Karma = -1, CurrentKarma = 44 };
        var b = new Player("Bravo", Server.ASIA, "1", "3539940816") { AccountWinrate = 0.5 };
        Check(RosterOrdering.CompareWinrate(a, b, false) == 0, "Equal statistics compare equal");
        Check(new Battlefield("history", DateTimeOffset.UtcNow, new() { a, b }, archived: true).EnemyAvgAccountWinrate == -1,
            "Empty team has a missing value");

        using (var db = HistoryStore.Open(Path.Combine(root, "regression.db"), false))
        using (var command = db.CreateCommand())
        {
            command.CommandText = "SELECT 1";
            Check((long)command.ExecuteScalar()! == 1, "SQLite provider works with the upgraded platform");
        }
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
        string installation = Directory.CreateDirectory(Path.Combine(root, "installed")).FullName;
        string payload = Directory.CreateDirectory(Path.Combine(root, "payload")).FullName;
        File.WriteAllText(Path.Combine(installation, "README.txt"), "old");
        File.WriteAllText(Path.Combine(installation, "placement.config"), "user");
        File.WriteAllText(Path.Combine(payload, "README.txt"), "new");
        ApplicationUpdate.InstallFiles(payload, installation, Path.Combine(root, "backup"));
        Check(File.ReadAllText(Path.Combine(installation, "README.txt")) == "new" &&
            File.ReadAllText(Path.Combine(installation, "placement.config")) == "user", "Preserve user files when updating");

        var fake = new ReplayStatsClient((url, _) =>
        {
            if (url.Contains("search/"))
                return Task.FromResult(JObject.Parse("""{"status":"ok","data":[{"name":"PlayerOne","spa_id":"1"}]}"""));
            if (url.Contains("/clans/"))
                return Task.FromResult(JObject.Parse("""{"status":"ok","data":{"clan":{"tag":"DEMO","color":1024991}}}"""));
            if (url.Contains("/ships/")) throw new HttpRequestException("Simulated missing ship service");
            return Task.FromResult(JObject.Parse("""{"status":"ok","data":{"1":{"statistics":{"basic":{"karma":21},"pvp":{"battles_count":10,"wins":6,"damage_dealt":500000}}}}}"""));
        });
        var fetched = fake.QueryRoster((JArray)JObject.Parse(valid)["vehicles"]!, Server.ASIA, null, true).GetAwaiter().GetResult();
        Check(!fetched.Complete && fetched.Players.Single() is { Karma: 21, AccountWinrate: 0.6, ClanTag: "[DEMO]", ShipWinrate: -1 },
            "One unavailable endpoint preserves usable fields and marks the roster partial");
        bool canceled = false;
        try { fake.QueryRoster((JArray)JObject.Parse(valid)["vehicles"]!, Server.ASIA, null, true, new CancellationToken(true)).GetAwaiter().GetResult(); }
        catch (OperationCanceledException) { canceled = true; }
        Check(canceled, "An obsolete request is canceled");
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

    private static void Check(bool passed, string name)
    {
        if (!passed) throw new InvalidOperationException(name);
    }
}
