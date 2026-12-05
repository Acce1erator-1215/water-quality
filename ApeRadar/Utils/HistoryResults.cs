using System;
using System.Collections.Generic;
using System.Globalization;

namespace ApeRadar.Utils
{
    internal readonly record struct HistoryResults(int Wins, int Losses, int Draws, int Unknown)
    {
        public int Known => Wins + Losses + Draws;
        public int Total => Known + Unknown;
        public double? WinRate => Known == 0 ? null : (double)Wins / Known;

        public static bool IsKnown(string outcome) => outcome is "win" or "loss" or "draw";
        public static bool IsRandom(string? mode) => string.Equals(mode, "pvp", StringComparison.OrdinalIgnoreCase);

        public string Rate(string format) => WinRate?.ToString(format, CultureInfo.CurrentCulture) ?? "—";

        public static DateOnly? Day(string stamp)
        {
            int separator = stamp.IndexOfAny([' ', 'T']);
            return DateOnly.TryParseExact(separator < 0 ? stamp : stamp[..separator],
                ["yyyy-MM-dd", "dd.MM.yyyy"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day : null;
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
