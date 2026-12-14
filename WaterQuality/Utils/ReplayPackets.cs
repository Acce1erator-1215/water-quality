using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading;
using Org.BouncyCastle.Crypto.Engines;
using Org.BouncyCastle.Crypto.Parameters;

namespace WaterQuality.Utils
{
    internal static class ReplayPackets
    {
        private static readonly KeyParameter ReplayKey = new(Convert.FromHexString("29B7C909383F8488FA98EC4E131979FB"));
        internal sealed record Packet(uint Kind, float Seconds, byte[] Payload);

        public static Stream Open(string path, out int expanded, out long? arenaId, CancellationToken token = default)
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var file = new BinaryReader(stream);
            if (file.ReadUInt32() != 0x11343212) throw new InvalidDataException("Invalid replay file.");
            uint blocks = file.ReadUInt32();
            if (blocks is < 1 or > 8) throw new InvalidDataException("Invalid replay metadata.");
            arenaId = null;
            for (int block = 0; block < blocks; block++)
            {
                int size = file.ReadInt32();
                if (size < 0 || size > stream.Length - stream.Position || size > 2_000_000)
                    throw new InvalidDataException("Invalid replay metadata size.");
                if (block == 2 && size is >= 3 and <= 48)
                {
                    string tag = Encoding.ASCII.GetString(file.ReadBytes(size));
                    int delimiter = tag.IndexOf('.');
                    if (delimiter >= 0 && long.TryParse(tag.AsSpan(delimiter + 1), NumberStyles.None, CultureInfo.InvariantCulture, out long id))
                        arenaId = id;
                }
                else stream.Seek(size, SeekOrigin.Current);
            }
            expanded = file.ReadInt32();
            int packed = file.ReadInt32();
            if (expanded is < 12 or > 160_000_000 || packed is < 8 or > 48_000_000)
                throw new InvalidDataException("Invalid replay packet size.");
            int aligned = (packed + 7) & ~7;
            if (aligned > stream.Length - stream.Position) throw new EndOfStreamException("Incomplete replay packet data.");
            byte[] bytes = file.ReadBytes(aligned);
            var cipher = new BlowfishEngine();
            cipher.Init(false, ReplayKey);
            ulong previous = 0;
            Span<byte> plain = stackalloc byte[8];
            for (int i = 0; i < aligned; i += 8)
            {
                if ((i & 0x3FFFF) == 0) token.ThrowIfCancellationRequested();
                cipher.ProcessBlock(bytes.AsSpan(i, 8), plain);
                previous ^= BinaryPrimitives.ReadUInt64LittleEndian(plain);
                BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(i, 8), previous);
            }
            return new ZLibStream(new MemoryStream(bytes, 0, packed, writable: false), CompressionMode.Decompress);
        }

        public static IEnumerable<Packet> Scan(Stream packets, int remaining, Func<uint, int, bool> select, CancellationToken token = default)
        {
            byte[] header = new byte[12];
            byte[] skip = new byte[8192];
            while (remaining >= header.Length)
            {
                token.ThrowIfCancellationRequested();
                packets.ReadExactly(header);
                int length = BinaryPrimitives.ReadInt32LittleEndian(header);
                uint kind = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4));
                remaining -= header.Length;
                if (length < 0 || length > remaining) throw new InvalidDataException("Invalid replay packet length.");
                remaining -= length;
                if (select(kind, length))
                {
                    byte[] payload = new byte[length];
                    packets.ReadExactly(payload);
                    yield return new Packet(kind, BinaryPrimitives.ReadSingleLittleEndian(header.AsSpan(8)), payload);
                }
                else
                {
                    while (length > 0)
                    {
                        int chunk = Math.Min(length, skip.Length);
                        packets.ReadExactly(skip.AsSpan(0, chunk));
                        length -= chunk;
                    }
                }
            }
        }
    }
}
