using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.IO;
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
        internal static JObject ReadCatalogHeader(string filename, out string? arenaId)
        {
            using var stream = Open(filename);
            using var reader = new BinaryReader(stream);
            var arena = ReadReplay(reader, out uint blocks);
            arenaId = null;
            if (blocks >= 3 && arena["teamsCount"]?.ToString() == "2")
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

        public static JObject ReadTempArenaInfoFile(string filename)
        {
            using var stream = Open(filename);
            using var reader = new BinaryReader(stream);
            if (stream.ReadByte() == 0x12)
            {
                stream.Position = 0;
                return ReadReplay(reader, out _);
            }
            stream.Position = 0;
            if (stream.Length > MaxArenaBytes) throw Invalid();
            var bytes = reader.ReadBytes(MaxArenaBytes + 1);
            if (bytes.Length > MaxArenaBytes) throw Invalid();
            return ParseArena(bytes);
        }

        private static FileStream Open(string filename) =>
            new(filename, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

        private static JObject ReadReplay(BinaryReader reader, out uint blocks)
        {
            var stream = reader.BaseStream;
            if (stream.Length < 12 || reader.ReadUInt32() != 0x11343212 || (blocks = reader.ReadUInt32()) == 0)
                throw Invalid();

            int length = reader.ReadInt32();
            if (length is <= 0 or > MaxArenaBytes || length > stream.Length - stream.Position)
                throw Invalid();

            byte[] bytes = reader.ReadBytes(length);
            if (bytes.Length != length) throw Invalid();
            return ParseArena(bytes);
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
