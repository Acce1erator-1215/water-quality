using System.Collections;
using ApeRadar.Models;

namespace ApeRadar.Utils.Sorters
{
    internal class CustomSorterByBattlesDescending : IComparer
    {
        public int Compare(object? x, object? y)
        {
            Player? a = x as Player;
            Player? b = y as Player;
            return b!.Battles.CompareTo(a!.Battles);
        }
    }
}
