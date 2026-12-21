using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using WaterQuality.Models;
using WaterQuality.Utils;

internal static partial class Program
{
    private static void VerifyStorageOwnership(string? copies)
    {
        string root = Directory.CreateTempSubdirectory("water-native-storage-").FullName;
        string path = Path.Combine(root, "戰績 資料庫.db");
        string favorites = Path.Combine(root, "舊版快照.db");
        var player = new PlayerReports.Favorite("Fleet Captain", Server.ASIA);
        PlayerReports.SetFavorite(player, true, favorites);
        PlayerReports.SetFavorite(player with { Name = "fLEET cAPTAIN" }, true, favorites);
        var date = new DateOnly(2026, 1, 20);
        PlayerReports.MarkChecked(player, date, favorites);
        PlayerReports.MarkChecked(player, date.AddDays(-1), favorites);
        Check(PlayerReports.Favorites(favorites).Single() == player && PlayerReports.Favorites(favorites, date).Length == 0 &&
            PlayerReports.Favorites(favorites, date.AddDays(1)).Single() == player, "Favorites preserve the NOCASE key and latest check date");
        PlayerReports.SetFavorite(player with { Name = "fleet captain" }, false, favorites);
        Check(PlayerReports.Favorites(favorites).Length == 0, "Favorites can be removed with a case-insensitive match");

        string stamp = "2026-01-20 15:00:00";
        string[][][] teams = [[new[] { "測試艦長", "Test", "10", "50" }], []];
        HistoryStore.Save(path, new(stamp, "測試艦長", "map", "Test", teams, "pvp"));
        HistoryStore.Save(path, new(stamp, "測試艦長", "map", "Replacement", teams, "pvp"));
        Check(LocalStorage.Read(path, LocalStorage.Query.LocalMatches).Single()[3].GetString() == "Replacement", "Battle upsert preserves the unique key");

        var key = new HistoryStore.ReportKey(stamp, "測試艦長", "ASIA");
        var result = new ReplayPostBattle.Result("win", 45123, 3, 910, 0, 1);
        HistoryStore.SaveReports(path, [new(key, "revision-a", result)]);
        var revised = result with { Damage = 50000 };
        HistoryStore.SaveReports(path, [new(key, "revision-b", revised)]);
        Check(HistoryStore.ReadReports(path)[key] == new HistoryStore.CachedReport(key, "revision-b", revised), "Cached report replacement round-trips");
        HistoryStore.SaveScanCache(path, "fixture", new[] { "快取", "row" });
        Check(HistoryStore.ReadScanCache<string[]>(path, "fixture")!.SequenceEqual(new[] { "快取", "row" }) &&
            LocalStorage.Read(path, LocalStorage.Query.ScanCache, "fixture", "stale-build").Count() == 0,
            "Cache data is isolated by build and remains readable by its caller");

        string replay = Path.Combine(root, "École 回放.wowsreplay");
        LocalStorage.Write(path, LocalStorage.Mutation.ReplaySnapshot, replay, "capture", HistoryStore.Encode(teams), 1, "r1");
        var replayRow = LocalStorage.Read(path, LocalStorage.Query.OneReplay, replay.ToLowerInvariant()).Single();
        Check(replayRow[0].GetString() == replay && replayRow[3].GetInt64() == 1 && replayRow[4].GetString() == "r1",
            "Single replay lookup preserves ordinal Unicode path matching and snapshot metadata");

        LocalStorage.WriteBatch(path, LocalStorage.Mutation.Outcomes, [[stamp, "owner", "win", 50000L, 2]]);
        LocalStorage.WriteBatch(path, LocalStorage.Mutation.Outcomes, [[stamp, "owner", "loss", null, 3]]);
        var outcome = LocalStorage.Read(path, LocalStorage.Query.Outcomes).Single();
        Check(outcome[2].GetString() == "win" && outcome[3].GetInt64() == 50000 && outcome[4].GetInt64() == 3,
            "Outcome merges preserve established results and nonempty details");

        try
        {
            LocalStorage.WriteBatch(path, LocalStorage.Mutation.Outcomes, [[stamp, "rollback", "win", 1, null], [stamp, "bad"]]);
            throw new InvalidOperationException("Invalid batch unexpectedly committed");
        }
        catch (LocalStorage.StorageException error) when (error.Code == 21) { }
        Check(LocalStorage.Read(path, LocalStorage.Query.Outcomes).Single()[1].GetString() == "owner", "A second-row failure rolls back both tables");

        using (var legacy = LegacySqliteFixture.Open(path, false))
        using (var command = legacy.CreateCommand())
        {
            command.CommandText = "PRAGMA journal_mode=WAL";
            Check((string?)command.ExecuteScalar() == "wal", "Existing provider can enable WAL on the Rust-owned database");
            command.CommandText = "SELECT revision FROM replay_cache_metadata";
            Check((string?)command.ExecuteScalar() == "r1", "Previous provider can read the new replay cache");
            using (var transaction = legacy.BeginTransaction())
            {
                command.Transaction = transaction;
                command.CommandText = "UPDATE battles SET ship='uncommitted'";
                command.ExecuteNonQuery();
                Check(LocalStorage.Read(path, LocalStorage.Query.LocalMatches).Single()[3].GetString() == "Replacement",
                    "Rust WAL reader sees the last committed row during an earlier provider's write transaction");
                transaction.Rollback();
                command.Transaction = null;
            }
            // Creating an earlier database with just the original table is supported as well.
            using var old = LegacySqliteFixture.Open(Path.Combine(root, "legacy.db"), false);
            using var seed = old.CreateCommand();
            seed.CommandText = "CREATE TABLE replay_supplements(replay_path TEXT PRIMARY KEY,queried_at TEXT NOT NULL,data TEXT NOT NULL); INSERT INTO replay_supplements VALUES('old','then','[]');";
            seed.ExecuteNonQuery();
            var oldRow = LocalStorage.Read(Path.Combine(root, "legacy.db"), LocalStorage.Query.ReplaySnapshots).Single();
            Check(oldRow[3].GetInt64() == 0 && oldRow[4].ValueKind == JsonValueKind.Null,
                "Snapshots from before metadata was added are still readable");
        }
        Check(LocalStorage.Read(path, LocalStorage.Query.LocalMatches).Count() == 1 &&
            LocalStorage.Read(path, LocalStorage.Query.LocalMatches).First()[3].GetString() == "Replacement", "Partial enumeration releases the database cursor");
        Parallel.For(0, 16, i => HistoryStore.Save(path, new(stamp, $"concurrent-{i}", "map", "Test", teams, "pvp")));
        Check(LocalStorage.Read(path, LocalStorage.Query.LocalMatches).Count() == 17,
            "Concurrent Rust connections commit every distinct battle without the old application write lock");

        if (copies != null) VerifyLocalHistoryRust(copies);
        Console.WriteLine("Rust opened and queried both desktop databases, committed domain writes, rolled back failed batches, and interoperated with the previous Windows SQLite provider.");
    }
}
