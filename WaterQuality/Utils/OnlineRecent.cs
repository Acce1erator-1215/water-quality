using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace WaterQuality.Utils
{
    // Battle Intel publishes nightly results in its public player trend charts.
    internal static class OnlineRecent
    {
        internal sealed record Bucket(DateOnly From, DateOnly To, long Battles, double? WinRate, double? Damage);
        internal sealed record ShipRow(string Id, long Battles, long? Frags);
        internal sealed record ShipTrend(string Id, Bucket[] Daily, Bucket[] Weekly);
        internal sealed record Mode(string Name, Bucket[] Daily, Bucket[] Weekly,
            ShipRow[]? DailyShips = null, ShipRow[]? WeeklyShips = null, ShipTrend[]? Trends = null);
        internal sealed record Summary(DateOnly From, DateOnly To, ReplayStatsClient.AccountMode[] Modes,
            bool Partial, ReplayStatsClient.ShipMode[] Ships, int CompleteDays,
            IReadOnlyDictionary<string, Bucket[]> ModeIntervals,
            IReadOnlyDictionary<(string Mode, string ShipId), Bucket[]> ShipIntervals);
        internal sealed record ExperienceLabels(IReadOnlyDictionary<string, string> ByMode, IReadOnlyDictionary<string, string> ByShip,
            ReplayPostBattle.ParticipantExperience[] Matched);
        private static readonly string[] Modes = ["pvp_solo", "pvp_div2", "pvp_div3"];
        private static readonly TimeZoneInfo NightlyUpdateZone = TimeZoneInfo.FindSystemTimeZoneById("W. Europe Standard Time");
        private static readonly HttpClient Client = new(new HttpClientHandler { MaxConnectionsPerServer = 6 })
            { Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = 2_000_000 };
        private static readonly SemaphoreSlim ActiveRequests = new(6);

        static OnlineRecent() => Client.DefaultRequestHeaders.UserAgent.ParseAdd("WaterQuality/" + ApplicationUpdate.Current);

        internal static async Task<Mode[]> Load(string id, DateOnly today, CancellationToken token, bool includeShips = true)
        {
            if (WoWsNumbers.AccountId(id) != id) return [];

            async Task<Mode> ReadMode(string mode)
            {
                var root = $"https://api.battleintel.net/GlobalReports/Player/{id}";
                var pages = await Task.WhenAll(ReadPage($"{root}?mode={mode}&period=day", token),
                    ReadPage($"{root}?mode={mode}&period=week", token)).ConfigureAwait(false);
                var daily = Parse(pages[0], today, false);
                var weekly = Parse(pages[1], today, true);
                var dailyShips = ParseShips(pages[0]);
                var weeklyShips = ParseShips(pages[1]);
                return new Mode(mode, daily, weekly, dailyShips, weeklyShips);
            }

            var history = await Task.WhenAll(Modes.Select(ReadMode)).ConfigureAwait(false);
            return includeShips ? await LoadShips(id, history, today, token).ConfigureAwait(false) : history;
        }

        internal static async Task<Mode[]> LoadShips(string id, Mode[] history, DateOnly today, CancellationToken token)
        {
            if (WoWsNumbers.AccountId(id) != id) return history;
            return await Task.WhenAll(history.Select(async mode =>
            {
                var candidates = (mode.DailyShips ?? []).Concat(mode.WeeklyShips ?? []).DistinctBy(ship => ship.Id);
                var trends = await Task.WhenAll(candidates.Select(async ship =>
                {
                    var page = await ReadPage($"https://api.battleintel.net/GlobalReports/Player/{id}/Ship/{ship.Id}?mode={mode.Name}", token)
                        .ConfigureAwait(false);
                    return new ShipTrend(ship.Id, Parse(page, today, false), Parse(page, today, true));
                })).ConfigureAwait(false);
                return mode with { Trends = trends };
            })).ConfigureAwait(false);
        }

        private static async Task<string> ReadPage(string url, CancellationToken token)
        {
            for (int attempt = 0; ; attempt++)
            {
                await ActiveRequests.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    long started = Stopwatch.GetTimestamp();
                    var native = await NativeStatsHttp.Request(url, NativeStatsHttp.Service.OnlineRecent,
                        Client.DefaultRequestHeaders.UserAgent.ToString(), token).ConfigureAwait(false);
                    using var response = await NativeStatsHttp.CompleteGet(Client, url, HttpCompletionOption.ResponseContentRead, native, started, token)
                        .ConfigureAwait(false);
                    response.EnsureSuccessStatusCode();
                    return await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
                }
                catch (Exception ex) when (!token.IsCancellationRequested && ex is HttpRequestException or OperationCanceledException)
                {
                    if (attempt > 0 || ex is HttpRequestException http && (int?)http.StatusCode is >= 400 and < 500 and not 429)
                    {
                        LogUtils.WriteError("Online recent player history", ex);
                        return "";
                    }
                }
                finally { ActiveRequests.Release(); }
                await Task.Delay(450, token).ConfigureAwait(false);
            }
        }

        internal sealed record MonthlyShip(string Id, DateOnly Month, long Battles, long Wins, long AvgDamage, long Frags);

        // The monthly card covers all modes. Only use rows whose complete sample is accounted for.
        internal static async Task<MonthlyShip[]> LoadMonths(string id, Mode[] modes, CancellationToken token)
        {
            if (WoWsNumbers.AccountId(id) != id) return [];
            var months = modes.SelectMany(mode => mode.Weekly).Where(row => row.Battles > 0)
                .Select(row => row.To.AddDays(1)).Select(day => new DateOnly(day.Year, day.Month, 1))
                .Distinct().OrderDescending().Take(3);
            var cards = await Task.WhenAll(months.Select(async month =>
            {
                string key = month.ToString("yyyy-MM", CultureInfo.InvariantCulture);
                string page = await ReadPage($"https://api.battleintel.net/GlobalReports/Player/{id}/Month/{key}", token)
                    .ConfigureAwait(false);
                try { return ParseMonth(page, id, month); }
                catch (RegexMatchTimeoutException) { return Array.Empty<MonthlyShip>(); }
            })).ConfigureAwait(false);
            return cards.SelectMany(card => card).ToArray();
        }

        internal static MonthlyShip[] ParseMonth(string html, string id, DateOnly month)
        {
            var title = month.ToString("MMMM yyyy", CultureInfo.InvariantCulture);
            if (!html.Contains(title + " | Battle Intel</title>", StringComparison.Ordinal)) return [];
            var rows = new List<MonthlyShip>();
            var timeout = TimeSpan.FromSeconds(1);
            foreach (Match line in Regex.Matches(html, @"<tr>.*?</tr>", RegexOptions.Singleline, timeout))
            {
                var ship = Regex.Match(line.Value, $@"/GlobalReports/Player/{id}/Ship/(\d+)""").Groups[1].Value;
                if (WoWsNumbers.UInt32Id(ship) != ship) continue;
                var cells = Regex.Matches(line.Value, @"<td>(.*?)</td>", RegexOptions.Singleline, timeout)
                    .Select(cell => cell.Groups[1].Value).ToArray();
                if (cells.Length != 8) continue;
                static string Plain(string value) => Regex.Replace(value, "<[^>]*>", "").Trim();
                var exact = Regex.Match(cells[5], @"title=""([0-9,]+)""").Groups[1].Value;
                if (!long.TryParse(cells[2], out var count) || count is <= 0 or > 100000 ||
                    !double.TryParse(Plain(cells[3]).TrimEnd('%'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var wr) ||
                    !long.TryParse(exact.Length > 0 ? exact : Plain(cells[5]), NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var damage) ||
                    !double.TryParse(Plain(cells[6]), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var frags) ||
                    wr is < 0 or > 100 || damage is < 0 or > 10000000 || frags is < 0 or > 100 ||
                    WholeCount(count, wr / 100, .00005) is not long wins || WholeCount(count, frags, .005) is not long kills) continue;
                rows.Add(new(ship, month, count, wins, damage, kills));
            }
            return rows.ToArray();
        }

        internal static Summary? FillMonthFrags(Summary? summary, MonthlyShip[] cards)
        {
            if (summary == null || cards.Length == 0) return summary;
            var ships = summary.Ships.Select(ship =>
            {
                var row = ship.Stats;
                if (row.Frags != null || row.Damage == null ||
                    !summary.ShipIntervals.TryGetValue((row.Mode, ship.ShipId), out var buckets)) return ship;
                var matches = cards.Where(card => card.Id == ship.ShipId && card.Battles == row.Battles &&
                    card.Wins == row.Wins && Math.Abs(row.Damage.Value - card.AvgDamage * row.Battles) <= row.Battles &&
                    buckets.Where(bucket => bucket.Battles > 0).All(bucket => bucket.From.AddDays(1) >= card.Month &&
                        bucket.To.AddDays(1) < card.Month.AddMonths(1))).ToArray();
                return matches.Length == 1 ? ship with { Stats = row with { Frags = matches[0].Frags } } : ship;
            }).ToArray();
            return summary with { Ships = ships };
        }

        internal static ShipRow[] ParseShips(string html)
        {
            var table = Regex.Matches(html, @"<table\b[^>]*>(.*?)</table>", RegexOptions.Singleline, TimeSpan.FromSeconds(2))
                .Cast<Match>().FirstOrDefault(entry => entry.Value.Contains("Avg Frags", StringComparison.Ordinal) &&
                    entry.Value.Contains("/GlobalReports/Ship/", StringComparison.Ordinal));
            if (table == null) return [];
            var headers = Regex.Matches(table.Value, @"<th\b[^>]*>(.*?)</th>", RegexOptions.Singleline)
                .Select(cell => Plain(cell.Groups[1].Value)).ToArray();
            int battles = Array.IndexOf(headers, "Battles");
            int frags = Array.IndexOf(headers, "Avg Frags");
            if (battles < 0 || frags < 0) return [];
            var ships = new List<ShipRow>();
            foreach (Match row in Regex.Matches(table.Value, @"<tr\b[^>]*>(.*?)</tr>", RegexOptions.Singleline))
            {
                var id = Regex.Match(row.Value, @"/GlobalReports/Ship/(\d+)").Groups[1].Value;
                if (WoWsNumbers.UInt32Id(id) != id) continue;
                var cells = Regex.Matches(row.Value, @"<td\b[^>]*>(.*?)</td>", RegexOptions.Singleline)
                    .Select(cell => Plain(cell.Groups[1].Value)).ToArray();
                if (cells.Length <= Math.Max(battles, frags) || !long.TryParse(cells[battles], NumberStyles.AllowThousands,
                    CultureInfo.InvariantCulture, out long count) || count <= 0) continue;
                long? kills = double.TryParse(cells[frags], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double rate)
                    ? WholeCount(count, rate, .005) : null;
                ships.Add(new ShipRow(id, count, kills));
            }
            return ships.DistinctBy(ship => ship.Id).ToArray();

            static string Plain(string cell) => WebUtility.HtmlDecode(Regex.Replace(cell, "<[^>]*>", "")).Trim();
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

        internal static Summary? Select(Mode[] source, DateOnly today, int days, DateOnly? before = null)
        {
            var start = days == 0 ? DateOnly.MinValue : today.AddDays(1 - days);
            var used = new List<Bucket>();
            var counts = new List<ReplayStatsClient.AccountMode>();
            var ships = new List<ReplayStatsClient.ShipMode>();
            var coverage = new List<HashSet<DateOnly>>();
            var modeIntervals = new Dictionary<string, Bucket[]>();
            var shipIntervals = new Dictionary<(string, string), Bucket[]>();
            foreach (var mode in source)
            {
                var daily = mode.Daily.Where(bucket => bucket.From >= start && bucket.To <= today && (before == null || bucket.To < before)).ToArray();
                var weekly = days is 0 or > 7
                    ? mode.Weekly.Where(bucket => bucket.From >= start && bucket.To <= today && (before == null || bucket.To < before)).ToArray() : [];
                var selected = weekly.Concat(daily.Where(bucket =>
                    !weekly.Any(week => week.From <= bucket.From && week.To >= bucket.To))).ToArray();
                if (selected.Length == 0) continue;
                coverage.Add(selected.SelectMany(bucket => Enumerable.Range(0, bucket.To.DayNumber - bucket.From.DayNumber + 1)
                    .Select(offset => bucket.From.AddDays(offset))).ToHashSet());
                used.AddRange(selected);
                modeIntervals[mode.Name] = selected;
                var total = Aggregate(mode.Name, selected);
                var matched = new List<(ReplayStatsClient.ShipMode Ship, Bucket[] Intervals)>();
                foreach (var trend in mode.Trends ?? [])
                {
                    var shipBuckets = selected.Select(interval =>
                        (weekly.Contains(interval) ? trend.Weekly : trend.Daily).FirstOrDefault(bucket =>
                            interval.From == bucket.From && interval.To == bucket.To)).OfType<Bucket>().ToArray();
                    var stats = Aggregate(mode.Name, shipBuckets);
                    if (stats.Battles <= 0) continue;
                    // A period-wide frags average is usable only when all its battles are in the selected buckets.
                    long? Frags(ShipRow[]? rows, Bucket[] chart)
                    {
                        var summary = rows?.FirstOrDefault(row => row.Id == trend.Id);
                        if (summary?.Frags == null || summary.Battles != stats.Battles ||
                            chart.Sum(bucket => bucket.Battles) != stats.Battles) return null;
                        return chart.Where(bucket => bucket.Battles > 0).All(bucket =>
                            shipBuckets.Any(used => used.From == bucket.From && used.To == bucket.To)) ? summary.Frags : null;
                    }
                    var frags = Frags(mode.DailyShips, trend.Daily) ?? Frags(mode.WeeklyShips, trend.Weekly);
                    matched.Add((new ReplayStatsClient.ShipMode(trend.Id, stats with { Frags = frags }), shipBuckets));
                }
                if (matched.Sum(item => item.Ship.Stats.Battles) <= total.Battles)
                {
                    foreach (var (ship, intervals) in matched)
                    {
                        ships.Add(ship);
                        shipIntervals[(mode.Name, ship.ShipId)] = intervals;
                    }
                }
                counts.Add(total);
            }
            if (used.Count == 0) return null;
            var from = used.Min(bucket => bucket.From);
            var to = used.Max(bucket => bucket.To);
            int completeDays = coverage.Count == Modes.Length ? coverage[0].Count(day => coverage.All(dates => dates.Contains(day))) : 0;
            return new Summary(from, to, counts.ToArray(), coverage.Count != Modes.Length ||
                completeDays != today.DayNumber - (days == 0 ? from : start).DayNumber + 1, ships.ToArray(), completeDays,
                modeIntervals, shipIntervals);
        }

        internal static Summary? EarlierHistory(Mode[] source, DateOnly today, int days, DateTimeOffset boundary)
        {
            // Discard the entire nightly bucket crossing the other provider's baseline.
            return Select(source, today, days, PlayedDay(boundary));
        }

        internal static int UncoveredReplays(Summary summary, ReplayPostBattle.ParticipantExperience[] replays) =>
            Outside(summary, replays).Length;

        internal static ReplayPostBattle.ParticipantExperience[] Outside(Summary summary, ReplayPostBattle.ParticipantExperience[] replays) =>
            replays.DistinctBy(replay => replay.ArenaId).Where(replay =>
            {
                if (replay.PlayedAt is not DateTimeOffset time) return false;
                DateOnly day = PlayedDay(time);
                var intervals = replay.Mode is string mode ? summary.ModeIntervals.GetValueOrDefault(mode) ?? [] :
                    summary.ModeIntervals.Values.SelectMany(rows => rows);
                return intervals.All(interval => day < interval.From || day > interval.To);
            }).ToArray();

        // A shorter saved interval can still cover every game on a particular ship.
        // Match its counters against the chart instead of appending the same games again.
        internal static Summary? FillSnapshot(Summary? history, PlayerReports.Recent? snapshot, string? id,
            DateTimeOffset now, YuyukoHistory.Period? newer = null)
        {
            if (history == null || snapshot is not { HasTime: true } || snapshot.Totals.Hidden ||
                snapshot.Totals.Id != id || snapshot.To != now || snapshot.From >= now || PlayedDay(snapshot.From) > history.To)
                return history;
            var saved = snapshot.Totals.Ships.ToDictionary(s => (s.Stats.Mode, s.ShipId), s => s.Stats);
            var excluded = newer?.Ships.Select(s => (s.Stats.Mode, s.ShipId)).ToHashSet();
            var ships = history.Ships.Select(ship =>
            {
                var row = ship.Stats;
                var key = (row.Mode, ship.ShipId);
                if (excluded?.Contains(key) == true || !saved.TryGetValue(key, out var match) ||
                    row.Battles != match.Battles || row.Wins != match.Wins ||
                    row.Damage is not long damage || match.Damage is not long actual || Math.Abs(actual - damage) > row.Battles ||
                    row.Frags.HasValue && row.Frags != match.Frags ||
                    !history.ShipIntervals.TryGetValue(key, out var periods) ||
                    !periods.Any(p => p.Battles > 0 && p.To >= PlayedDay(snapshot.From))) return ship;
                return ship with { Stats = row with { Frags = row.Frags ?? match.Frags,
                    Planes = row.Planes ?? match.Planes, Xp = row.Xp ?? match.Xp } };
            }).ToArray();
            return history with { Ships = ships };
        }

        internal static Summary? BeforeSnapshot(Mode[] source, Summary complete, DateOnly today, int days,
            PlayerReports.Recent? delta)
        {
            if (delta is not { HasTime: true } || delta.Totals.Hidden) return null;
            var prior = EarlierHistory(source, today, days, delta.From);
            if (prior == null || !CanAppend(prior, delta) || !prior.Modes.Any(m => m.Battles > 0)) return null;
            // Drop overlapping nightly buckets only if the snapshot covers at least as many
            // battles in every division. Don't drop an earlier week just to get better XP.
            foreach (var mode in complete.Modes)
            {
                var before = prior.Modes.FirstOrDefault(m => m.Mode == mode.Mode)?.Battles ?? 0;
                var after = delta.Totals.Modes.FirstOrDefault(m => m.Mode == mode.Mode)?.Battles ?? 0;
                if (before + after < mode.Battles) return null;
            }
            return prior;
        }

        internal static bool CanAppend(Summary history, PlayerReports.Recent? delta)
        {
            if (delta is not { HasTime: true } || PlayedDay(delta.From) <= history.To) return false;
            var modes = delta.Totals.Modes.Where(row => row.Mode != "pvp" && row.Battles > 0).ToArray();
            return modes.Length > 0 && modes.Sum(row => row.Battles) == delta.Totals.Modes.First(row => row.Mode == "pvp").Battles &&
                modes.All(row => delta.Totals.Ships.Where(ship => ship.Stats.Mode == row.Mode)
                    .Sum(ship => ship.Stats.Battles) == row.Battles);
        }

        private static DateOnly PlayedDay(DateTimeOffset time) =>
            DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(time, NightlyUpdateZone).DateTime.AddHours(-3));

        internal static ExperienceLabels ReplayExperience(Summary summary, ReplayPostBattle.ParticipantExperience[] replays)
        {
            // Battle Intel's daily charts use the preceding play date for the 03:00 Berlin snapshot.
            var dated = replays.Where(replay => replay.PlayedAt.HasValue && replay.Mode != null).DistinctBy(replay => replay.ArenaId)
                .Select(replay => (Replay: replay, Day: PlayedDay(replay.PlayedAt!.Value)))
                .ToLookup(item => item.Replay.Mode!);
            var byMode = new Dictionary<string, string>();
            var byShip = new Dictionary<string, string>();
            var modeSamples = new Dictionary<string, (ReplayPostBattle.ParticipantExperience Replay, DateOnly Day)[]>();
            foreach (var row in summary.Modes.Where(row => row.Battles > 0))
            {
                var samples = InIntervals(dated[row.Mode], summary.ModeIntervals[row.Mode]).ToArray();
                modeSamples[row.Mode] = samples;
                if (samples.Length > 0)
                    byMode[row.Mode] = ReplayPostBattle.SampleLabel(samples.Select(item => item.Replay).ToArray(), row.Battles);
            }
            var verified = new List<ReplayPostBattle.ParticipantExperience>();
            foreach (var group in summary.Ships.GroupBy(ship => ship.ShipId))
            {
                var samples = group.SelectMany(row => InIntervals(
                    modeSamples[row.Stats.Mode].Where(item => item.Replay.ShipId == row.ShipId),
                    summary.ShipIntervals[(row.Stats.Mode, row.ShipId)])).Select(item => item.Replay).ToArray();
                verified.AddRange(samples);
                if (samples.Length > 0) byShip[group.Key] = ReplayPostBattle.SampleLabel(samples, group.Sum(row => row.Stats.Battles));
            }
            verified.AddRange(modeSamples.Values.SelectMany(samples => samples).Select(item => item.Replay)
                .Where(row => !summary.ShipIntervals.ContainsKey((row.Mode!, row.ShipId))));
            return new(byMode, byShip, verified.ToArray());

            static IEnumerable<(ReplayPostBattle.ParticipantExperience Replay, DateOnly Day)> InIntervals(
                IEnumerable<(ReplayPostBattle.ParticipantExperience Replay, DateOnly Day)> data, Bucket[] intervals)
            {
                var samples = data.ToArray();
                foreach (var interval in intervals.Where(interval => interval.Battles > 0))
                {
                    var matched = samples.Where(item => item.Day >= interval.From && item.Day <= interval.To).ToArray();
                    if (matched.Length <= interval.Battles)
                        foreach (var item in matched) yield return item;
                }
            }
        }

        internal static bool PreferOnline(PlayerReports.Recent? snapshots, Summary? online)
        {
            if (online == null) return false;
            if (snapshots == null) return true;
            long snapshotBattles = snapshots.Totals.Modes.First(row => row.Mode == "pvp").Battles;
            long onlineBattles = online.Modes.Sum(row => row.Battles);
            if (snapshotBattles > 0 && snapshotBattles >= onlineBattles) return false;
            if (!snapshots.PartialWindow) return false;
            if (onlineBattles > 0 && snapshotBattles == 0) return true;
            var localDays = snapshots.To - snapshots.From;
            return TimeSpan.FromDays(online.CompleteDays) > localDays ||
                onlineBattles > snapshotBattles && online.From < DateOnly.FromDateTime(snapshots.From.LocalDateTime);
        }

        private static ReplayStatsClient.AccountMode Aggregate(string mode, Bucket[] buckets)
        {
            var played = buckets.Where(bucket => bucket.Battles > 0).ToArray();
            var wins = played.Select(bucket => bucket.WinRate is double rate ?
                WholeCount(bucket.Battles, rate / 100, .0005) : null).ToArray();
            long? damage = played.All(bucket => bucket.Damage.HasValue)
                ? played.Sum(bucket => (long)Math.Round(bucket.Battles * bucket.Damage!.Value)) : null;
            return new(mode, played.Sum(bucket => bucket.Battles),
                wins.All(value => value.HasValue) ? wins.Sum(value => value!.Value) : -1, damage, null, null, null);
        }

        private static long? WholeCount(long battles, double average, double uncertainty)
        {
            var min = (long)Math.Ceiling(battles * Math.Max(0, average - uncertainty) - 1e-8);
            var max = (long)Math.Floor(battles * (average + uncertainty) + 1e-8);
            return min == max ? min : null;
        }
    }
}
