using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace WaterQuality.Utils
{
    internal static class PersonalRating
    {
        private const string ExpectedUrl = "https://api.wows-numbers.com/personal/rating/expected/json/";
        private static readonly object Gate = new();
        private static DateTimeOffset expires;
        private static Task<JObject?>? current;
        private static readonly Lazy<JObject?> Bundled = new(() => ReadBundled());
        private static JObject? latest;

        internal static JObject? LocalExpected() => Volatile.Read(ref latest) ?? Bundled.Value;

        private static JObject? ReadBundled()
        {
            try { return JObject.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Resources", "Json", "pr-expected.json")))["data"] as JObject; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Newtonsoft.Json.JsonException)
            {
                LogUtils.WriteError("Read bundled WoWS Numbers benchmarks", ex);
                return null;
            }
        }

        internal sealed record ShipResult(string? ShipId, long Battles, long Wins, double? Damage, double? Frags);
        internal sealed record Rating(double Value, long Battles, long Total)
        {
            public string Color => Value switch
            {
                >= 2450 => "Violet", >= 2100 => "Purple", >= 1750 => "Cyan", >= 1550 => "DeepGreen",
                >= 1350 => "Green", >= 1100 => "Gold", >= 750 => "Orange", _ => "Red"
            };
            public string Label => Battles == Total ? Value.ToString("0") : $"{Value:0} ({Battles}/{Total})";
        }

        public static Task<JObject?> Expected()
        {
            lock (Gate)
            {
                if (current == null || DateTimeOffset.UtcNow >= expires)
                {
                    expires = DateTimeOffset.UtcNow.AddMinutes(5);
                    current = LoadExpected();
                }
                return current;
            }
        }

        private static async Task<JObject?> LoadExpected()
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            try
            {
                if ((await NetworkUtils.GetJson(ExpectedUrl, timeout.Token).ConfigureAwait(false))["data"] is JObject { Count: > 100 } data)
                    Volatile.Write(ref latest, data);
                return LocalExpected();
            }
            catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or OperationCanceledException or Newtonsoft.Json.JsonException)
            {
                LogUtils.WriteError("Personal Rating expected values", ex);
                return LocalExpected();
            }
        }

        public static Rating? Calculate(IEnumerable<ShipResult> ships, JObject? expected, long? total = null)
        {
            if (expected == null) return null;
            var rows = ships as IReadOnlyList<ShipResult> ?? new List<ShipResult>(ships);
            return NativeStatistics.TryRating(rows, expected, total, out var result)
                ? result : CalculateManaged(rows, expected, total);
        }

        internal static Rating? CalculateManaged(IEnumerable<ShipResult> ships, JObject? expected, long? total = null)
        {
            if (expected == null) return null;
            long rated = 0, all = 0;
            double damage = 0, frags = 0, wins = 0, expectedDamage = 0, expectedFrags = 0, expectedWins = 0;
            foreach (var ship in ships)
            {
                all += ship.Battles;
                if (ship.Battles <= 0 || ship.Wins < 0 || ship.Damage is not double dealt || ship.Frags is not double sunk ||
                    ship.ShipId == null || expected[ship.ShipId] is not JObject reference) continue;
                if (Positive(reference["average_damage_dealt"]) is not double avgDamage ||
                    Positive(reference["average_frags"]) is not double avgFrags ||
                    Positive(reference["win_rate"]) is not double winRate || winRate > 100) continue;
                rated += ship.Battles;
                damage += dealt;
                frags += sunk;
                wins += ship.Wins;
                expectedDamage += ship.Battles * avgDamage;
                expectedFrags += ship.Battles * avgFrags;
                expectedWins += ship.Battles * winRate / 100;
            }
            if (rated == 0) return null;
            double value = 700 * Normalize(damage, expectedDamage, .4) + 300 * Normalize(frags, expectedFrags, .1) +
                150 * Normalize(wins, expectedWins, .7);
            return double.IsFinite(value) ? new Rating(value, rated, Math.Max(all, total ?? 0)) : null;
        }

        internal static double Normalize(double actual, double expected, double floor) =>
            Math.Max(0, (actual / expected - floor) / (1 - floor));

        internal static double? Positive(JToken? token) =>
            token is JValue { Type: JTokenType.Integer or JTokenType.Float } value &&
            value.Value<double>() is double number && double.IsFinite(number) && number > 0 ? number : null;
    }
}
