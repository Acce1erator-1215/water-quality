using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace WaterQuality.Utils
{
    internal static class BattlePerformance
    {
        internal sealed record Player(ReplayPostBattle.PlayerScore Score, PersonalRating.Rating? Rating, double? Contribution, bool Masked = false);
        internal sealed record Mean(double? Value, int Count, int Total)
        {
            public string Label => Value == null ? "—" : Count == Total ? $"{Value:N0}" : $"{Value:N0} ({Count}/{Total})";
        }
        internal sealed record Team(Player[] Players, Mean Rating, double? MedianRating, Mean Experience, Mean Damage, long? TotalDamage);
        internal sealed record Report(Team Allies, Team Enemies);

        internal static bool SupportsRating(string mode) => HistoryResults.IsRandom(mode) ||
            mode.Equals("ranked", StringComparison.OrdinalIgnoreCase) || mode.Equals("RankedBattle", StringComparison.OrdinalIgnoreCase);

        internal static Report Build(ReplayPostBattle.Scoreboard scoreboard, string mode, JObject? expected,
            bool developerMode = false)
        {
            var catalog = TestShips.Current;
            return NativeStatistics.TryBattle(scoreboard, mode, expected, catalog, developerMode, out var report) && report != null
                ? report : BuildManaged(scoreboard, mode, expected, catalog, developerMode);
        }

        internal static Player Mask(ReplayPostBattle.PlayerScore player) => new(player with
        {
            Damage = null, Spotting = null, Potential = null, Planes = null,
            Interactions = null, AntiAirPoints = null, ObjectivePoints = null
        }, null, null, Masked: true);

        internal static Report BuildManaged(ReplayPostBattle.Scoreboard scoreboard, string mode, JObject? expected,
            TestShips.Snapshot catalog, bool developerMode = false)
        {
            bool rate = SupportsRating(mode);
            bool Visible(ReplayPostBattle.PlayerScore player) => !catalog.Mask(player.Ship, developerMode);
            // Filter before computing totals and MC baselines. The original replay stays intact.
            var scored = scoreboard.Players.Where(Visible).Where(player => player.MaxHealth is > 0).ToArray();
            var shipsByClass = scored.ToLookup(player => ShipInfoUtils.GetShipTypeByID(player.Ship));
            var targets = scored.ToDictionary(player => player.Account);
            Team Group(int team)
            {
                var roster = scoreboard.Players.Where(player => player.Team == team).ToArray();
                var scores = roster.Where(Visible).ToArray();
                long? damage = scores.Length > 0 && scores.All(player => player.Damage.HasValue)
                    ? scores.Sum(player => (long)player.Damage!.Value) : null;
                var rows = roster.Select(player =>
                {
                    if (!Visible(player)) return Mask(player);
                    var rating = rate && scoreboard.Winner is int winner
                        ? PersonalRating.CalculateManaged([new(player.Ship, 1, winner == scoreboard.OwnerTeam ? 1 : 0, player.Damage, player.Frags)], expected)
                        : null;
                    // A single-match PR is displayed as the integer part, unlike aggregate PR.
                    if (rating != null) rating = rating with { Value = Math.Truncate(rating.Value) };
                    return new Player(player, rating, rate ? Contribution(player, scores, shipsByClass, targets, expected) : null);
                }).OrderByDescending(player => player.Score.Experience).ThenBy(player => player.Score.Name).ToArray();
                var ratings = rows.Where(row => !row.Masked).Select(row => row.Rating?.Value).ToArray();
                var rated = ratings.OfType<double>().Order().ToArray();
                double? median = rated.Length == 0 ? null : (rated[(rated.Length - 1) / 2] + rated[rated.Length / 2]) / 2;
                return new(rows, Average(ratings), median,
                    Average(scores.Select(player => (double?)player.Experience).ToArray()),
                    Average(scores.Select(player => (double?)player.Damage).ToArray()), damage);
            }
            return new(Group(scoreboard.OwnerTeam), Group(1 - scoreboard.OwnerTeam));
        }

        private static Mean Average(double?[] values)
        {
            var recorded = values.OfType<double>().ToArray();
            return new(recorded.Length == 0 ? null : recorded.Average(), recorded.Length, values.Length);
        }

        // Scoreboard terms of WoWs Toolkit v1.1.3 match_contribution.rs.
        // The two event terms (torpedo warnings and critical bursts) are not in the scoreboard.
        private static double? Contribution(ReplayPostBattle.PlayerScore player, ReplayPostBattle.PlayerScore[] team,
            ILookup<string, ReplayPostBattle.PlayerScore> classes, IReadOnlyDictionary<string, ReplayPostBattle.PlayerScore> targets, JObject? expected)
        {
            if (player.Damage is not int damage || player.Frags is not int kills || player.MaxHealth is not > 0 ||
                player.Interactions == null || expected?[player.Ship] is not JObject reference ||
                PersonalRating.Positive(reference["average_damage_dealt"]) is not double baselineDamage ||
                PersonalRating.Positive(reference["average_frags"]) is not double baselineKills) return null;

            string shipType = ShipInfoUtils.GetShipTypeByID(player.Ship);
            double? spottingBaseline = shipType switch
            {
                "Destroyer" or "Submarine" or "AirCarrier" => 75000,
                "Cruiser" or "Battleship" => 35000,
                _ => null
            };
            if (spottingBaseline == null) return null;

            var teamDamage = team.Select(row => row.Damage).OfType<int>().ToArray();
            long total = teamDamage.Sum(value => (long)value);
            double outputShare = total > 0 ? 200d * damage * teamDamage.Length / total : 0;
            double priorityDamage = 0, spottedShips = 0;
            foreach (var interaction in player.Interactions)
            {
                if (!targets.TryGetValue(interaction.Target, out var victim)) continue;
                if (ShipInfoUtils.GetShipTypeByID(victim.Ship) is "Destroyer" or "Submarine")
                    priorityDamage += interaction.Damage;
                spottedShips += (double)interaction.Spotting / victim.MaxHealth!.Value;
            }
            double spotting = player.Spotting is int spotted
                ? .2 * SpottingPoints((spotted + spottedShips * 65000) / (2 * spottingBaseline.Value)) : 0;
            return 550 * PersonalRating.Normalize(damage + .2 * priorityDamage, baselineDamage, .4) +
                150 * PersonalRating.Normalize(kills, baselineKills, .1) + outputShare + spotting +
                TankingPoints(player, classes[shipType], team, shipType) + (player.ObjectivePoints ?? 0) + (player.AntiAirPoints ?? 0);
        }

        private static double TankingPoints(ReplayPostBattle.PlayerScore player, IEnumerable<ReplayPostBattle.PlayerScore> peers,
            ReplayPostBattle.PlayerScore[] team, string shipType)
        {
            var peerValues = peers.Where(row => row.Account != player.Account).Select(row => (double)(row.Potential ?? 0)).ToArray();
            var teamValues = team.Where(row => row.MaxHealth is > 0).Select(row => (double)(row.Potential ?? 0)).ToArray();
            if (peerValues.Length == 0 || peerValues.Sum() <= 0 || teamValues.Sum() <= 0 || player.Potential is not long potential)
                return 0;
            double classRatio = potential / peerValues.Average();
            double teamRatio = potential / teamValues.Average();
            double reward = Math.Clamp(100 * (Math.Min(classRatio, teamRatio) - 1), 0, 150);
            double maxPenalty = shipType switch { "Cruiser" => 40, "Battleship" => 150, _ => 0 };
            return reward - maxPenalty * Math.Clamp(1 - 2 * classRatio, 0, 1);
        }

        private static double SpottingPoints(double ratio) => ratio switch
        {
            <= 1 => ratio * 1150,
            <= 2 => 1150 + (ratio - 1) * 600,
            <= 7d / 3 => 1750 + (ratio - 2) * 2100,
            _ => 2450 + (ratio - 7d / 3) * 975
        };
    }
}
