using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using WaterQuality.Utils;
using WaterQuality.Utils.Converters;
using Microsoft.Data.Sqlite;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using WaterQuality.Models;

namespace WaterQuality
{
    partial class MainWindow
    {
        private static readonly string LocalDb = HistoryStore.LocalDb;
        private static readonly string PotatoDb = HistoryStore.PotatoDb;
        private static readonly string[] Fields = {"name","ship","battles","win_rate","avg_dmg","battles_ship","win_rate_ship","avg_dmg_ship","karma"};
        private static readonly string[] Headers = {"DataGridHeaderPlayer","ColShip","ColBattles","ColWR","ColDmg","ColSB","ColSW","ColSD","KarmaLabel"};
        private sealed record MatchEntry(string File, long Id, string Stamp, string Map, string PlayerName, bool Imported,
            string Outcome, bool ReplayOnly = false, string Region = "", string ShipId = "", string? ReplayPath = null,
            string? ReplayRevision = null, string RecordedShip = "", double? Damage = null, int? Frags = null,
            int? Planes = null, string MatchGroup = "", int? Experience = null, int? Division = null, bool? InferredWin = null)
        {
            public bool IsRandom => HistoryResults.IsRandom(MatchGroup);
            public DateOnly? Day => HistoryResults.Day(Stamp);
            public string? LookupPath => ReplayOnly ? File : ReplayPath;
            public string Label => $"{DisplayStamp}   {VisibleDetail}";
            public string DisplayStamp => HistoryResults.DisplayStamp(Stamp);
            public string VisibleDetail =>
                $"{ShipInfoUtils.LocalizeArchivedName(RecordedShip, ShipId)}   {Map}";
            public string SourceLabel => ReplayOnly ? (string)Application.Current.FindResource("ReplayOnlyHistory") : "";
            public string OutcomeLabel => (string)Application.Current.FindResource(Outcome switch {
                "win" => "HistoryWin", "loss" => "HistoryLoss", "draw" => "HistoryDraw",
                _ => InferredWin switch { true => "HistoryLikelyWin", false => "HistoryLikelyNonWin",
                    null => LookupPath == null ? "HistoryMissingReport" : "HistoryNoResult" }
            });
            public Brush OutcomeFill => (Brush)Application.Current.FindResource(Outcome switch {
                "win" => "OutcomeWin", "loss" => "OutcomeLoss", _ => "OutcomeNeutral"
            });
            public override string ToString() => Label;
        }
        private string T(string key) => (string)FindResource(key);

        private static SqliteConnection OpenDb(string path, bool readOnly) => HistoryStore.Open(path, readOnly);

        private static string[][][] Rows(Battlefield battle) => [
            battle.Allies.Select(player => HistoryRow.FromPlayer(player).Cells()).ToArray(),
            battle.Enemies.Select(player => HistoryRow.FromPlayer(player).Cells()).ToArray()
        ];

        private static HistoryStore.BattleRecord CreateHistoryRecord(Battlefield battle, string map)
        {
            var owner = battle.Allies.FirstOrDefault(player => player.Relation == "0");
            return new HistoryStore.BattleRecord(battle.BattleStartTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                owner?.Name ?? "", map, owner?.ShipName ?? "", Rows(battle), battle.BattleType);
        }

        private static List<MatchEntry> Matches(string path, bool imported, bool background = false)
        {
            var list=new List<MatchEntry>();
            if(!File.Exists(path)) return list;
            using var db=OpenDb(path,true); using var cmd=db.CreateCommand();
            var previous = new Dictionary<(string Region, string Player, string Ship), (int Index, ShipSnapshot Stats)>();
            bool hasSnapshots = false;
            if (imported && !background)
            {
                cmd.CommandText = "SELECT COUNT(*) FROM pragma_table_info('matches') WHERE lower(name) IN ('json','statsmode')";
                hasSnapshots = Convert.ToInt32(cmd.ExecuteScalar()) == 2;
            }
            cmd.CommandText = imported
                ? background
                    // Replay headers provide the mode. Enemy/ally snapshots and win inference are history-only.
                    ? "SELECT Id,Date,Map,Ship,Player,NULL,Region,MatchGroup,NULL,NULL FROM matches ORDER BY Date,Id"
                    : "SELECT Id,Date,Map,Ship,Player,ReplaySummary,Region,MatchGroup,ArenaInfo," +
                  (hasSnapshots ? "CASE WHEN m.StatsMode='pvp' THEN m.Json END" : "NULL") +
                  " FROM matches m ORDER BY Date,Id"
                : "SELECT rowid,stamp,map,ship,owner,CASE WHEN json_valid(data) THEN json_extract(data,'$.MatchGroup') END FROM battles";
            using var reader=cmd.ExecuteReader();
            while (reader.Read())
            {
                string outcome = "unknown";
                double? damage = null;
                int? frags = null;
                int? planes = null;
                if (imported && reader[5].ToString() is string summary && summary.Length > 0)
                {
                    try
                    {
                        var result = JObject.Parse(summary);
                        outcome = (string?)result["outcome"] ?? "unknown";
                        var ribbons = result["ribbons"] as JObject;
                        // Imported histories can contain an empty summary filled with zero counters.
                        bool recorded = HistoryResults.IsKnown(outcome) || ribbons?.HasValues == true ||
                            new[] { "damage_dealt", "damage_taken", "damage_spotting", "damage_potential" }.Any(field =>
                                result[field] is JValue { Type: JTokenType.Integer or JTokenType.Float } counter && counter.Value<double>() > 0);
                        if (recorded && result["damage_dealt"] is JValue { Type: JTokenType.Integer or JTokenType.Float } value &&
                            value.Value<double>() is double amount && double.IsFinite(amount) && amount >= 0)
                            damage = amount;
                        if (recorded && ribbons != null)
                        {
                            frags = RibbonCount(ribbons, "Destroyed");
                            planes = RibbonCount(ribbons, "PlaneShotDown");
                        }
                    }
                    catch (JsonException) { }
                }
                string mode = reader[imported ? 7 : 5].ToString() ?? "";
                if (imported && HistoryResults.IsRandom(mode) && reader[8].ToString() is { Length: > 0 } arena)
                {
                    try { mode = ReplayCatalog.MatchGroup(arena, mode); }
                    catch (JsonException) { }
                }
                list.Add(new MatchEntry(path, reader.GetInt64(0), reader[1].ToString() ?? "",
                    reader[2].ToString() ?? "", reader[4].ToString() ?? "", imported, outcome,
                    Region: imported ? reader[6].ToString() ?? "" : "", RecordedShip: reader[3].ToString() ?? "",
                    Damage: damage, Frags: frags, Planes: planes, MatchGroup: mode));
                var entry = list[^1];
                if (!hasSnapshots || !entry.IsRandom || entry.RecordedShip.Length == 0 || entry.PlayerName.Length == 0) continue;
                var key = (entry.Region, entry.PlayerName, entry.RecordedShip);
                previous.Remove(key, out var prior);
                // A known result only needs a snapshot when resolving the preceding unknown one.
                if (prior.Stats == null && HistoryResults.IsKnown(entry.Outcome)) continue;
                if (reader.IsDBNull(9) || ShipSnapshot.FromTeam(reader.GetString(9), entry.PlayerName, entry.Stamp) is not { } current) continue;
                if (prior.Stats != null && !HistoryResults.IsKnown(list[prior.Index].Outcome))
                    list[prior.Index] = list[prior.Index] with { InferredWin = prior.Stats.Infer(current) };
                if (!HistoryResults.IsKnown(entry.Outcome)) previous[key] = (list.Count - 1, current);
            }
            return list;
        }

        // Hints only. A zero win delta cannot distinguish a defeat from a draw.
        internal sealed record ShipSnapshot(DateTime Time, int AccountBattles, int Battles, int Wins)
        {
            internal bool? Infer(ShipSnapshot next) =>
                next.Time - Time >= TimeSpan.FromMinutes(15) && next.AccountBattles > AccountBattles &&
                next.Battles == Battles + 1L ? (next.Wins - Wins) switch { 1 => true, 0 => false, _ => null } : null;

            internal static ShipSnapshot? FromTeam(string raw, string owner, string stamp)
            {
                try
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(raw);
                    var players = doc.RootElement.Child("team1").Child("players");
                    if (players.ValueKind == System.Text.Json.JsonValueKind.Array)
                        foreach (var player in players.EnumerateArray())
                            if (player.Scalar("name") == owner) return Parse(player.GetRawText(), stamp);
                }
                catch (System.Text.Json.JsonException) { }
                return null;
            }

            internal static ShipSnapshot? Parse(string? json, string stamp)
            {
                if (string.IsNullOrEmpty(json) || HistoryResults.Timestamp(stamp) is not DateTime time) return null;
                try
                {
                    var player = JObject.Parse(json);
                    string? Stat(string name) => (player[name] as JObject)?["string"]?.ToString();
                    if (!int.TryParse(Stat("battles_ship"), out int n) || n < 0 ||
                        !int.TryParse(Stat("battles"), out int total) || total < n ||
                        !decimal.TryParse(Stat("win_rate_ship"), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture,
                            out decimal rate) || rate is < 0 or > 100) return null;
                    // Only a unique integer win count at one decimal place is usable.
                    decimal wins = Math.Ceiling(n * (rate - 0.05m) / 100);
                    return wins == Math.Floor(n * (rate + 0.05m) / 100) ? new(time, total, n, (int)wins) : null;
                }
                catch (JsonException) { return null; }
            }
        }

        private static int? RibbonCount(JObject ribbons, string key) =>
            !ribbons.TryGetValue(key, out var count) ? 0 :
            count is JValue { Type: JTokenType.Integer } value && value.Value<long>() is >= 0 and <= int.MaxValue
                ? value.Value<int>() : null;

        private static HistoryStore.ReportKey ReportKey(MatchEntry entry)
        {
            var (stamp, owner) = HistoryResults.MatchKey(entry.Stamp, entry.PlayerName);
            var realm = WoWsNumbers.ReadServer(entry.Region);
            return new HistoryStore.ReportKey(stamp, owner, realm == Server.AUTO ? "" : realm.ToString());
        }

        private static Dictionary<string, Server[]> HistoryRealms(IEnumerable<MatchEntry> entries) => entries
            .GroupBy(entry => entry.PlayerName, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.Select(entry => WoWsNumbers.ReadServer(entry.Region))
                .Where(server => server != Server.AUTO).Distinct().ToArray(), StringComparer.OrdinalIgnoreCase);

