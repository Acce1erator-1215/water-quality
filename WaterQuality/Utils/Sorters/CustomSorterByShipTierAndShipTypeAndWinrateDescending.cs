using WaterQuality.Models;
using System.Collections;

namespace WaterQuality.Utils.Sorters
{
    internal class CustomSorterByShipTierAndShipTypeAndWinrateDescending : IComparer
    {
        public int Compare(object? x, object? y)
        {
            Player? a = x as Player;
            Player? b = y as Player;
            return a!.ShipTier != b!.ShipTier ? b.ShipTier - a.ShipTier : a.ShipType != b.ShipType ? a.ShipType.CompareTo(b.ShipType) : RosterOrdering.CompareWinrate(a!, b!, ascending: false);
        }
    }
}
