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

        internal static JObject ReadReplayArenaInfo(string filename)
        {
            using var stream = Open(filename);
            using var reader = new BinaryReader(stream);
            return ReadReplay(reader, out _);
        }

        // Read the optional game-log key from the same stream as the catalog header.
        internal static NativeStatistics.ReplayHeader ReadCatalogHeader(string filename, out string? arenaId, bool useNative = true)
        {
            using var stream = Open(filename);
            using var reader = new BinaryReader(stream);
            var bytes = ReadReplayBytes(reader, out uint blocks);
            var arena = (useNative ? NativeStatistics.ReplayMetadata(bytes) : null) ?? ReadCatalogHeaderManaged(bytes);
            arenaId = null;
            if (blocks >= 3 && arena.HasTwoTeams)
            {
                try
                {
                    int extra = reader.ReadInt32();
                    if (extra < 0 || extra > stream.Length - stream.Position - sizeof(int)) return arena;
                    stream.Seek(extra, SeekOrigin.Current);
                    int length = reader.ReadInt32();
                    if (length is < 3 or > 48 || length > stream.Length - stream.Position) return arena;
                    string identifier = Encoding.ASCII.GetString(reader.ReadBytes(length));
                    int dot = identifier.IndexOf('.');
                    if (dot > 0 && identifier.Length == length) arenaId = identifier[(dot + 1)..];
                }
                catch (IOException) { /* A growing replay can still provide a usable roster. */ }
            }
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

        private static byte[] ReadTempArenaBytes(string filename)
        {
            using var stream = Open(filename);
            using var reader = new BinaryReader(stream);
            if (stream.ReadByte() == 0x12)
            {
                stream.Position = 0;
                return ReadReplayBytes(reader, out _);
            }
            stream.Position = 0;
            if (stream.Length > MaxArenaBytes) throw Invalid();
            var bytes = reader.ReadBytes(MaxArenaBytes + 1);
            if (bytes.Length > MaxArenaBytes) throw Invalid();
            return bytes;
        }

        private static FileStream Open(string filename) =>
            new(filename, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

        private static JObject ReadReplay(BinaryReader reader, out uint blocks) =>
            ParseArena(ReadReplayBytes(reader, out blocks));

        private static byte[] ReadReplayBytes(BinaryReader reader, out uint blocks)
        {
            var stream = reader.BaseStream;
            if (stream.Length < 12 || reader.ReadUInt32() != 0x11343212 || (blocks = reader.ReadUInt32()) == 0)
                throw Invalid();

            int length = reader.ReadInt32();
            if (length is <= 0 or > MaxArenaBytes || length > stream.Length - stream.Position)
                throw Invalid();

            byte[] bytes = reader.ReadBytes(length);
            if (bytes.Length != length) throw Invalid();
            return bytes;
        }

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