        private static MatchEntry ApplyHistoryRealm(MatchEntry entry, IReadOnlyDictionary<string, Server[]> realms)
        {
            var recorded = WoWsNumbers.ReadServer(entry.Region);
            return entry with { Region = recorded != Server.AUTO ? recorded.ToString() :
                realms[entry.PlayerName] is [var oneRealm] ? oneRealm.ToString() : "" };
        }

        private static MatchEntry ApplyBattleReport(MatchEntry entry, ReplayPostBattle.Result report) => entry with
        {
            Outcome = HistoryResults.IsKnown(report.Outcome) ? report.Outcome : entry.Outcome,
            Damage = report.Damage ?? entry.Damage,
            Frags = report.Frags ?? entry.Frags,
            Experience = report.Experience ?? entry.Experience,
            Planes = report.Planes ?? entry.Planes,
            Division = report.Division ?? entry.Division
        };

        private static (bool Match, HistoryStore.CachedReport? Report) ReadBackupReport(MatchEntry entry, string path, string gamePath,
            CancellationToken token)
        {
            var replay = ReplayCatalog.FromKnownFiles([path]).SingleOrDefault();
            var key = HistoryResults.MatchKey(entry.Stamp, entry.PlayerName);
            if (replay == null || HistoryResults.MatchKey(replay.Stamp, replay.Player) != key ||
                ShipId(entry) is string recordedShip && recordedShip != replay.Ship)
                return (false, null);

            var report = ReplayPostBattle.Read(path, replay.Revision, replay.Player, replay.Ship, token);
            if (report == null || !HistoryResults.IsKnown(report.Outcome))
            {
                var wanted = new Dictionary<(string, string), string> { [key] = path };
                if (ReplayOutcomes.Find(gamePath, wanted).TryGetValue(key, out var log))
                    report = new ReplayPostBattle.Result(log.Outcome,
                        report?.Damage ?? (log.Damage is long damage and <= int.MaxValue ? (int)damage : null),
                        report?.Frags ?? log.Frags, report?.Experience, report?.Planes, report?.Division);
            }
            if (report == null || !HistoryResults.IsKnown(report.Outcome)) return (true, null);

            var saved = new HistoryStore.CachedReport(ReportKey(entry), replay.Revision, report);
            token.ThrowIfCancellationRequested();
            HistoryStore.SaveReports(LocalDb, [saved]);
            return (true, saved);
        }

        private static int[] ApplySavedBattleReports(List<MatchEntry> entries)
        {
            var saved = HistoryStore.ReadReports(LocalDb);
            var pending = new List<int>();
            for (int i = 0; i < entries.Count; i++)
            {
                var entry = entries[i];
                if (saved.TryGetValue(ReportKey(entry), out var cached))
                {
                    entries[i] = ApplyBattleReport(entry, cached.Report);
                    if (entry.ReplayRevision == null || (entry.ReplayRevision == cached.Revision && HistoryResults.IsKnown(entries[i].Outcome))) continue;
                }
                if (entry.LookupPath != null && entry.ReplayRevision != null && ShipId(entry) != null)
                    pending.Add(i);
            }
            return pending.ToArray();
        }

        private static HistoryStore.CachedReport? RecoverBattleReport(MatchEntry entry, CancellationToken token)
        {
            if (entry.LookupPath is not string path || entry.ReplayRevision is not string revision || ShipId(entry) is not string ship ||
                ReplayPostBattle.Read(path, revision, entry.PlayerName, ship, token) is not { } report)
                return null;
            if (!HistoryResults.IsKnown(report.Outcome) && ApplyBattleReport(entry, report) == entry) return null;
            return new HistoryStore.CachedReport(ReportKey(entry), revision, report);
        }

        private static List<MatchEntry> CompleteBattleReports(List<MatchEntry> entries, int[] pending, CancellationToken token)
        {
            var updated = entries.ToArray();
            var recovered = new HistoryStore.CachedReport?[pending.Length];
            // This is already a worker task. Do not inflate several replays alongside the roster queries.
            for (int i = 0; i < pending.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                var entry = entries[pending[i]];
                if (RecoverBattleReport(entry, token) is not { } report) continue;
                updated[pending[i]] = ApplyBattleReport(entry, report.Report);
                recovered[i] = report;
            }
            try { HistoryStore.SaveReports(LocalDb, recovered.OfType<HistoryStore.CachedReport>().ToArray()); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException)
            { LogUtils.WriteError("Save battle reports", ex); }
            return updated.ToList();
        }

