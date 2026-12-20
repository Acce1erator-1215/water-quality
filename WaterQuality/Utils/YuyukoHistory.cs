using System;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using WaterQuality.Models;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using ShipMode = WaterQuality.Utils.ReplayStatsClient.ShipMode;

namespace WaterQuality.Utils
{
    internal static class YuyukoHistory
    {
        internal sealed record Period(DateTimeOffset Start, ShipMode[] Ships, ShipMode[]? VerifiedScores = null, ShipMode[]? InferredScores = null);
        private static readonly HttpClient Client = new()
        {
            Timeout = TimeSpan.FromSeconds(12),
            MaxResponseContentBufferSize = 8_000_000
        };

        internal static Task<Period[]> Load(Server server, string id, CancellationToken token) =>
            Load(server, id, Client.GetStringAsync, token);

        internal static async Task<Period[]> Load(Server server, string id, Func<string, CancellationToken, Task<string>> download,
            CancellationToken token)
        {
            if (!WoWsNumbers.IsSupported(server) || WoWsNumbers.UInt32Id(id) != id) return [];
            var region = server.ToString().ToLowerInvariant();
            const string root = "https://v3-api.wows.shinoaki.com/public/wows/account/day/";
            foreach (string endpoint in new[] { "list/info", "info" })
            {
                try
                {
                    var url = $"{root}{endpoint}?server={region}&accountId={id}";
                    var payload = await download(url, token).ConfigureAwait(false);
                    var records = NativeStatistics.ReadYuyukoResponse(payload, region, id) ?? [];
                    // The last interval is also present in the list. Never concatenate the two feeds.
                    if (records.Length != 0) return records;
                }
                catch (Exception ex) when (!token.IsCancellationRequested && ex is HttpRequestException or
                    OperationCanceledException)
                { /* The day endpoint may still have a complete interval. */ }
            }
            return [];
        }

        internal static Period[] Parse(JObject data, string region, string id)
        {
            using var document = JsonDocument.Parse(data.ToString(Formatting.None));
            return NativeStatistics.ReadYuyuko(document.RootElement, region, id) ?? [];
        }

        internal static long? InferSingleBxp(ShipMode game, ShipMode? career) =>
            NativeStatistics.InferYuyuko(game, career)?.Xp;

        internal static Period? Select(Period[] periods, DateOnly first, DateTimeOffset now,
            ReplayStatsClient.AccountTotals? account, PlayerReports.Recent? snapshot = null) =>
            NativeStatistics.TrySelectYuyuko(periods, first, now, account, snapshot, out var result)
                ? result : null;
    }
}
