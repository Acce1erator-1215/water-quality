using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using WaterQuality.Models;
using Newtonsoft.Json.Linq;

namespace WaterQuality.Utils
{
    internal static class ArchivedShips
    {
        public static string PlayerName(string label)
        {
            int clanEnd = ClanTagEnd(label);
            return label[(clanEnd + 1)..].TrimStart();
        }

        public static string? ClanTag(string label)
        {
            int clanEnd = ClanTagEnd(label);
            return clanEnd > 1 ? label[1..clanEnd] : null;
        }

        private static int ClanTagEnd(string label) => label.StartsWith('[') ? label.IndexOf(']') : -1;

        public static void Restore(string[][][] teams, Language language, JObject? arena = null)
        {
            var replayShips = new Dictionary<(int Team, string Name), string?>();
            if (arena?["vehicles"] is JArray vehicles)
            {
                foreach (var vehicle in vehicles.OfType<JObject>())
                {
                    if (!int.TryParse(Scalar(vehicle["relation"]), out int relation) || relation is < 0 or > 2 ||
                        Scalar(vehicle["name"]) is not { Length: > 0 } name ||
                        Scalar(vehicle["shipId"]) is not { Length: > 0 } id || !uint.TryParse(id, out uint number) || number == 0)
                        continue;
                    var key = (relation == 2 ? 1 : 0, name.ToUpperInvariant());
                    if (!replayShips.TryAdd(key, id) && replayShips[key] != id) replayShips[key] = null;
                }
            }

            for (int team = 0; team < teams.Length; team++)
            {
                for (int index = 0; index < teams[team].Length; index++)
                {
                    var row = HistoryRow.FromCells(teams[team][index]);
                    string? replayId = replayShips.Count == 0 ? null : replayShips.GetValueOrDefault((team, PlayerName(row.Player).ToUpperInvariant()));
                    string id = replayId ?? (uint.TryParse(row.ShipId, out uint storedId) && storedId > 0
                        ? row.ShipId : ShipInfoUtils.FindArchivedShipId(row.Ship) ?? "-1");
                    int tier = ShipInfoUtils.GetShipTierByID(id);
                    string shipType = ShipInfoUtils.GetShipTypeByID(id);
                    teams[team][index] = (row with {
                        Ship = ShipInfoUtils.GetShipNameByID(id, language, row.Ship),
                        ShipId = id,
                        Tier = tier > 0 ? tier.ToString(CultureInfo.InvariantCulture) : row.Tier,
                        ShipType = shipType != "Unknown" ? shipType : NormalizeShipType(row.ShipType)
                    }).Cells();
                }
            }
        }

        public static string? Scalar(JToken? value) =>
            value is JValue { Type: JTokenType.String or JTokenType.Integer } ? (string?)value : null;

        private static string NormalizeShipType(string value) => value.Trim().ToLowerInvariant() switch
        {
            "battleship" => "Battleship",
            "cruiser" => "Cruiser",
            "destroyer" => "Destroyer",
            "submarine" => "Submarine",
            "aircarrier" or "aircraftcarrier" or "aircraft carrier" => "AirCarrier",
            _ => "Unknown",
        };
    }
}
