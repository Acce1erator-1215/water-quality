using System;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace WaterQuality.Utils
{
    internal static class UsageReporting
    {
        private static readonly HttpClient Client = new(new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false
        })
        {
            Timeout = TimeSpan.FromSeconds(8)
        };

        internal static Uri? Service { get; } = ReadService();

        private static Uri? ReadService()
        {
            string? value = typeof(UsageReporting).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
                .FirstOrDefault(attribute => attribute.Key == "UsageService")?.Value;
            return Uri.TryCreate(value, UriKind.Absolute, out var address) &&
                   (address.Scheme == Uri.UriSchemeHttps || address.Scheme == Uri.UriSchemeHttp && address.IsLoopback) &&
                   address.AbsolutePath == "/" && address.Query.Length == 0 && address.Fragment.Length == 0 &&
                   address.UserInfo.Length == 0 ? address : null;
        }

        internal static async Task RunAsync(Uri service, CancellationToken stop)
        {
            // This ID exists only in memory and is never shared with game APIs or written to settings.
            byte[] session = Encoding.ASCII.GetBytes(RandomNumberGenerator.GetHexString(32, lowercase: true));
            var target = new Uri(service, "/api/heartbeat");

            try
            {
                using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
                do
                {
                    using var request = new HttpRequestMessage(HttpMethod.Post, target) { Content = new ByteArrayContent(session) };
                    request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
                    try
                    {
                        using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stop)
                            .ConfigureAwait(false);
                    }
                    catch (HttpRequestException) { }
                    catch (OperationCanceledException) when (!stop.IsCancellationRequested) { }
                } while (await timer.WaitForNextTickAsync(stop).ConfigureAwait(false));
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }
    }
}
