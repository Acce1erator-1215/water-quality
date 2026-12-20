using System.Linq;
using WaterQuality.Utils;
using LiveChartsCore.Defaults;
using System;
using System.Collections.Generic;

namespace WaterQuality.Models
{
    internal class Battlefield
    {
        public string BattleType { get; set; }
        public DateTimeOffset BattleStartTime { get; set; }
        public double AllyAvgAccountWinrate { get; set; }
        public double EnemyAvgAccountWinrate { get; set; }
        public double AllyAvgWeightedWinrate { get; set; }
        public double EnemyAvgWeightedWinrate { get; set; }
        public double AllyAvgBattleCount { get; set; }
        public double EnemyAvgBattleCount { get; set; }

        public double AllyAvgDamage => Average(Allies.Where(p => p.Battles > 0), p => p.AccountAvgDamage);
        public double EnemyAvgDamage => Average(Enemies.Where(p => p.Battles > 0), p => p.AccountAvgDamage);
        private static double Average(IEnumerable<Player> team, Func<Player, double> metric) =>
            team.Select(metric).Where(value => value >= 0 && double.IsFinite(value)).DefaultIfEmpty(-1).Average();

        public List<Player> Allies { get; set; }
        public List<Player> Enemies { get; set; }


        private int SortPlayersByWinrateAscending(Player? a, Player? b)
        {
            return RosterOrdering.CompareWinrate(a!, b!, ascending: true);
        }

        private int SortPlayersByWinrateDescending(Player? a, Player? b)
        {
            return RosterOrdering.CompareWinrate(a!, b!, ascending: false);
        }

        private int SortPlayersByShipTypeAndWinrateDescending(Player? a, Player? b)
        {
            return a!.ShipType != b!.ShipType ? a.ShipType.CompareTo(b.ShipType) : SortPlayersByWinrateDescending(a, b);
        }

        private int SortPlayersByShipTypeAndShipTierAndWinrateDescending(Player? a, Player? b)
        {
            return a!.ShipType != b!.ShipType ? a.ShipType.CompareTo(b.ShipType) : a!.ShipTier != b!.ShipTier ? b.ShipTier - a.ShipTier : SortPlayersByWinrateDescending(a, b);
        }

        private int SortPlayersByShipTierAndWinrateDescending(Player? a, Player? b)
        {
            return a!.ShipTier != b!.ShipTier ? b.ShipTier - a.ShipTier : SortPlayersByWinrateDescending(a, b);
        }

        private int SortPlayersByShipTierAndShipTypeAndWinrateDescending(Player? a, Player? b)
        {
            return a!.ShipTier != b!.ShipTier ? b.ShipTier - a.ShipTier : a.ShipType != b.ShipType ? a.ShipType.CompareTo(b.ShipType) : SortPlayersByWinrateDescending(a, b);
        }

        private void SortPlayers(List<Player?> playerList, int sortBy)
        {
            playerList.Sort(sortBy switch
            {
                0 => SortPlayersByShipTypeAndShipTierAndWinrateDescending,
                1 => SortPlayersByShipTierAndShipTypeAndWinrateDescending,
                2 => SortPlayersByShipTypeAndWinrateDescending,
                3 => SortPlayersByShipTierAndWinrateDescending,
                4 => SortPlayersByWinrateDescending,
                5 => SortPlayersByWinrateAscending,
                _ => throw new ArgumentException(),
            });
        }

        private static bool ComparePlayers(Player a, Player b, int compareBy)
        {
            return compareBy switch
            {
                0 => a.ShipType == b.ShipType && a.ShipTier == b.ShipTier,
                1 => a.ShipType == b.ShipType && a.ShipTier == b.ShipTier,
                2 => a.ShipType == b.ShipType,
                3 => a.ShipTier == b.ShipTier,
                4 => throw new ArgumentException(),
                5 => throw new ArgumentException(),
                _ => throw new ArgumentException(),
            };
        }
        private static ObservablePoint[] KernelDensityEstimation(double[] data, double MAX, double MIN, double sigma, int nsteps)
        {
            // based on ksandric's code
            // https://gist.github.com/ksandric/e91860143f1dd378645c01d518ddf013

            ObservablePoint[] result = new ObservablePoint[nsteps];
            double[] x = new double[nsteps], y = new double[nsteps];

            int N = data.Length;

            x[0] = MIN;
            for (int i = 1; i < nsteps; i++)
            {
                x[i] = x[i - 1] + ((MAX - MIN) / nsteps);
            }

            if (!NativeStatistics.TryWinrateDensity(data, x, sigma, y))
            {
                Array.Clear(y);
                double c = 1.0 / (Math.Sqrt(2 * Math.PI * sigma * sigma));
                for (int i = 0; i < N; i++)
                {
                    for (int j = 0; j < nsteps; j++)
                    {
                        y[j] = y[j] + 1.0 / N * c * Math.Exp(-(data[i] - x[j]) * (data[i] - x[j]) / (2 * sigma * sigma));
                    }
                }
            }

            for (int i = 0; i < nsteps; i++)
            {
                result[i] = new ObservablePoint(x[i], y[i]);
            }
            return result;
        }

        public List<double[]> GetSectionsForPlot(int sortBy)
        {
            List<double[]> result = new();
            List<Player?> alliesList = new(Allies);
            List<Player?> enemiesList = new(Enemies);
            if (sortBy == 4 || sortBy == 5 || enemiesList.Count != 0 && alliesList.Count != enemiesList.Count)
            {
                return result;
            }
            SortPlayers(alliesList, sortBy);
            SortPlayers(enemiesList, sortBy);
            double[] section = { -0.5, 0 };
            for (int i = 0; i < alliesList.Count - 1; i++)
            {
                if (!ComparePlayers(alliesList[i]!, alliesList[i + 1]!, sortBy) || enemiesList.Count != 0 && !ComparePlayers(enemiesList[i]!, enemiesList[i + 1]!, sortBy))
                {
                    section[1] = i + 0.5;
                    result.Add(new double[] { section[0], section[1] });
                    section[0] = i + 0.5;
                }
            }
            section[1] = alliesList.Count - 0.5;
            result.Add(section);
            return result;
        }

