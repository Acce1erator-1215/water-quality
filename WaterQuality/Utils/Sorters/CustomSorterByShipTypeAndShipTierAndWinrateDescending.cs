using System.Collections;
using WaterQuality.Models;

namespace WaterQuality.Utils.Sorters
{
    internal class CustomSorterByShipTypeAndShipTierAndWinrateDescending : IComparer
    {
        public int Compare(object? x, object? y)
        {
            Player? a = x as Player;
            Player? b = y as Player;
            return a!.ShipType != b!.ShipType ? a.ShipType.CompareTo(b.ShipType) : a!.ShipTier != b!.ShipTier ? b.ShipTier - a.ShipTier : RosterOrdering.CompareWinrate(a!, b!, ascending: false);
        }
    }
}
