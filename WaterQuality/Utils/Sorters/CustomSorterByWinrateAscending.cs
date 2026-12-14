using System.Collections;
using WaterQuality.Models;

namespace WaterQuality.Utils.Sorters
{
    internal class CustomSorterByWinrateAscending : IComparer
    {
        public int Compare(object? x, object? y)
        {
            Player? a = x as Player;
            Player? b = y as Player;
            return RosterOrdering.CompareWinrate(a!, b!, ascending: true);
        }
    }
}
