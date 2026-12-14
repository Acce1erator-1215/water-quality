using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using Newtonsoft.Json.Linq;

namespace WaterQuality.Utils
{
    internal static class PlayerEmblem
    {
        private const string Root = "https://raw.githubusercontent.com/wowsinfo/data/master/live/shared/";
        private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(6), MaxResponseContentBufferSize = 1_000_000 };
        private static readonly Lazy<Task<JObject?>> Catalog = new(async () =>
        {
            try { return JObject.Parse(await Client.GetStringAsync(Root + "dogtag.json").ConfigureAwait(false)); }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or Newtonsoft.Json.JsonException) { return null; }
        });
        private static readonly ConcurrentDictionary<string, Lazy<Task<BitmapSource?>>> Images = new();

        public static Task<BitmapSource?> Get(string? id) => id == null ? Task.FromResult<BitmapSource?>(null) :
            Images.GetOrAdd(id, value => new Lazy<Task<BitmapSource?>>(() => Download(value))).Value;

        private static async Task<BitmapSource?> Download(string id)
        {
            try
            {
                var catalog = await Catalog.Value.ConfigureAwait(false);
                if (catalog?[id]?["index"]?.Value<string>() is not { Length: > 0 and <= 24 } index ||
                    !index.All(char.IsAsciiLetterOrDigit)) return null;
                byte[] bytes = await Client.GetByteArrayAsync(Root + $"dogtags/{index}.png").ConfigureAwait(false);
                using var stream = new MemoryStream(bytes);
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.DecodePixelWidth = 96;
                image.StreamSource = stream;
                image.EndInit();
                image.Freeze();
                return image;
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException or
                NotSupportedException or ArgumentException or InvalidOperationException) { return null; }
        }
    }
}
