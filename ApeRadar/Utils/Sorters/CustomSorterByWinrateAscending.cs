using System.Collections;
using ApeRadar.Models;

namespace ApeRadar.Utils.Sorters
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
