using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.IO;
using System.Linq;
using WaterQuality.Utils;
using Newtonsoft.Json.Linq;
using static WaterQuality.Utils.ReplayPostBattle;

internal static class ReplayParity
{
    private sealed record Original(JObject Document, long Arena, Scoreboard Board);

    // Produce the wire format independently, including the feedback between Blowfish blocks.
    internal static void VerifyFixture(string root, JObject document)
    {
        Directory.CreateDirectory(root);
        string path = Path.Combine(root, "測試.wowsreplay");
        var sample = (JObject)document.DeepClone();
        sample["arenaUniqueID"] = 55;
        void Write()
        {
            byte[] json = System.Text.Encoding.UTF8.GetBytes(sample.ToString(Newtonsoft.Json.Formatting.None));
            using var compressed = new MemoryStream();
            using (var writer = new BinaryWriter(new System.IO.Compression.ZLibStream(compressed,
                System.IO.Compression.CompressionLevel.Fastest, leaveOpen: true)))
            {
                writer.Write(json.Length + 4);
                writer.Write(0x22);
                writer.Write(0);
                writer.Write(json.Length);
                writer.Write(json);
            }
            using var file = new BinaryWriter(File.Create(path));
            file.Write(0x11343212);
            file.Write(3);
            var header = """{"dateTime":"01.01.2026 12:00:00","matchGroup":"pvp","vehicles":[{"relation":1,"name":"Mate","shipId":3298768880}]}"""u8;
            file.Write(header.Length);
            file.Write(header);
            file.Write(0);
            file.Write(4);
            file.Write("1.55"u8);
            file.Write(json.Length + 16);
            file.Write((int)compressed.Length);
            compressed.SetLength((compressed.Length + 7) & ~7L);
            var cipher = new Org.BouncyCastle.Crypto.Engines.BlowfishEngine();
            cipher.Init(true, new Org.BouncyCastle.Crypto.Parameters.KeyParameter(Convert.FromHexString("29B7C909383F8488FA98EC4E131979FB")));
            long previous = 0;
            var block = new byte[8];
            for (int i = 0; i < compressed.Length; i += 8)
            {
                var current = BitConverter.ToInt64(compressed.GetBuffer(), i);
                cipher.ProcessBlock(BitConverter.GetBytes(current ^ previous), 0, block, 0);
                file.Write(block);
                previous = current;
            }
        }
        Write();
        bool hasLibrary = File.Exists(Path.Combine(AppContext.BaseDirectory, "water_replay.dll"));
        if (NativeReplay.TryRead(path, default, out var parsed, out _) != hasLibrary || (hasLibrary && parsed?.Arena != 55))
            throw new InvalidDataException("Native ABI or managed fallback unavailable");
        if (ReadScoreboard(path)?.Players.Length != 3 ||
            ReadParticipantExperience(path, "41", "Mate", "3298768880", default)?.Experience != 1490 ||
            Read(path, ReplayCatalog.Revision(new FileInfo(path)), "PlayerOne", "3298768880")?.Damage != 87000)
            throw new InvalidDataException("Replay entry points");
        try
        {
            NativeReplay.ReadCached(path, new System.Threading.CancellationToken(true), out _);
            throw new InvalidOperationException("Cache ignored cancellation");
        }
        catch (OperationCanceledException) { }
        ParticipantExperience[] RecentFor(string account) => ReadRecentExperience([path, path], account, "Mate", default);
        if (RecentFor("41") is not [{ Experience: 1490 }] || RecentFor("42").Length != 0 ||
            RecentFor("41") is not [{ Experience: 1490 }]) throw new InvalidDataException("Recent identity and deduplication");
        if (hasLibrary)
            System.Threading.Tasks.Parallel.For(0, 32, new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = 4 }, i =>
            {
                if (!NativeReplay.TryRead(path, default, out var concurrent, out _) ||
                    concurrent?.Participant("41", "Mate", "3298768880")?.Experience != 1490)
                    throw new InvalidDataException("Concurrent native reads");
            });
        ((JArray)sample["playersPublicInfo"]!["41"]!)[416] = 1800;
        ((JArray)sample["playersPublicInfo"]!["42"]!).Add(0);
        Write();
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(-1));
        if (NativeReplay.TryRead(path, default, out _, out _) || ReadScoreboard(path)?.Players.Length != 2 || RecentFor("41") is not [{ Experience: 1800 }])
            throw new InvalidDataException("Mixed schema must retry with managed decoder");
        sample["arenaUniqueID"] = 56;
        Write();
        if (ReadScoreboard(path) != null) throw new InvalidDataException("Wrong arena");
        File.WriteAllBytes(path, [1,2,3]);
        if (ReadScoreboard(path) != null) throw new InvalidDataException("Truncated replay");
    }

    // Read the existing database without migration or writes. Scope the comparison to
    // the exact replay revisions in the supplied catalog, including cached unknowns.
    internal static void VerifySaved(string root, int expectedReports)
    {
        var saved = HistoryStore.ReadReports(HistoryStore.LocalDb).Values.ToLookup(x => x.Revision);
        int compared = 0, empty = 0;
        foreach (var file in ReplayCatalog.Scan(root))
        {
            var (stamp, owner) = HistoryResults.MatchKey(file.Stamp, file.Player);
            var rows = saved[file.Revision].Where(x => x.Key.Stamp == stamp && x.Key.Owner == owner).ToArray();
            var report = Read(file.Path, file.Revision, file.Player, file.Ship);
            if (report == null && rows.Length == 0) { empty++; continue; }
            if (report == null || rows.Length != 1 || rows[0].Report != report)
                throw new InvalidDataException($"Stored report mismatch at {stamp}");
            compared++;
        }
        Console.WriteLine($"Existing reports verified={compared}, no recorded report={empty}");
        if (compared != expectedReports) throw new InvalidDataException("Saved report count changed");
    }

    [DllImport("kernel32.dll")]
    private static extern bool QueryThreadCycleTime(IntPtr thread, out ulong cycles);
    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentThread();

    // Use the same executable with each release's DLL in its own folder.
    // Bypass the report cache, warm the JIT and count native allocations too.
    internal static void Benchmark(string root)
    {
        var files = ReplayCatalog.Scan(root).OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ToArray();
        if (files.Length == 0) throw new InvalidDataException("No replays");
        int boards = 0, players = 0;
        long native = 0;
        void Parse(ReplayCatalog.Item file)
        {
            if (!NativeReplay.TryRead(file.Path, default, out var report, out ulong bytes))
                throw new InvalidDataException("Native parser unavailable or rejected file");
            if (report?.Board() is { } board)
            {
                boards++;
                players += board.Players.Length;
            }
            native += (long)bytes;
        }
        foreach (var f in files.Take(10)) Parse(f);
        boards = players = 0;
        native = 0;
        using var process = Process.GetCurrentProcess();
        var cpu = process.TotalProcessorTime;
        if (!QueryThreadCycleTime(GetCurrentThread(), out ulong first)) throw new InvalidOperationException();
        long before = GC.GetAllocatedBytesForCurrentThread();
        var watch = Stopwatch.StartNew();
        foreach (var f in files) Parse(f);
        watch.Stop();
        var managed = GC.GetAllocatedBytesForCurrentThread() - before;
        cpu = process.TotalProcessorTime - cpu;
        if (!QueryThreadCycleTime(GetCurrentThread(), out ulong last)) throw new InvalidOperationException();
        Console.WriteLine($"files={files.Length} boards={boards} players={players} elapsed={watch.Elapsed.TotalSeconds:F3}s CPU={cpu.TotalSeconds:F3}s managed={managed} native={native} total={managed+native} cycles={last-first}");
        before = GC.GetAllocatedBytesForCurrentThread();
        watch.Restart();
        for (int i = 0; i < 20; i++)
            if (ReplayCatalog.Scan(root).Count != files.Length) throw new InvalidDataException("Rescan changed replay count");
        watch.Stop();
        Console.WriteLine($"20 warm scans elapsed={watch.Elapsed.TotalMilliseconds:F2}ms managed={GC.GetAllocatedBytesForCurrentThread()-before}");
    }

    internal static void Run(string root, int? limit)
    {
        ShipInfoUtils.ReadShipInfoFile(Path.Combine(AppContext.BaseDirectory, "Resources", "Json", "ships.json"));
        var expected = PersonalRating.LocalExpected() ?? throw new InvalidOperationException("Missing PR data");
        var files = ReplayCatalog.Scan(root).OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase).Take(limit ?? int.MaxValue).ToArray();
        if (files.Length == 0 || (limit != null && files.Length != limit)) throw new InvalidOperationException("Replay count");
        var recent = new System.Collections.Generic.Dictionary<(string Id, string Player),
            System.Collections.Generic.List<(string Path, ParticipantExperience Score)>>();
        long oldTime = 0, newTime = 0, managed = 0, hybrid = 0, rust = 0;
        int reports = 0, players = 0, failures = 0, retries = 0, empty = 0, pr = 0, mc = 0, xp = 0;
        int nativeCredits = 0, fallbackCredits = 0, absentCredits = 0, nativeReports = 0, nativeCareerPr = 0;
        var catalog = TestShips.Current;
        for (int i = -Math.Min(files.Length, 6); i < files.Length; i++)
        {
            var file = files[i < 0 ? -i - 1 : i];
            Original? old = null;
            NativeReplay? native = null;
            Scoreboard? board = null;
            bool success = false;
            void Reference()
            {
                long start = Stopwatch.GetTimestamp(), before = GC.GetAllocatedBytesForCurrentThread();
                old = FindResult(file.Path, (doc, id) => DecodeScoreboard(doc) is { } b ? new Original(doc, id, b) : null, default);
                if (i < 0) return;
                oldTime += Stopwatch.GetTimestamp() - start;
                managed += GC.GetAllocatedBytesForCurrentThread() - before;
            }
            void Hybrid()
            {
                long start = Stopwatch.GetTimestamp(), before = GC.GetAllocatedBytesForCurrentThread();
                success = NativeReplay.TryRead(file.Path, default, out native, out ulong bytes);
                board = native?.Board();
                if (i < 0) return;
                newTime += Stopwatch.GetTimestamp() - start;
                hybrid += GC.GetAllocatedBytesForCurrentThread() - before;
                rust += (long)bytes;
            }
            if (i % 2 == 0) { Reference(); Hybrid(); } else { Hybrid(); Reference(); }
            if (i < 0) continue;
            if (i % 100 == 99) Console.WriteLine($"checked {i+1} files, {retries} retries, {failures} differences");
            if (!success)
            {
                if (++retries <= 5) Console.WriteLine($"Native rejection #{i}, reference board={old != null}");
                continue;
            }
            if (old == null && native == null) { empty++; continue; }
            if (old == null || native == null || board == null || old.Arena != native.Arena)
            {
                failures++;
                continue;
            }
            reports++;
            void Compare(object a, object b)
            {
                var left = JToken.FromObject(a);
                var right = JToken.FromObject(b);
                if (JToken.DeepEquals(left, right)) return;
                if (++failures <= 3)
                {
                    var diff = ((JObject)left).Descendants().OfType<JValue>()
                        .FirstOrDefault(t => !JToken.DeepEquals(t, right.SelectToken(t.Path)));
                    Console.WriteLine($"Difference #{i} {diff?.Path}");
                }
            }
            if (native.NetCredits.HasValue) nativeCredits++;
            else if (board.NetCredits.HasValue) fallbackCredits++;
            else absentCredits++;
            Compare(old.Board, board);
            Compare(old.Board, (native with { NetCredits = null }).Board());
            var result = BattlePerformance.Build(board, file.MatchGroup, expected);
            Compare(BattlePerformance.BuildManaged(old.Board, file.MatchGroup, expected, catalog), result);
            if (NativeStatistics.TryBattle(board, file.MatchGroup, expected, catalog, false, out var nativeReport)
                && nativeReport != null)
            {
                nativeReports++;
                Compare(result, nativeReport);
            }
            var sampleFleet = board.Players.Select(p => new PersonalRating.ShipResult(p.Ship, 2, 1, p.Damage, p.Frags)).ToArray();
            if (NativeStatistics.TryRating(sampleFleet, expected, sampleFleet.Length * 2, out var nativeRating))
            {
                nativeCareerPr++;
                if (PersonalRating.CalculateManaged(sampleFleet, expected, sampleFleet.Length * 2) != nativeRating)
                {
                    if (++failures <= 3) Console.WriteLine($"Career PR difference #{i}");
                }
            }
            foreach (var row in result.Allies.Players.Concat(result.Enemies.Players))
            {
                if (row.Rating != null) pr++;
                if (row.Contribution != null) mc++;
            }
            if (Decode(old.Document, file.Player, file.Ship) != native.Own(file.Player, file.Ship)) failures++;
            foreach (var p in old.Board.Players)
            {
                players++;
                var sample = DecodeParticipantExperience(old.Document, old.Arena, p.Account, p.Name, p.Ship);
                if (sample != null) xp++;
                if (sample != null && p.Account == old.Board.OwnerAccount &&
                    HistoryResults.IsRandom(file.MatchGroup) && HistoryResults.Timestamp(file.Stamp) is DateTime played)
                {
                    var key = (p.Account, file.Player);
                    if (!recent.TryGetValue(key, out var list)) recent[key] = list = new();
                    list.Add((file.Path, sample with { PlayedAt = new DateTimeOffset(played) }));
                }
                if (sample != native.Participant(p.Account, p.Name, p.Ship)) failures++;
            }
            if (ReplayCatalog.Revision(new FileInfo(file.Path)) != file.Revision) failures++;
        }
        foreach (var (identity, entries) in recent)
        {
            var paths = entries.Select(e => e.Path).ToArray();
            var samples = entries.Select(e => e.Score).DistinctBy(s => s.ArenaId).ToArray();
            for (int pass = 0; pass < 2; pass++)
            {
                var sw = Stopwatch.StartNew();
                var scores = ReadRecentExperience(paths, identity.Id, identity.Player, default);
                Console.WriteLine($"Recent pass={pass+1} samples={scores.Length}/{samples.Length} elapsed={sw.Elapsed.TotalMilliseconds:F1}ms");
                if (!scores.SequenceEqual(samples)) failures++;
            }
        }
        double speed = (double)oldTime / newTime, saved = 1 - (double)(hybrid + rust) / managed;
        Console.WriteLine($"credits Rust={nativeCredits} C# fallback={fallbackCredits} unavailable={absentCredits}, report Rust={nativeReports}/{reports}, career PR Rust={nativeCareerPr}/{reports}");
        Console.WriteLine($"files={files.Length} reports={reports} empty={empty} retries={retries} differences={failures} players={players} BXP={xp} PR={pr} MC={mc}");
        Console.WriteLine($"C# {oldTime/(double)Stopwatch.Frequency:F3}s {managed}B, hybrid {newTime/(double)Stopwatch.Frequency:F3}s {hybrid}B managed + {rust}B Rust, speed={speed:F3}x saved={saved:P2}");
        if (failures + retries != 0 || reports == 0 || pr == 0 || mc == 0 || xp == 0 ||
            nativeCredits == 0 || nativeReports != reports || nativeCareerPr != reports || speed < 1.5 || saved < .70)
            throw new InvalidOperationException("Replay parity or performance gate failed.");
    }
}
