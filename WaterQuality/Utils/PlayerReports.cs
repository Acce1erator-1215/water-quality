using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using WaterQuality.Models;

namespace WaterQuality.Utils
{
    internal static class PlayerReports
    {
        private static readonly string PathName = Path.Combine(Path.GetDirectoryName(HistoryStore.LocalDb)!, "player-reports.db");
        internal sealed record Favorite(string Name, Server Region)
        {
            public string Label => $"{Name} · {Region}";
        }
        internal sealed record Recent(DateTimeOffset From, DateTimeOffset To, ReplayStatsClient.AccountTotals Totals,
            bool HasTime, bool PartialWindow);
        internal sealed record SavedSnapshot(DateTimeOffset Timestamp, bool HasTime, long Battles)
        {
            public string Label => Timestamp.ToString(HasTime ? HistoryResults.TimestampFormat : HistoryResults.DateFormat,
                CultureInfo.InvariantCulture);
        }

        private static Microsoft.Data.Sqlite.SqliteConnection Open(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var db = HistoryStore.Open(path, false);
            try
            {
                using var command = db.CreateCommand();
                command.CommandText = """
                    CREATE TABLE IF NOT EXISTS favorites (region TEXT, name TEXT COLLATE NOCASE, PRIMARY KEY(region,name));
                    CREATE TABLE IF NOT EXISTS reports (region TEXT, id TEXT, day TEXT, totals TEXT NOT NULL,
                        PRIMARY KEY(region,id,day));
                    CREATE TABLE IF NOT EXISTS player_snapshots (region TEXT, id TEXT, captured INTEGER NOT NULL,
                        day TEXT NOT NULL, totals TEXT NOT NULL, PRIMARY KEY(region,id,captured));
                    CREATE TABLE IF NOT EXISTS favorite_checks (region TEXT, name TEXT COLLATE NOCASE, day TEXT NOT NULL,
                        PRIMARY KEY(region,name));
                    """;
                command.ExecuteNonQuery();
                return db;
            }
            catch { db.Dispose(); throw; }
        }

        internal static Favorite[] Favorites(string? path = null, DateOnly? uncheckedOn = null)
        {
            using var db = Open(path ?? PathName);
            using var command = db.CreateCommand();
            command.CommandText = """
                SELECT f.name,f.region FROM favorites f
                LEFT JOIN favorite_checks c ON f.name=c.name AND f.region=c.region
                WHERE $day IS NULL OR c.day IS NULL OR c.day < $day
                ORDER BY f.name COLLATE NOCASE,f.region
                """;
            command.Parameters.AddWithValue("$day", uncheckedOn is DateOnly day ? DateKey(day) : DBNull.Value);
            using var reader = command.ExecuteReader();
            var result = new List<Favorite>();
            while (reader.Read())
            {
                var region = WoWsNumbers.ReadServer(reader.GetString(1));
                if (WoWsNumbers.IsSupported(region)) result.Add(new Favorite(reader.GetString(0), region));
            }
            return result.ToArray();
        }

        internal static void SetFavorite(Favorite player, bool keep, string? path = null)
        {
            using var db = Open(path ?? PathName);
            using var command = db.CreateCommand();
            command.CommandText = keep ? "INSERT OR IGNORE INTO favorites(region,name) VALUES ($region,$name)" :
                "DELETE FROM favorites WHERE region=$region AND name=$name";
            command.Parameters.AddWithValue("$region", player.Region.ToString());
            command.Parameters.AddWithValue("$name", player.Name);
            command.ExecuteWrite();
        }

