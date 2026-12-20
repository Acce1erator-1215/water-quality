using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using Newtonsoft.Json.Linq;

namespace WaterQuality.Utils
{
    internal static class ReplayChat
    {
        internal enum Channel { All, Team, Division }
        internal enum Side { Unknown, Self, Ally, Enemy }
        internal sealed record Speaker(string Name, string ShipId, Side Side, bool InOwnDivision = false);
        internal sealed record Message(float Seconds, int SenderId, Speaker? Source, Channel Channel, string Text)
        {
            public string? Sender => Source?.Name;
        }
        internal sealed record Transcript(string Stamp, string Map, IReadOnlyList<Message> Messages);

        public static Transcript Read(string path, CancellationToken token, bool useNativeFields = true)
        {
            var arena = FileUtils.ReadReplayArenaInfo(path);
            var vehicles = (JArray)arena["vehicles"]!;
            var speakers = (useNativeFields ? TryReadSpeakers(vehicles) : null) ?? ReadSpeakersManaged(vehicles);

            using var packets = ReplayPackets.Open(path, out int expanded, out var arenaId, token);
            var messages = new List<Message>();
            var own = speakers.Values.FirstOrDefault(speaker => speaker.Side == Side.Self);
            var division = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var chat = new List<ReplayPackets.Packet>(NativeChatFields.BatchSize);
            void Collect(Message? message)
            {
                if (message == null) return;
                messages.Add(message);
                if (message.Channel == Channel.Division && message.Source is { Side: Side.Self or Side.Ally } sender)
                {
                    division.Add(sender.Name);
                    if (own != null) division.Add(own.Name);
                }
            }
            void FlushChat()
            {
                if (chat.Count == 0) return;
                token.ThrowIfCancellationRequested();
                if (useNativeFields && NativeChatFields.TryRead(chat, out var results))
                {
                    foreach (var row in results)
                    {
                        var packet = chat[row.Index];
                        Collect(MessageText(packet.Seconds, row.Sender, row.Channel,
                            packet.Payload.AsSpan(row.Offset, row.Length), speakers));
                    }
                }
                else
                {
                    foreach (var packet in chat)
                        Collect(Decode(packet.Seconds, packet.Payload, speakers));
                }
                chat.Clear();
            }
            foreach (var packet in ReplayPackets.Scan(packets, expanded, (kind, size) =>
                kind == 0x08 && size is >= 19 and <= 8256 ||
                kind == 0x22 && arenaId.HasValue && own != null && size is > 4 and <= 5_000_000, token))
            {
                if (packet.Kind == 0x08)
                {
                    chat.Add(packet);
                    if (chat.Count == NativeChatFields.BatchSize) FlushChat();
                    continue;
                }
                try
                {
                    if (ReplayPostBattle.ReadDocument(packet.Payload, arenaId!.Value) is { } document)
                        division.UnionWith(useNativeFields ? DivisionMembers(document, own!) : DivisionMembersManaged(document, own!));
                }
                catch (Exception ex) when (ex is Newtonsoft.Json.JsonException or ArgumentException or InvalidCastException or OverflowException)
                { /* A missing or unreadable report should not hide the chat. */ }
            }
            FlushChat();
            for (int i = 0; i < messages.Count; i++)
                if (messages[i].Source is { Side: Side.Self or Side.Ally } speaker && division.Contains(speaker.Name))
                    messages[i] = messages[i] with { Source = speaker with { InOwnDivision = true } };
            return new Transcript((string?)arena["dateTime"] ?? "",
                (string?)arena["mapDisplayName"] ?? (string?)arena["mapName"] ?? "", messages);
        }

        internal static Dictionary<int, Speaker>? TryReadSpeakers(JArray vehicles)
        {
            var rows = vehicles.OfType<JObject>().Select(vehicle =>
            {
                int? id = (int?)vehicle["id"];
                string? name = (string?)vehicle["name"];
                return id.HasValue && name is { Length: > 0 }
                    ? new NativeStatistics.ChatVehicle(id, name, ArchivedShips.Scalar(vehicle["shipId"]), (int?)vehicle["relation"])
                    : new NativeStatistics.ChatVehicle(null, null, null, null);
            }).ToArray();
            return NativeStatistics.ReplaySpeakers(rows)?.ToDictionary(row => row.Id,
                row => new Speaker(row.Name, row.Ship, (Side)row.Side));
        }

