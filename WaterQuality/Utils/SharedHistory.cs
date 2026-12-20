using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using WaterQuality.Models;
using static WaterQuality.Utils.ReplayStatsClient;

namespace WaterQuality.Utils
{
    internal static class SharedHistory
    {
        private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false })
        {
            Timeout = TimeSpan.FromSeconds(18), MaxResponseContentBufferSize = 2_000_000
        };
        private static readonly string[] Modes = ["pvp", "pvp_solo", "pvp_div2", "pvp_div3"];
        internal sealed record Snapshot(string region, string id, long? captured, long[][] rows);
        internal sealed record Result(DateTimeOffset Baseline, PlayerReports.Recent? Report);

        private const string Service = "https://water-quality-recent.water-quality-usage.workers.dev/v1";

        internal static async Task<bool> Watch(Server server, string id, CancellationToken token)
        {
            if (!Properties.Settings.Default.RecordEncounters || !WoWsNumbers.IsSupported(server) ||
                string.IsNullOrEmpty(id) || WoWsNumbers.UInt32Id(id) != id) return false;
            using var response = await Query($"{Service}/{server.ToString().ToLowerInvariant()}/{id}?days=30&watch=1", token)
                .ConfigureAwait(false);
            return response.IsSuccessStatusCode || response.StatusCode == System.Net.HttpStatusCode.NotFound;
        }

        internal static async Task<Result?> Load(Server server, AccountTotals account, DateTimeOffset observed,
            int days, CancellationToken token)
        {
            if (account.Hidden || !WoWsNumbers.IsSupported(server) || WoWsNumbers.UInt32Id(account.Id) != account.Id ||
                string.IsNullOrEmpty(account.Id) || days is < 0 or > 30) return null;
            try
            {
                var region = server.ToString().ToLowerInvariant();
                using var response = await Query($"{Service}/{region}/{account.Id}?days={days}", token).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode) return null;
                var payload = await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false);
                return Parse(JsonSerializer.Deserialize<Snapshot>(payload), server, account, observed, days);
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException)
            { return null; }
        }

        private static async Task<HttpResponseMessage> Query(string url, CancellationToken token) =>
            await NativeStatsHttp.Request(url, NativeStatsHttp.Service.SharedHistory, "", token).ConfigureAwait(false)
            ?? await Client.PostAsync(url, null, token).ConfigureAwait(false);

        internal static Result? Parse(Snapshot? snapshot, Server server, AccountTotals account, DateTimeOffset observed, int days)
        {
            if (account.Hidden || snapshot?.captured is not long ts || snapshot.id != account.Id ||
                snapshot.region != server.ToString().ToLowerInvariant() || days is < 0 or > 30 ||
                snapshot.rows is not { Length: > 0 and <= 20000 } ||
                ts < observed.AddDays(days == 0 ? -30 : -days).ToUnixTimeSeconds() ||
                ts > observed.AddMinutes(2).ToUnixTimeSeconds()) return null;
            var baseline = DateTimeOffset.FromUnixTimeSeconds(ts).ToLocalTime();
            var projection = NativeStatistics.ProjectSharedHistory(snapshot.rows) ?? ProjectRowsManaged(snapshot.rows);
            if (projection == null) return null;
            if (baseline >= observed) return new(baseline, null);
            var delta = PlayerReports.CompareCounters(account, account with { Modes = projection.Modes, Ships = projection.Ships });
            return delta == null ? null : new(baseline, new(baseline, observed, delta, true, true));
        }

        internal static NativeStatistics.SharedSnapshot? ProjectRowsManaged(long[][] source)
        {
            var ships = new List<ShipMode>();
            var headers = new Dictionary<string, AccountMode>();
            var seen = new HashSet<(long, long)>();
            foreach (var row in source)
            {
                if (row is not { Length: 8 } || row[0] is < 0 or > uint.MaxValue || row[1] is < 0 or > 3 ||
                    row[2] is <= 0 or > 10000000 || row[3] > row[2] ||
                    row.Any(v => v < 0 || v > 100000000000000) || !seen.Add((row[0], row[1]))) return null;
                var stats = new AccountMode(Modes[row[1]], row[2], row[3], row[4], row[5], row[6], row[7]);
                if (row[0] == 0) headers.Add(stats.Mode, stats);
                else ships.Add(new ShipMode(row[0].ToString(CultureInfo.InvariantCulture), stats));
            }
            if (!headers.ContainsKey("pvp")) return null;
            var rows = ships.ToArray();
            var modes = SumShipModes(rows);
            for (int i = 0; i < modes.Length; i++)
            {
                var sum = modes[i];
                if (!headers.TryGetValue(sum.Mode, out var header))
                {
                    if (sum.Battles != 0) return null;
                    continue;
                }
                // Account and ship frag counters can disagree for old battles.
                if ((sum with { Frags = header.Frags }) != header) return null;
                modes[i] = header;
            }
            return new(modes, rows);
        }
    }
}