        public static double ChartWinrate(Player player)
        {
            double rate = Properties.Settings.Default.WinrateTypeUsed == 0 ? player.AccountWinrate : player.WeightedWinrate;
            return WoWsNumbers.IsPlayer(player.Name) && player.Battles > 0 && rate is >= 0 and <= 1 ? rate : -1;
        }

        internal sealed record AnalysisTeam(int Players, int Rated, double? Mean, double? Median, double? MeanDamage);

        internal static AnalysisTeam AnalyzeTeam(IEnumerable<Player> team)
        {
            var players = team.Where(player => WoWsNumbers.IsPlayer(player.Name)).ToArray();
            var rates = players.Select(ChartWinrate).Where(rate => rate >= 0).ToArray();
            var damage = players.Where(player => player.Battles > 0 && player.AccountAvgDamage >= 0 && double.IsFinite(player.AccountAvgDamage))
                .Select(player => player.AccountAvgDamage).ToArray();
            int count = rates.Length;
            if (NativeStatistics.AnalysisTeam(rates, damage) is { } metrics)
                return new AnalysisTeam(players.Length, count, metrics.Mean, metrics.Median, metrics.MeanDamage);

            Array.Sort(rates);
            double? median = count == 0 ? null : (rates[(count - 1) / 2] + rates[count / 2]) / 2;
            return new AnalysisTeam(players.Length, count, count > 0 ? rates.Average() : null, median,
                damage.Length > 0 ? damage.Average() : null);
        }

        public List<List<Player?>> GetPlayersForPlot(int sortBy)
        {
            int steps = Math.Max(Allies.Count, Enemies.Count) - 1;
            List<Player?> Plot(List<Player> team)
            {
                var sorted = team.Cast<Player?>().ToList();
                SortPlayers(sorted, sortBy);
                bool ranked = sortBy is 4 or 5;
                if (sorted.Count != 0 &&
                    NativeStatistics.WinratePositions(sorted.Select(player => ChartWinrate(player!) >= 0 ? (byte)1 : (byte)0).ToArray(),
                        steps, ranked) is { } positions)
                {
                    var projected = new List<Player?>(sorted.Count);
                    for (int i = 0; i < positions.Length; i++)
                    {
                        if (positions[i] >= 0)
                        {
                            var player = sorted[i]!;
                            player.PlotXPosition = positions[i];
                            projected.Add(player);
                        }
                        else if (!ranked) projected.Add(null);
                    }
                    return projected;
                }
                if (ranked)
                    sorted.RemoveAll(player => ChartWinrate(player!) < 0);
                for (int i = 0; i < sorted.Count; i++)
                {
                    var player = sorted[i]!;
                    if (ChartWinrate(player) < 0) sorted[i] = null;
                    else player.PlotXPosition = sortBy is 4 or 5
                        ? sorted.Count == 1 ? steps / 2d : i * (double)steps / (sorted.Count - 1)
                        : i;
                }
                return sorted;
            }
            return [Plot(Allies), Plot(Enemies)];
        }

        public List<ObservablePoint[]> GetPlayersKDEForPlot(double lower, double upper)
        {
            ObservablePoint[] Plot(List<Player> team)
            {
                var valid = team.Select(ChartWinrate).Where(value => value >= 0).ToArray();
                return valid.Length > 0 ? KernelDensityEstimation(valid, upper, lower, 0.025, 100) : [];
            }
            return [Plot(Allies), Plot(Enemies)];
        }

        public Battlefield(string battleType, DateTimeOffset battleStartTime, List<Player> playerList, bool archived = false)
        {
            BattleType = battleType;
            BattleStartTime = battleStartTime;

            Allies = new List<Player>();
            Enemies = new List<Player>();


            AllyAvgAccountWinrate = 0;
            AllyAvgWeightedWinrate = 0;
            AllyAvgBattleCount = 0;

            foreach (Player p in playerList)
            {
                if (!archived)
                {
                    p.ShipName = ShipInfoUtils.GetShipNameByID(p.ShipID, LanguageExt.GetLanguageByName(Properties.Settings.Default.ShipNameLanguage));
                    p.ShipType = ShipInfoUtils.GetShipTypeByID(p.ShipID);
                    p.ShipTier = ShipInfoUtils.GetShipTierByID(p.ShipID);
                }

                if (p.Relation == "0" || p.Relation == "1")
                {
                    Allies.Add(p);
                }
                else
                {
                    Enemies.Add(p);
                }
            }


            AllyAvgAccountWinrate = Average(Allies.Where(p => p.Battles > 0), p => p.AccountWinrate);
            AllyAvgWeightedWinrate = Average(Allies.Where(p => p.Battles > 0), p => p.WeightedWinrate);
            AllyAvgBattleCount = Average(Allies, p => p.Battles);
            EnemyAvgAccountWinrate = Average(Enemies.Where(p => p.Battles > 0), p => p.AccountWinrate);
            EnemyAvgWeightedWinrate = Average(Enemies.Where(p => p.Battles > 0), p => p.WeightedWinrate);
            EnemyAvgBattleCount = Average(Enemies, p => p.Battles);

            Allies.Sort(SortPlayersByShipTypeAndShipTierAndWinrateDescending);
            Enemies.Sort(SortPlayersByShipTypeAndShipTierAndWinrateDescending);


        }
    }
}