        internal static Dictionary<int, Speaker> ReadSpeakersManaged(JArray vehicles)
        {
            var speakers = new Dictionary<int, Speaker>();
            foreach (var vehicle in vehicles.OfType<JObject>())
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
            return speakers;
        }

        internal static IEnumerable<string> DivisionMembers(JObject document, Speaker own) =>
            TryDivisionMembers(document, own) ?? DivisionMembersManaged(document, own);

        internal static string[]? TryDivisionMembers(JObject document, Speaker own)
        {
            if (WoWsNumbers.AccountId((string?)document["accountDBID"]) is not string account ||
                document["playersPublicInfo"] is not JObject roster || roster[account] is not JArray owner ||
                owner.Count is not (538 or 550))
                return [];
            if (roster.Count > 128) return null;

            var names = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { [own.Name] = 0 };
            var players = new List<NativeStatistics.DivisionPlayer>();
            foreach (var entry in roster.Properties())
            {
                if (entry.Value is not JArray player || player.Count != owner.Count) continue;
                // DeepEquals in the original parser distinguishes numeric team
                // tokens from strings. Keep all other shapes on that path.
                if (!ReadNumber(player[6], out long? team) || team is < int.MinValue or > int.MaxValue ||
                    !ReadNumber(player[14], out long? initial) ||
                    !ReadNumber(player[8], out long? group) ||
                    player[0].Type is not (JTokenType.Integer or JTokenType.String or JTokenType.Null) ||
                    player[1].Type is not (JTokenType.String or JTokenType.Null) ||
                    player[7].Type is not (JTokenType.Integer or JTokenType.String or JTokenType.Null))
                    return null;

                string? name = (string?)player[1];
                int? nameKey = null;
                if (name != null)
                {
                    if (!names.TryGetValue(name, out int key))
                    {
                        key = names.Count;
                        names.Add(name, key);
                    }
                    nameKey = key;
                }
                players.Add(new(entry.Name, player.Count, (string?)player[0], name, nameKey, (string?)player[7],
                    (int?)team, initial, group));
            }
            return NativeStatistics.ReplayDivision(new(account, 0, own.ShipId, players.ToArray()));

            static bool ReadNumber(JToken token, out long? value)
            {
                value = null;
                if (token.Type == JTokenType.Null) return true;
                if (token.Type != JTokenType.Integer ||
                    !long.TryParse(token.ToString(Newtonsoft.Json.Formatting.None), NumberStyles.AllowLeadingSign,
                        CultureInfo.InvariantCulture, out long number)) return false;
                value = number;
                return true;
            }
        }

        internal static IEnumerable<string> DivisionMembersManaged(JObject document, Speaker own)
        {
            if (WoWsNumbers.AccountId((string?)document["accountDBID"]) is not string account ||
                document["playersPublicInfo"] is not JObject roster || roster[account] is not JArray row ||
                row.Count is not (538 or 550) || (string?)row[0] != account ||
                !string.Equals((string?)row[1], own.Name, StringComparison.OrdinalIgnoreCase) ||
                (string?)row[7] != own.ShipId || (int?)row[6] is not (0 or 1) ||
                ReplayPostBattle.DivisionId(row) is not (> 0 and var group))
                return [];

            var members = roster.Values().OfType<JArray>().Where(player => player.Count == row.Count &&
                JToken.DeepEquals(player[6], row[6]) && ReplayPostBattle.DivisionId(player) == group)
                .Select(player => (string?)player[1]).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            return members.Length is 2 or 3 ? members : [];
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

            return MessageText(seconds, sender, channel, body, speakers);
        }

        private static Message? MessageText(float seconds, int sender, Channel channel, ReadOnlySpan<byte> body,
            IReadOnlyDictionary<int, Speaker> speakers)
        {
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
