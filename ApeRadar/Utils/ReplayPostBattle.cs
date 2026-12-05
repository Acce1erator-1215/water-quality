using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;
using Org.BouncyCastle.Crypto.Engines;
using Org.BouncyCastle.Crypto.Parameters;

namespace ApeRadar.Utils
{
    internal static class ReplayPostBattle
    {
        internal sealed record Result(string Outcome, int? Damage, int? Frags, int? Experience, int? Planes, int? Division);
        private sealed record Cached(string Revision, string Player, string Ship, Result? Value);
        private static readonly ConcurrentDictionary<string, Cached> Cache = new(StringComparer.OrdinalIgnoreCase);
        private static readonly KeyParameter ReplayKey = new(Convert.FromHexString("29B7C909383F8488FA98EC4E131979FB"));

        public static Result? Read(string path, string revision, string player, string ship)
        {
            if (Cache.TryGetValue(path, out var cached) && cached.Revision == revision &&
                cached.Player == player && cached.Ship == ship) return cached.Value;
            try
            {
                var result = ReadFile(path, player, ship);
                Cache[path] = new Cached(revision, player, ship, result);
                return result;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Newtonsoft.Json.JsonException or
                ArgumentException or InvalidOperationException or InvalidCastException or InvalidDataException or OverflowException)
            {
                return null;
            }
        }

        private static Result? ReadFile(string path, string player, string ship)
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var file = new BinaryReader(stream);
            if (file.ReadUInt32() != 0x11343212) return null;
            uint blocks = file.ReadUInt32();
            if (blocks is < 3 or > 8) return null;
            long? arenaId = null;
            for (int block = 0; block < blocks; block++)
            {
                int size = file.ReadInt32();
                if (size < 0 || size > stream.Length - stream.Position || size > 2_000_000) return null;
                if (block == 2 && size is >= 3 and <= 48)
                {
                    string tag = Encoding.ASCII.GetString(file.ReadBytes(size));
                    int delimiter = tag.IndexOf('.');
                    if (delimiter >= 0 && long.TryParse(tag.AsSpan(delimiter + 1), NumberStyles.None, CultureInfo.InvariantCulture, out long id))
                        arenaId = id;
                }
                else stream.Seek(size, SeekOrigin.Current);
            }
            if (arenaId == null) return null;
            int expanded = file.ReadInt32();
            int packed = file.ReadInt32();
            if (expanded is < 12 or > 160_000_000 || packed is < 8 or > 48_000_000) return null;
            int aligned = (packed + 7) & ~7;
            if (aligned > stream.Length - stream.Position) return null;
            byte[] bytes = file.ReadBytes(aligned);
            var cipher = new BlowfishEngine();
            cipher.Init(false, ReplayKey);
            ulong previous = 0;
            Span<byte> blockBytes = stackalloc byte[8];
            for (int i = 0; i < aligned; i += 8)
            {
                cipher.ProcessBlock(bytes.AsSpan(i, 8), blockBytes);
                previous ^= BinaryPrimitives.ReadUInt64LittleEndian(blockBytes);
                BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(i, 8), previous);
            }

            using var compressed = new MemoryStream(bytes, 0, packed, writable: false);
            using var packets = new ZLibStream(compressed, CompressionMode.Decompress);
            Span<byte> header = stackalloc byte[12];
            Span<byte> skip = stackalloc byte[8192];
            int remaining = expanded;
            while (remaining >= header.Length)
            {
                packets.ReadExactly(header);
                int length = BinaryPrimitives.ReadInt32LittleEndian(header);
                uint kind = BinaryPrimitives.ReadUInt32LittleEndian(header[4..]);
                remaining -= header.Length;
                if (length < 0 || length > remaining) return null;
                remaining -= length;
                if (kind == 0x22 && length is > 4 and <= 5_000_000)
                {
                    byte[] packet = new byte[length];
                    packets.ReadExactly(packet);
                    if (BinaryPrimitives.ReadInt32LittleEndian(packet) != length - 4) continue;
                    var document = JObject.Parse(Encoding.UTF8.GetString(packet, 4, length - 4));
                    if ((long?)document["arenaUniqueID"] == arenaId && Decode(document, player, ship) is { } result)
                        return result;
                    continue;
                }
                while (length > 0)
                {
                    int chunk = Math.Min(length, skip.Length);
                    packets.ReadExactly(skip[..chunk]);
                    length -= chunk;
                }
            }
            return null;
        }

        internal static Result? Decode(JObject document, string player, string ship)
        {
            if (WoWsNumbers.AccountId((string?)document["accountDBID"]) is not string account ||
                document["playersPublicInfo"] is not JObject roster || roster[account] is not JArray own ||
                own.Count is not (538 or 550) || (string?)own[0] != account ||
                !string.Equals((string?)own[1], player, StringComparison.OrdinalIgnoreCase) || (string?)own[7] != ship ||
                (int?)own[6] is not (0 or 1) || document["commonList"] is not JArray { Count: >= 4 } common)
                return null;

            // Public post-battle row schemas measured for 15.3–15.9 and 15.10–15.11.
            // See toalba/wows-replay-parser, battle_results.py.
            int shift = own.Count == 550 ? 12 : 0;
            int? Number(int index) => Counter(own[index]);
            int? aircraft = Number(280 + shift) is int fromShip && Number(281 + shift) is int fromAircraft &&
                (long)fromShip + fromAircraft <= int.MaxValue ? fromShip + fromAircraft : null;
            int? division = null;
            if (ownerDivision(own) is long group)
            {
                if (group == 0) division = 1;
                else
                {
                    int members = roster.Values().OfType<JArray>().Count(row => row.Count == own.Count &&
                        JToken.DeepEquals(row[6], own[6]) && ownerDivision(row) == group);
                    if (members is 2 or 3) division = members;
                }
            }
            string outcome = (int?)common[3] switch
            {
                0 or 1 => JToken.DeepEquals(common[3], own[6]) ? "win" : "loss",
                -1 => "draw", _ => "unknown"
            };
            return new Result(outcome, Number(426 + shift), Number(32),
                Number(404 + shift) is > 0 and var xp ? xp : null, aircraft, division);

            static long? ownerDivision(JArray row) =>
                (long?)row[14] is >= 0 and var initial ? initial : (long?)row[8] is >= 0 and var group ? group : null;
        }

        private static int? Counter(JToken value) =>
            value.Type == JTokenType.Integer && value.Value<long>() is >= 0 and <= int.MaxValue ? value.Value<int>() : null;
    }
}
