using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.IO;
using System.Linq;
using System.Text;

namespace WaterQuality.Utils
{
    internal static class FileUtils
    {
        internal const int MaxArenaBytes = 2_000_000;
        private static readonly string[] ArenaTextFields =
            ["dateTime", "playerName", "mapDisplayName", "mapName", "matchGroup", "gameType", "scenario"];

        internal static JObject ReadReplayArenaInfo(string filename) =>
            ParseArena(NativeFileServices.ReadHeader(filename, NativeFileServices.HeaderMode.Replay, out _));

        internal static NativeStatistics.ReplayHeader ReadCatalogHeader(string filename, out string? arenaId, bool useNative = true)
        {
            var bytes = NativeFileServices.ReadHeader(filename, NativeFileServices.HeaderMode.Catalog, out var identifier);
            var arena = (useNative ? NativeStatistics.ReplayMetadata(bytes) : null) ?? ReadCatalogHeaderManaged(bytes);
            arenaId = arena.HasTwoTeams ? identifier : null;
            return arena;
        }

        private static NativeStatistics.ReplayHeader ReadCatalogHeaderManaged(byte[] bytes)
        {
            var arena = ParseArena(bytes);
            var vehicles = (JArray)arena["vehicles"]!;
            string ship = (string?)vehicles.FirstOrDefault(vehicle => (int?)vehicle["relation"] == 0)?["shipId"] ?? "-1";
            return new(
                (string?)arena["dateTime"], (string?)arena["playerName"],
                (string?)arena["mapDisplayName"] ?? (string?)arena["mapName"] ?? "", ship,
                ArchivedShips.Scalar(arena["matchGroup"]), ArchivedShips.Scalar(arena["gameType"]),
                ArchivedShips.Scalar(arena["scenario"]), arena["teamsCount"]?.ToString() == "2");
        }

        public static JObject ReadTempArenaInfoFile(string filename) => ParseArena(ReadTempArenaBytes(filename));

        internal static void ValidateTempArenaInfoFile(string filename)
        {
            var bytes = ReadTempArenaBytes(filename);
            if (NativeStatistics.ReplayMetadata(bytes) == null)
                ParseArena(bytes);
        }

        private static byte[] ReadTempArenaBytes(string filename) =>
            NativeFileServices.ReadHeader(filename, NativeFileServices.HeaderMode.ArenaOrReplay, out _);

        private static JObject ParseArena(byte[] bytes)
        {
            try
            {
                using var text = new StreamReader(new MemoryStream(bytes, writable: false), new UTF8Encoding(false, true));
                using var json = new JsonTextReader(text) { MaxDepth = 32, DateParseHandling = DateParseHandling.None };
                var arena = JObject.Load(json);
                if (json.Read() || arena["vehicles"] is not JArray vehicles || vehicles.Count is < 1 or > 128)
                    throw Invalid();
                foreach (var item in vehicles)
                {
                    if (item is not JObject vehicle ||
                        (string?)vehicle["name"] is not { Length: > 0 and <= 128 } ||
                        !int.TryParse((string?)vehicle["relation"], out int relation) || relation is < 0 or > 2 ||
                        !uint.TryParse((string?)vehicle["shipId"], out _) ||
                        (vehicle["id"] is { Type: not JTokenType.Null } id && !int.TryParse((string?)id, out _)))
                        throw Invalid();
                }
                foreach (string field in ArenaTextFields)
                    if (arena[field] is { Type: not (JTokenType.String or JTokenType.Null) }) throw Invalid();
                return arena;
            }
            catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidCastException)
            {
                throw Invalid(ex);
            }
        }

        private static FileFormatException Invalid(Exception? inner = null) => new("FileFormatIncorrect", inner);
    }
}
