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
        private (string Key, int Done, int Total)? replayProgress;

        private void SetReplayBatchText(string key, int done = 0, int total = 0)
        {
            replayProgress = (key, done, total);
            RefreshReplayBatchText();
        }

        private void RefreshReplayBatchText()
        {
            if (replayProgress is { } p)
                ReplayBatchStatus.Text = string.Format(T(p.Key), p.Done, p.Total);
        }

        private readonly ReplayStatsClient replayLookupClient = new();
        private readonly Dictionary<string, Task<bool>> pendingReplayLookups = new(StringComparer.OrdinalIgnoreCase);
        private event Action<string>? ReplayStatsReady;
        private bool replayBatchRunning;
        private readonly HashSet<string> unreadableSnapshots = new(StringComparer.OrdinalIgnoreCase);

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
            foreach (var row in LocalStorage.Read(LocalDb, LocalStorage.Query.ReplayIndex))
                if (DateTimeOffset.TryParseExact(row[1].GetString(), "O", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var when))
                    index[row[0].GetString()!] = new(when, row[2].GetInt64() != 0, row[3].GetString());
            return index;
        }

        // Read just the selected match, or stream the rows needed by the tracker. Keep the
        // connection scoped to the read so a background save cannot leave a stale reader.
        internal static IEnumerable<(string Path, ReplayStatsSnapshot? Snapshot)> ReadReplaySnapshots(
            HashSet<string> wanted, CancellationToken token = default)
        {
            if (wanted.Count == 0 || !File.Exists(LocalDb)) yield break;
            var rows = wanted.Count == 1 ? LocalStorage.Read(LocalDb, LocalStorage.Query.OneReplay, wanted.Single()) :
                LocalStorage.Read(LocalDb, LocalStorage.Query.ReplaySnapshots);
            foreach (var row in rows)
            {
                token.ThrowIfCancellationRequested();
                var path = row[0].GetString()!;
                if (!wanted.Contains(path)) continue;
                ReplayStatsSnapshot? snapshot = null;
                try
                {
                    if (DateTimeOffset.TryParseExact(row[1].GetString()!, "O", CultureInfo.InvariantCulture,
                        DateTimeStyles.None, out var when))
                        snapshot = new(HistoryStore.Decode(row[2].GetString()!), when, row[3].GetInt64() != 0,
                            row[4].GetString());
                }
                catch (Exception ex) when (ex is JsonException or InvalidDataException)
                { LogUtils.WriteError("Skipped unreadable replay snapshot", ex); }
                yield return (path, snapshot);
            }
        }

        private void LoadSelectedSnapshot(MatchEntry entry)
        {
            if (entry.LookupPath is not string path || replayStats.ContainsKey(path)) return;
            foreach (var (_, snapshot) in ReadReplaySnapshots(new(StringComparer.OrdinalIgnoreCase) { path }))
            {
                if (snapshot == null) { unreadableSnapshots.Add(path); continue; }
                var language = LanguageExt.GetLanguageByName(Properties.Settings.Default.ShipNameLanguage);
                if (language == Models.Language.AUTO) language = LanguageExt.GetLanguageByName(Properties.Settings.Default.Language);
                ArchivedShips.Restore(snapshot.Rows, language);
                RememberSnapshot(path, snapshot);
            }
        }

        private void RememberSnapshot(string path, ReplayStatsSnapshot snapshot)
        {
            unreadableSnapshots.Remove(path);
            replayStats[path] = snapshot;
            if (replayStats.Count > 12)
            {
                var victim = replayStats.Keys.First(key => !StringComparer.OrdinalIgnoreCase.Equals(key, path) &&
                    !StringComparer.OrdinalIgnoreCase.Equals(key, activeArchive?.LookupPath));
                replayStats.Remove(victim);
            }
        }

        private static void WriteReplaySnapshot(string file, ReplayStatsSnapshot snapshot) =>
            LocalStorage.Write(LocalDb, LocalStorage.Mutation.ReplaySnapshot, file,
                snapshot.QueriedAt.ToString("O", CultureInfo.InvariantCulture), HistoryStore.Encode(snapshot.Rows),
                snapshot.IncludesPlayerDetails ? 1 : 0, snapshot.Revision ?? "");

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
                try { return await pending; }
                catch (System.Net.Http.HttpRequestException error) when (force && error.StatusCode == System.Net.HttpStatusCode.Forbidden)
                {
                    // A foreground retry can use the official API when the background scan had to pause.
                    if (pendingReplayLookups.GetValueOrDefault(path) == pending) pendingReplayLookups.Remove(path);
                    if (pendingReplayLookups.TryGetValue(path, out var retry)) return await retry;
                }
            }

            var task = CollectAndSave();
            pendingReplayLookups.Add(path, task);
            try { return await task; }
            finally { if (pendingReplayLookups.GetValueOrDefault(path) == task) pendingReplayLookups.Remove(path); }

            async Task<bool> CollectAndSave()
            {
                var snapshot = await QueryReplayStats(entry, fallback, token, interactive: force);
                token.ThrowIfCancellationRequested();
                if (!snapshot.IncludesPlayerDetails && FindReplaySnapshot(entry) is { IncludesPlayerDetails: true } previous &&
                    previous.Revision == snapshot.Revision)
                    throw new System.Net.Http.HttpRequestException("HttpRequestFailed");

                await Task.Run(() => WriteReplaySnapshot(path, snapshot));
                unreadableSnapshots.Remove(path);
                if (force || replayStats.ContainsKey(path) || activeArchive?.LookupPath == path)
                    RememberSnapshot(path, snapshot);
                ReplayStatsReady?.Invoke(path);
                if (activeArchive is MatchEntry selected && selected.LookupPath == path)
                    ShowArchivedBattle(selected, GetArchivedRows(selected));
                return snapshot.IncludesPlayerDetails;
            }
        }

        internal static List<MatchEntry> ReadMatchCatalog(bool background = false)
        {
            var entries = new List<MatchEntry>();
            foreach (var (path, imported) in new[] { (LocalDb, false), (PotatoDb, true) })
            {
                try { entries.AddRange(Matches(path, imported, background)); }
                catch (IOException ex) { LogUtils.WriteError("Read replay catalog", ex); }
            }
            return entries;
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
                    else if (unreadableSnapshots.Contains(entry.LookupPath!))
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
                    SetReplayBatchText("AutoReplayProgress", completed, replays.Length);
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
                        catch (System.Net.Http.HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.Forbidden)
                        {
                            LogUtils.WriteError("Pause automatic replay lookup", ex);
                            break;
                        }
                        catch (Exception ex) when (!token.IsCancellationRequested)
                        {
                            LogUtils.WriteError("Replay lookup pending", ex);
                        }
                        await Task.Delay(150, token);
                    }
                }
                if (completed < replays.Length)
                    SetReplayBatchText("AutoReplayRetry", completed, replays.Length);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex)
            {
                LogUtils.WriteError("Automatic replay lookup", ex);
                ReplayBatchFooter.Visibility = System.Windows.Visibility.Visible;
                SetReplayBatchText("AutoReplayUnavailable");
            }
            finally { replayBatchRunning = false; }
        }

        private async Task SaveBackgroundReports(List<MatchEntry> entries, string gamePath, CancellationToken token)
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
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            { LogUtils.WriteError("Save reports in replay background scan", ex); }
        }
    }
}
