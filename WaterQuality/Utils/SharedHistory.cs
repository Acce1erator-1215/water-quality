using System;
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

        internal static Task<Result?> Load(Server server, AccountTotals account, DateTimeOffset observed,
            int days, CancellationToken token) => Load(server, account, observed, days, Query, token);

        internal static async Task<Result?> Load(Server server, AccountTotals account, DateTimeOffset observed,
            int days, Func<string, CancellationToken, Task<HttpResponseMessage>> query, CancellationToken token)
        {
            if (account.Hidden || !WoWsNumbers.IsSupported(server) || WoWsNumbers.UInt32Id(account.Id) != account.Id ||
                string.IsNullOrEmpty(account.Id) || days is < 0 or > 30) return null;
            try
            {
                var region = server.ToString().ToLowerInvariant();
                using var response = await query($"{Service}/{region}/{account.Id}?days={days}", token).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode) return null;
                var payload = await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false);
                return ReadPayload(payload, server, account, observed, days);
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
            { return null; }
        }

        internal static Result? ReadPayload(byte[] payload, Server server, AccountTotals account, DateTimeOffset observed, int days) =>
            NativeStatistics.TryReadSharedRecent(payload, server, account, observed, days, out var result)
                ? result : null;

        private static async Task<HttpResponseMessage> Query(string url, CancellationToken token) =>
            await NativeStatsHttp.Request(url, NativeStatsHttp.Service.SharedHistory, "", token).ConfigureAwait(false)
            ?? await Client.PostAsync(url, null, token).ConfigureAwait(false);

        internal static Result? Parse(Snapshot? snapshot, Server server, AccountTotals account, DateTimeOffset observed, int days) =>
            ReadPayload(JsonSerializer.SerializeToUtf8Bytes(snapshot), server, account, observed, days);

        internal static bool PreferCloud(PlayerReports.Recent cloud, PlayerReports.Recent? local) =>
            NativeStatistics.RecentPreferCloud(cloud, local) == true;
    }
}
