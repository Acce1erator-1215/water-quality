using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Newtonsoft.Json.Linq;

namespace ApeRadar.Utils
{
    internal static class ReplayPostBattle
    {
        internal sealed record Result(string Outcome, int? Damage, int? Frags, int? Experience, int? Planes, int? Division);
        internal sealed record ParticipantExperience(long ArenaId, string ShipId, int Experience, int? Division, DateTimeOffset? PlayedAt = null)
        {
            public string? Mode => Division switch { 1 => "pvp_solo", 2 => "pvp_div2", 3 => "pvp_div3", _ => null };
        }
        private sealed record Cached(string Revision, string Player, string Ship, Result? Value);
        private static readonly ConcurrentDictionary<string, Cached> Cache = new(StringComparer.OrdinalIgnoreCase);

        public static Result? Read(string path, string revision, string player, string ship, CancellationToken token = default)
        {
            if (Cache.TryGetValue(path, out var cached) && cached.Revision == revision &&
                cached.Player == player && cached.Ship == ship) return cached.Value;
            try
            {
                var result = ReadFile(path, player, ship, token);
                Cache[path] = new Cached(revision, player, ship, result);
                return result;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Newtonsoft.Json.JsonException or
                ArgumentException or InvalidOperationException or InvalidCastException or InvalidDataException or OverflowException)
            {
                return null;
            }
        }

        private static Result? ReadFile(string path, string player, string ship, CancellationToken token)
            => FindResult(path, (document, _) => Decode(document, player, ship), token);

        internal static ParticipantExperience? ReadParticipantExperience(string path, string account, string player, string ship,
            CancellationToken token)
        {
            try
            {
                return FindResult(path, (document, arena) =>
                    DecodeParticipantExperience(document, arena, account, player, ship), token);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Newtonsoft.Json.JsonException or
                ArgumentException or InvalidOperationException or InvalidCastException or InvalidDataException or OverflowException)
            { return null; }
        }

        internal static ParticipantExperience[] ReadRecentExperience(string[] paths, string account, string player, CancellationToken token)
        {
            var scores = new System.Collections.Generic.Dictionary<long, ParticipantExperience>();
            foreach (string path in paths)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    var arena = FileUtils.ReadReplayArenaInfo(path);
                    if (!HistoryResults.IsRandom(ReplayCatalog.MatchGroup(arena)) || arena["vehicles"] is not JArray vehicles ||
                        HistoryResults.Timestamp((string?)arena["dateTime"] ?? "") is not DateTime playedAt) continue;
                    var entry = vehicles.OfType<JObject>().FirstOrDefault(vehicle =>
                        string.Equals((string?)vehicle["name"], player, StringComparison.OrdinalIgnoreCase));
                    if ((string?)entry?["shipId"] is string ship &&
                        ReadParticipantExperience(path, account, player, ship, token) is { } score)
                        scores.TryAdd(score.ArenaId, score with { PlayedAt = new DateTimeOffset(playedAt) });
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FileFormatException or
                    ArgumentException or InvalidCastException)
                { /* A moved or invalid replay can be skipped. */ }
            }
            return scores.Values.ToArray();
        }

        private static T? FindResult<T>(string path, Func<JObject, long, T?> decode, CancellationToken token) where T : class
        {
            using var packets = ReplayPackets.Open(path, out int expanded, out long? arenaId, token);
            if (arenaId == null) return null;
            foreach (var packet in ReplayPackets.Scan(packets, expanded, (kind, length) => kind == 0x22 && length is > 4 and <= 5_000_000, token))
            {
                if (ReadDocument(packet.Payload, arenaId.Value) is { } document && decode(document, arenaId.Value) is { } result)
                    return result;
            }
            return null;
        }

        internal static ParticipantExperience? DecodeParticipantExperience(JObject document, long arena, string account,
            string player, string ship)
        {
            var row = PlayerRow(document, account, player, ship);
            return row != null && Counter(row[row.Count == 550 ? 416 : 404]) is > 0 and var experience
                ? new ParticipantExperience(arena, ship, experience, DivisionSize(row, (JObject)document["playersPublicInfo"]!))
                : null;
        }

        internal static string SampleLabel(ParticipantExperience[] samples, long battles)
        {
            if (samples.Length == 0 || samples.Length > battles) return "—";
            return $"{samples.Average(sample => sample.Experience):0} ({samples.Length}/{battles})";
        }

        private static JArray? PlayerRow(JObject document, string account, string player, string ship)
        {
            if (document["playersPublicInfo"] is not JObject roster || roster[account] is not JArray row ||
                row.Count is not (538 or 550) || (string?)row[0] != account || (string?)row[7] != ship ||
                !string.Equals((string?)row[1], player, StringComparison.OrdinalIgnoreCase) || (int?)row[6] is not (0 or 1))
                return null;
            return row;
        }

        internal static JObject? ReadDocument(byte[] payload, long arenaId)
        {
            if (payload.Length <= 4 || BinaryPrimitives.ReadInt32LittleEndian(payload) != payload.Length - 4) return null;
            var document = JObject.Parse(Encoding.UTF8.GetString(payload, 4, payload.Length - 4));
            return (long?)document["arenaUniqueID"] == arenaId ? document : null;
        }

        internal static long? DivisionId(JArray row) =>
            (long?)row[14] is >= 0 and var initial ? initial : (long?)row[8] is >= 0 and var group ? group : null;

        private static int? DivisionSize(JArray player, JObject roster)
        {
            if (DivisionId(player) is not long group) return null;
            if (group == 0) return 1;
            int members = roster.Values().OfType<JArray>().Count(row => row.Count == player.Count &&
                JToken.DeepEquals(row[6], player[6]) && DivisionId(row) == group);
            return members is 2 or 3 ? members : null;
        }

        internal static Result? Decode(JObject document, string player, string ship)
        {
            if (WoWsNumbers.AccountId((string?)document["accountDBID"]) is not string account ||
                PlayerRow(document, account, player, ship) is not { } own ||
                document["playersPublicInfo"] is not JObject roster || document["commonList"] is not JArray { Count: >= 4 } common)
                return null;

            // Public post-battle row schemas measured for 15.3–15.9 and 15.10–15.11.
            // See toalba/wows-replay-parser, battle_results.py.
            int shift = own.Count == 550 ? 12 : 0;
            int? Number(int index) => Counter(own[index]);
            int? aircraft = Number(280 + shift) is int fromShip && Number(281 + shift) is int fromAircraft &&
                (long)fromShip + fromAircraft <= int.MaxValue ? fromShip + fromAircraft : null;
            string outcome = (int?)common[3] switch
            {
                0 or 1 => JToken.DeepEquals(common[3], own[6]) ? "win" : "loss",
                -1 => "draw", _ => "unknown"
            };
            return new Result(outcome, Number(426 + shift), Number(32),
                Number(404 + shift) is > 0 and var xp ? xp : null, aircraft, DivisionSize(own, roster));

        }

        private static int? Counter(JToken value) =>
            value.Type == JTokenType.Integer && value.Value<long>() is >= 0 and <= int.MaxValue ? value.Value<int>() : null;
    }
}
