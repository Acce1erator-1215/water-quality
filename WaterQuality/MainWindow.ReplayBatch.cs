using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using WaterQuality.Models;
using WaterQuality.Utils;
using Newtonsoft.Json;

namespace WaterQuality
{
    partial class MainWindow
    {
        private readonly ReplayStatsClient replayLookupClient = new();
        private readonly Dictionary<string, Task<bool>> pendingReplayLookups = new(StringComparer.OrdinalIgnoreCase);
        private event Action<string>? ReplayStatsReady;
        private bool replayBatchRunning;
        private Task? replaySnapshotsLoading;
        private static readonly object SnapshotWriteLock = new();

        private void StartAutomaticReplayLookup()
        {
            // Let the live roster and first render finish before starting archive work.
            var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(8) };
            var stop = new CancellationTokenSource();
            timer.Tick += async (_, _) =>
            {
                timer.Interval = TimeSpan.FromMinutes(1);
                await RunReplayBatch(stop.Token);
            };
            Closed += (_, _) => { timer.Stop(); stop.Cancel(); };
            timer.Start();
        }

        private readonly record struct SnapshotInfo(DateTimeOffset QueriedAt, bool Complete, string? Revision)
        {
            public bool NeedsRefresh(string revision) => Revision != revision ||
                !Complete && DateTimeOffset.Now - QueriedAt > TimeSpan.FromMinutes(5);
        }

        private static Dictionary<string, SnapshotInfo> ReadSnapshotIndex()
        {
            var index = new Dictionary<string, SnapshotInfo>(StringComparer.OrdinalIgnoreCase);
            if (!File.Exists(LocalDb)) return index;
            using var db = OpenDb(LocalDb, false);
            lock (SnapshotWriteLock)
                EnsureReplaySnapshotTable(db);
            using var cmd = db.CreateCommand();
            cmd.CommandText = @"SELECT s.replay_path,s.queried_at,COALESCE(m.complete,0),m.revision
                FROM replay_supplements s LEFT JOIN replay_cache_metadata m
                ON s.replay_path=m.replay_path AND s.queried_at=m.queried_at";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
                if (DateTimeOffset.TryParseExact(reader.GetString(1), "O", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var when))
                    index[reader.GetString(0)] = new(when, reader.GetBoolean(2), reader.IsDBNull(3) ? null : reader.GetString(3));
            return index;
        }

