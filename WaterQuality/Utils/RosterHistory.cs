using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using WaterQuality.Models;

namespace WaterQuality.Utils
{
    // Process live rosters independently of the selected match and the foreground lookup.
    internal sealed class RosterHistory
    {
        private readonly SemaphoreSlim gate = new(1, 1);
        private readonly Dictionary<(Server, string), DateTimeOffset> recorded = new();
        private readonly Func<Server, string, CancellationToken, Task<bool>> watch;
        private readonly TimeSpan interval;
        private CancellationTokenSource stop = new();

        internal RosterHistory(Func<Server, string, CancellationToken, Task<bool>>? watch = null, TimeSpan? interval = null)
        {
            this.watch = watch ?? SharedHistory.Watch;
            this.interval = interval ?? TimeSpan.FromSeconds(3);
        }

        internal void Cancel()
        {
            var previous = stop;
            stop = new();
            previous.Cancel();
        }

        internal static bool IsRecent(DateTimeOffset start, DateTimeOffset now) =>
            start >= now.AddDays(-1) && start <= now.AddMinutes(5);

        internal async Task Record(IEnumerable<Player> roster, DateTimeOffset start)
        {
            var token = stop.Token;
            if (!IsRecent(start, DateTimeOffset.Now)) return;
            var targets = roster.Where(p => !p.IsHidden && WoWsNumbers.IsSupported(p.Server) &&
                    WoWsNumbers.IsPlayer(p.Name) && !string.IsNullOrEmpty(p.ID) && WoWsNumbers.AccountId(p.ID) == p.ID)
                .Select(p => (p.Server, p.ID)).Distinct().ToArray();
            if (targets.Length == 0) return;
            Random.Shared.Shuffle(targets);
            try
            {
                await gate.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    var now = DateTimeOffset.UtcNow;
                    foreach (var item in recorded.Where(p => p.Value <= now).ToArray()) recorded.Remove(item.Key);
                    var pending = targets.Where(t => !recorded.ContainsKey(t)).ToList();
                    for (int attempt = 0; attempt < 2 && pending.Count > 0; attempt++)
                    {
                        if (attempt > 0 && interval > TimeSpan.Zero)
                            await Task.Delay(TimeSpan.FromSeconds(30), token).ConfigureAwait(false);
                        foreach (var batch in pending.ToArray().Chunk(2))
                        {
                            token.ThrowIfCancellationRequested();
                            var results = await Task.WhenAll(batch.Select(async t =>
                            {
                                try { return await watch(t.Server,t.ID,token).ConfigureAwait(false); }
                                catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException) { return false; }
                            })).ConfigureAwait(false);
                            for (int i = 0; i < batch.Length; i++)
                                if (results[i])
                                {
                                    recorded[batch[i]] = now.AddHours(12);
                                    pending.Remove(batch[i]);
                                }
                            await Task.Delay(interval, token).ConfigureAwait(false);
                        }
                    }
                    if (pending.Count > 0) LogUtils.WriteInfo($"Shared battle history: {pending.Count} requests unavailable");
                }
                finally { gate.Release(); }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex) { LogUtils.WriteError("Shared battle history queue", ex); }
        }
    }
}
