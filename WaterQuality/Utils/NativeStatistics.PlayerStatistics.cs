using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using Newtonsoft.Json.Linq;
using static WaterQuality.Utils.ReplayStatsClient;

namespace WaterQuality.Utils;

internal static partial class NativeStatistics
{
    internal sealed record CareerMode(AccountMode Stats, PersonalRating.Rating? Rating);
    internal sealed record CareerClass(string Name, AccountMode Stats, bool HasShips);
    internal sealed record CareerTier(int Tier, long Battles);
    internal sealed record CareerReport(CareerMode Overall, CareerMode[] Divisions, CareerClass[] Classes, CareerTier[] Tiers);
    internal sealed record FleetReport(AccountMode[] Modes, int[] Indexes);
    internal sealed record OpeningRow(string Name, string Relation, string Ship, bool Secondary, bool Lookup, bool Bot);
    internal sealed record OpeningStats(bool Hidden, bool Complete, string? Clan, string? ClanId, string? Color,
        RosterCounters? Counters, double Weighted);
    internal sealed record OpeningWeights(double Solo, double Duo, double Trio, double Maximum, double AtBattles)
    {
        internal static OpeningWeights Current => new(Properties.Settings.Default.WeightedWinrateAccountSoloWeightMultiplier,
            Properties.Settings.Default.WeightedWinrateAccountDiv2WeightMultiplier, Properties.Settings.Default.WeightedWinrateAccountDiv3WeightMultiplier,
            Properties.Settings.Default.WeightedWinrateShipMaxWeight, Properties.Settings.Default.WeightedWinrateShipBattlesAtMaxWeight);
    }
    internal sealed record WgMode(double Battles, double Wins, double Damage, double Rate, double MeanDamage);
    internal sealed record WgOpening(bool Hidden, string? Clan, string? ClanId, WgMode[] Account, WgMode[] Ship, double Weighted);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(SearchPath)]
    private static extern int water_player_statistics_v1(byte[] input, nuint length, [Out] byte[] output, nuint capacity);

    internal static CareerReport? ProjectCareer(AccountTotals account, JObject? expected) =>
        ReadRecentReply<CareerReport>(water_player_statistics_v1, new
        {
            Kind = "Career", account.Modes, Ships = account.Ships.Select(ship => new
            {
                Id = ship.ShipId, ship.Stats, Class = ship.Stats.Mode == "pvp" ? ShipInfoUtils.GetShipTypeByID(ship.ShipId) : "",
                Tier = ship.Stats.Mode == "pvp" ? ShipInfoUtils.GetShipTierByID(ship.ShipId) : 0,
                Reference = Benchmark(expected, ship.ShipId)
            })
        });

    internal static WgOpening? ProjectWgOpening(JObject account, JObject clan, JObject ship, string accountId, OpeningWeights weights) =>
        ReadRecentReply<WgOpening>(water_player_statistics_v1, new
        {
            Kind = "Wg", Input = new { Account = JsonToken(account), Clan = JsonToken(clan), Ship = JsonToken(ship), AccountId = accountId, Weights = weights }
        });

    internal static FleetReport? ProjectCareerFleet(AccountMode[] modes, ShipMode[] fleet) =>
        ReadRecentReply<FleetReport>(water_player_statistics_v1, new
        {
            Kind = "Fleet", Modes = modes, Ships = fleet.Select(ship => new { Id = ship.ShipId, ship.Stats })
        });

    internal static ShipMode[]? DecodeCareerFleet(string payload, string account) =>
        ReadRecentReply<ShipMode[]>(water_player_statistics_v1, new { Kind = "DecodeFleet", Payload = payload, Account = account });

    internal static OpeningRow[]? ProjectOpeningRoster(JArray vehicles) =>
        ReadRecentReply<OpeningRow[]>(water_player_statistics_v1, new { Kind = "RosterPlan", Vehicles = JsonToken(vehicles) });

    internal static OpeningStats? ProjectOpeningStats(JToken? account, JToken? clan, JToken? ship, string accountId, string shipId,
        bool includeShipStats, OpeningWeights weights) => ReadRecentReply<OpeningStats>(water_player_statistics_v1, new
        {
            Kind = "Vortex", Input = new { Account = JsonToken(account), Clan = JsonToken(clan), Ship = JsonToken(ship),
                AccountId = accountId, ShipId = shipId, ShipPresent = ship != null, IncludeShipStats = includeShipStats, Weights = weights }
        });

    private static JsonElement JsonToken(JToken? token)
    {
        using var data = JsonDocument.Parse(token?.ToString(Newtonsoft.Json.Formatting.None) ?? "null");
        return data.RootElement.Clone();
    }
}
