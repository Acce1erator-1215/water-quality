using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace ApeRadar.Utils
{
    // Battle Intel publishes nightly results in its public player trend charts.
    internal static class OnlineRecent
    {
        internal sealed record Bucket(DateOnly From, DateOnly To, long Battles, double? WinRate, double? Damage);
        internal sealed record Mode(string Name, Bucket[] Daily, Bucket[] Weekly);
        internal sealed record Summary(DateOnly From, DateOnly To, ReplayStatsClient.AccountMode[] Modes, bool Partial);
        private static readonly string[] Modes = ["pvp_solo", "pvp_div2", "pvp_div3"];
        private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = 2_000_000 };

        static OnlineRecent() => Client.DefaultRequestHeaders.UserAgent.ParseAdd("WaterQuality/2.4.11");

        internal static async Task<Mode[]> Load(string id, DateOnly today, CancellationToken token)
        {
            if (WoWsNumbers.AccountId(id) != id) return [];

            async Task<Bucket[]> Read(string mode, bool weekly)
            {
                string period = weekly ? "week" : "day";
                try
                {
                    var html = await Client.GetStringAsync(
                        $"https://api.battleintel.net/GlobalReports/Player/{id}?mode={mode}&period={period}", token).ConfigureAwait(false);
                    return Parse(html, today, weekly);
                }
                catch (Exception ex) when (!token.IsCancellationRequested &&
                    ex is HttpRequestException or OperationCanceledException or RegexMatchTimeoutException)
                {
                    LogUtils.WriteError("Online recent player history", ex);
                    return [];
                }
            }

            return await Task.WhenAll(Modes.Select(async mode =>
            {
                var periods = await Task.WhenAll(Read(mode, false), Read(mode, true)).ConfigureAwait(false);
                return new Mode(mode, periods[0], periods[1]);
            })).ConfigureAwait(false);
        }

        internal static Bucket[] Parse(string html, DateOnly today, bool weekly)
        {
            string suffix = weekly ? "week" : "day";
            // Select only the interval series. Lifetime tooltips are separate series in the same chart.
            var charts = Regex.Matches(html, """<svg class="trend-chart"[^>]*aria-label="([^"]+)"[^>]*>(.*?)</svg>""",
                RegexOptions.Singleline, TimeSpan.FromSeconds(2)).Cast<Match>();
            var battles = Read("Battles", "Battles");
            var wins = Read("Win rate", "Win rate");
            var damage = Read("Average damage", "Avg damage");
            var rows = new List<Bucket>();
            foreach (var (label, count) in battles)
            {
                var date = Regex.Match(label, weekly
                    ? @"^Week of \d{1,2} [A-Z][a-z]{2}: nightly updates (\d{1,2} [A-Z][a-z]{2})[–-](\d{1,2} [A-Z][a-z]{2})$"
                    : @"^Played [A-Z][a-z]{2} (\d{1,2} [A-Z][a-z]{2}) \(nightly update of [^)]+\)$");
                if (!date.Success || count < 0 || count > int.MaxValue || count != Math.Truncate(count)) continue;
                var end = ReadDate(date.Groups[weekly ? 2 : 1].Value, today, weekly ? 7 : 0);
                if (end == null) continue;
                // Weekly labels use the dates of the nightly updates, one day after play.
                var from = weekly && ReadDate(date.Groups[1].Value, end.Value, 0) is DateOnly first
                    ? first.AddDays(-1) : end.Value;
                var to = weekly ? end.Value.AddDays(-1) : end.Value;
                if (from > to || from > today) continue;
                rows.Add(new Bucket(from, to, (long)count, wins.TryGetValue(label, out var rate) && rate is >= 0 and <= 100 ? rate : null,
                    damage.TryGetValue(label, out var avg) && avg >= 0 ? avg : null));
            }
            return rows.OrderBy(bucket => bucket.From).ToArray();

            Dictionary<string, double> Read(string title, string metric)
            {
                var chart = charts.FirstOrDefault(match =>
                    WebUtility.HtmlDecode(match.Groups[1].Value) == $"{title} · per {suffix}");
                var values = new Dictionary<string, double>(StringComparer.Ordinal);
                if (chart == null) return values;
                string separator = $" · {metric}: ";
                foreach (Match point in Regex.Matches(chart.Groups[2].Value, "<title>([^<]*)</title>"))
                {
                    string label = WebUtility.HtmlDecode(point.Groups[1].Value);
                    int index = label.LastIndexOf(separator, StringComparison.Ordinal);
                    if (index < 0) continue;
                    string raw = label[(index + separator.Length)..].TrimEnd('%');
                    if (double.TryParse(raw, NumberStyles.AllowDecimalPoint | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out double value))
                        values[label[..index]] = value;
                }
                return values;
            }
        }

        private static DateOnly? ReadDate(string label, DateOnly today, int futureDays)
        {
            var latest = today.AddDays(futureDays);
            foreach (int year in new[] { latest.Year, latest.Year - 1 })
                if (DateOnly.TryParseExact($"{label} {year}", "d MMM yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None,
                    out var day) && day <= latest) return day;
            return null;
        }

        internal static Summary? Select(Mode[] source, DateOnly today, int days)
        {
            var start = days == 0 ? DateOnly.MinValue : today.AddDays(1 - days);
            var used = new List<Bucket>();
            var counts = new List<ReplayStatsClient.AccountMode>();
            var coverage = new List<HashSet<DateOnly>>();
            foreach (var mode in source)
            {
                var daily = mode.Daily.Where(bucket => bucket.From >= start && bucket.To <= today).ToArray();
                var weekly = days is 0 or > 7
                    ? mode.Weekly.Where(bucket => bucket.From >= start && bucket.To <= today).ToArray() : [];
                var selected = weekly.Concat(daily.Where(bucket =>
                    !weekly.Any(week => week.From <= bucket.From && week.To >= bucket.To))).ToArray();
                if (selected.Length == 0) continue;
                coverage.Add(selected.SelectMany(bucket => Enumerable.Range(0, bucket.To.DayNumber - bucket.From.DayNumber + 1)
                    .Select(offset => bucket.From.AddDays(offset))).ToHashSet());
                used.AddRange(selected);
                var played = selected.Where(bucket => bucket.Battles > 0).ToArray();
                long? Sum(Func<Bucket, double?> metric) => played.All(bucket => metric(bucket).HasValue)
                    ? played.Sum(bucket => (long)Math.Round(bucket.Battles * metric(bucket)!.Value, MidpointRounding.AwayFromZero)) : null;
                // Infer whole wins from the chart's rounded percentage. Keep unknown if a large bucket is ambiguous.
                long? Wins(Bucket bucket)
                {
                    if (bucket.WinRate is not double rate) return null;
                    var min = (long)Math.Ceiling(bucket.Battles * Math.Max(0, rate - .05) / 100 - 1e-8);
                    var max = (long)Math.Floor(bucket.Battles * Math.Min(100, rate + .05) / 100 + 1e-8);
                    return min == max ? min : null;
                }
                var wins = played.Select(Wins).ToArray();
                counts.Add(new ReplayStatsClient.AccountMode(mode.Name, played.Sum(bucket => bucket.Battles),
                    wins.All(value => value.HasValue) ? wins.Sum(value => value!.Value) : -1, Sum(bucket => bucket.Damage), null, null, null));
            }
            if (used.Count == 0) return null;
            var from = used.Min(bucket => bucket.From);
            var to = used.Max(bucket => bucket.To);
            return new Summary(from, to, counts.ToArray(), coverage.Count != Modes.Length ||
                coverage.Any(dates => dates.Count != today.DayNumber - (days == 0 ? from : start).DayNumber + 1));
        }
    }
}
