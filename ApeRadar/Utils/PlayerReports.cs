using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using ApeRadar.Models;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ApeRadar.Utils
{
    internal static class PlayerReports
    {
        private static readonly string PathName = Path.Combine(Path.GetDirectoryName(HistoryStore.LocalDb)!, "player-reports.db");
        internal sealed record Favorite(string Name, Server Region)
        {
            public string Label => $"{Name} · {Region}";
        }
        internal sealed record Recent(DateTimeOffset From, DateTimeOffset To, ReplayStatsClient.AccountTotals Totals, bool HasTime);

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
            command.ExecuteNonQuery();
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
                WHERE NOT EXISTS (SELECT 1 FROM player_snapshots WHERE region=$region AND id=$id AND day=$day)
                """;
            command.Parameters.AddWithValue("$region", region.ToString());
            command.Parameters.AddWithValue("$id", account.Id);
            command.Parameters.AddWithValue("$captured", when.ToUnixTimeSeconds());
            command.Parameters.AddWithValue("$day", DateKey(DateOnly.FromDateTime(when.LocalDateTime)));
            command.Parameters.AddWithValue("$totals", JsonConvert.SerializeObject(account));
            command.ExecuteNonQuery();
        }

        internal static void MarkChecked(Favorite favorite, DateOnly day)
        {
            using var db = Open(PathName);
            using var command = db.CreateCommand();
            command.CommandText = """
                INSERT INTO favorite_checks(region,name,day) VALUES ($region,$name,$day)
                ON CONFLICT(region,name) DO UPDATE SET day=excluded.day
                """;
            command.Parameters.AddWithValue("$region", favorite.Region.ToString());
            command.Parameters.AddWithValue("$name", favorite.Name);
            command.Parameters.AddWithValue("$day", DateKey(day));
            command.ExecuteNonQuery();
        }

        internal static int ImportIsac(string file, Server region, ReplayStatsClient.AccountTotals account,
            DateTimeOffset now, string? path = null)
        {
            var info = new FileInfo(file);
            // ISAC omits account metadata from the JSON itself. Its region directory and filename identify the player.
            if (info.Length > 32_000_000 || !WoWsNumbers.IsSupported(region) ||
                WoWsNumbers.ReadServer(info.Directory?.Name) != region || Path.GetFileNameWithoutExtension(info.Name) != account.Id)
                throw new InvalidDataException("ISAC snapshot identity or size is invalid.");
            if (JObject.Parse(File.ReadAllText(file))["data"] is not JObject data || data.Count is 0 or > 1000)
                throw new InvalidDataException("ISAC data is missing.");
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
            var currentModes = account.Modes.ToDictionary(mode => mode.Mode);
            foreach (var entry in data.Properties())
            {
                if (!long.TryParse(entry.Name, NumberStyles.None, CultureInfo.InvariantCulture, out long seconds) ||
                    seconds < 1_472_688_000 || seconds > now.ToUnixTimeSeconds() || entry.Value is not JObject raw)
                    throw new InvalidDataException("Invalid ISAC snapshot timestamp or ship data.");
                var ships = ReplayStatsClient.ReadShipModes(raw).ToArray();
                var modes = ReplayStatsClient.SumShipModes(ships);
                if (modes.All(mode => mode.Battles == 0) || modes.Any(mode =>
                    currentModes.TryGetValue(mode.Mode, out var current) && mode.Battles > current.Battles))
                    throw new InvalidDataException("ISAC snapshot counters do not match the selected player.");
                captured.Value = seconds;
                day.Value = DateKey(DateOnly.FromDateTime(DateTimeOffset.FromUnixTimeSeconds(seconds).LocalDateTime));
                totals.Value = JsonConvert.SerializeObject(account with { Modes = modes, Ships = ships });
                added += command.ExecuteNonQuery();
            }
            transaction.Commit();
            return added;
        }

        internal static Recent? Compare(Server region, ReplayStatsClient.AccountTotals account, DateOnly today, int days, string? path = null)
            => Compare(region, account, new DateTimeOffset(today.ToDateTime(TimeOnly.MinValue)),
                days > 0 ? today.AddDays(1 - days) : DateOnly.MinValue, path);

        internal static Recent? Compare(Server region, ReplayStatsClient.AccountTotals account, DateTimeOffset now, int days, string? path = null)
            => Compare(region, account, now, days > 0 ? DateOnly.FromDateTime(now.AddDays(-days).LocalDateTime) : DateOnly.MinValue, path,
                days > 0 ? now.AddDays(-days).ToUnixTimeSeconds() : 0);

        private static Recent? Compare(Server region, ReplayStatsClient.AccountTotals account, DateTimeOffset now,
            DateOnly from, string? path, long earliest = 0)
        {
            using var db = Open(path ?? PathName);
            using var command = db.CreateCommand();
            command.CommandText = """
                SELECT day,captured,totals FROM (
                    SELECT day,captured,totals FROM player_snapshots
                    WHERE region=$region AND id=$id AND day >= $from AND captured BETWEEN $earliest AND $latest
                    UNION ALL
                    SELECT day,NULL,totals FROM reports WHERE region=$region AND id=$id AND day BETWEEN $legacyFrom AND $to
                ) ORDER BY day,captured LIMIT 1
                """;
            command.Parameters.AddWithValue("$region", region.ToString());
            command.Parameters.AddWithValue("$id", account.Id);
            command.Parameters.AddWithValue("$from", DateKey(from));
            command.Parameters.AddWithValue("$legacyFrom", DateKey(earliest == 0 ? from : from.AddDays(1)));
            command.Parameters.AddWithValue("$to", DateKey(DateOnly.FromDateTime(now.LocalDateTime)));
            command.Parameters.AddWithValue("$earliest", earliest);
            command.Parameters.AddWithValue("$latest", now.ToUnixTimeSeconds());
            using var reader = command.ExecuteReader();
            if (!reader.Read() || JsonConvert.DeserializeObject<ReplayStatsClient.AccountTotals>(reader.GetString(2)) is not { } previous)
                return null;
            var oldModes = previous.Modes.ToDictionary(row => row.Mode);
            var modes = account.Modes.Select(row => Difference(row, oldModes.GetValueOrDefault(row.Mode)))
                .OfType<ReplayStatsClient.AccountMode>().ToArray();
            if (modes.FirstOrDefault(row => row.Mode == "pvp") is not { Battles: > 0 } total) return null;
            var oldShips = previous.Ships.ToDictionary(row => (row.ShipId, row.Stats.Mode), row => row.Stats);
            var ships = account.Ships.Select(ship =>
            {
                var old = oldShips.GetValueOrDefault((ship.ShipId, ship.Stats.Mode));
                var difference = Difference(ship.Stats, old, wasAbsent: true);
                return difference is { Battles: > 0 } ? ship with { Stats = difference } : null;
            }).OfType<ReplayStatsClient.ShipMode>().ToArray();
            var completeModes = modes.Where(mode =>
                oldModes.TryGetValue(mode.Mode, out var prior) &&
                previous.Ships.Where(ship => ship.Stats.Mode == mode.Mode).Sum(ship => ship.Stats.Battles) == prior.Battles &&
                ships.Where(ship => ship.Stats.Mode == mode.Mode).Sum(ship => ship.Stats.Battles) == mode.Battles)
                .Select(mode => mode.Mode).ToHashSet();
            ships = ships.Where(ship => completeModes.Contains(ship.Stats.Mode)).ToArray();
            bool hasTime = !reader.IsDBNull(1);
            var baseline = !hasTime
                ? new DateTimeOffset(DateOnly.ParseExact(reader.GetString(0), "yyyy-MM-dd", CultureInfo.InvariantCulture).ToDateTime(TimeOnly.MinValue))
                : DateTimeOffset.FromUnixTimeSeconds(reader.GetInt64(1)).ToLocalTime();
            return new Recent(baseline, now, account with { Modes = modes, Ships = ships }, hasTime);
        }

        private static string DateKey(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        private static ReplayStatsClient.AccountMode? Difference(ReplayStatsClient.AccountMode current,
            ReplayStatsClient.AccountMode? before, bool wasAbsent = false)
        {
            if (before == null) return wasAbsent ? current : null;
            long battles = current.Battles - before.Battles;
            long wins = current.Wins - before.Wins;
            if (battles < 0 || wins < 0 || wins > battles) return null;
            long? Delta(long? now, long? then) => now.HasValue && then.HasValue && now >= then ? now - then : null;
            if (before.Battles == 0)
                return current;
            return new(current.Mode, battles, wins, Delta(current.Damage, before.Damage),
                Delta(current.Frags, before.Frags), Delta(current.Xp, before.Xp), Delta(current.Planes, before.Planes));
        }
    }
}