        private static List<MatchEntry> AddMissingReplays(List<MatchEntry> entries, string gamePath, string[]? cachedFiles = null, string? cacheDb = null)
        {
            var known = entries.Select((entry, index) => (entry, index))
                .ToLookup(item => HistoryResults.MatchKey(item.entry.Stamp, item.entry.PlayerName), item => item.index);
            var replayKeys = new HashSet<(string, string)>();
            var result = new List<MatchEntry>(entries);
            var replays = ReplayCatalog.Scan(gamePath, cacheDb);
            if (cachedFiles is { Length: > 0 })
            {
                var indexed = replays.Select(replay => replay.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
                replays.AddRange(ReplayCatalog.FromKnownFiles(cachedFiles.Where(path => indexed.Add(path))));
            }
            foreach (var replay in replays)
            {
                var key = HistoryResults.MatchKey(replay.Stamp, replay.Player);
                if (!replayKeys.Add(key)) continue;
                if (known.Contains(key))
                {
                    foreach (int index in known[key])
                        result[index] = result[index] with { ShipId = replay.Ship, ReplayPath = replay.Path,
                            ReplayRevision = replay.Revision, MatchGroup = replay.MatchGroup.Length == 0 ? result[index].MatchGroup : replay.MatchGroup };
                    continue;
                }

                result.Add(new MatchEntry(replay.Path, 0, replay.Stamp, replay.Map, replay.Player,
                    false, "unknown", ReplayOnly: true, ShipId: replay.Ship, ReplayRevision: replay.Revision, MatchGroup: replay.MatchGroup));
            }
            return result;
        }

        private static string[][][] ReplayRows(MatchEntry entry)
        {
            var arena = FileUtils.ReadReplayArenaInfo(entry.File);
            var language = LanguageExt.GetLanguageByName(Properties.Settings.Default.ShipNameLanguage);
            var allies = new List<string[]>();
            var enemies = new List<string[]>();
            foreach (var vehicle in (JArray)arena["vehicles"]!)
            {
                long relation = (long?)vehicle["relation"] ?? -1;
                if (relation is < 0 or > 2 || (string?)vehicle["name"] is not string name || name.Length == 0) continue;
                string id = (string?)vehicle["shipId"] ?? "-1";
                var row = Enumerable.Repeat("—", Fields.Length).ToArray();
                row[0] = name;
                row[1] = ShipInfoUtils.GetShipNameByID(id, language);
                (relation is 0 or 1 ? allies : enemies).Add(row.Concat(new[] { "", "", id,
                    ShipInfoUtils.GetShipTierByID(id).ToString(CultureInfo.InvariantCulture),
                    ShipInfoUtils.GetShipTypeByID(id), "", "", "", "", "" }).ToArray());
            }
            return new[] { allies.ToArray(), enemies.ToArray() };
        }

        private static string[][][] LoadRows(MatchEntry entry)
        {
            if (entry.ReplayOnly) return ReplayRows(entry);

            using var db=OpenDb(entry.File,true); using var cmd=db.CreateCommand();
            cmd.CommandText = entry.Imported ? "SELECT Json,ArenaInfo FROM matches WHERE Id=$id" : "SELECT data FROM battles WHERE rowid=$id";
            cmd.Parameters.AddWithValue("$id", entry.Id);
            using var reader = cmd.ExecuteReader();
            if (!reader.Read()) throw new InvalidDataException("Match not found");
            string data = reader.GetString(0);

            JObject? arena = null;
            if (entry.LookupPath is string replay)
            {
                try { arena = FileUtils.ReadReplayArenaInfo(replay); }
                catch (Exception ex) when (ex is IOException or FileFormatException or UnauthorizedAccessException)
                { LogUtils.WriteError("Read stored match replay", ex); }
            }

            string[][][] teams;
            if (entry.Imported)
            {
                if (arena == null && !reader.IsDBNull(1))
                {
                    string savedArena = reader.GetString(1);
                    if (savedArena.Length is > 0 and <= FileUtils.MaxArenaBytes)
                    {
                        try { arena = JObject.Parse(savedArena); }
                        catch (JsonException ex) { LogUtils.WriteError("Read archived arena", ex); }
                    }
                }
                var json = JObject.Parse(data);
                var sides = new[] { (JArray)json["team1"]!["players"]!, (JArray)json["team2"]!["players"]! };
                if (sides[1].Any(p => string.Equals((string?)p["name"], entry.PlayerName, StringComparison.OrdinalIgnoreCase)))
                    Array.Reverse(sides);
                teams = sides.Select(side => side.Select(p => ImportedPlayerRow((JObject)p)).ToArray()).ToArray();
            }
            else
            {
                teams = HistoryStore.Decode(data);
            }

            ArchivedShips.Restore(teams, LanguageExt.GetLanguageByName(Properties.Settings.Default.ShipNameLanguage), arena);
            return teams;
        }

        private static string[] ImportedPlayerRow(JObject player)
        {
            var ship = player["ship"] as JObject;
            var clan = player["clan"] as JObject;
            string name = (string?)player["name"] ?? "";
            string? tag = (string?)clan?["tag"];
            var identity = WoWsNumbers.ReadRecordedProfile((string?)player["wows_numbers_link"]);
            return Fields.Select(key => key switch
            {
                "name" => string.IsNullOrEmpty(tag) ? name : $"[{tag}] {name}",
                "ship" => (string?)ship?["name"] ?? "",
                _ => player[key] is JObject metric ? (string?)metric["string"] ?? "—" :
                    key == "karma" ? ArchivedShips.Scalar(player[key]) ?? "—" : "—",
            }).Concat(new[] { ClanColors.Read(clan?["color"]) ?? "", "", ArchivedShips.Scalar(ship?["id"]) ?? "",
                ArchivedShips.Scalar(ship?["tier"]) ?? "", (string?)ship?["class"] ?? "", "", "", "",
                identity.Id ?? "", identity.Server.ToString(), WoWsNumbers.AccountId(ArchivedShips.Scalar(clan?["id"])) ?? "" }).ToArray();
        }

        private void ExportRows(string[][][] teams, Window owner, DateTimeOffset? queriedAt = null, bool replayOnlySnapshot = false)
        {
            var dialog=new Microsoft.Win32.SaveFileDialog { Filter="CSV (*.csv)|*.csv", FileName="水質檢測器-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+".csv" };
            if(dialog.ShowDialog(owner)!=true) return;
            try
            {
                using var writer=new StreamWriter(dialog.FileName,false,new UTF8Encoding(true));
                var headers = new[] { T("Roster") }.Concat(Headers.Select(T)).Append(T("CurrentKarmaLabel")).Append(T("DevastatingStrikesTotal"));
                if (queriedAt.HasValue) headers = headers.Append(T("CurrentReplayStats"));
                writer.WriteLine(string.Join(",", headers.Select(HistoryStore.CsvCell)));
                for (int i = 0; i < 2; i++)
                {
                    foreach (var row in teams[i])
                    {
                        var metrics = HistoryRow.FromCells(row);
                        if (replayOnlySnapshot) metrics = metrics with { CurrentKarma = metrics.Karma, Karma = "—" };
                        var cells = new[] { T(i == 0 ? "LabelAllies" : "LabelEnemies") }.Concat(metrics.Cells().Take(Headers.Length))
                            .Append(metrics.CurrentKarma).Append(metrics.DevastatingStrikes);
                        if (queriedAt.HasValue) cells = cells.Append(queriedAt.Value.ToString(HistoryResults.TimestampFormat + " zzz", CultureInfo.InvariantCulture));
                        writer.WriteLine(string.Join(",", cells.Select(HistoryStore.CsvCell)));
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                LogUtils.WriteError("Export team roster", ex);
                MessageBox.Show(owner, ex.Message, T("Export"), MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void Export_Click(object sender,RoutedEventArgs e)
        {
            if (DataContext is not Battlefield battle) return;
            ExportRows(Rows(battle), this, activeArchive is MatchEntry entry ? FindReplaySnapshot(entry)?.QueriedAt : null);
        }

        private async void ExportHistory(IReadOnlyList<MatchEntry> entries, Window owner)
        {
            if (entries.Count == 0) return;
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Filter = "CSV (*.csv)|*.csv",
                FileName = "水質檢測器-history-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".csv"
            };
            if (dialog.ShowDialog(owner) != true) return;
            try
            {
                await TestShips.RefreshAsync(Properties.Settings.Default.GamePath);
                if (!owner.IsLoaded) return;
                var catalog = TestShips.Current;
                bool developerMode = Properties.Settings.Default.DeveloperMode;
                using var writer = new StreamWriter(dialog.FileName, false, new UTF8Encoding(true));
                void Row(IEnumerable<string> values) => writer.WriteLine(string.Join(",", values.Select(HistoryStore.CsvCell)));
                string Number(IFormattable? value) => value?.ToString(null, CultureInfo.InvariantCulture) ?? "";
                Row(new[] { "DataGridHeaderTime", "PersonalAccount", "PersonalServer", "ColShip", "HistoryMap",
                    "HistoryModeFilter", "HistoryOutcomeFilter", "HistoryBattleDamage", "PersonalBaseXp", "HistoryBattleFrags", "HistoryBattlePlanes" }.Select(T));
                foreach (var entry in entries)
                {
                    bool masked = catalog.Mask(ShipId(entry), developerMode);
                    Row([entry.DisplayStamp, entry.PlayerName, entry.Region,
                        ShipInfoUtils.LocalizeArchivedName(entry.RecordedShip, entry.ShipId), entry.Map,
                        HistoryResults.ModeBucket(entry.MatchGroup) switch
                        {
                            "pvp" => T("HistoryModeRandom"), "unknown" => T("HistoryUnknown"), _ => entry.MatchGroup
                        },
                        entry.OutcomeLabel, masked ? "NDA" : Number(entry.Damage), Number(entry.Experience), Number(entry.Frags),
                        masked ? "NDA" : Number(entry.Planes)]);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                LogUtils.WriteError("Export match history", ex);
                MessageBox.Show(owner, T("HistoryExportFailed"), T("Export"), MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private sealed class HistoryPlayer : System.ComponentModel.INotifyPropertyChanged
        {
            public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
            private Player? starSource;
            public Player? StarSource
            {
                get => starSource;
                set { starSource = value; PropertyChanged?.Invoke(this, new(nameof(StarSource))); }
            }
            public string[] Cells { get; }
            public string ClanTag { get; }
            public string PlayerName { get; }
            public string ShipName => Cells[1];
            public string ShipType => Cells[13];
            public int ShipTier => int.TryParse(Cells[12], out int tier) ? tier : 0;
            public string AccountId => Cells[17];
            public Server AccountServer { get; }
            public Brush ClanBrush { get; private set; }

            public async System.Threading.Tasks.Task LoadClanColor(Server server)
            {
                if (ClanTag.Length == 0)
                    return;

                if (await ClanColors.QueryAsync(server, ClanTag) is string color)
                {
                    ClanBrush = ClanColors.Brush(color);
                    PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(ClanBrush)));
                }
            }
            public bool UsesCurrentKarma { get; }
            public string DisplayedKarma { get; }
            private PersonalRating.Rating? careerRating;
            public PersonalRating.Rating? CareerRating
            {
                get => careerRating;
                set
                {
                    careerRating = value;
                    PropertyChanged?.Invoke(this, new(nameof(CareerRating)));
                }
            }
            public Brush[] MetricBrushes { get; }

            public HistoryPlayer(string[] cells, bool currentSnapshot, Server fallbackServer)
            {
                Cells = cells;
                var recordedServer = WoWsNumbers.ReadServer(cells.ElementAtOrDefault(18));
                AccountServer = recordedServer == Server.AUTO ? fallbackServer : recordedServer;
                string supplementalKarma = cells.ElementAtOrDefault(14) ?? "";
                DisplayedKarma = ReadMetric(supplementalKarma, false) >= 0 ? supplementalKarma : cells[8];
                UsesCurrentKarma = (currentSnapshot || DisplayedKarma != cells[8]) && ReadMetric(DisplayedKarma, false) >= 0;
                int clanEnd = cells[0].StartsWith("[") ? cells[0].IndexOf(']') : -1;
                ClanTag = clanEnd > 0 ? cells[0][..(clanEnd + 1)] + " " : "";
                PlayerName = cells[0][(clanEnd + 1)..].TrimStart();
                ClanBrush = ClanColors.Brush(string.IsNullOrEmpty(cells.ElementAtOrDefault(15)) ? cells[9] : cells[15]);
                var converter = new RosterMetricConverter();
                var metrics = new[] { "", "", "Battles", "AccountWinrate", "AccountAvgDamage",
                    "ShipBattles", "ShipWinrate", "ShipAvgDmgPerBattle", "Karma" };
                MetricBrushes = metrics.Select((metric, index) => (Brush)converter.Convert(
                    ReadMetric(cells[index], index is 3 or 6), typeof(Brush), metric, CultureInfo.InvariantCulture)).ToArray();
            }

            internal static double ReadMetric(string text, bool percent) =>
                double.TryParse(text.Trim().TrimEnd('%'), NumberStyles.Float | NumberStyles.AllowThousands,
                    CultureInfo.InvariantCulture, out double value) && double.IsFinite(value) && value >= 0
                    ? value / (percent ? 100 : 1) : -1;
        }

        private DataGrid CreateHistoryGrid()
        {
            var grid = new DataGrid { RowStyle = (Style)FindResource("CareerRatingRowStyle"), RowHeight = 34 };
            grid.PreviewMouseLeftButtonDown += Roster_DoubleClick;
            grid.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Auto);
            grid.Columns.Add(new DataGridTemplateColumn {
                Header = T(Headers[0]), HeaderTemplate = (DataTemplate)FindResource("WrappedColumnCaption"), CellTemplate = (DataTemplate)FindResource("HistoryPlayerName"),
                Width = new DataGridLength(2, DataGridLengthUnitType.Star), MinWidth = 134
            });
            grid.Columns.Add(new DataGridTemplateColumn {
                Header = T(Headers[1]), HeaderTemplate = (DataTemplate)FindResource("WrappedColumnCaption"), CellTemplate = (DataTemplate)FindResource("RosterShip"),
                Width = new DataGridLength(2, DataGridLengthUnitType.Star), MinWidth = 164
            });
            for (int i = 2; i < Fields.Length; i++)
            {
                var style = new Style(typeof(TextBlock));
                style.Setters.Add(new Setter(MarginProperty, new Thickness(5, 0, 5, 0)));
                style.Setters.Add(new Setter(VerticalAlignmentProperty, VerticalAlignment.Center));
                style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
                style.Setters.Add(new Setter(TextBlock.TextAlignmentProperty, TextAlignment.Right));
                style.Setters.Add(new Setter(TextBlock.FontWeightProperty, FontWeights.SemiBold));
                style.Setters.Add(new Setter(TextBlock.ForegroundProperty, new Binding($"MetricBrushes[{i}]")));
                if (i == 8)
                {
                    var current = new DataTrigger { Binding = new Binding(nameof(HistoryPlayer.UsesCurrentKarma)), Value = true };
                    current.Setters.Add(new Setter(TextBlock.ForegroundProperty, FindResource("CurrentKarmaInk")));
                    current.Setters.Add(new Setter(ToolTipProperty, T("CurrentKarmaLabel")));
                    style.Triggers.Add(current);
                }

                grid.Columns.Add(new DataGridTextColumn {
                    Header = T(Headers[i]), HeaderTemplate = (DataTemplate)FindResource("WrappedColumnCaption"), Binding = new Binding(i == 8 ? nameof(HistoryPlayer.DisplayedKarma) : $"Cells[{i}]") { Mode = BindingMode.OneWay },
                    Width = new DataGridLength(1, DataGridLengthUnitType.Star),
                    MinWidth = i is 2 or 3 or 8 ? 65 : 82,
                    ElementStyle = style
                });
            }
            return grid;
        }

        private static List<MatchEntry> ResolveHistoryOutcomes(List<MatchEntry> entries, string gamePath, string? cacheDb = null)
        {
            var saved = new Dictionary<(string Stamp, string Player), ReplayOutcomes.BattleResult>();
            Directory.CreateDirectory(Path.GetDirectoryName(LocalDb)!);
            using var db = OpenDb(LocalDb, false);
            using var cmd = db.CreateCommand();
            cmd.CommandText = "CREATE TABLE IF NOT EXISTS battle_outcomes (stamp TEXT, owner TEXT, outcome TEXT, PRIMARY KEY(stamp, owner))";
            cmd.ExecuteNonQuery();
            // Preserve confirmed counters when python.log rotates, without changing the legacy table layout.
            cmd.CommandText = "CREATE TABLE IF NOT EXISTS battle_log_details (stamp TEXT, owner TEXT, damage INTEGER, frags INTEGER, PRIMARY KEY(stamp, owner))";
            cmd.ExecuteNonQuery();
            cmd.CommandText = "SELECT stamp,owner,outcome,damage,frags FROM battle_outcomes LEFT JOIN battle_log_details USING(stamp,owner)";
            using (var reader = cmd.ExecuteReader())
                while (reader.Read())
                    if (HistoryResults.IsKnown(reader.GetString(2)))
                        saved[HistoryResults.MatchKey(reader.GetString(0), reader.GetString(1))] = new(reader.GetString(2),
                            reader.IsDBNull(3) ? null : reader.GetInt64(3), reader.IsDBNull(4) ? null : reader.GetInt32(4));

            var wanted = entries
                .Where(entry => entry.LookupPath != null &&
                    (!HistoryResults.IsKnown(entry.Outcome) && !saved.ContainsKey(HistoryResults.MatchKey(entry.Stamp, entry.PlayerName)) ||
                    entry.Damage == null || entry.Frags == null))
                .DistinctBy(entry => HistoryResults.MatchKey(entry.Stamp, entry.PlayerName))
                .ToDictionary(entry => HistoryResults.MatchKey(entry.Stamp, entry.PlayerName), entry => entry.LookupPath!);
            var discovered = ReplayOutcomes.Find(gamePath, wanted, cacheDb);
            if (discovered.Count > 0)
            {
                using var transaction = db.BeginTransaction();
                cmd.Transaction = transaction;
                cmd.CommandText = """
                    INSERT OR IGNORE INTO battle_outcomes VALUES($stamp,$owner,$outcome);
                    INSERT INTO battle_log_details VALUES($stamp,$owner,$damage,$frags)
                    ON CONFLICT(stamp,owner) DO UPDATE SET damage=COALESCE(excluded.damage,damage),
                        frags=COALESCE(excluded.frags,frags);
                    """;
                foreach (var result in discovered)
                {
                    cmd.Parameters.Clear();
                    cmd.Parameters.AddWithValue("$stamp", result.Key.Stamp);
                    cmd.Parameters.AddWithValue("$owner", result.Key.Player);
                    cmd.Parameters.AddWithValue("$outcome", result.Value.Outcome);
                    cmd.Parameters.AddWithValue("$damage", (object?)result.Value.Damage ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("$frags", (object?)result.Value.Frags ?? DBNull.Value);
                    cmd.ExecuteNonQuery();
                    saved.TryGetValue(result.Key, out var previous);
                    saved[result.Key] = new(previous?.Outcome ?? result.Value.Outcome,
                        result.Value.Damage ?? previous?.Damage, result.Value.Frags ?? previous?.Frags);
                }
                transaction.Commit();
            }
            return entries.Select(entry =>
            {
                var key = HistoryResults.MatchKey(entry.Stamp, entry.PlayerName);
                saved.TryGetValue(key, out var result);
                return entry with
                {
                    Outcome = !HistoryResults.IsKnown(entry.Outcome) && result != null ? result.Outcome : entry.Outcome,
                    Damage = entry.Damage ?? result?.Damage,
                    Frags = entry.Frags ?? result?.Frags
                };
            }).ToList();
        }

        internal sealed record ReplayStatsSnapshot(string[][][] Rows, DateTimeOffset QueriedAt, bool IncludesPlayerDetails, string? Revision = null);

        private ReplayStatsSnapshot? FindReplaySnapshot(MatchEntry entry) =>
            entry.LookupPath is string path && replayStats.TryGetValue(path, out var value) ? value : null;

        private string[][][] GetArchivedRows(MatchEntry entry)
        {
            var snapshot = FindReplaySnapshot(entry);
            if (entry.ReplayOnly && snapshot != null) return snapshot.Rows;

            var rows = LoadRows(entry);
            if (snapshot == null) return rows;

            var currentPlayers = snapshot.Rows.SelectMany(team => team)
                .ToLookup(row => ArchivedShips.PlayerName(row[0]), StringComparer.OrdinalIgnoreCase);
            foreach (var team in rows)
            {
                for (int i = 0; i < team.Length; i++)
                {
                    var original = team[i];
                    var matches = currentPlayers[ArchivedShips.PlayerName(original[0])];
                    var current = matches.FirstOrDefault();
                    if (current == null || matches.Skip(1).Any()) continue;

                    var copy = new string[Math.Max(20, original.Length)];
                    Array.Copy(original, copy, original.Length);
                    if (HistoryPlayer.ReadMetric(copy[8], false) < 0)
                        copy[14] = current[8];
                    if (string.IsNullOrEmpty(copy[9]) && !string.IsNullOrEmpty(current.ElementAtOrDefault(9)) &&
                        copy[0].StartsWith("[") && current[0].StartsWith(copy[0].Split(']')[0] + "]", StringComparison.OrdinalIgnoreCase))
                        copy[15] = current[9];
                    if (string.IsNullOrEmpty(copy[16])) copy[16] = current[16];
                    if (WoWsNumbers.AccountId(copy[17]) == null && WoWsNumbers.AccountId(current[17]) != null)
                    {
                        copy[17] = current[17];
                        copy[18] = current[18];
                    }
                    if (WoWsNumbers.AccountId(copy[19]) == null && WoWsNumbers.AccountId(copy[17]) is string id &&
                        id == WoWsNumbers.AccountId(current[17]) && WoWsNumbers.ReadServer(copy[18]) == WoWsNumbers.ReadServer(current[18]))
                        copy[19] = WoWsNumbers.AccountId(current.ElementAtOrDefault(19)) ?? "";
                    team[i] = copy;
                }
            }
            return rows;
        }
        private readonly Dictionary<string, ReplayStatsSnapshot> replayStats = new(StringComparer.OrdinalIgnoreCase);

        private async System.Threading.Tasks.Task<ReplayStatsSnapshot> QueryReplayStats(MatchEntry entry, Server? fallback, CancellationToken token)
        {
            JObject arena = await Task.Run(() => FileUtils.ReadReplayArenaInfo(entry.LookupPath!), token);
            if (arena["vehicles"] is not JArray vehicles || vehicles.Count == 0)
                throw new FileFormatException("FileFormatIncorrect");

            var settings = Properties.Settings.Default;
            Server primary = ResolveArchiveServer(entry, fallback);
            if (primary == Server.AUTO) throw new IOException("ServerAutoDetectionFailed");
            string revision = SnapshotRevision(entry, primary);
            string matchGroup = ReplayCatalog.MatchGroup(arena, entry.MatchGroup);
            Server? secondary = ResolveRosterSecondaryServer(matchGroup, primary);
            var result = await replayLookupClient.QueryRoster(vehicles, primary, secondary, includeShipStats: entry.ReplayOnly, token: token, background: true);
            var players = result.Players;
            if (settings.ShowDevastatingStrikes)
                await Task.WhenAll(players.Where(player => !player.IsHidden && !player.Name.StartsWith(":")).Select(async player =>
                    player.DevastatingStrikeCount = await replayLookupClient.QueryDevastatingStrikes(player, player.Server, token, background: true)));

            var start = new DateTimeOffset(HistoryResults.Timestamp(entry.Stamp) ?? throw new InvalidDataException("Invalid replay date."));
            // Retry unresolved participants only for games played after opting in this session.
            if (settings.RecordEncounters && IsLoaded && !entry.Imported && start >= recordNewReplaysFrom)
                _ = rosterHistory.Record(players, start);
            var language = LanguageExt.GetLanguageByName(settings.ShipNameLanguage);
            foreach (var player in players)
            {
                player.ShipName = ShipInfoUtils.GetShipNameByID(player.ShipID, language);
                player.ShipTier = ShipInfoUtils.GetShipTierByID(player.ShipID);
                player.ShipType = ShipInfoUtils.GetShipTypeByID(player.ShipID);
            }
            var battle = new Battlefield(matchGroup, start, players, archived: true);
            return new ReplayStatsSnapshot(Rows(battle), DateTimeOffset.Now, result.Complete, revision);
        }

        private MatchEntry? activeArchive;
        private static bool CanSupplement(Player player) =>
            player.Name.Length > 0 && !player.Name.StartsWith(":") && player.DisplayedKarma < 0;

        private static Server ResolveArchiveServer(MatchEntry entry, Server? fallback = null)
        {
            if (Enum.TryParse(entry.Region.Trim(), ignoreCase: true, out Server server) &&
                Enum.IsDefined(server) && server != Server.AUTO)
                return server;
            return fallback ?? ResolveConfiguredArchiveServer();
        }

        private static Server ResolveProfileArchiveServer(MatchEntry entry)
        {
            var server = ResolveArchiveServer(entry);
            if (server != Server.AUTO || entry.LookupPath == null) return server;

            for (var folder = new FileInfo(entry.LookupPath).Directory; folder != null; folder = folder.Parent)
            {
                if (!string.Equals(folder.Name, "replays", StringComparison.OrdinalIgnoreCase)) continue;
                if (folder.Parent == null) break;
                try { return ServerExt.AutoDetectServer(Path.Combine(folder.Parent.FullName, "profile", "clientrunner.log")); }
                catch (Exception ex) when (ex.Message == "ServerAutoDetectionFailed") { break; }
            }
            return Server.AUTO;
        }

        private static Server ResolveConfiguredArchiveServer()
        {
            var settings = Properties.Settings.Default;
            var server = ServerExt.GetServerByName(settings.Server);
            if (server != Server.AUTO)
                return server;

            try
            {
                return ServerExt.AutoDetectServer(Path.Combine(settings.GamePath, "profile", "clientrunner.log"));
            }
            catch (Exception ex) when (ex.Message == "ServerAutoDetectionFailed")
            {
                return Server.AUTO;
            }
        }

        private static Task LoadClanColors(Battlefield battle, Server archiveServer, bool historical) =>
            Task.WhenAll(battle.Allies.Concat(battle.Enemies)
                .Where(player => player.ClanTag.Length > 0)
                .Select(async player =>
                {
                    var server = player.Server == Server.AUTO ? archiveServer : player.Server;
                    if (!historical && !string.IsNullOrEmpty(player.ClanColor)) return;
                    if (await ClanColors.QueryAsync(server, player.ClanTag) is not string color)
                        return;

                    if (historical) player.CurrentClanColor = color;
                    else player.ClanColor = color;
                }));

        private bool historyQueryInProgress;
        private bool historyUsesSnapshot;

        private async void QueryCurrentKarma_Click(object sender, RoutedEventArgs e)
        {
            if (historyQueryInProgress || activeArchive is not MatchEntry source || DataContext is not Battlefield battle) return;
            var roster = battle.Allies.Concat(battle.Enemies).ToArray();
            bool checkStars = Properties.Settings.Default.ShowClanBattleStar && roster.Any(ClanBattles.Eligible);
            var missing = roster.Where(p => !historyUsesSnapshot && CanSupplement(p)).ToArray();
            string? message = null;
            historyQueryInProgress = true;
            UpdateHistoryBanner(source, battle);
            try
            {
                var stars = checkStars ? LoadClanBattleStars(battle, refresh: true) : Task.FromResult(0);
                var karma = ApiUtils.GetCurrentKarma(missing, ResolveProfileArchiveServer(source));
                await Task.WhenAll(stars, karma);
                if (!ReferenceEquals(DataContext, battle)) return;

                var values = await karma;
                foreach (var player in missing)
                    if (values.TryGetValue(player.Name, out double value)) player.CurrentKarma = value;

                if (checkStars && Properties.Settings.Default.ShowClanBattleStar)
                    message = string.Format(T("ClanBattlesVerified"), await stars);
                else if (missing.Length > 0 && values.Count == 0)
                    message = T("KarmaUnavailable");
            }
            finally
            {
                if (ReferenceEquals(DataContext, battle))
                {
                    historyQueryInProgress = false;
                    UpdateHistoryBanner(activeArchive ?? source, battle);
                    if (message != null) HistoryMatchCaption.Text += " · " + message;
                }
            }
        }

        private void ShowArchivedBattle(MatchEntry entry, string[][][] teams,
            Dictionary<string[], HistoryPlayer>? preview = null, bool refreshStars = false)
        {
            if (HistoryResults.Timestamp(entry.Stamp) is not DateTime recorded) return;
            var start = new DateTimeOffset(recorded);

            var currentSnapshot = entry.ReplayOnly && ReferenceEquals(teams, FindReplaySnapshot(entry)?.Rows);
            var players = new List<Player>();
            var archiveServer = ResolveProfileArchiveServer(entry);
            for (int team = 0; team < teams.Length; team++)
            {
                foreach (var row in teams[team])
                {
                    int clanEnd = row[0].StartsWith("[") ? row[0].IndexOf(']') : -1;
                    string name = row[0][(clanEnd + 1)..].TrimStart();
                    string shipName = row[1];
                    string? shipId = row.ElementAtOrDefault(11);
                    if (string.IsNullOrEmpty(shipId) || shipId == "-1")
                        shipId = ShipInfoUtils.FindArchivedShipId(shipName) ?? "-1";
                    if (!int.TryParse(row.ElementAtOrDefault(12), out int tier) || tier is < 1 or > 11)
                        tier = ShipInfoUtils.GetShipTierByID(shipId);
                    string? shipClass = row.ElementAtOrDefault(13);
                    double winrate = HistoryPlayer.ReadMetric(row[3], true);
                    double weighted = HistoryPlayer.ReadMetric(row.ElementAtOrDefault(10) ?? "", true);
                    string relation = team == 0 ? (name == entry.PlayerName ? "0" : "1") : "2";
                    var recordedServer = WoWsNumbers.ReadServer(row.ElementAtOrDefault(18));
                    players.Add(new Player(name, recordedServer == Server.AUTO ? archiveServer : recordedServer, relation, shipId) {
                        ID = WoWsNumbers.AccountId(row.ElementAtOrDefault(17)) ?? "-1",
                        ClanID = WoWsNumbers.AccountId(row.ElementAtOrDefault(19)) ?? "-1",
                        ClanTag = clanEnd > 0 ? row[0][..(clanEnd + 1)] : "",
                        ClanColor = currentSnapshot ? null : row.ElementAtOrDefault(9),
                        ShipName = shipName,
                        ShipTier = tier,
                        ShipType = string.IsNullOrEmpty(shipClass) || shipClass == "Unknown" ? ShipInfoUtils.GetShipTypeByID(shipId) : shipClass,
                        Battles = HistoryPlayer.ReadMetric(row[2], false),
                        AccountWinrate = winrate,
                        WeightedWinrate = weighted,
                        AccountAvgDamage = HistoryPlayer.ReadMetric(row[4], false),
                        ShipBattles = HistoryPlayer.ReadMetric(row[5], false),
                        ShipWinrate = HistoryPlayer.ReadMetric(row[6], true),
                        ShipAvgDmgPerBattle = HistoryPlayer.ReadMetric(row[7], false),
                        Karma = currentSnapshot ? -1 : HistoryPlayer.ReadMetric(row[8], false),
                        CurrentKarma = HistoryPlayer.ReadMetric(currentSnapshot ? row[8] : row.ElementAtOrDefault(14) ?? "", false),
                        CurrentClanColor = row.ElementAtOrDefault(currentSnapshot ? 9 : 15),
                        DevastatingStrikeCount = int.TryParse(row.ElementAtOrDefault(16), out int strikes) ? strikes : null
                    });
                    if (preview != null && preview.TryGetValue(row, out var item)) item.StarSource = players[^1];
                }
            }

            var battle = new Battlefield("history", start, players, archived: true);
            liveRequest?.Cancel();
            activeArchive = entry;
            historyQueryInProgress = false;
            historyUsesSnapshot = currentSnapshot;
            DataContext = battle;
            if (refreshStars) _ = LoadClanBattleStars(battle, refresh: true);
            _ = LoadClanColors(battle, archiveServer, historical: true);
            _ = LoadDevastatingStrikes(battle);
            UpdateHistoryBanner(entry, battle);
            TxtOutputText.Text = TextUtils.GenerateGeneralStatisticsOutputText(battle);
            ExportButton.IsEnabled = true;
            SwitchSorting(Properties.Settings.Default.PlayerListSortBy);
            SwitchWinrateChartType(Properties.Settings.Default.WinrateChartType);
            SetPage(true);
        }

        private void UpdateHistoryBanner(MatchEntry entry, Battlefield battle)
        {
            var players = battle.Allies.Concat(battle.Enemies);
            bool currentSnapshot = FindReplaySnapshot(entry) != null;
            var tiers = players.Select(player => player.ShipTier).Where(tier => tier > 0).Distinct().OrderBy(tier => tier).ToArray();
            var formatTier = (ShipTierConverter)FindResource("CvtShipTier");
            string Tier(int number) => (string)formatTier.Convert(number, null, null, null);
            string range = tiers.Length == 0 ? "—" : tiers.Length == 1 ? Tier(tiers[0]) : $"{Tier(tiers[0])}–{Tier(tiers[^1])}";
            HistoryMatchCaption.Text = $"{T("History")} · {entry.Label} · {entry.OutcomeLabel} · {T("HistoryTierRange")} {range}";
            if (entry.ReplayOnly) HistoryMatchCaption.Text += $" · {T(currentSnapshot
                ? SnapshotComplete(entry) ? "CurrentReplayStats" : "ReplayStatsPartial" : "ReplayOnlyHistory")}";
            else if (players.Any(player => player.UsesCurrentKarma))
                HistoryMatchCaption.Text += $" · {T("CurrentKarmaNote")}";
            bool checkStars = Properties.Settings.Default.ShowClanBattleStar && players.Any(ClanBattles.Eligible);
            QueryCurrentKarmaButton.IsEnabled = !historyQueryInProgress &&
                (checkStars || !historyUsesSnapshot && players.Any(CanSupplement));
            QueryCurrentKarmaButton.ToolTip = T(checkStars ? "RefreshClanBattles" : "CurrentKarmaLabel");
            if (historyQueryInProgress)
                HistoryMatchCaption.Text += " · " + T(checkStars ? "CheckingClanBattles" : "QueryingKarma");
            HistoryMatchBanner.Visibility = Visibility.Visible;
        }

        private void History_Click(object sender, RoutedEventArgs e) => ShowHistory(HistoryPage.Matches);

        private void PlayerTracker_Click(object sender, RoutedEventArgs e) => ShowHistory(HistoryPage.Tracker);

        private enum HistoryPage { Matches, Tracker, Recent }

        private void Recent_Click(object sender, RoutedEventArgs e) => ShowHistory(HistoryPage.Recent);

        private void ShowHistory(HistoryPage page)
        {
            var titleKey = page switch
            {
                HistoryPage.Tracker => "PlayerTracker",
                HistoryPage.Recent => "NavPlayerStats",
                _ => "History"
            };
            var win = new Window
            {
                Title = T(titleKey) + " · " + T("WindowTitleWaterQuality"),
                Owner = this,
                Width = Math.Min(1360, ActualWidth),
                Height = Math.Min(800, ActualHeight),
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Background = Background,
                Foreground = Foreground
            };
            win.SetResourceReference(FontFamilyProperty, "InterfaceFont");
            win.FontSize = FontSize;
            System.Windows.Media.TextOptions.SetTextFormattingMode(win, System.Windows.Media.TextFormattingMode.Display);
            win.MinWidth = 740;
            win.MinHeight = 390;
            win.SourceInitialized+=(_,_)=>App.ThemeCaption(win);
            using var reportCancellation = new CancellationTokenSource();
            var reportToken = reportCancellation.Token;
            win.Closed += (_, _) => reportCancellation.Cancel();
            var shell = new DockPanel { Margin = new Thickness(12) };
            win.Content = shell;
            var accountBar = Toolbar(shell);
            var accountChoice = Choice(accountBar, "PersonalAccount", 260);
            accountChoice.DisplayMemberPath = nameof(HistoryAccount.Label);
            var tabs = new TabControl { HorizontalContentAlignment = HorizontalAlignment.Stretch };
            shell.Children.Add(tabs);
            var body = new DockPanel { Margin = new Thickness(12) };
            var matchesTab = new TabItem { Header = T("HistoryMatches"), Content = body,
                HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
            tabs.Items.Add(matchesTab);
            var encounterEntries = new List<MatchEntry>();
            var encountersTab = CreateEncounterHistory(win, tabs, accountChoice, () => encounterEntries);
            tabs.Items.Add(encountersTab);
            var (recentTab, overallTab, setPersonalMatches) = CreatePersonalHistory(win, tabs, accountChoice, accountBar);
            tabs.Items.Add(recentTab);
            tabs.Items.Add(overallTab);
            tabs.SelectionChanged += (_, args) =>
            {
                if (args.Source != tabs || accountBar.Children[0] is not Label label) return;
                string text = tabs.SelectedItem == recentTab || tabs.SelectedItem == overallTab
                    ? R("PersonalAccount") : T("PersonalAccount");
                label.Content = text;
                System.Windows.Automation.AutomationProperties.SetName(accountChoice, text);
            };
            tabs.SelectedItem = page switch
            {
                HistoryPage.Tracker => encountersTab,
                HistoryPage.Recent => recentTab,
                _ => matchesTab
            };
            var toolbar = Toolbar(body);
            toolbar.Margin = new Thickness(0, 0, 0, 8);
            toolbar.Children.Add(new Label { Content = T("SearchMatches"), VerticalAlignment = VerticalAlignment.Center });
            var search = new TextBox { Width = 220, VerticalAlignment = VerticalAlignment.Center };
            System.Windows.Automation.AutomationProperties.SetName(search, T("SearchMatches"));
            toolbar.Children.Add(search);
            var export=new Button {Content=T("Export"), IsEnabled=false};
            var open = new Button { Content = T("OpenHistoryMatch"), IsEnabled = false, Margin = new Thickness(0, 0, 8, 0) };
            var battleReport = new Button { Content = T("BattleReport"), IsEnabled = false, Margin = new Thickness(0, 0, 8, 0) };
            var clear = new Button { Content="×", Width=30, Padding=new Thickness(0), ToolTip=T("ClearSearch"), Margin=new Thickness(4,0,10,0) };
            System.Windows.Automation.AutomationProperties.SetName(clear,T("ClearSearch"));
            toolbar.Children.Add(clear);
            toolbar.Children.Add(battleReport);
            toolbar.Children.Add(open);
            toolbar.Children.Add(export);
            var filters = Toolbar(body);
            filters.Margin = new Thickness(0, 0, 0, 8);
            ComboBox HistoryChoice(string label, params (string? Value, string Caption)[] options)
            {
                var choice = Choice(filters, label, 185);
                choice.ItemsSource = options.Select(option => new ComboBoxItem
                    { Content = T(option.Caption), Tag = option.Value }).ToArray();
                choice.SelectedIndex = 0;
                return choice;
            }
            var modeChoice = HistoryChoice("HistoryModeFilter", (null, "HistoryFilterAll"), ("pvp", "HistoryModeRandom"),
                ("other", "HistoryModeOther"), ("unknown", "HistoryUnknown"));
            var outcomeChoice = HistoryChoice("HistoryOutcomeFilter", (null, "HistoryFilterAll"), ("win", "HistoryWin"),
                ("loss", "HistoryLoss"), ("draw", "HistoryDraw"), ("unknown", "HistoryUnconfirmed"));
            var exportList = new Button { Content = T("HistoryExportList"), IsEnabled = false, VerticalAlignment = VerticalAlignment.Center };
            filters.Children.Add(exportList);
            var panes = new Grid();
            panes.ColumnDefinitions.Add(new ColumnDefinition { Width=new GridLength(.26, GridUnitType.Star), MinWidth=190 });
            panes.ColumnDefinitions.Add(new ColumnDefinition { Width=new GridLength(6) });
            panes.ColumnDefinitions.Add(new ColumnDefinition { Width=new GridLength(.74, GridUnitType.Star), MinWidth=310 });
            body.Children.Add(panes);
            var sidebar = new DockPanel();
            panes.Children.Add(sidebar);
            var divider = new GridSplitter { ResizeDirection=GridResizeDirection.Columns,
                ResizeBehavior=GridResizeBehavior.PreviousAndNext, HorizontalAlignment=HorizontalAlignment.Stretch,
                VerticalAlignment=VerticalAlignment.Stretch, Style=(Style)FindResource("Divider"), ToolTip=T("SidebarResize") };
            Grid.SetColumn(divider,1);
            panes.Children.Add(divider);
            var count = new TextBlock { Margin=new Thickness(6,0,4,6), FontSize=12, TextWrapping=TextWrapping.Wrap };
            count.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            DockPanel.SetDock(count,Dock.Top);sidebar.Children.Add(count);
            var reportStatus = new TextBlock { Margin = new Thickness(6, 0, 4, 6), FontSize = 12,
                TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
            reportStatus.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            DockPanel.SetDock(reportStatus, Dock.Top);
            sidebar.Children.Add(reportStatus);
            var list = new ListBox { BorderThickness = new Thickness(0), Padding = new Thickness(2,0,3,0), Foreground = Foreground };
            list.SetResourceReference(Control.BackgroundProperty, "Canvas");
            list.ItemTemplateSelector = new HistoryEntryTemplates((DataTemplate)FindResource("HistoryEntry"),
                (DataTemplate)FindResource("HistoryDayEntry"));
            list.ItemContainerStyle = (Style)FindResource("HistoryEntryContainer");
            VirtualizingPanel.SetVirtualizationMode(list, VirtualizationMode.Recycling);
            ScrollViewer.SetCanContentScroll(list, true);
            ScrollViewer.SetHorizontalScrollBarVisibility(list,ScrollBarVisibility.Disabled);
            sidebar.Children.Add(list);
            System.Windows.Automation.AutomationProperties.SetName(search,T("SearchMatches"));
            clear.Click += (_,_) => { search.Clear(); search.Focus(); };
            win.ContentRendered += (_,_) => search.Focus();
            win.PreviewKeyDown += (_,args) =>
            {
                if(args.Key==System.Windows.Input.Key.F && System.Windows.Input.Keyboard.Modifiers==System.Windows.Input.ModifierKeys.Control)
                { tabs.SelectedIndex=0;search.Focus();search.SelectAll();args.Handled=true; }
                if(args.Key==System.Windows.Input.Key.Escape)
                { if(tabs.SelectedIndex==0 && search.Text.Length>0) search.Clear();else win.Close();args.Handled=true; }
            };
            var detail = new DockPanel { Margin = new Thickness(10, 0, 0, 0) };
            Grid.SetColumn(detail, 2);
            panes.Children.Add(detail);
            var matchTitle = new TextBlock { FontSize = 18, FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(6, 3, 0, 7) };
            DockPanel.SetDock(matchTitle, Dock.Top);
            detail.Children.Add(matchTitle);
            var resultNotice = new DockPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(5, 0, 0, 8) };
            DockPanel.SetDock(resultNotice, Dock.Top);
            detail.Children.Add(resultNotice);
            var restoreReplay = new Button { Content = T("HistoryRestoreReplay"), Margin = new Thickness(10, 0, 0, 0) };
            DockPanel.SetDock(restoreReplay, Dock.Right);
            resultNotice.Children.Add(restoreReplay);
            var resultDescription = new TextBlock { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
            resultDescription.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            resultNotice.Children.Add(resultDescription);
            var replayNotice = new DockPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(5, 0, 0, 8) };
            DockPanel.SetDock(replayNotice, Dock.Top);
            detail.Children.Add(replayNotice);
            var lookup = new Button { Content = T("QueryReplayStats"), Margin = new Thickness(10, 0, 0, 0) };
            DockPanel.SetDock(lookup, Dock.Right);
            replayNotice.Children.Add(lookup);
            var replayDescription = new TextBlock { TextWrapping = TextWrapping.Wrap,
                Foreground = (Brush)FindResource("Muted"), VerticalAlignment = VerticalAlignment.Center };
            replayNotice.Children.Add(replayDescription);
            var stack = new Grid();
            detail.Children.Add(stack);
            var grids=new List<DataGrid>();
            foreach(var key in new[]{"LabelAllies","LabelEnemies"}){
                stack.RowDefinitions.Add(new RowDefinition());var panel=new DockPanel();Grid.SetRow(panel,grids.Count);stack.Children.Add(panel);
                var title=new Label{Content=T(key),FontSize=16,FontWeight=FontWeights.SemiBold};DockPanel.SetDock(title,Dock.Top);panel.Children.Add(title);
                var grid = CreateHistoryGrid();
                panel.Children.Add(grid);
                grids.Add(grid);
            }
            var entries=new List<MatchEntry>();
            string[][][]? current = null;
            bool filtering = false;
            Dictionary<string[], HistoryPlayer> PreviewRows() =>
                grids.SelectMany(grid => grid.Items.OfType<HistoryPlayer>()).ToDictionary(player => player.Cells);
            var loadingReplays = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var restoredReports = new Dictionary<HistoryStore.ReportKey, ReplayPostBattle.Result>();
            CancellationTokenSource? historyDetailsRequest = null;

            async Task LoadHistoryPlayerDetails(HistoryPlayer[] players)
            {
                historyDetailsRequest?.Cancel();
                using var request = CancellationTokenSource.CreateLinkedTokenSource(reportToken);
                historyDetailsRequest = request;
                try
                {
                    // Rapid selection changes should not start requests for discarded teams.
                    await Task.Delay(180, request.Token);
                    Task stars = Task.CompletedTask;
                    // Filter-only previews do not open the battle on the main window.
                    if (Properties.Settings.Default.ShowClanBattleStar && players.Any(p => p.StarSource == null))
                    {
                        foreach (var row in players)
                            row.StarSource ??= new Player(row.PlayerName, row.AccountServer, "1", row.Cells[11]) {
                                ID = row.AccountId, ClanTag = row.ClanTag, ClanID = row.Cells.ElementAtOrDefault(19) ?? "-1"
                            };
                        stars = ClanBattles.Load(players.Select(p => p.StarSource!), request.Token, replayLookupClient);
                    }
                    var expected = await PersonalRating.Expected().WaitAsync(request.Token);
                    await Task.WhenAll(players.Select(async player =>
                    {
                        var battles = HistoryPlayer.ReadMetric(player.Cells[2], false);
                        var rating = await replayLookupClient.QueryCareerRating(player.AccountServer, player.PlayerName,
                            player.AccountId, battles >= 0 ? (long)battles : null, expected, request.Token);
                        if (!request.IsCancellationRequested) player.CareerRating = rating;
                    }));
                    await stars;
                }
                catch (OperationCanceledException) when (request.IsCancellationRequested) { }
                finally { if (ReferenceEquals(historyDetailsRequest, request)) historyDetailsRequest = null; }
            }

            void RenderMatch(MatchEntry entry)
            {
                LoadSelectedSnapshot(entry);
                var snapshot = FindReplaySnapshot(entry);
                current = GetArchivedRows(entry);
                Server historyServer = ResolveProfileArchiveServer(entry);
                for (int i = 0; i < grids.Count; i++)
                {
                    var players = RosterOrdering.GroupShips(current[i], row => RosterOrdering.ShipKey(
                        row.ElementAtOrDefault(11), row.ElementAtOrDefault(1)))
                        .Select(row => new HistoryPlayer(row, entry.ReplayOnly && snapshot != null, historyServer)).ToArray();
                    grids[i].ItemsSource = players;
                    grids[i].SelectedIndex = -1;
                    _ = System.Threading.Tasks.Task.WhenAll(players.Select(player => player.LoadClanColor(historyServer)));
                }
                _ = LoadHistoryPlayerDetails(grids.SelectMany(grid => grid.Items.OfType<HistoryPlayer>()).ToArray());

                matchTitle.Text = entry.Label;
                export.IsEnabled = open.IsEnabled = true;
                battleReport.IsEnabled = true;
                resultNotice.Visibility = HistoryResults.IsKnown(entry.Outcome) ? Visibility.Collapsed : Visibility.Visible;
                resultDescription.Text = (entry.InferredWin.HasValue ? T("HistoryInferenceHelp") + " " : "") +
                    T(entry.LookupPath == null ? "HistoryResultNeedsReplay" : "HistoryResultNotRecorded");
                replayNotice.Visibility = entry.LookupPath != null ? Visibility.Visible : Visibility.Collapsed;
                lookup.Visibility = Visibility.Visible;
                lookup.IsEnabled = entry.LookupPath is string path && !loadingReplays.Contains(path);
                replayDescription.Text = snapshot != null
                    ? $"{T(SnapshotComplete(entry) ? "CurrentReplayStats" : "ReplayStatsPartial")} · {snapshot.QueriedAt.LocalDateTime.ToString(HistoryResults.TimestampFormat, CultureInfo.InvariantCulture)}"
                    : T(entry.LookupPath is string queuedPath && (loadingReplays.Contains(queuedPath) || pendingReplayLookups.ContainsKey(queuedPath)) ? "QueryingReplayStats" : "ReplayStatsExplanation");
            }

            list.SelectionChanged += (_, _) =>
            {
                historyDetailsRequest?.Cancel();
                current = null;
                export.IsEnabled = open.IsEnabled = false;
                battleReport.IsEnabled = false;
                matchTitle.Text = "";
                replayNotice.Visibility = Visibility.Collapsed;
                resultNotice.Visibility = Visibility.Collapsed;
                foreach (var grid in grids) grid.ItemsSource = null;
                if (list.SelectedItem is not MatchEntry entry) return;
                try
                {
                    RenderMatch(entry);
                    if (!filtering && current != null) ShowArchivedBattle(entry, current, PreviewRows());
                }
                catch (Exception ex) { MessageBox.Show(win, ex.Message, T("History")); }
            };
            battleReport.Click += (_, _) =>
            {
                if (list.SelectedItem is MatchEntry selected) ShowBattleReport(win, selected);
            };

            lookup.Click += async (_, _) =>
            {
                if (list.SelectedItem is not MatchEntry { LookupPath: string path } entry || !loadingReplays.Add(path)) return;
                lookup.IsEnabled = false;
                replayDescription.Text = T("QueryingReplayStats");
                bool success = false;
                try
                {
                    await LoadAndSaveReplayStats(entry, force: true);
                    success = true;
                }
                catch (Exception ex)
                {
                    LogUtils.WriteError("Replay statistics", ex);
                }
                finally
                {
                    loadingReplays.Remove(path);
                }

                if (!win.IsLoaded || list.SelectedItem is not MatchEntry selected || selected.File != entry.File) return;
                if (success)
                {
                    RenderMatch(selected);
                    if (current != null) ShowArchivedBattle(selected, current, PreviewRows(), refreshStars: true);
                }
                else
                {
                    replayDescription.Text = T("ReplayStatsFailed");
                    lookup.IsEnabled = true;
                }
            };
            void OpenInMain()
            {
                if (list.SelectedItem is not MatchEntry entry || current == null) return;
                ShowArchivedBattle(entry, current, PreviewRows());
                win.Close();
            }

            open.Click += (_, _) => OpenInMain();
            list.MouseDoubleClick += (_, args) =>
            {
                if (args.OriginalSource is DependencyObject origin &&
                    ItemsControl.ContainerFromElement(list, origin) is ListBoxItem { Content: MatchEntry }) OpenInMain();
            };
            export.Click += (_, _) =>
            {
                if (current == null || list.SelectedItem is not MatchEntry entry) return;
                var snapshot = FindReplaySnapshot(entry);
                ExportRows(current, win, snapshot?.QueriedAt, entry.ReplayOnly && ReferenceEquals(current, snapshot?.Rows));
            };
            var days = new Dictionary<string, HistoryDay>();
            var filteredExpansion = new Dictionary<string, bool>();
            var searchIndex = new Dictionary<(string File, long Id), string[]>();
            List<MatchEntry> accountEntries = [];
            List<MatchEntry> visible = [];
            exportList.Click += (_, _) => ExportHistory(visible, win);
            string[] SearchFields(MatchEntry entry)
            {
                var key = (entry.File, entry.Id);
                if (!searchIndex.TryGetValue(key, out var fields))
                {
                    string shipId = WoWsNumbers.AccountId(entry.ShipId) ??
                        ShipInfoUtils.FindArchivedShipId(entry.RecordedShip) ?? entry.ShipId;
                    fields = [
                        entry.DisplayStamp, entry.Stamp, entry.Map, entry.Map.Replace('_', ' '), entry.RecordedShip,
                        ShipInfoUtils.LocalizeArchivedName(entry.RecordedShip, entry.ShipId),
                        ShipInfoUtils.DisplayName(shipId, Models.Language.EN_US, false, entry.RecordedShip),
                        ShipInfoUtils.DisplayName(shipId, Models.Language.EN_US, true, entry.RecordedShip),
                        entry.Day?.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture) ?? ""
                    ];
                    searchIndex.Add(key, fields);
                }
                return fields;
            }
            void Filter(HistoryDay? toggle = null)
            {
                var selected = list.SelectedItem as MatchEntry;
                var terms = search.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                string? mode = (modeChoice.SelectedItem as ComboBoxItem)?.Tag as string;
                string? outcome = (outcomeChoice.SelectedItem as ComboBoxItem)?.Tag as string;
                bool isFiltered = terms.Length > 0 || mode != null || outcome != null;
                if (isFiltered && toggle != null) filteredExpansion[toggle.Date] = toggle.IsExpanded;
                visible = accountEntries.Where(entry => HistoryResults.MatchesFilters(entry.MatchGroup, entry.Outcome, mode, outcome) &&
                    (terms.Length == 0 || HistoryResults.MatchesSearch(SearchFields(entry), terms))).ToList();
                var items = new List<object>();
                foreach (var group in visible.GroupBy(entry => DailyKey(entry.Day)))
                {
                    var summary = days[group.Key];
                    var header = !isFiltered ? summary :
                        new HistoryDay(summary.Date, summary.Results, filteredExpansion.GetValueOrDefault(summary.Date, true));
                    items.Add(header);
                    if (header.IsExpanded) items.AddRange(group);
                }
                filtering = true;
                try
                {
                    list.ItemsSource = items;
                    var matches = items.OfType<MatchEntry>();
                    list.SelectedItem = selected == null ? matches.FirstOrDefault() :
                        matches.FirstOrDefault(entry => entry.File == selected.File && entry.Id == selected.Id) ?? matches.FirstOrDefault();
                    if (toggle != null && items.OfType<HistoryDay>().FirstOrDefault(day => day.Date == toggle.Date) is { } updated)
                    {
                        list.ScrollIntoView(updated);
                        list.UpdateLayout();
                        if (list.ItemContainerGenerator.ContainerFromItem(updated) is ListBoxItem item)
                            item.MoveFocus(new System.Windows.Input.TraversalRequest(System.Windows.Input.FocusNavigationDirection.First));
                    }
                }
                finally { filtering = false; }
                count.Text = visible.Count == 0 ? T(isFiltered ? "NoSearchResults" : "NoMatches") :
                    $"{string.Format(T(isFiltered ? "HistoryFilteredCount" : "MatchCount"), visible.Count, accountEntries.Count)}  ·  " +
                    T(isFiltered ? "HistoryDailyAllRandom" : "HistoryRandomRate");
                clear.IsEnabled = search.Text.Length > 0;
                exportList.IsEnabled = visible.Count > 0;
            }
            // Day headers can outlive their containers. Keep the window callback on the list.
            list.AddHandler(Button.ClickEvent, new RoutedEventHandler((_, args) =>
            {
                if (args.OriginalSource is not Button { DataContext: HistoryDay day }) return;
                args.Handled = true;
                day.IsExpanded = !day.IsExpanded;
                Filter(day);
            }));
            string DailyKey(DateOnly? day) => day?.ToString(HistoryResults.DateFormat, CultureInfo.InvariantCulture) ?? T("HistoryUnknownDate");
            bool accountPending = false;
            void SelectHistoryAccount(bool keepExpanded = false)
            {
                // Selecting a hidden match also starts network queries for both teams.
                if (tabs.SelectedItem != matchesTab)
                {
                    accountPending = true;
                    return;
                }
                accountPending = false;
                var selected = accountChoice.SelectedItem as HistoryAccount;
                accountEntries = selected == null ? [] : entries.Where(selected.Matches).ToList();
                var expanded = keepExpanded ? days.ToDictionary(day => day.Key, day => day.Value.IsExpanded) : null;
                days.Clear();
                foreach (var day in accountEntries.GroupBy(entry => DailyKey(entry.Day)))
                    days.Add(day.Key, new HistoryDay(day.Key, HistoryResults.Count(day.Where(entry => entry.IsRandom).Select(entry => entry.Outcome)),
                        expanded?.GetValueOrDefault(day.Key) ?? (days.Count == 0)));
                Filter();
            }
            tabs.SelectionChanged += (_, e) =>
            {
                if (e.Source == tabs && tabs.SelectedItem == matchesTab && accountPending)
                    SelectHistoryAccount();
            };
            accountChoice.SelectionChanged += (_, _) => { filteredExpansion.Clear(); SelectHistoryAccount(); };
            void ResetFilters() { filteredExpansion.Clear(); Filter(); }
            search.TextChanged += (_, _) => ResetFilters();
            modeChoice.SelectionChanged += (_, _) => ResetFilters();
            outcomeChoice.SelectionChanged += (_, _) => ResetFilters();
            void RefreshReportViews()
            {
                setPersonalMatches(entries);
                SelectHistoryAccount(keepExpanded: true);
                if (activeArchive is MatchEntry active && DataContext is Battlefield shown &&
                    entries.FirstOrDefault(entry => entry.File == active.File && entry.Id == active.Id) is { } refreshed &&
                    refreshed.Outcome != active.Outcome)
                {
                    activeArchive = refreshed;
                    UpdateHistoryBanner(refreshed, shown);
                }
            }
            restoreReplay.Click += async (_, _) =>
            {
                if (list.SelectedItem is not MatchEntry entry) return;
                var chooser = new Microsoft.Win32.OpenFileDialog { Filter = "World of Warships (*.wowsreplay)|*.wowsreplay" };
                if (chooser.ShowDialog(win) != true) return;
                restoreReplay.IsEnabled = false;
                string gamePath = Properties.Settings.Default.GamePath;
                try
                {
                    var recovered = await Task.Run(() => ReadBackupReport(entry, chooser.FileName, gamePath, reportToken), reportToken);
                    if (reportToken.IsCancellationRequested) return;
                    if (recovered.Report is not { } saved)
                    {
                        MessageBox.Show(win, T(recovered.Match ? "HistoryResultNotRecorded" : "HistoryRestoreWrongMatch"), T("History"));
                        return;
                    }
                    restoredReports[saved.Key] = saved.Report;
                    entries = entries.Select(item => ReportKey(item) == saved.Key ? ApplyBattleReport(item, saved.Report) : item).ToList();
                    RefreshReportViews();
                }
                catch (OperationCanceledException) when (reportToken.IsCancellationRequested) { }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException)
                {
                    LogUtils.WriteError("Restore battle results from a backup replay", ex);
                    if (!reportToken.IsCancellationRequested) MessageBox.Show(win, T("HistoryRestoreFailed"), T("History"));
                }
                finally { if (!reportToken.IsCancellationRequested) restoreReplay.IsEnabled = true; }
            };
            Filter();
            win.Loaded += async (_, _) =>
            {
                try
                {
                    string gamePath = Properties.Settings.Default.GamePath;

                    var refreshCatalog = TestShips.RefreshAsync(gamePath);
                    var resolved = await Task.Run(() => ResolveHistoryOutcomes(
                        AddMissingReplays(ReadMatchCatalog(), gamePath, ReadSnapshotIndex().Keys.ToArray(), LocalDb), gamePath, LocalDb));
                    await refreshCatalog;
                    if (!win.IsLoaded) return;
                    var realms = HistoryRealms(resolved);
                    encounterEntries = resolved.Select(entry => ApplyHistoryRealm(entry, realms)).ToList();
                    entries = encounterEntries
                        .GroupBy(entry =>
                        {
                            var timestamp = HistoryResults.Timestamp(entry.Stamp);
                            // Without a timestamp, keep each source row distinct.
                            return (Timestamp: timestamp, Owner: entry.PlayerName.ToUpperInvariant(), entry.Region,
                                Unidentified: timestamp == null || entry.PlayerName.Length == 0 ? (entry.File, entry.Id) : ("", 0L));
                        })
                        .Select(group =>
                        {
                            var first = group.OrderBy(entry => entry.ReplayOnly).ThenBy(entry => entry.Imported).First();
                            var known = group.FirstOrDefault(entry => HistoryResults.IsKnown(entry.Outcome));
                            return first with
                            {
                                InferredWin = group.Select(entry => entry.InferredWin).FirstOrDefault(value => value.HasValue),
                                Outcome = HistoryResults.IsKnown(first.Outcome) ? first.Outcome : known?.Outcome ?? first.Outcome,
                                Region = group.Select(entry => entry.Region).FirstOrDefault(region => region.Length > 0) ?? first.Region,
                                Damage = first.Damage ?? group.Select(entry => entry.Damage).FirstOrDefault(value => value.HasValue),
                                Frags = first.Frags ?? group.Select(entry => entry.Frags).FirstOrDefault(value => value.HasValue),
                                Planes = first.Planes ?? group.Select(entry => entry.Planes).FirstOrDefault(value => value.HasValue),
                                Experience = first.Experience ?? group.Select(entry => entry.Experience).FirstOrDefault(value => value.HasValue),
                                Division = first.Division ?? group.Select(entry => entry.Division).FirstOrDefault(value => value.HasValue),
                                MatchGroup = group.Select(entry => entry.MatchGroup).FirstOrDefault(mode => mode.Length > 0) ?? ""
                            };
                        })
                        .OrderByDescending(entry => entry.Day).ThenByDescending(entry => HistoryResults.Timestamp(entry.Stamp))
                        .ThenByDescending(entry => entry.Stamp, StringComparer.Ordinal).ToList();
                    var pending = await Task.Run(() =>
                    {
                        // Only skip a confirmed empty result from this parser and exact replay revision.
                        var empty = HistoryStore.ReadEmptyReplays(LocalDb);
                        return ApplySavedBattleReports(entries).Where(i =>
                        {
                            var entry = entries[i];
                            return !empty.Contains(new HistoryStore.EmptyReplay(entry.LookupPath!, entry.ReplayRevision!,
                                entry.PlayerName, ShipId(entry)!));
                        }).ToArray();
                    }, reportToken);
                    if (!win.IsLoaded || reportToken.IsCancellationRequested) return;
                    setPersonalMatches(entries);
                    var names = entries.Where(entry => WoWsNumbers.IsPlayer(entry.PlayerName))
                        .DistinctBy(entry => (entry.PlayerName.ToUpperInvariant(), entry.Region)).Select(entry =>
                        {
                            var server = WoWsNumbers.ReadServer(entry.Region);
                            var label = realms[entry.PlayerName].Length <= 1 ? entry.PlayerName :
                                $"{entry.PlayerName} · {(server == Server.AUTO ? T("HistoryUnknown") : server.ToString())}";
                            return new HistoryAccount(entry.PlayerName, server, label);
                        }).ToList();
                    if (entries.Any(entry => !WoWsNumbers.IsPlayer(entry.PlayerName)))
                        names.Add(new HistoryAccount(null, Server.AUTO, T("HistoryUnknownAccount")));
                    accountChoice.ItemsSource = names;
                    var activePlayer = (DataContext as Battlefield)?.Allies.FirstOrDefault(player => player.Relation == "0");
                    var activeAccount = page == HistoryPage.Tracker && activePlayer != null
                        ? names.FirstOrDefault(account => string.Equals(account.Name, activePlayer.Name, StringComparison.OrdinalIgnoreCase) &&
                            (account.Region == activePlayer.Server || account.Region == Server.AUTO)) : null;
                    if (activeAccount != null) accountChoice.SelectedItem = activeAccount;
                    else accountChoice.SelectedIndex = names.Count > 0 ? 0 : -1;
                    if (pending.Length == 0) return;
                    reportStatus.Text = string.Format(T("HistoryReadingReports"), 0, pending.Length);
                    reportStatus.Visibility = Visibility.Visible;
                    int finished = 0;
                    foreach (var batch in pending.Chunk(64))
                    {
                        var source = entries;
                        var completed = await Task.Run(() => CompleteBattleReports(source, batch, reportToken), reportToken);
                        if (!win.IsLoaded || reportToken.IsCancellationRequested) return;
                        finished += batch.Length;
                        reportStatus.Text = string.Format(T("HistoryReadingReports"), finished, pending.Length);
                        // Missing result packets are common. Do not rebuild an unchanged roster.
                        if (batch.All(i => ReferenceEquals(source[i], completed[i]))) continue;
                        entries = restoredReports.Count == 0 ? completed : completed.Select(entry =>
                            restoredReports.TryGetValue(ReportKey(entry), out var report) ? ApplyBattleReport(entry, report) : entry).ToList();
                        RefreshReportViews();
                    }
                }
                catch (OperationCanceledException) when (reportToken.IsCancellationRequested) { }
                catch (Exception ex) when (ex is IOException or SqliteException or UnauthorizedAccessException or JsonException)
                {
                    LogUtils.WriteError("Replay results", ex);
                }
                finally { reportStatus.Visibility = Visibility.Collapsed; }
            };
            void UpdateSelectedReplay(string file)
            {
                if (list.SelectedItem is MatchEntry selected && selected.LookupPath == file)
                    RenderMatch(selected);
            }
            ReplayStatsReady += UpdateSelectedReplay;
            try { win.ShowDialog(); }
            finally { ReplayStatsReady -= UpdateSelectedReplay; }
        }

        private void Layout_Click(object sender,RoutedEventArgs e)
        {
            bool vertical=TeamsView.RowDefinitions.Count==0;
            TeamsView.ColumnDefinitions.Clear();TeamsView.RowDefinitions.Clear();
            foreach(var length in new[]{new GridLength(1,GridUnitType.Star),new GridLength(6),new GridLength(1,GridUnitType.Star)})
                if(vertical)TeamsView.RowDefinitions.Add(new RowDefinition{Height=length,MinHeight=length.IsStar?96:0});else TeamsView.ColumnDefinitions.Add(new ColumnDefinition{Width=length,MinWidth=length.IsStar?120:0});
            Grid.SetRow(TeamGrip,vertical?1:0); Grid.SetColumn(TeamGrip,vertical?0:1);
            Grid.SetRow(EnemyPanel,vertical?2:0);Grid.SetColumn(EnemyPanel,vertical?0:2);
            SetPage(true);
        }
    }
}
