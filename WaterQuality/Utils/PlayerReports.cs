using System.Threading.Tasks;
using System.Threading;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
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

        internal static Favorite[] Favorites(string? path = null, DateOnly? uncheckedOn = null) =>
            LocalStorage.Read(path ?? PathName, LocalStorage.Query.Favorites, [uncheckedOn is DateOnly day ? DateKey(day) : null])
                .Select(row => new Favorite(row[0].GetString()!, WoWsNumbers.ReadServer(row[1].GetString()!)))
                .Where(row => WoWsNumbers.IsSupported(row.Region)).ToArray();

        internal static void SetFavorite(Favorite player, bool keep, string? path = null) =>
            LocalStorage.Write(path ?? PathName, keep ? LocalStorage.Mutation.Favorite : LocalStorage.Mutation.Unfavorite,
                player.Region.ToString(), player.Name);

        internal static void Capture(Server region, ReplayStatsClient.AccountTotals account, DateOnly day, string? path = null)
            => Capture(region, account, new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue)), path);

        internal static void Capture(Server region, ReplayStatsClient.AccountTotals account, DateTimeOffset when, string? path = null)
        {
            if (account.Hidden) return;
            LocalStorage.Write(path ?? PathName, LocalStorage.Mutation.Capture, region.ToString(), account.Id,
                when.ToUnixTimeSeconds(), DateKey(DateOnly.FromDateTime(when.LocalDateTime)), EncodeCounters(account));
        }

        internal static void MarkChecked(Favorite favorite, DateOnly day, string? path = null) =>
            LocalStorage.Write(path ?? PathName, LocalStorage.Mutation.FavoriteChecked,
                favorite.Region.ToString(), favorite.Name, DateKey(day));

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
            NativeStatistics.ImportedPlayerSnapshot[] snapshots, string? path) =>
            LocalStorage.WriteBatch(path ?? PathName, LocalStorage.Mutation.Import, snapshots.Select(row => new object?[]
            {
                region.ToString(), account.Id, row.Seconds,
                DateKey(DateOnly.FromDateTime(DateTimeOffset.FromUnixTimeSeconds(row.Seconds).LocalDateTime)),
                EncodeCounters(account with { Modes = row.Totals.Modes, Ships = row.Totals.Ships })
            }).ToArray());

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
            var source = LocalStorage.Read(path ?? PathName, LocalStorage.Query.PlayerSnapshots, region.ToString(),
                accountId, now.ToUnixTimeSeconds(), DateKey(DateOnly.FromDateTime(now.LocalDateTime)));
            var snapshots = new List<SavedSnapshot>();
            foreach (var rows in ReadBatches(source))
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

        private static bool TryCompareWindow(Server region, ReplayStatsClient.AccountTotals account, DateTimeOffset now,
            NativeStatistics.PlayerSnapshotRange window, SavedSnapshot? selected, string? path, out Recent? result)
        {
            var source = LocalStorage.Read(path ?? PathName, LocalStorage.Query.PlayerWindow, region.ToString(),
                account.Id, DateKey(window.From), window.Earliest, now.ToUnixTimeSeconds(), DateKey(window.LegacyFrom),
                DateKey(DateOnly.FromDateTime(now.LocalDateTime)),
                selected is { HasTime: true } ? selected.Timestamp.ToUnixTimeSeconds() : null,
                selected is { HasTime: false } ? DateKey(DateOnly.FromDateTime(selected.Timestamp.LocalDateTime)) : null);
            result = null;
            foreach (var rows in ReadBatches(source))
            {
                if (!NativeStatistics.TryChoosePlayerSnapshot(rows, account, now, window.Earliest, out result)) return false;
                if (result != null) return true;
            }
            return true;
        }

        private static IEnumerable<NativeStatistics.PlayerSnapshotInput[]> ReadBatches(IEnumerable<JsonElement[]> rows)
        {
            const int batchSize = 32;
            const int batchTextLimit = 2_000_000;
            var batch = new List<NativeStatistics.PlayerSnapshotInput>(batchSize);
            int textLength = 0;
            foreach (var row in rows)
            {
                if (SnapshotTime(row) is not DateTimeOffset time || row[2].ValueKind != JsonValueKind.String) continue;
                string payload = row[2].GetString()!;
                if (batch.Count == batchSize || (batch.Count > 0 && payload.Length > batchTextLimit - textLength))
                {
                    yield return batch.ToArray();
                    batch.Clear();
                    textLength = 0;
                }
                batch.Add(new(time, row[1].ValueKind != JsonValueKind.Null, payload));
                textLength += payload.Length;
            }
            if (batch.Count > 0) yield return batch.ToArray();
        }

        private static DateTimeOffset? SnapshotTime(JsonElement[] row)
        {
            if (row[1].ValueKind != JsonValueKind.Null)
            {
                return row[1].ValueKind == JsonValueKind.Number && row[1].TryGetInt64(out long seconds) &&
                    seconds >= DateTimeOffset.MinValue.ToUnixTimeSeconds() && seconds <= DateTimeOffset.MaxValue.ToUnixTimeSeconds()
                    ? DateTimeOffset.FromUnixTimeSeconds(seconds).ToLocalTime() : null;
            }
            if (row[0].ValueKind != JsonValueKind.String) return null;
            string date = row[0].GetString()!;
            return NativeStatistics.TrySnapshotDate(date, out var parsed) && parsed is DateOnly day
                ? new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue)) : null;
        }

        private static string EncodeCounters(ReplayStatsClient.AccountTotals account) =>
            NativeStatistics.EncodePlayerSnapshot(account) ?? throw new IOException("Unable to encode the player snapshot.");

        internal static async Task RunFavoriteSnapshots(ReplayStatsClient queries, CancellationToken stop)
        {
            using var timer = new PeriodicTimer(TimeSpan.FromHours(1));
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(20), stop);
                do
                {
                    PlayerReports.Favorite[] favorites;
                    try
                    {
                        var day = DateOnly.FromDateTime(DateTime.Today);
                        favorites = await Task.Run(() => PlayerReports.Favorites(uncheckedOn: day), stop);
                    }
                    catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
                    {
                        LogUtils.WriteError("Read tracked favorite players", ex);
                        continue;
                    }
                    foreach (var favorite in favorites)
                    {
                        stop.ThrowIfCancellationRequested();
                        try
                        {
                            var account = await queries.QueryAccountTotals(favorite.Region, favorite.Name, stop,
                                includeIdentity: false);
                            var observed = DateTimeOffset.Now;
                            if (account is { Hidden: false })
                                await Task.Run(() => PlayerReports.Capture(favorite.Region, account, observed), stop);
                            await Task.Run(() => PlayerReports.MarkChecked(favorite, DateOnly.FromDateTime(observed.LocalDateTime)), stop);
                        }
                        catch (Exception ex) when (!stop.IsCancellationRequested &&
                            ex is System.Net.Http.HttpRequestException or OperationCanceledException or Newtonsoft.Json.JsonException or
                                System.IO.IOException or UnauthorizedAccessException)
                        { LogUtils.WriteError("Capture favorite Vortex stats", ex); }
                    }
                } while (await timer.WaitForNextTickAsync(stop));
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }

        private static string DateKey(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }
}