        private static Dictionary<string, ReplayStatsSnapshot> ReadReplaySnapshots()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LocalDb)!);
            using var db = OpenDb(LocalDb, false);
            lock (SnapshotWriteLock)
                EnsureReplaySnapshotTable(db);
            using var cmd = db.CreateCommand();
            cmd.CommandText = @"SELECT s.replay_path,s.queried_at,s.data,COALESCE(m.complete,0),m.revision
                FROM replay_supplements s LEFT JOIN replay_cache_metadata m
                ON s.replay_path=m.replay_path AND s.queried_at=m.queried_at";
            using var reader = cmd.ExecuteReader();
            var language = LanguageExt.GetLanguageByName(Properties.Settings.Default.ShipNameLanguage);
            if (language == Models.Language.AUTO) language = LanguageExt.GetLanguageByName(Properties.Settings.Default.Language);
            language = LanguageExt.Resolve(language);
            var snapshots = new Dictionary<string, ReplayStatsSnapshot>(StringComparer.OrdinalIgnoreCase);
            while (reader.Read())
            {
                try
                {
                    if (!DateTimeOffset.TryParseExact(reader.GetString(1), "O", CultureInfo.InvariantCulture,
                        DateTimeStyles.None, out var when)) continue;
                    var rows = HistoryStore.Decode(reader.GetString(2));
                    ArchivedShips.Restore(rows, language);
                    snapshots[reader.GetString(0)] = new ReplayStatsSnapshot(rows, when, reader.GetBoolean(3),
                        reader.IsDBNull(4) ? null : reader.GetString(4));
                }
                catch (Exception ex) when (ex is JsonException or InvalidDataException)
                { LogUtils.WriteError("Skipped unreadable replay snapshot", ex); }
            }
            return snapshots;
        }

        private static void EnsureReplaySnapshotTable(Microsoft.Data.Sqlite.SqliteConnection db)
        {
            using var cmd = db.CreateCommand();
            cmd.CommandText = @"CREATE TABLE IF NOT EXISTS replay_supplements (
                replay_path TEXT PRIMARY KEY, queried_at TEXT NOT NULL, data TEXT NOT NULL);
                CREATE TABLE IF NOT EXISTS replay_cache_metadata (
                replay_path TEXT PRIMARY KEY, queried_at TEXT NOT NULL, complete INTEGER NOT NULL, revision TEXT NOT NULL)";
            cmd.ExecuteNonQuery();
        }

        private static void WriteReplaySnapshot(string file, ReplayStatsSnapshot snapshot)
        {
            using var db = OpenDb(LocalDb, false);
            EnsureReplaySnapshotTable(db);
            using var cmd = db.CreateCommand();
            using var transaction = db.BeginTransaction();
            cmd.Transaction = transaction;
            cmd.CommandText = @"INSERT INTO replay_supplements(replay_path, queried_at, data) VALUES($file,$time,$data)
                ON CONFLICT(replay_path) DO UPDATE SET queried_at=excluded.queried_at, data=excluded.data;
                INSERT INTO replay_cache_metadata VALUES($file,$time,$complete,$revision)
                ON CONFLICT(replay_path) DO UPDATE SET queried_at=excluded.queried_at, complete=excluded.complete, revision=excluded.revision";
            cmd.Parameters.AddWithValue("$file", file);
            cmd.Parameters.AddWithValue("$time", snapshot.QueriedAt.ToString("O", CultureInfo.InvariantCulture));
            cmd.Parameters.AddWithValue("$data", HistoryStore.Encode(snapshot.Rows));
            cmd.Parameters.AddWithValue("$complete", snapshot.IncludesPlayerDetails);
            cmd.Parameters.AddWithValue("$revision", snapshot.Revision ?? "");
            cmd.ExecuteNonQuery();
            transaction.Commit();
        }

        private static string SnapshotRevision(MatchEntry entry, Server primary) =>
            $"{entry.ReplayRevision}:{primary}:{ResolveRosterSecondaryServer(entry.MatchGroup, primary)}";

        private bool SnapshotComplete(MatchEntry entry, Server? fallback = null) =>
            FindReplaySnapshot(entry) is { IncludesPlayerDetails: true } snapshot &&
            snapshot.Revision == SnapshotRevision(entry, ResolveArchiveServer(entry, fallback));

        private async Task<bool> LoadAndSaveReplayStats(MatchEntry entry, bool force = false, Server? fallback = null, CancellationToken token = default)
        {
            string path = entry.LookupPath!;
            if (!force && SnapshotComplete(entry, fallback)) return true;
            if (force) replayLookupClient.ClearCache();
            if (pendingReplayLookups.TryGetValue(path, out var pending))
            {
                return await pending;
            }

            var task = CollectAndSave();
            pendingReplayLookups.Add(path, task);
            try { return await task; }
            finally { pendingReplayLookups.Remove(path); }

            async Task<bool> CollectAndSave()
            {
                var snapshot = await QueryReplayStats(entry, fallback, token);
                token.ThrowIfCancellationRequested();
                if (!snapshot.IncludesPlayerDetails && FindReplaySnapshot(entry) is { IncludesPlayerDetails: true } previous &&
                    previous.Revision == snapshot.Revision)
                    throw new System.Net.Http.HttpRequestException("HttpRequestFailed");

                await Task.Run(() =>
                {
                    lock (SnapshotWriteLock)
                        WriteReplaySnapshot(path, snapshot);
                });
                // If history is open (or loading), a new write must win over its earlier DB read.
                if (replaySnapshotsLoading != null || force) replayStats[path] = snapshot;
                ReplayStatsReady?.Invoke(path);
                if (activeArchive is MatchEntry selected && selected.LookupPath == path)
                    ShowArchivedBattle(selected, GetArchivedRows(selected));
                return snapshot.IncludesPlayerDetails;
            }
        }

        private static List<MatchEntry> ReadMatchCatalog(bool background = false)
        {
            var entries = new List<MatchEntry>();
            foreach (var (path, imported) in new[] { (LocalDb, false), (PotatoDb, true) })
            {
                try { entries.AddRange(Matches(path, imported, background)); }
                catch (Microsoft.Data.Sqlite.SqliteException ex) { LogUtils.WriteError("Read replay catalog", ex); }
            }
            return entries;
        }

        private async Task EnsureReplaySnapshotsLoaded()
        {
            var loading = replaySnapshotsLoading ??= Load();
            try { await loading; }
            catch
            {
                if (ReferenceEquals(replaySnapshotsLoading, loading)) replaySnapshotsLoading = null;
                throw;
            }

            async Task Load()
            {
                foreach (var saved in await Task.Run(ReadReplaySnapshots))
                    replayStats.TryAdd(saved.Key, saved.Value);
            }
        }

        private async Task RunReplayBatch(CancellationToken token)
        {
            if (replayBatchRunning) return;
            string gamePath = Properties.Settings.Default.GamePath;
            if (string.IsNullOrWhiteSpace(gamePath) || !Directory.Exists(Path.Combine(gamePath, "replays"))) return;

            replayBatchRunning = true;
            try
            {
                var (index, entries, fallback) = await Task.Run(() =>
                {
                    var saved = ReadSnapshotIndex();
                    var catalog = AddMissingReplays(ReadMatchCatalog(background: true), gamePath, saved.Keys.ToArray(), LocalDb);
                    return (saved, catalog, ResolveConfiguredArchiveServer());
                }, token);
                token.ThrowIfCancellationRequested();
                var replays = entries.Where(entry => entry.LookupPath != null)
                    .OrderByDescending(entry => entry.Stamp)
                    .ThenByDescending(entry => !string.IsNullOrWhiteSpace(entry.Region))
                    .DistinctBy(entry => entry.LookupPath, StringComparer.OrdinalIgnoreCase).ToArray();
                if (replays.Length == 0) return;

                int completed = 0;
                var pending = new List<MatchEntry>();
                foreach (var entry in replays)
                {
                    var info = index.GetValueOrDefault(entry.LookupPath!);
                    if (FindReplaySnapshot(entry) is { } current)
                        info = new(current.QueriedAt, current.IncludesPlayerDetails, current.Revision);
                    else if (replaySnapshotsLoading?.IsCompletedSuccessfully == true)
                        info = default; // Full history rejected this snapshot as unreadable.
                    if (info.NeedsRefresh(SnapshotRevision(entry, ResolveArchiveServer(entry, fallback))))
                        pending.Add(entry);
                    else if (info.Complete) completed++;
                }

                ReplayBatchFooter.Visibility = System.Windows.Visibility.Visible;
                ReplayBatchProgress.Maximum = replays.Length;
                void Progress()
                {
                    ReplayBatchProgress.Value = completed;
                    ReplayBatchStatus.Text = string.Format(T("AutoReplayProgress"), completed, replays.Length);
                }
                Progress();
                await Task.WhenAll(Task.Run(() => SaveBackgroundReports(entries, gamePath, token), token), LookupPending());

                async Task LookupPending()
                {
                    foreach (var entry in pending)
                    {
                        token.ThrowIfCancellationRequested();
                        try
                        {
                            if (await LoadAndSaveReplayStats(entry, fallback: fallback, token: token)) completed++;
                            Progress();
                        }
                        catch (Exception ex) when (!token.IsCancellationRequested)
                        {
                            LogUtils.WriteError("Replay lookup pending", ex);
                        }
                        await Task.Delay(150, token);
                    }
                }
                if (completed < replays.Length)
                    ReplayBatchStatus.Text = string.Format(T("AutoReplayRetry"), completed, replays.Length);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex)
            {
                LogUtils.WriteError("Automatic replay lookup", ex);
                ReplayBatchFooter.Visibility = System.Windows.Visibility.Visible;
                ReplayBatchStatus.Text = T("AutoReplayUnavailable");
            }
            finally { replayBatchRunning = false; }
        }

        private static async Task SaveBackgroundReports(List<MatchEntry> entries, string gamePath, CancellationToken token)
        {
            try
            {
                var realms = HistoryRealms(entries);
                var reports = ResolveHistoryOutcomes(entries, gamePath, LocalDb).Where(entry => entry.LookupPath != null)
                    .Select(entry => ApplyHistoryRealm(entry, realms))
                    .DistinctBy(ReportKey).OrderByDescending(entry => entry.Stamp, StringComparer.Ordinal).ToList();
                var missing = ApplySavedBattleReports(reports);
                var previous = HistoryStore.ReadEmptyReplays(LocalDb);
                var empty = new HashSet<HistoryStore.EmptyReplay>();
                var recovered = new List<HistoryStore.CachedReport>(8);
                foreach (int i in missing)
                {
                    token.ThrowIfCancellationRequested();
                    var entry = reports[i];
                    var key = new HistoryStore.EmptyReplay(entry.LookupPath!, entry.ReplayRevision!, entry.PlayerName, ShipId(entry)!);
                    if (previous.Contains(key))
                    {
                        empty.Add(key);
                        continue;
                    }
                    if (RecoverBattleReport(entry, token) is { } result)
                        recovered.Add(result);
                    else if (ReplayPostBattle.ScannedWithoutResult(key.Path, key.Revision, key.Player, key.Ship))
                        empty.Add(key);
                    if (recovered.Count == 8)
                    {
                        HistoryStore.SaveReports(LocalDb, recovered);
                        recovered.Clear();
                    }
                    await Task.Delay(100, token).ConfigureAwait(false);
                }
                HistoryStore.SaveReports(LocalDb, recovered);
                if (!previous.SetEquals(empty)) HistoryStore.SaveEmptyReplays(LocalDb, empty);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException or JsonException)
            { LogUtils.WriteError("Save reports in replay background scan", ex); }
        }
    }
}
