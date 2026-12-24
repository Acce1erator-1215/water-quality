using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using WaterQuality.Models;
using Newtonsoft.Json;

namespace WaterQuality.Utils
{
    internal static class HistoryStore
    {
#if WATER_QUALITY_LOCAL_TRIAL
        public static readonly string LocalDb = Path.Combine(AppContext.BaseDirectory, "測試資料", "matches.db");
        public static readonly string PotatoDb = Path.Combine(AppContext.BaseDirectory, "測試資料", "match_history.db");
#else
        public static readonly string LocalDb = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "水質檢測器", "matches.db");
        public static readonly string PotatoDb = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PotatoAlert", "Matches", "match_history.db");
#endif

        internal sealed record BattleRecord(string Stamp, string Owner, string Map, string Ship, string[][][] Rows, string MatchGroup = "");
        internal readonly record struct ReportKey(string Stamp, string Owner, string Region);
        internal sealed record CachedReport(ReportKey Key, string Revision, ReplayPostBattle.Result Report);

        internal static Dictionary<ReportKey, CachedReport> ReadReports(string path)
        {
            var reports = new Dictionary<ReportKey, CachedReport>();
            if (!File.Exists(path)) return reports;
            var stored = new List<(ReportKey Key, string Revision, string Json)>(NativeStatistics.CachedReportBatchSize);

            void FlushReports()
            {
                if (stored.Count == 0) return;
                var native = NativeStatistics.DecodeCachedReports(stored.Select(row => row.Json).ToArray());
                for (int i = 0; i < stored.Count; i++)
                {
                    var row = stored[i];
                    try
                    {
                        var report = native?[i] ?? JsonConvert.DeserializeObject<ReplayPostBattle.Result>(row.Json);
                        if (report != null) reports[row.Key] = new CachedReport(row.Key, row.Revision, report);
                    }
                    catch (JsonException ex) { LogUtils.WriteError("Read saved battle report", ex); }
                }
                stored.Clear();
            }

            try
            {
                foreach (var row in LocalStorage.Read(path, LocalStorage.Query.CachedReports))
                {
                    var key = new ReportKey(row[0].GetString()!, row[1].GetString()!, row[2].GetString()!);
                    stored.Add((key, row[3].GetString()!, row[4].GetString()!));
                    if (stored.Count == NativeStatistics.CachedReportBatchSize) FlushReports();
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { LogUtils.WriteError("Read battle reports", ex); }
            FlushReports();
            return reports;
        }

        internal static void SaveReports(string path, IReadOnlyCollection<CachedReport> reports)
        {
            if (reports.Count == 0) return;
            LocalStorage.WriteBatch(path, LocalStorage.Mutation.Reports, reports.Select(row => new object?[]
            {
                row.Key.Stamp, row.Key.Owner, row.Key.Region, row.Revision, JsonConvert.SerializeObject(row.Report)
            }).ToArray());
        }

        internal readonly record struct EmptyReplay(string Path, string Revision, string Player, string Ship);

        // Derived metadata only. Reject entries from another parser build and fall back to real files.
        internal static T? ReadScanCache<T>(string path, string key, Func<string, T?>? project = null) where T : class
        {
            if (!File.Exists(path)) return null;
            try
            {
                var row = LocalStorage.Read(path, LocalStorage.Query.ScanCache, key, ScanBuild).FirstOrDefault();
                return row?[0].GetString() is string data ? project?.Invoke(data) ?? JsonConvert.DeserializeObject<T>(data) : null;
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
            {
                LogUtils.WriteError("Read replay scan cache", ex);
                return null;
            }
        }

        internal static void SaveScanCache<T>(string path, string key, T rows)
        {
            try
            {
                LocalStorage.Write(path, LocalStorage.Mutation.ScanCache, key, ScanBuild, JsonConvert.SerializeObject(rows));
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
            { LogUtils.WriteError("Save replay scan cache", ex); }
        }

        internal static HashSet<EmptyReplay> ReadEmptyReplays(string path) =>
            ReadScanCache<HashSet<EmptyReplay>>(path, "empty") ?? [];

        internal static void SaveEmptyReplays(string path, HashSet<EmptyReplay> rows) =>
            SaveScanCache(path, "empty", rows);

        private static string ScanBuild => typeof(ReplayPostBattle).Module.ModuleVersionId.ToString();

        public static void Save(BattleRecord record) => Save(LocalDb, record);

        internal static void Save(string path, BattleRecord record) =>
            LocalStorage.Write(path, LocalStorage.Mutation.Battle, record.Stamp, record.Owner, record.Map, record.Ship,
                Encode(record.Rows, record.MatchGroup));

        internal static bool CsvPrefixRequired(string value) =>
            value.Length > 0 && (char.IsControl(value[0]) || value.TrimStart().FirstOrDefault() is '=' or '+' or '-' or '@');

        public static string CsvCell(string value)
        {
            if (CsvPrefixRequired(value))
                value = "'" + value;
            return "\"" + value.Replace("\"", "\"\"") + "\"";
        }

        private sealed record StoredBattle(int Version, HistoryRow[][] Teams, string? MatchGroup = null);
        public static string Encode(string[][][] rows, string? matchGroup = null) =>
            JsonConvert.SerializeObject(new StoredBattle(2, rows.Select(team => team.Select(HistoryRow.FromCells).ToArray()).ToArray(), matchGroup));

        public static string[][][] Decode(string raw) =>
            NativeHistoryRows.TryDecode(raw, out var rows) ? rows : DecodeManaged(raw);

        internal static string[][][] DecodeManaged(string raw)
        {
            if (raw.TrimStart().StartsWith("{", StringComparison.Ordinal)) return ReadVersioned(raw);
            var rows = JsonConvert.DeserializeObject<string[][][]>(raw);
            if (rows is not { Length: 2 } || rows.Any(team => team == null || team.Any(row => row is not { Length: >= 2 })))
                throw new InvalidDataException("Invalid stored battle");
            return rows.Select(team => team.Select(row => HistoryRow.FromCells(row).Cells()).ToArray()).ToArray();
        }

        private static string[][][] ReadVersioned(string raw)
        {
            var record = JsonConvert.DeserializeObject<StoredBattle>(raw);
            if (record == null || record.Version != 2 || record.Teams is not { Length: 2 } ||
                record.Teams.Any(team => team == null || team.Any(row => row == null)))
                throw new InvalidDataException("Unsupported battle format");
            return record.Teams.Select(team => team.Select(row =>
            {
                var cells = row.Cells();
                // Preserve legacy defaults without creating a second HistoryRow and array.
                for (int i = 0; i < cells.Length; i++) cells[i] ??= i is >= 2 and <= 8 ? "—" : "";
                return cells;
            }).ToArray()).ToArray();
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
            string Cell(int i) => (i < row.Length ? row[i] : null) ?? (i is >= 2 and <= 8 ? "—" : "");
            return new HistoryRow(Cell(0), Cell(1), Cell(2), Cell(3), Cell(4), Cell(5), Cell(6), Cell(7), Cell(8),
                Cell(9), Cell(10), Cell(11), Cell(12), Cell(13), Cell(14), Cell(15), Cell(16), Cell(17), Cell(18), Cell(19));
        }

        public string[] Cells() => [Player, Ship, Battles, WinRate, Damage, ShipBattles, ShipWinRate, ShipDamage,
            Karma, ClanColor, WeightedWinRate, ShipId, Tier, ShipType, CurrentKarma, CurrentClanColor, DevastatingStrikes,
            AccountId ?? "", AccountServer ?? "", ClanId ?? ""];
    }
}