        internal static void Capture(Server region, ReplayStatsClient.AccountTotals account, DateOnly day, string? path = null)
            => Capture(region, account, new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue)), path);

        internal static void Capture(Server region, ReplayStatsClient.AccountTotals account, DateTimeOffset when, string? path = null)
        {
            if (account.Hidden) return;
            using var db = Open(path ?? PathName);
            using var command = db.CreateCommand();
            command.CommandText = """
                INSERT OR IGNORE INTO player_snapshots(region,id,captured,day,totals)
                SELECT $region,$id,$captured,$day,$totals
                WHERE $totals IS NOT (
                    SELECT totals FROM player_snapshots
                    WHERE region=$region AND id=$id AND day=$day AND captured <= $captured
                    ORDER BY captured DESC LIMIT 1
                )
                """;
            command.Parameters.AddWithValue("$region", region.ToString());
            command.Parameters.AddWithValue("$id", account.Id);
            command.Parameters.AddWithValue("$captured", when.ToUnixTimeSeconds());
            command.Parameters.AddWithValue("$day", DateKey(DateOnly.FromDateTime(when.LocalDateTime)));
            command.Parameters.AddWithValue("$totals", EncodeCounters(account));
            command.ExecuteWrite();
        }

        internal static void MarkChecked(Favorite favorite, DateOnly day)
        {
            using var db = Open(PathName);
            using var command = db.CreateCommand();
            command.CommandText = """
                INSERT INTO favorite_checks(region,name,day) VALUES ($region,$name,$day)
                ON CONFLICT(region,name) DO UPDATE SET day=MAX(favorite_checks.day,excluded.day)
                """;
            command.Parameters.AddWithValue("$region", favorite.Region.ToString());
            command.Parameters.AddWithValue("$name", favorite.Name);
            command.Parameters.AddWithValue("$day", DateKey(day));
            command.ExecuteWrite();
        }

        internal static int ImportIsac(string file, Server region, ReplayStatsClient.AccountTotals account,
            DateTimeOffset now, string? path = null)
        {
            var info = new FileInfo(file);
            // ISAC omits account metadata from the JSON itself. Its region directory and filename identify the player.
            if (info.Length > 32_000_000 || !WoWsNumbers.IsSupported(region) ||
                WoWsNumbers.ReadServer(info.Directory?.Name) != region || Path.GetFileNameWithoutExtension(info.Name) != account.Id)
                throw new InvalidDataException("ISAC snapshot identity or size is invalid.");
            var payload = File.ReadAllText(file);
            if (!NativeStatistics.TryImportPlayerSnapshots(payload, account, now, out var snapshots) || snapshots == null)
                throw new InvalidDataException("Invalid ISAC history or counters.");
            return WriteImported(region, account, snapshots, path);
        }

        private static int WriteImported(Server region, ReplayStatsClient.AccountTotals account,
            NativeStatistics.ImportedPlayerSnapshot[] snapshots, string? path)
        {
            using var db = Open(path ?? PathName);
            using var transaction = db.BeginTransaction();
            using var command = db.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT OR IGNORE INTO player_snapshots(region,id,captured,day,totals)
                VALUES ($region,$id,$captured,$day,$totals)
                """;
            command.Parameters.AddWithValue("$region", region.ToString());
            command.Parameters.AddWithValue("$id", account.Id);
            var captured = command.Parameters.Add("$captured", Microsoft.Data.Sqlite.SqliteType.Integer);
            var day = command.Parameters.Add("$day", Microsoft.Data.Sqlite.SqliteType.Text);
            var totals = command.Parameters.Add("$totals", Microsoft.Data.Sqlite.SqliteType.Text);
            int added = 0;
            foreach (var row in snapshots)
            {
                captured.Value = row.Seconds;
                day.Value = DateKey(DateOnly.FromDateTime(DateTimeOffset.FromUnixTimeSeconds(row.Seconds).LocalDateTime));
                totals.Value = EncodeCounters(account with { Modes = row.Totals.Modes, Ships = row.Totals.Ships });
                added += command.ExecuteWrite();
            }
            transaction.Commit();
            return added;
        }

        internal static Recent? Compare(Server region, ReplayStatsClient.AccountTotals account, DateOnly today, int days, string? path = null)
            => CompareWindow(region, account, new DateTimeOffset(today.ToDateTime(TimeOnly.MinValue)), days, true, path);

        internal static Recent? Compare(Server region, ReplayStatsClient.AccountTotals account, DateTimeOffset now, int days, string? path = null)
            => CompareWindow(region, account, now, days, false, path);

        internal static Recent? CompareFrom(Server region, ReplayStatsClient.AccountTotals account, DateTimeOffset now,
            SavedSnapshot selected, string? path = null) => CompareWindow(region, account, now, 0, false, path, selected);

        private static Recent? CompareWindow(Server region, ReplayStatsClient.AccountTotals account, DateTimeOffset now,
            int days, bool dateOnly, string? path, SavedSnapshot? selected = null)
        {
            var window = NativeStatistics.PlanPlayerSnapshots(now, days, dateOnly);
            return window != null && TryCompareWindow(region, account, now, window, selected, path, out var result)
                ? result : null;
        }

        internal static SavedSnapshot[] SavedSnapshots(Server region, string accountId, DateTimeOffset now, string? path = null)
        {
            using var db = Open(path ?? PathName);
            using var command = SavedSnapshotQuery(db, region, accountId, now);
            using var reader = command.ExecuteReader();
            var snapshots = new List<SavedSnapshot>();
            foreach (var rows in ReadBatches(reader))
            {
                var listing = NativeStatistics.ListPlayerSnapshots(rows, accountId, now);
                if (listing == null) return [];
                foreach (var entry in listing)
                {
                    var row = rows[entry.Index];
                    snapshots.Add(new(row.Timestamp!.Value, row.HasTime, entry.Battles));
                }
            }
            return snapshots.ToArray();
        }

        private static Microsoft.Data.Sqlite.SqliteCommand SavedSnapshotQuery(Microsoft.Data.Sqlite.SqliteConnection db,
            Server region, string accountId, DateTimeOffset now)
        {
            var command = db.CreateCommand();
            command.CommandText = """
                SELECT day,captured,totals FROM (
                    SELECT day,captured,totals FROM player_snapshots WHERE region=$region AND id=$id AND captured < $latest
                    UNION ALL
                    SELECT day,NULL,totals FROM reports WHERE region=$region AND id=$id AND day <= $to
                ) ORDER BY day DESC,captured DESC
                """;
            command.Parameters.AddWithValue("$region", region.ToString());
            command.Parameters.AddWithValue("$id", accountId);
            command.Parameters.AddWithValue("$latest", now.ToUnixTimeSeconds());
            command.Parameters.AddWithValue("$to", DateKey(DateOnly.FromDateTime(now.LocalDateTime)));
            return command;
        }

        private static bool TryCompareWindow(Server region, ReplayStatsClient.AccountTotals account, DateTimeOffset now,
            NativeStatistics.PlayerSnapshotRange window, SavedSnapshot? selected, string? path, out Recent? result)
        {
            using var db = Open(path ?? PathName);
            using var command = WindowQuery(db, region, account.Id, now, window, selected);
            using var reader = command.ExecuteReader();
            result = null;
            foreach (var rows in ReadBatches(reader))
            {
                if (!NativeStatistics.TryChoosePlayerSnapshot(rows, account, now, window.Earliest, out result)) return false;
                if (result != null) return true;
            }
            return true;
        }

        private static Microsoft.Data.Sqlite.SqliteCommand WindowQuery(Microsoft.Data.Sqlite.SqliteConnection db, Server region,
            string accountId, DateTimeOffset now, NativeStatistics.PlayerSnapshotRange window, SavedSnapshot? selected)
        {
            var command = db.CreateCommand();
            command.CommandText = """
                SELECT day,captured,totals FROM (
                    SELECT day,captured,totals FROM player_snapshots
                    WHERE region=$region AND id=$id AND day >= $from AND captured >= $earliest AND captured < $latest
                    UNION ALL
                    SELECT day,NULL,totals FROM reports WHERE region=$region AND id=$id AND day BETWEEN $legacyFrom AND $to
                ) WHERE ($selectedCaptured IS NULL AND $selectedDay IS NULL) OR captured=$selectedCaptured
                    OR (captured IS NULL AND day=$selectedDay)
                ORDER BY day,captured
                """;
            command.Parameters.AddWithValue("$region", region.ToString());
            command.Parameters.AddWithValue("$id", accountId);
            command.Parameters.AddWithValue("$from", DateKey(window.From));
            command.Parameters.AddWithValue("$legacyFrom", DateKey(window.LegacyFrom));
            command.Parameters.AddWithValue("$to", DateKey(DateOnly.FromDateTime(now.LocalDateTime)));
            command.Parameters.AddWithValue("$earliest", window.Earliest);
            command.Parameters.AddWithValue("$latest", now.ToUnixTimeSeconds());
            command.Parameters.AddWithValue("$selectedCaptured", selected is { HasTime: true }
                ? selected.Timestamp.ToUnixTimeSeconds() : DBNull.Value);
            command.Parameters.AddWithValue("$selectedDay", selected is { HasTime: false }
                ? DateKey(DateOnly.FromDateTime(selected.Timestamp.LocalDateTime)) : DBNull.Value);
            return command;
        }

        private static IEnumerable<NativeStatistics.PlayerSnapshotInput[]> ReadBatches(Microsoft.Data.Sqlite.SqliteDataReader reader)
        {
            const int batchSize = 32;
            const int batchTextLimit = 2_000_000;
            var batch = new List<NativeStatistics.PlayerSnapshotInput>(batchSize);
            int textLength = 0;
            while (reader.Read())
            {
                if (SnapshotTime(reader) is not DateTimeOffset time || reader.GetValue(2) is not string payload) continue;
                if (batch.Count == batchSize || (batch.Count > 0 && payload.Length > batchTextLimit - textLength))
                {
                    yield return batch.ToArray();
                    batch.Clear();
                    textLength = 0;
                }
                batch.Add(new(time, !reader.IsDBNull(1), payload));
                textLength += payload.Length;
            }
            if (batch.Count > 0) yield return batch.ToArray();
        }

        private static DateTimeOffset? SnapshotTime(Microsoft.Data.Sqlite.SqliteDataReader reader)
        {
            if (!reader.IsDBNull(1))
            {
                return reader.GetValue(1) is long seconds &&
                    seconds >= DateTimeOffset.MinValue.ToUnixTimeSeconds() && seconds <= DateTimeOffset.MaxValue.ToUnixTimeSeconds()
                    ? DateTimeOffset.FromUnixTimeSeconds(seconds).ToLocalTime() : null;
            }
            if (reader.GetValue(0) is not string date) return null;
            return NativeStatistics.TrySnapshotDate(date, out var parsed) && parsed is DateOnly day
                ? new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue)) : null;
        }

        private static string EncodeCounters(ReplayStatsClient.AccountTotals account) =>
            NativeStatistics.EncodePlayerSnapshot(account) ?? throw new IOException("Unable to encode the player snapshot.");

        private static string DateKey(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }
}
