using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using ApeRadar.Models;
using Newtonsoft.Json;

namespace ApeRadar.Utils
{
    internal static class PlayerReports
    {
        private static readonly string PathName = Path.Combine(Path.GetDirectoryName(HistoryStore.LocalDb)!, "player-reports.db");
        internal sealed record Favorite(string Name, Server Region)
        {
            public string Label => $"{Name} · {Region}";
        }
        internal sealed record Recent(DateOnly From, DateOnly To, ReplayStatsClient.AccountTotals Totals);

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
                    """;
                command.ExecuteNonQuery();
                return db;
            }
            catch { db.Dispose(); throw; }
        }

        internal static Favorite[] Favorites(string? path = null)
        {
            using var db = Open(path ?? PathName);
            using var command = db.CreateCommand();
            command.CommandText = "SELECT name,region FROM favorites ORDER BY name COLLATE NOCASE,region";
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
        {
            if (account.Hidden) return;
            using var db = Open(path ?? PathName);
            using var command = db.CreateCommand();
            command.CommandText = "INSERT OR IGNORE INTO reports(region,id,day,totals) VALUES ($region,$id,$day,$totals)";
            command.Parameters.AddWithValue("$region", region.ToString());
            command.Parameters.AddWithValue("$id", account.Id);
            command.Parameters.AddWithValue("$day", day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            command.Parameters.AddWithValue("$totals", JsonConvert.SerializeObject(account));
            command.ExecuteNonQuery();
        }

        internal static Recent? Compare(Server region, ReplayStatsClient.AccountTotals account, DateOnly today, int days, string? path = null)
        {
            using var db = Open(path ?? PathName);
            using var command = db.CreateCommand();
            command.CommandText = """
                SELECT day,totals FROM reports WHERE region=$region AND id=$id AND day BETWEEN $from AND $to
                ORDER BY day LIMIT 1
                """;
            command.Parameters.AddWithValue("$region", region.ToString());
            command.Parameters.AddWithValue("$id", account.Id);
            command.Parameters.AddWithValue("$from", (days > 0 ? today.AddDays(1 - days) : DateOnly.MinValue)
                .ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            command.Parameters.AddWithValue("$to", today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            using var reader = command.ExecuteReader();
            if (!reader.Read() || JsonConvert.DeserializeObject<ReplayStatsClient.AccountTotals>(reader.GetString(1)) is not { } previous)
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
            return new Recent(DateOnly.ParseExact(reader.GetString(0), "yyyy-MM-dd", CultureInfo.InvariantCulture), today,
                account with { Modes = modes, Ships = ships });
        }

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
