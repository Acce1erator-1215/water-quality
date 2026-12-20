using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;

namespace WaterQuality.Utils
{
    // Battle Intel publishes nightly results in its public player trend charts.
    internal static partial class OnlineRecent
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
        private static readonly TimeZoneInfo NightlyUpdateZone = TimeZoneInfo.FindSystemTimeZoneById("W. Europe Standard Time");
        private static readonly HttpClient Client = new(new HttpClientHandler { MaxConnectionsPerServer = 6 })
            { Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = 2_000_000 };

        static OnlineRecent() => Client.DefaultRequestHeaders.UserAgent.ParseAdd("WaterQuality/" + ApplicationUpdate.Current);

        internal sealed record MonthlyShip(string Id, DateOnly Month, long Battles, long Wins, long AvgDamage, long Frags);

        internal static MonthlyShip[] ParseMonth(string html, string id, DateOnly month) =>
            NativeStatistics.BattleIntelMonth(html, id, month) ?? [];

        internal static Summary? FillMonthFrags(Summary? summary, MonthlyShip[] cards) =>
            summary == null || cards.Length == 0 ? summary :
                NativeStatistics.RecentMonthFrags(summary, cards) ?? summary;

        internal static ShipRow[] ParseShips(string html) =>
            NativeStatistics.BattleIntelShipRows(html) ?? [];

        internal static Bucket[] Parse(string html, DateOnly today, bool weekly) =>
            NativeStatistics.BattleIntelChart(html, today, weekly) ?? [];

        internal static Summary? Select(Mode[] source, DateOnly today, int days, DateOnly? before = null)
        {
            if (NativeStatistics.TryOnlineRecent(source, today, days, before, out var result))
                return result;
            LogUtils.WriteInfo("Public recent history projection unavailable; other history sources remain available.");
            return null;
        }

        internal static Summary? EarlierHistory(Mode[] source, DateOnly today, int days, DateTimeOffset boundary)
        {
            // Discard the entire nightly bucket crossing the other provider's baseline.
            return Select(source, today, days, PlayedDay(boundary));
        }

        internal static int UncoveredReplays(Summary summary, ReplayPostBattle.ParticipantExperience[] replays) =>
            Outside(summary, replays).Length;

        internal static ReplayPostBattle.ParticipantExperience[] Outside(Summary summary, ReplayPostBattle.ParticipantExperience[] replays) =>
            NativeStatistics.RecentReplayMatches(summary, replays, coverageOnly: true) is { } result
                ? result.Outside.Select(index => replays[index]).ToArray() : [];

        // A shorter saved interval can still cover every game on a particular ship.
        // Match its counters against the chart instead of appending the same games again.
        internal static Summary? FillSnapshot(Summary? history, PlayerReports.Recent? snapshot, string? id,
            DateTimeOffset now, YuyukoHistory.Period? newer = null)
        {
            if (history == null || snapshot is not { HasTime: true } || snapshot.Totals.Hidden ||
                snapshot.Totals.Id != id || snapshot.To != now || snapshot.From >= now || PlayedDay(snapshot.From) > history.To)
                return history;
            return NativeStatistics.RecentSavedCounters(history, snapshot.Totals.Ships, newer?.Ships, PlayedDay(snapshot.From))
                ?? history;
        }

        internal static Summary? BeforeSnapshot(Mode[] source, Summary complete, DateOnly today, int days,
            PlayerReports.Recent? delta)
        {
            if (delta is not { HasTime: true } || delta.Totals.Hidden) return null;
            var prior = EarlierHistory(source, today, days, delta.From);
            if (prior == null || !CanAppend(prior, delta)) return null;
            return NativeStatistics.RecentKeepsEarlier(complete, prior, delta) == true ? prior : null;
        }

        internal static bool CanAppend(Summary history, PlayerReports.Recent? delta)
        {
            if (delta is not { HasTime: true } || PlayedDay(delta.From) <= history.To) return false;
            return NativeStatistics.RecentCanAppend(delta.Totals) == true;
        }

        internal static DateOnly PlayedDay(DateTimeOffset time) =>
            DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(time, NightlyUpdateZone).DateTime.AddHours(-3));

        internal static ExperienceLabels ReplayExperience(Summary summary, ReplayPostBattle.ParticipantExperience[] replays)
        {
            var reply = NativeStatistics.RecentReplayMatches(summary, replays, coverageOnly: false);
            if (reply == null) return new(new Dictionary<string, string>(), new Dictionary<string, string>(), []);
            ReplayPostBattle.ParticipantExperience[] Read(int[] indexes) => indexes.Select(index => replays[index]).ToArray();
            Dictionary<string, string> Labels(NativeStatistics.RecentSamples[] groups) => groups.ToDictionary(
                group => group.Name, group => ReplayPostBattle.SampleLabel(Read(group.Indexes), group.Battles));
            return new(Labels(reply.Modes), Labels(reply.Ships), Read(reply.Matched));
        }

        internal static bool PreferOnline(PlayerReports.Recent? snapshots, Summary? online)
        {
            if (online == null) return false;
            if (snapshots == null) return true;
            return NativeStatistics.RecentPreferOnline(snapshots, online) == true;
        }
    }
}
