using System;
using System.Globalization;
using System.IO;
using System.Linq;
using ApeRadar.Models;
using Microsoft.Data.Sqlite;
using Newtonsoft.Json;

namespace ApeRadar.Utils
{
    internal static class HistoryStore
    {
        public static readonly string LocalDb = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "水質檢測器", "matches.db");
        public static readonly string PotatoDb = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PotatoAlert", "Matches", "match_history.db");
        private static readonly object WriteLock = new();

        static HistoryStore() => SQLitePCL.raw.SetProvider(new SQLitePCL.SQLite3Provider_winsqlite3());

        public static SqliteConnection Open(string path, bool readOnly)
        {
            var db = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = path, Mode = readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWriteCreate,
                Pooling = false, DefaultTimeout = 5
            }.ToString());
            db.Open();
            return db;
        }

        internal sealed record BattleRecord(string Stamp, string Owner, string Map, string Ship, string[][][] Rows, string MatchGroup = "");
        public static void Save(BattleRecord record)
        {
            lock (WriteLock)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(LocalDb)!);
                using var db = Open(LocalDb, false);
                using var cmd = db.CreateCommand();
                cmd.CommandText = "CREATE TABLE IF NOT EXISTS battles (stamp TEXT, owner TEXT, map TEXT, ship TEXT, data TEXT, UNIQUE(stamp,owner,map));";
                cmd.ExecuteNonQuery();
                cmd.CommandText = "INSERT INTO battles VALUES($t,$p,$m,$s,$d) ON CONFLICT(stamp,owner,map) DO UPDATE SET data=excluded.data,ship=excluded.ship";
                cmd.Parameters.AddWithValue("$t", record.Stamp);
                cmd.Parameters.AddWithValue("$p", record.Owner);
                cmd.Parameters.AddWithValue("$m", record.Map);
                cmd.Parameters.AddWithValue("$s", record.Ship);
                cmd.Parameters.AddWithValue("$d", Encode(record.Rows, record.MatchGroup));
                cmd.ExecuteNonQuery();
            }
        }

        public static string CsvCell(string value)
        {
            if (value.Length > 0 && (char.IsControl(value[0]) || value.TrimStart().FirstOrDefault() is '=' or '+' or '-' or '@'))
                value = "'" + value;
            return "\"" + value.Replace("\"", "\"\"") + "\"";
        }

        private sealed record StoredBattle(int Version, HistoryRow[][] Teams, string? MatchGroup = null);
        public static string Encode(string[][][] rows, string? matchGroup = null) =>
            JsonConvert.SerializeObject(new StoredBattle(2, rows.Select(team => team.Select(HistoryRow.FromCells).ToArray()).ToArray(), matchGroup));

        public static string[][][] Decode(string raw)
        {
            var rows = raw.TrimStart().StartsWith("{", StringComparison.Ordinal)
                ? ReadVersioned(raw)
                : JsonConvert.DeserializeObject<string[][][]>(raw);
            if (rows is not { Length: 2 } || rows.Any(team => team == null || team.Any(row => row is not { Length: >= 2 })))
                throw new InvalidDataException("Invalid stored battle");
            return rows.Select(team => team.Select(row => HistoryRow.FromCells(row).Cells()).ToArray()).ToArray();
        }

        private static string[][][]? ReadVersioned(string raw)
        {
            var record = JsonConvert.DeserializeObject<StoredBattle>(raw);
            if (record == null || record.Version != 2 || record.Teams == null ||
                record.Teams.Any(team => team == null || team.Any(row => row == null)))
                throw new InvalidDataException("Unsupported battle format");
            return record.Teams.Select(team => team.Select(row => row.Cells()).ToArray()).ToArray();
        }
    }

    internal sealed record HistoryRow(string Player, string Ship, string Battles, string WinRate, string Damage,
        string ShipBattles, string ShipWinRate, string ShipDamage, string Karma, string ClanColor, string WeightedWinRate,
        string ShipId, string Tier, string ShipType, string CurrentKarma, string CurrentClanColor, string DevastatingStrikes,
        string? AccountId = null, string? AccountServer = null, string? ClanId = null)
    {
        private static string Number(double n, string format) =>
            n >= 0 && double.IsFinite(n) ? n.ToString(format, CultureInfo.InvariantCulture) : "—";

        public static HistoryRow FromPlayer(Player p) => new((p.ClanTag + " " + p.Name).Trim(), p.ShipName,
            Number(p.Battles, "0"), Number(p.AccountWinrate * 100, "0.0"), Number(p.AccountAvgDamage, "0"),
            Number(p.ShipBattles, "0"), Number(p.ShipWinrate * 100, "0.0"), Number(p.ShipAvgDmgPerBattle, "0"),
            Number(p.Karma, "0"), p.ClanColor ?? "", Number(p.WeightedWinrate * 100, "0.0000"),
            p.ShipID, p.ShipTier.ToString(CultureInfo.InvariantCulture), p.ShipType,
            p.UsesCurrentKarma ? Number(p.DisplayedKarma, "0") : "", p.UsesCurrentClanColor ? p.DisplayedClanColor ?? "" : "",
            p.DevastatingStrikeCount?.ToString(CultureInfo.InvariantCulture) ?? "", WoWsNumbers.AccountId(p.ID), p.Server.ToString(),
            WoWsNumbers.AccountId(p.ClanID));

        public static HistoryRow FromCells(string[] row)
        {
            string Cell(int i) => row.ElementAtOrDefault(i) ?? (i is >= 2 and <= 8 ? "—" : "");
            return new HistoryRow(Cell(0), Cell(1), Cell(2), Cell(3), Cell(4), Cell(5), Cell(6), Cell(7), Cell(8),
                Cell(9), Cell(10), Cell(11), Cell(12), Cell(13), Cell(14), Cell(15), Cell(16), Cell(17), Cell(18), Cell(19));
        }

        public string[] Cells() => [Player, Ship, Battles, WinRate, Damage, ShipBattles, ShipWinRate, ShipDamage,
            Karma, ClanColor, WeightedWinRate, ShipId, Tier, ShipType, CurrentKarma, CurrentClanColor, DevastatingStrikes,
            AccountId ?? "", AccountServer ?? "", ClanId ?? ""];
    }
}
