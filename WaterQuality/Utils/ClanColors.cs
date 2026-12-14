using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using WaterQuality.Models;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using Newtonsoft.Json.Linq;

namespace WaterQuality.Utils
{
    internal static class ClanColors
    {
        private static readonly SemaphoreSlim Slots = new(4);
        private sealed record CachedColor(DateTimeOffset Expires, Lazy<Task<string?>> Request);
        private static readonly ConcurrentDictionary<(Server, string), CachedColor> ColorsByClan = new();

        public static async Task<string?> QueryAsync(Server server, string tag)
        {
            if (server is not (Server.ASIA or Server.EU or Server.NA or Server.RU or Server.CN) ||
                string.IsNullOrWhiteSpace(tag))
                return null;

            tag = tag.Trim().Trim('[', ']').ToUpperInvariant();
            var key = (server, tag);
            var now = DateTimeOffset.UtcNow;
            var next = new CachedColor(now.AddMinutes(30), new Lazy<Task<string?>>(() => FetchClanColor(server, tag)));
            var cache = ColorsByClan.AddOrUpdate(key, next, (_, current) => current.Expires > now ? current : next);
            try
            {
                return await cache.Request.Value;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or Newtonsoft.Json.JsonException)
            {
                ColorsByClan.TryRemove(new System.Collections.Generic.KeyValuePair<(Server, string), CachedColor>(key, cache));
                return null;
            }
        }

        private static async Task<string?> FetchClanColor(Server server, string tag)
        {
            await Slots.WaitAsync();
            try
            {
                string host = ServerExt.GetFullUrlStringByServer(server);
                string url = $"https://clans.{host}/api/search/autocomplete/?search={Uri.EscapeDataString(tag)}&type=clans";
                var response = await NetworkUtils.GetJson(url);
                var clans = response["search_autocomplete_result"] as JArray;
                var clan = clans?.OfType<JObject>().FirstOrDefault(item =>
                    string.Equals((string?)item["tag"], tag, StringComparison.OrdinalIgnoreCase));
                return Read(clan?["hex_color"]);
            }
            finally
            {
                Slots.Release();
            }
        }

        public static string? Read(JToken? color)
        {
            string? value = (color as JValue)?.ToString();
            if (value is { Length: 7 } && value[0] == '#' && Appearance.TryColor(value, out var hex))
                return $"#{hex.R:X2}{hex.G:X2}{hex.B:X2}";
            if (color is JArray rgb && rgb.Count == 3 && rgb.All(c => c.Type == JTokenType.Integer
                && c.Value<long>() is >= 0 and <= 255))
                return "#" + string.Concat(rgb.Select(c => c.Value<int>().ToString("X2")));
            if (long.TryParse((color as JValue)?.ToString(), out long number) && number is > 0 and <= 0xFFFFFF)
                return $"#{number:X6}";
            return null;
        }

        public static Brush Brush(string? hex)
        {
            if (hex == null || hex.Length != 7 || !hex.StartsWith("#")
                || !int.TryParse(hex.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int rgb)
                || rgb is 0xB3B3B3 or 0xB2B2B2)
                return (Brush)Application.Current.FindResource("Muted");

            var color = Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }
    }
}
