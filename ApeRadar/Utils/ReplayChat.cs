using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using Newtonsoft.Json.Linq;

namespace ApeRadar.Utils
{
    internal static class ReplayChat
    {
        internal enum Channel { All, Team, Division }
        internal enum Side { Unknown, Self, Ally, Enemy }
        internal sealed record Speaker(string Name, string ShipId, Side Side);
        internal sealed record Message(float Seconds, int SenderId, Speaker? Source, Channel Channel, string Text)
        {
            public string? Sender => Source?.Name;
        }
        internal sealed record Transcript(string Stamp, string Map, IReadOnlyList<Message> Messages);

        public static Transcript Read(string path, CancellationToken token)
        {
            var arena = FileUtils.ReadReplayArenaInfo(path);
            var speakers = new Dictionary<int, Speaker>();
            foreach (var vehicle in ((JArray)arena["vehicles"]!).OfType<JObject>())
            {
                if ((int?)vehicle["id"] is int id && (string?)vehicle["name"] is { Length: > 0 } name)
                {
                    Side side = (int?)vehicle["relation"] switch
                    {
                        0 => Side.Self, 1 => Side.Ally, 2 => Side.Enemy, _ => Side.Unknown
                    };
                    speakers.TryAdd(id, new Speaker(name, ArchivedShips.Scalar(vehicle["shipId"]) ?? "", side));
                }
            }

            using var packets = ReplayPackets.Open(path, out int expanded, out _, token);
            var messages = new List<Message>();
            foreach (var packet in ReplayPackets.Scan(packets, expanded, (kind, size) => kind == 0x08 && size is >= 19 and <= 8256, token))
                if (Decode(packet.Seconds, packet.Payload, speakers) is { } message) messages.Add(message);
            return new Transcript((string?)arena["dateTime"] ?? "",
                (string?)arena["mapDisplayName"] ?? (string?)arena["mapName"] ?? "", messages);
        }

        internal static Message? Decode(float seconds, ReadOnlySpan<byte> payload, IReadOnlyDictionary<int, Speaker> speakers)
        {
            if (!float.IsFinite(seconds) || seconds is < 0 or >= 86_400 || payload.Length < 19 ||
                BinaryPrimitives.ReadInt32LittleEndian(payload[8..]) != payload.Length - 12)
                return null;

            // The Avatar onChatMessage method index can change between game versions.
            // Identify its argument layout and known battle channels inside an entity-method packet.
            // https://github.com/toalba/wows-replay-parser/blob/main/src/wows_replay_parser/events/stream.py
            int sender = BinaryPrimitives.ReadInt32LittleEndian(payload[12..]);
            var arguments = payload[16..];
            if (!TakeString(ref arguments, 32, out var channelName)) return null;
            Channel channel;
            if (channelName.SequenceEqual("battle_common"u8)) channel = Channel.All;
            else if (channelName.SequenceEqual("battle_team"u8)) channel = Channel.Team;
            else if (channelName.SequenceEqual("battle_prebattle"u8)) channel = Channel.Division;
            else return null;
            if (!TakeString(ref arguments, 4096, out var body) ||
                !TakeString(ref arguments, 4096, out _) || !arguments.IsEmpty)
                return null;

            string text = Encoding.UTF8.GetString(body).Replace("\0", "").ReplaceLineEndings(" ").Trim();
            return text.Length == 0 ? null : new Message(seconds, sender, speakers.GetValueOrDefault(sender), channel, text);
        }

        private static bool TakeString(ref ReadOnlySpan<byte> rest, int maxLength, out ReadOnlySpan<byte> value)
        {
            value = default;
            if (rest.IsEmpty) return false;
            int prefix = rest[0] == 0xFF ? 4 : 1;
            if (rest.Length < prefix) return false;
            int length = prefix == 1 ? rest[0] : rest[1] | rest[2] << 8 | rest[3] << 16;
            if (length > maxLength || length > rest.Length - prefix) return false;
            value = rest.Slice(prefix, length);
            rest = rest[(prefix + length)..];
            return true;
        }
    }
}
