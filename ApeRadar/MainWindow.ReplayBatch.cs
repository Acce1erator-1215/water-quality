using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Threading;
using ApeRadar.Models;
using ApeRadar.Utils;
using Newtonsoft.Json;

namespace ApeRadar
{
    partial class MainWindow
    {
        private readonly ReplayStatsClient replayLookupClient = new();
        private readonly Dictionary<string, Task> pendingReplayLookups = new(StringComparer.OrdinalIgnoreCase);
        private event Action<string>? ReplayStatsReady;
        private bool replayBatchRunning;
        private Task? replaySnapshotsLoading;
        private static readonly object SnapshotWriteLock = new();

        private void StartAutomaticReplayLookup()
        {
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
            timer.Tick += async (_, _) => await RunReplayBatch();
            Closed += (_, _) => timer.Stop();
            timer.Start();
            _ = RunReplayBatch();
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
            var snapshots = new Dictionary<string, ReplayStatsSnapshot>(StringComparer.OrdinalIgnoreCase);
            while (reader.Read())
            {
                try
                {
                    if (!DateTimeOffset.TryParseExact(reader.GetString(1), "O", CultureInfo.InvariantCulture,
                        DateTimeStyles.None, out var when)) continue;
                    var rows = HistoryStore.Decode(reader.GetString(2));
                    ArchivedShips.Restore(rows, LanguageExt.GetLanguageByName(Properties.Settings.Default.ShipNameLanguage));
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

        private static string SnapshotRevision(MatchEntry entry, Server primary)
        {
            var settings = Properties.Settings.Default;
            return $"{entry.ReplayRevision}:{primary}:{(settings.SecondaryServerEnabled ? settings.SecondaryServer : "")}";
        }

        private bool SnapshotComplete(MatchEntry entry, Server? fallback = null) =>
            FindReplaySnapshot(entry) is { IncludesPlayerDetails: true } snapshot &&
            snapshot.Revision == SnapshotRevision(entry, ResolveArchiveServer(entry, fallback));

        private async Task LoadAndSaveReplayStats(MatchEntry entry, bool force = false)
        {
            string path = entry.LookupPath!;
            if (!force && SnapshotComplete(entry)) return;
            if (force) replayLookupClient.ClearCache();
            if (pendingReplayLookups.TryGetValue(path, out var pending))
            {
                await pending;
                return;
            }

            var task = CollectAndSave();
            pendingReplayLookups.Add(path, task);
            try { await task; }
            finally { pendingReplayLookups.Remove(path); }

            async Task CollectAndSave()
            {
                var snapshot = await QueryReplayStats(entry);
                if (!snapshot.IncludesPlayerDetails && FindReplaySnapshot(entry) is { IncludesPlayerDetails: true } previous &&
                    previous.Revision == snapshot.Revision)
                    throw new System.Net.Http.HttpRequestException("HttpRequestFailed");

                await Task.Run(() =>
                {
                    lock (SnapshotWriteLock)
                        WriteReplaySnapshot(path, snapshot);
                });
                replayStats[path] = snapshot;
                ReplayStatsReady?.Invoke(path);
                if (activeArchive is MatchEntry selected && selected.LookupPath == path)
                    ShowArchivedBattle(selected, GetArchivedRows(selected));
            }
        }

        private static List<MatchEntry> ReadMatchCatalog()
        {
            var entries = new List<MatchEntry>();
            foreach (var (path, imported) in new[] { (LocalDb, false), (PotatoDb, true) })
            {
                try { entries.AddRange(Matches(path, imported)); }
                catch (Microsoft.Data.Sqlite.SqliteException ex) { LogUtils.WriteError("Read replay catalog", ex); }
            }
            return entries;
        }

        private bool ShouldRefreshSnapshot(MatchEntry entry, Server fallback) =>
            FindReplaySnapshot(entry) is not { } snapshot || snapshot.Revision != SnapshotRevision(entry, ResolveArchiveServer(entry, fallback)) ||
            !snapshot.IncludesPlayerDetails && DateTimeOffset.Now - snapshot.QueriedAt > TimeSpan.FromMinutes(5);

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

        private async Task RunReplayBatch()
        {
            if (replayBatchRunning) return;
            string gamePath = Properties.Settings.Default.GamePath;
            if (string.IsNullOrWhiteSpace(gamePath) || !Directory.Exists(Path.Combine(gamePath, "replays"))) return;

            replayBatchRunning = true;
            try
            {
                await EnsureReplaySnapshotsLoaded();
                var knownReplays = replayStats.Keys.ToArray();
                var entries = await Task.Run(() => AddMissingReplays(ReadMatchCatalog(), gamePath, knownReplays));

                var replays = entries.Where(entry => entry.LookupPath != null)
                    .OrderByDescending(entry => entry.Stamp)
                    .ThenByDescending(entry => !string.IsNullOrWhiteSpace(entry.Region))
                    .DistinctBy(entry => entry.LookupPath, StringComparer.OrdinalIgnoreCase).ToArray();
                if (replays.Length == 0) return;

                // Save reports locally while the existing account lookups run.
                var savingReports = Task.Run(() => SaveBackgroundReports(entries, gamePath));
                Server fallback = await Task.Run(ResolveConfiguredArchiveServer);
                int completed = replays.Count(entry => SnapshotComplete(entry, fallback));
                ReplayBatchFooter.Visibility = System.Windows.Visibility.Visible;
                ReplayBatchProgress.Maximum = replays.Length;
                void Progress()
                {
                    ReplayBatchProgress.Value = completed;
                    ReplayBatchStatus.Text = string.Format(T("AutoReplayProgress"), completed, replays.Length);
                }
                Progress();
                var queue = new Queue<MatchEntry>(replays.Where(entry => ShouldRefreshSnapshot(entry, fallback)));
                await Task.WhenAll(Enumerable.Range(0, Math.Min(4, queue.Count)).Select(_ => RunWorker()).Append(savingReports));

                async Task RunWorker()
                {
                    while (queue.TryDequeue(out var entry))
                    {
                        try
                        {
                            await LoadAndSaveReplayStats(entry);
                            if (SnapshotComplete(entry, fallback)) completed++;
                            Progress();
                        }
                        catch (Exception ex)
                        {
                            LogUtils.WriteError("Replay lookup pending", ex);
                        }
                    }
                }
                if (completed < replays.Length)
                    ReplayBatchStatus.Text = string.Format(T("AutoReplayRetry"), completed, replays.Length);
            }
            catch (Exception ex)
            {
                LogUtils.WriteError("Automatic replay lookup", ex);
                ReplayBatchFooter.Visibility = System.Windows.Visibility.Visible;
                ReplayBatchStatus.Text = T("AutoReplayUnavailable");
            }
            finally { replayBatchRunning = false; }
        }

        private static void SaveBackgroundReports(List<MatchEntry> entries, string gamePath)
        {
            try
            {
                var realms = HistoryRealms(entries);
                var reports = ResolveHistoryOutcomes(entries, gamePath).Where(entry => entry.LookupPath != null)
                    .Select(entry => ApplyHistoryRealm(entry, realms))
                    .DistinctBy(ReportKey).OrderByDescending(entry => entry.Stamp, StringComparer.Ordinal).ToList();
                foreach (var batch in ApplySavedBattleReports(reports).Chunk(64))
                    reports = CompleteBattleReports(reports, batch, default);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException or JsonException)
            { LogUtils.WriteError("Save reports in replay background scan", ex); }
        }
    }
}
