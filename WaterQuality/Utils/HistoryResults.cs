using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace WaterQuality.Utils
{
    internal readonly record struct HistoryResults(int Wins, int Losses, int Draws, int Unknown)
    {
        public int Known => Wins + Losses + Draws;
        public int Total => Known + Unknown;
        public double? WinRate => Known == 0 ? null : (double)Wins / Known;

        public static bool IsKnown(string outcome) => outcome is "win" or "loss" or "draw";
        public static bool IsRandom(string? mode) => string.Equals(mode, "pvp", StringComparison.OrdinalIgnoreCase);

        internal static string ModeBucket(string? mode) =>
            string.IsNullOrWhiteSpace(mode) ? "unknown" : IsRandom(mode) ? "pvp" : "other";

        internal static bool MatchesFilters(string? mode, string outcome, string? modeFilter, string? outcomeFilter) =>
            (modeFilter == null || ModeBucket(mode) == modeFilter) &&
            (outcomeFilter == null || (IsKnown(outcome) ? outcome : "unknown") == outcomeFilter);

        internal static bool MatchesSearch(string[] fields, string[] terms) =>
            terms.All(term => fields.Any(field => field.Contains(term, StringComparison.CurrentCultureIgnoreCase)));

        public string Rate(string format) => WinRate?.ToString(format, CultureInfo.CurrentCulture) ?? "—";

        internal const string DateFormat = "yyyy.MM.dd";
        internal const string TimestampFormat = DateFormat + " HH:mm:ss";

        public static DateTime? Timestamp(string stamp) => NativeStatistics.HistoryDate(stamp, full: true) is >= 0 and var ticks
            ? new DateTime(ticks) : DateTime.TryParseExact(stamp,
                ["yyyy-MM-dd HH:mm:ss", "dd.MM.yyyy HH:mm:ss", "yyyy-MM-dd'T'HH:mm:ss", TimestampFormat],
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;

        public static string DisplayStamp(string stamp) => Timestamp(stamp)?.ToString(TimestampFormat, CultureInfo.InvariantCulture) ??
            Day(stamp)?.ToString(DateFormat, CultureInfo.InvariantCulture) ?? stamp;

        internal static (string Stamp, string Player) MatchKey(string stamp, string player) =>
            (Timestamp(stamp)?.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) ?? stamp, player.ToUpperInvariant());

        public static DateOnly? Day(string stamp)
        {
            if (NativeStatistics.HistoryDate(stamp, full: false) is >= 0 and var day)
                return DateOnly.FromDayNumber((int)day);
            int separator = stamp.IndexOfAny([' ', 'T']);
            return DateOnly.TryParseExact(separator < 0 ? stamp : stamp[..separator],
                ["yyyy-MM-dd", "dd.MM.yyyy", DateFormat], CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;
        }

        public static HistoryResults Count(IEnumerable<string> outcomes)
        {
            int wins = 0, losses = 0, draws = 0, unknown = 0;
            foreach (var outcome in outcomes)
            {
                switch (outcome)
                {
                    case "win": wins++; break;
                    case "loss": losses++; break;
                    case "draw": draws++; break;
                    default: unknown++; break;
                }
            }
            return new HistoryResults(wins, losses, draws, unknown);
        }
    }
}
