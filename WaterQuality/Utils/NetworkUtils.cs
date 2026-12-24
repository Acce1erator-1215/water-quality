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
        private static readonly SemaphoreSlim OfficialQueue = new(1, 1);
        private static long lastOfficialRequest;

        internal static async Task<JObject> GetOfficialJson(string url, CancellationToken token)
        {
            await OfficialQueue.WaitAsync(token).ConfigureAwait(false);
            try
            {
                var wait = TimeSpan.FromMilliseconds(145) - Stopwatch.GetElapsedTime(lastOfficialRequest);
                if (wait > TimeSpan.Zero) await Task.Delay(wait, token).ConfigureAwait(false);
                lastOfficialRequest = Stopwatch.GetTimestamp();
            }
            finally { OfficialQueue.Release(); }
            return await GetJson(url, token).ConfigureAwait(false);
        }
        public static void InitializeHttpClient() =>
            Client.DefaultRequestHeaders.TryAddWithoutValidation("X-Requested-With", "XMLHttpRequest");

        public static Task<string> HttpGet(string url, CancellationToken token = default) =>
            Get(url, token, fleet: false);

        internal static async Task<string> GetFleet(string url, CancellationToken token = default)
        {
            using var slot = await NativeQueryControl.Enter(fleet: true, delay: 0, token).ConfigureAwait(false);
            return await Get(url, token, fleet: true).ConfigureAwait(false);
        }

        private static async Task<string> Get(string url, CancellationToken token, bool fleet)
        {
            int delay = 0;
            for (int attempt = 0; ; attempt++)
            {
                using var slot = await NativeQueryControl.Enter(fleet: false, delay, token).ConfigureAwait(false);
                long retryAfter = 0;
                try
                {
                    var completion = fleet ? HttpCompletionOption.ResponseHeadersRead : HttpCompletionOption.ResponseContentRead;
                    long started = Stopwatch.GetTimestamp();
                    var native = await NativeStatsHttp.Get(url, fleet, Client.DefaultRequestHeaders.Contains("X-Requested-With"), token).ConfigureAwait(false);
                    using var response = await NativeStatsHttp.CompleteGet(Client, url, completion, native, started, token).ConfigureAwait(false);
                    if (response.StatusCode == HttpStatusCode.NotFound)
                        return "{\"status\":\"not_found\",\"data\":{}}";
                    if (response.StatusCode == HttpStatusCode.TooManyRequests)
                    {
                        var header = response.Headers.RetryAfter;
                        var requested = header?.Delta ?? (header?.Date is DateTimeOffset date ? date - DateTimeOffset.UtcNow : TimeSpan.FromSeconds(2));
                        retryAfter = (long)Math.Ceiling(requested.TotalMilliseconds);
                    }
                    response.EnsureSuccessStatusCode();
                    if (fleet)
                    {
                        using var body = CancellationTokenSource.CreateLinkedTokenSource(token);
                        body.CancelAfter(TimeSpan.FromSeconds(45));
                        await response.Content.LoadIntoBufferAsync(Client.MaxResponseContentBufferSize, body.Token).ConfigureAwait(false);
                    }
                    return await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
                }
                catch (Exception error) when (!token.IsCancellationRequested &&
                    (error is OperationCanceledException || error is HttpRequestException { Message: not "HttpRequestFailed" }))
                {
                    int status = error is HttpRequestException { StatusCode: { } code } ? (int)code : 0;
                    delay = NativeQueryControl.Retry(attempt, status, retryAfter);
                    if (delay == -2) throw new HttpRequestException("HttpRequestFailed", null, HttpStatusCode.ServiceUnavailable);
                    if (delay < 0) throw;
                }
            }
        }

        public static async Task<JObject> GetJson(string url, CancellationToken token = default) =>
            JObject.Parse(await HttpGet(url, token).ConfigureAwait(false));
    }
}
