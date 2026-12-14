using System;
using System.Collections.Generic;
using System.Linq;
using WaterQuality.Models;

namespace WaterQuality.Utils
{
    internal static class RosterOrdering
    {
        public static List<T> GroupShips<T>(IEnumerable<T> sorted, Func<T, string?> shipKey)
        {
            var groups = new List<List<T>>();
            var byShip = new Dictionary<string, List<T>>(StringComparer.OrdinalIgnoreCase);
            foreach (T row in sorted)
            {
                string? key = shipKey(row);
                if (string.IsNullOrWhiteSpace(key))
                {
                    groups.Add(new List<T> { row });
                    continue;
                }
                if (!byShip.TryGetValue(key, out var group))
                {
                    group = new List<T>();
                    byShip.Add(key, group);
                    groups.Add(group);
                }
                group.Add(row);
            }
            return groups.SelectMany(group => group).ToList();
        }

        public static string? ShipKey(string? id, string? name) =>
            id is not (null or "" or "-1" or "0") ? id :
            ShipInfoUtils.HasRecordedName(name) ? ShipInfoUtils.FindArchivedShipId(name!) ?? name : null;

        public static int CompareWinrate(Player first, Player second, bool ascending)
        {
            bool weighted = Properties.Settings.Default.WinrateTypeUsed != 0;
            double a = weighted ? first.WeightedWinrate : first.AccountWinrate;
            double b = weighted ? second.WeightedWinrate : second.AccountWinrate;
            if (!double.IsFinite(a) || a < 0) return double.IsFinite(b) && b >= 0 ? 1 : 0;
            if (!double.IsFinite(b) || b < 0) return -1;
            return ascending ? a.CompareTo(b) : b.CompareTo(a);
        }
    }
}
