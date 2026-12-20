using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace WaterQuality.Utils;

// Read only the GameParams entry. Never unpack game files to disk or execute pickle objects.
internal static class GameShipCatalog
{
    internal enum Disposition { Keep, Testing, Released }

    internal sealed record Ship(string Code, string Group, int Tier, string Name)
    {
        [System.Text.Json.Serialization.JsonIgnore]
        internal Disposition? NativeDisposition { get; init; }
        public bool Testing => Group.StartsWith("demoWithoutStats", StringComparison.Ordinal);
        public bool Released => Group is "start" or "upgradeable" or "premium" or "special"
            or "superShip" or "earlyAccess" or "ultimate" or "peculiar" or "upgradeableExclusive" or "event";
    }

    internal static Dictionary<string, Ship> Read(string folder, string build) =>
        NativeShipCatalog.TryRead(folder, build, out var ships) ? ships : ReadManaged(folder, build);

    internal static Dictionary<string, Ship> ReadManaged(string folder, string build)
    {
        var path = Path.Combine(folder, "bin", build, "idx", "system_data.idx");
        using var index = File.OpenRead(path);
        if (index.Length is < 56 or > 4_000_000) throw new InvalidDataException("Invalid system index");
        var bytes = new byte[index.Length];
        index.ReadExactly(bytes);
        if (!bytes.AsSpan(0, 4).SequenceEqual("ISFP"u8)) throw new InvalidDataException("Index signature");
        int Number(int offset) => BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(offset));
        long Id(int offset) => BinaryPrimitives.ReadInt64LittleEndian(bytes.AsSpan(offset));
        int Entry(int table, int stride, Func<int, bool> matches)
        {
            int count = Number(16 + table * 4);
            long start = checked(16 + Id(32 + table * 8));
            if (start < 56 || start > bytes.Length || count <= 0 || count > (bytes.Length - start) / stride)
                throw new InvalidDataException("Index bounds");
            for (int i = 0; i < count; i++)
            {
                int row = (int)start + i * stride;
                if (matches(row)) return row;
            }
            throw new InvalidDataException("GameParams entry missing");
        }
        int name = Entry(0, 32, p => Number(p) == 16 &&
            bytes.AsSpan(checked(p + Number(p + 8)), 16).SequenceEqual("GameParams.data\0"u8));
        int file = Entry(1, 48, p => Id(p) == Id(name + 16));
        int volume = Entry(2, 24, p => Id(p + 16) == Id(file + 8));
        string package = Encoding.ASCII.GetString(bytes.AsSpan(checked(volume + Number(volume + 8)), Number(volume) - 1));
        if (!package.StartsWith("system_data_", StringComparison.Ordinal) || !package.EndsWith(".pkg", StringComparison.Ordinal) ||
            package.AsSpan(12, package.Length - 16).ContainsAnyExceptInRange('0', '9'))
            throw new InvalidDataException("Unexpected package");
        using var source = File.OpenRead(Path.Combine(folder, "res_packages", package));
        long offset = Id(file + 16);
        int compressed = Number(file + 32);
        long size = Id(file + 40);
        if (size is < 1 or > 48_000_000 || compressed is < 1 or > 48_000_000 || offset < 0 || offset > source.Length - compressed)
            throw new InvalidDataException("Package bounds");
        source.Position = offset;
        var payload = new byte[size];
        if (Number(file + 24) == 0 && compressed == size) source.ReadExactly(payload);
        else
        {
            using var inflater = new DeflateStream(source, CompressionMode.Decompress, leaveOpen: true);
            inflater.ReadExactly(payload);
            if (inflater.ReadByte() != -1 || source.Position < offset + compressed) throw new InvalidDataException("Unexpected entry length");
        }
        Array.Reverse(payload);
        using var data = new ZLibStream(new MemoryStream(payload), CompressionMode.Decompress);
        return new Reader(data).Parse();
    }

    // Protocol 2 stack machine. Reduce each dictionary to the four scalar fields we need.
    // Memoize relevant strings only, not the object graph or millions of numeric attributes.
    private sealed class Reader(Stream data)
    {
        private readonly byte[] buffer = new byte[128 * 1024];
        private int start, end, total;
        private ReadOnlySpan<byte> Take(int length)
        {
            if ((uint)length > buffer.Length) throw new InvalidDataException("GameParams field too long");
            if (end - start < length)
            {
                buffer.AsSpan(start, end - start).CopyTo(buffer);
                end -= start;
                start = 0;
                do
                {
                    int n = data.Read(buffer.AsSpan(end));
                    total += n;
                    if (n == 0 || total > 256_000_000) throw new InvalidDataException("GameParams size");
                    end += n;
                } while (end < length);
            }
            var value = buffer.AsSpan(start, length);
            start += length;
            return value;
        }

        private int Int32() => BinaryPrimitives.ReadInt32LittleEndian(Take(4));
        private readonly record struct Value(string? Text = null, uint Number = 0);
        private readonly Dictionary<string, Ship> ships = new();
        private readonly Value[] stack = new Value[32768];
        private readonly Stack<int> marks = new();

        private void Collect(int from, int to)
        {
            if ((to - from) % 2 != 0) throw new InvalidDataException("Unpaired keys");
            if (to - from < 8) return;
            string? code = null, group = null, name = null;
            uint id = 0, tier = 0;
            for (int i = from; i < to; i += 2)
            {
                var value = stack[i + 1];
                switch (stack[i].Text)
                {
                    case "id": id = value.Number; break;
                    case "index": code = value.Text; break;
                    case "group": group = value.Text; break;
                    case "name": name = value.Text; break;
                    case "level": tier = value.Number; break;
                }
            }
            if (code is not { Length: 7 } || code[0] != 'P' || code[2] != 'S' ||
                !"ABCDS".Contains(code[3]) || code.AsSpan(4).ContainsAnyExceptInRange('0', '9')) return;
            if (id == 0 || group == null || tier is < 1 or > 11) return;
            var display = name != null && name.StartsWith(code + "_", StringComparison.Ordinal)
                ? name[8..].Replace('_', ' ') : code;
            ships[id.ToString(CultureInfo.InvariantCulture)] = new(code, group, (int)tier, display);
        }

        private static Value Text(ReadOnlySpan<byte> text)
        {
            if (text.Length is < 2 or > 120) return default;
            if ((text.Length > 26 || text[0] is < (byte)'a' or > (byte)'z') &&
                !text.StartsWith("demoWithoutStats"u8) &&
                !(text.Length is >= 7 and <= 120 && text[0] == 'P' && text[2] == 'S')) return default;
            return new(Encoding.UTF8.GetString(text));
        }

        internal Dictionary<string, Ship> Parse()
        {
            if (!Take(2).SequenceEqual(new byte[] { 0x80, 2 })) throw new InvalidDataException("GameParams protocol");
            var memo = new Dictionary<int, Value>();
            int count = 0;
            while (true)
            {
                if ((uint)count >= stack.Length || marks.Count > 256) throw new InvalidDataException("GameParams nesting");
                int op = Take(1)[0];
                switch (op)
                {
                    case '(': marks.Push(count); break;
                    case 'u': int mark = marks.Pop(); Collect(mark, count); count = mark; break;
                    case 'e': count = marks.Pop(); break;
                    case 'o': case 't': count = marks.Pop(); stack[count++] = default; break;
                    case 's': count -= 2; break;
                    case 'b': case 'a': count--; break;
                    case 0x81: case 0x86: count -= 2; stack[count++] = default; break;
                    case 0x87: count -= 3; stack[count++] = default; break;
                    case 0x85: stack[count - 1] = default; break;
                    case 'c':
                        for (int line = 0; line < 2; line++)
                            while (Take(1)[0] != '\n') { }
                        stack[count++] = default;
                        break;
                    case 'q': case 'r':
                        int key = op == 'q' ? Take(1)[0] : Int32();
                        if (stack[count - 1].Text != null) memo[key] = stack[count - 1];
                        break;
                    case 'h': case 'j':
                        stack[count++] = memo.GetValueOrDefault(op == 'h' ? Take(1)[0] : Int32());
                        break;
                    case 'U': case 'T': case 'X':
                        stack[count++] = Text(Take(op == 'U' ? Take(1)[0] : Int32()));
                        break;
                    case 'K': stack[count++] = new(Number: Take(1)[0]); break;
                    case 'M': stack[count++] = new(Number: BinaryPrimitives.ReadUInt16LittleEndian(Take(2))); break;
                    case 'J': stack[count++] = new(Number: (uint)Int32()); break;
                    case 0x8a:
                        var integer = Take(Take(1)[0]);
                        stack[count++] = integer.Length is 4 or 5 ? new(Number: BinaryPrimitives.ReadUInt32LittleEndian(integer)) : default;
                        break;
                    case 'G': Take(8); stack[count++] = default; break;
                    case '}': case ']': case ')': case 'N': case 0x88: case 0x89: stack[count++] = default; break;
                    case '.':
                        if (count != 1 || marks.Count != 0 || start != end || data.ReadByte() != -1 || ships.Count < 700)
                            throw new InvalidDataException($"Incomplete game catalog ({ships.Count})");
                        return ships;
                    default: throw new InvalidDataException($"Unsupported GameParams opcode {op}");
                }
            }
        }
    }
}
