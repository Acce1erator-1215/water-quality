using Newtonsoft.Json.Linq;
using System;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace WaterQuality.Utils
{
    internal static class NetworkUtils
    {
        private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(12), MaxResponseContentBufferSize = 8_000_000 };
        private static readonly SemaphoreSlim Requests = new(12);
        // Bound the actual transfers across windows, including ones whose UI stopped waiting.
        private static readonly SemaphoreSlim FleetTransfers = new(4);

        public static void InitializeHttpClient() =>
            Client.DefaultRequestHeaders.TryAddWithoutValidation("X-Requested-With", "XMLHttpRequest");

        public static Task<string> HttpGet(string url, CancellationToken token = default) =>
            Get(url, token, fleet: false);

        internal static async Task<string> GetFleet(string url, CancellationToken token = default)
        {
            await FleetTransfers.WaitAsync(token).ConfigureAwait(false);
            try { return await Get(url, token, fleet: true).ConfigureAwait(false); }
            finally { FleetTransfers.Release(); }
        }

        private static async Task<string> Get(string url, CancellationToken token, bool fleet)
        {
            for (int attempt = 0; ; attempt++)
            {
                var delay = TimeSpan.FromMilliseconds(500 * (1 << attempt) + Random.Shared.Next(250));
                await Requests.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    // Large career fleets can take longer than the 12 s request timeout to transfer.
                    // Keep the original deadline for headers and all normal roster requests.
                    var completion = fleet ? HttpCompletionOption.ResponseHeadersRead : HttpCompletionOption.ResponseContentRead;
                    long started = Stopwatch.GetTimestamp();
                    var native = await NativeStatsHttp.Get(url, fleet, Client.DefaultRequestHeaders.Contains("X-Requested-With"), token).ConfigureAwait(false);
                    using var response = await NativeStatsHttp.CompleteGet(Client, url, completion, native, started, token).ConfigureAwait(false);
                    if (response.StatusCode == HttpStatusCode.NotFound)
                        return "{\"status\":\"not_found\",\"data\":{}}";
                    if (response.StatusCode == HttpStatusCode.TooManyRequests)
                    {
                        var retry = response.Headers.RetryAfter;
                        var requested = retry?.Delta ?? (retry?.Date is DateTimeOffset date ? date - DateTimeOffset.UtcNow : TimeSpan.FromSeconds(2));
                        if (requested > TimeSpan.FromSeconds(30)) throw new HttpRequestException("HttpRequestFailed", null, HttpStatusCode.ServiceUnavailable);
                        if (requested > delay) delay = requested;
                    }
                    response.EnsureSuccessStatusCode();
                    if (fleet)
                    {
                        // ResponseHeadersRead bypasses HttpClient's body timeout and size limit.
                        using var body = CancellationTokenSource.CreateLinkedTokenSource(token);
                        body.CancelAfter(TimeSpan.FromSeconds(45));
                        await response.Content.LoadIntoBufferAsync(Client.MaxResponseContentBufferSize, body.Token).ConfigureAwait(false);
                    }
                    return await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
                }
                catch (Exception ex) when (attempt < 2 && !token.IsCancellationRequested && IsRetryable(ex))
                {
                    // Release the shared request slot before waiting.
                }
                finally { Requests.Release(); }
                await Task.Delay(delay, token).ConfigureAwait(false);
            }
        }

        private static bool IsRetryable(Exception ex) => ex is OperationCanceledException ||
            ex is HttpRequestException http && ((int?)http.StatusCode is null or 408 or 429 or >= 500)
            && http.Message != "HttpRequestFailed";

        public static async Task<JObject> GetJson(string url, CancellationToken token = default) =>
            JObject.Parse(await HttpGet(url, token).ConfigureAwait(false));
    }
}
