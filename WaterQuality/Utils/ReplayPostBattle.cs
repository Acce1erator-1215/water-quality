using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Newtonsoft.Json.Linq;

namespace WaterQuality.Utils
{
    internal static class ReplayPostBattle
    {
        internal sealed record Result(string Outcome, int? Damage, int? Frags, int? Experience, int? Planes, int? Division);
        internal sealed record PlayerScore(string Account, string Name, string Clan, string Ship, int Team,
            int? Experience, int? Damage, int? Frags, int? Spotting, long? Potential, int? Planes,
            int? MaxHealth = null, Interaction[]? Interactions = null, double? ObjectivePoints = null, double? AntiAirPoints = null);
        internal sealed record Interaction(string Target, long Damage, long Spotting);
        internal sealed record Scoreboard(int OwnerTeam, int? Winner, PlayerScore[] Players, string OwnerAccount = "", long? NetCredits = null);
        internal sealed record ParticipantExperience(long ArenaId, string ShipId, int Experience, int? Division, DateTimeOffset? PlayedAt = null,
            int? Damage = null, int? Frags = null, int? Planes = null, bool? Won = null)
        {
            public string? Mode => Division switch { 1 => "pvp_solo", 2 => "pvp_div2", 3 => "pvp_div3", _ => null };
        }
        private sealed record Cached(string Revision, string Player, string Ship, Result? Value);
        private static readonly ConcurrentDictionary<string, Cached> Cache = new(StringComparer.OrdinalIgnoreCase);

        // Only a normal scan that reached the end may suppress a later background scan.
        // IO failures, malformed packets and cancellations never enter Cache.
        internal static bool ScannedWithoutResult(string path, string revision, string player, string ship) =>
            Cache.TryGetValue(path, out var cached) && cached.Value == null && cached.Revision == revision &&
                cached.Player == player && cached.Ship == ship;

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
            => NativeReplay.ReadCached(path, token, out var replay) ? replay?.Own(player, ship)
                : FindResult(path, (document, _) => Decode(document, player, ship), token);

        internal static Scoreboard? ReadScoreboard(string path, CancellationToken token = default)
        {
            try
            {
                return NativeReplay.ReadCached(path, token, out var replay) ? replay?.Board()
                    : FindResult(path, (document, _) => DecodeScoreboard(document), token);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Newtonsoft.Json.JsonException or
                ArgumentException or InvalidOperationException or InvalidCastException or InvalidDataException or OverflowException)
            { return null; }
        }

        internal static Scoreboard? DecodeScoreboard(JObject document)
        {
            if (document["playersPublicInfo"] is not JObject roster ||
                WoWsNumbers.AccountId((string?)document["accountDBID"]) is not string account ||
                roster[account] is not JArray { Count: 538 or 550 } owner || (string?)owner[0] != account ||
                (int?)owner[6] is not (0 or 1) || document["commonList"] is not JArray { Count: >= 4 } common)
                return null;

            var players = new System.Collections.Generic.List<PlayerScore>(roster.Count);
            foreach (var property in roster.Properties())
            {
                if (property.Value is not JArray { Count: 538 or 550 } row || (string?)row[0] != property.Name ||
                    (string?)row[1] is not { Length: > 0 and <= 128 } name ||
                    WoWsNumbers.AccountId((string?)row[7]) is not string ship || (int?)row[6] is not (0 or 1) and not 2)
                    continue;
                int shift = row.Count == 550 ? 12 : 0;
                var potential = Enumerable.Range(416 + shift, 4).Select(index => NonnegativeNumber(row[index])).ToArray();
                players.Add(new(property.Name, name, row[3].Type == JTokenType.String ? ((string)row[3]!).Trim('[', ']') : "",
                    ship, (int)row[6], Counter(row[404 + shift]), Counter(row[426 + shift]), Counter(row[32]),
                    Counter(row[412 + shift]), potential.All(value => value.HasValue) ? potential.Sum(value => (long)value!.Value) : null,
                    AirKills(row, shift), Counter(row[15]), ReadInteractions(row[405 + shift], shift != 0),
                    ObjectivePoints(row, shift), AntiAirPoints(row, shift)));
            }
            return new((int)owner[6], (int?)common[3] is -1 or 0 or 1 or 2 ? (int?)common[3] : null, players.ToArray(), account, ReadNetCredits(document));
        }

        // End-of-battle private economy layout. Round each bonus separately before deducting purchases.
        internal static long? ReadNetCredits(JObject document)
        {
            if (document["privateDataList"] is not JArray { Count: >= 10 } data ||
                data[7] is not JArray { Count: 5 } initial || data[8] is not JArray { Count: 32 } common ||
                data[9] is not JArray { Count: 6 } totals || totals[3] is not JObject credits ||
                common[15].Type != JTokenType.Boolean || !(bool)common[15]) return null;
            static decimal Amount(JToken token) => token.Type is JTokenType.Integer or JTokenType.Float
                ? token.Value<decimal>() : throw new FormatException();
            decimal Cost(int index, int applied) => common[applied].Type != JTokenType.Boolean
                ? throw new FormatException() : (bool)common[applied] ? Amount(common[index]) : 0;
            try
            {
                decimal premium = Amount(data[4]) switch
                {
                    0 => 1, 1 => Amount(common[22]), 2 => Amount(common[24]), _ => throw new FormatException()
                };
                decimal battle = Math.Ceiling(Amount(initial[0]) * premium);
                decimal gross = battle + Amount(initial[4]);
                foreach (string group in new[] { "base", "mod", "sse" })
                {
                    if (credits[group] is not JArray bonuses) return null;
                    foreach (var item in bonuses)
                    {
                        if (item is not JArray { Count: 4 } modifier) return null;
                        decimal factor = Amount(modifier[1]);
                        gross += factor == 0 ? Amount(modifier[3]) : Math.Ceiling(battle * factor);
                    }
                }
                gross = Math.Max(0, Math.Ceiling(gross * Amount(common[30]) - Amount(initial[1])));
                return (long)(gross - Cost(1, 29) - Cost(4, 29) - Cost(5, 26) - Cost(9, 27) - Cost(11, 28));
            }
            catch (Exception ex) when (ex is FormatException or OverflowException or InvalidCastException)
            { return null; }
        }

        // Public wows-constants maps for 13533378 and 13699633 agree on these interaction offsets.
        private static readonly int[] ShipDamageFields =
            [49, 50, 51, 52, 53, 54, 55, 56, 57, 58, 59, 60, 62, 63, 64, 65, 67, 68, 69, 70, 71, 72,
             73, 74, 75, 77, 78, 79, 81, 82, 83, 84, 85, 86, 87, 88, 89, 94];
        private static readonly int[] LegacyShipDamageFields =
            [48, 49, 50, 51, 52, 53, 54, 55, 56, 57, 58, 59, 61, 62, 63, 64, 66, 67, 68, 69, 70, 71,
             72, 73, 74, 76, 77, 78, 80, 81, 82, 83, 84, 85, 86, 87, 91];

        private static Interaction[]? ReadInteractions(JToken token, bool modern)
        {
            if (token is not JObject interactions) return null;
            int spottingIndex = modern ? 237 : 233;
            var damageFields = modern ? ShipDamageFields : LegacyShipDamageFields;
            if (interactions.Properties().Any(target => target.Value is not JArray fields || fields.Count <= spottingIndex)) return null;
            return interactions.Properties().Select(target =>
            {
                var fields = (JArray)target.Value;
                return new Interaction(target.Name, damageFields.Sum(index => (long)(Counter(fields[index]) ?? 0)),
                    (long)(NonnegativeNumber(fields[spottingIndex]) ?? 0));
            }).ToArray();
        }

        private static double ObjectivePoints(JArray row, int shift)
        {
            double Sum(int start, int count) => Enumerable.Range(start + shift, count).Sum(index => NonnegativeNumber(row[index]) ?? 0);
            return (Sum(431, 3) + Sum(435, 7) + Sum(452, 3) + .25 * Sum(434, 1)) / 100;
        }

        private static double AntiAirPoints(JArray row, int shift)
        {
            double Sum(int start, int count) => Enumerable.Range(start + shift, count).Sum(index => NonnegativeNumber(row[index]) ?? 0);
            return 3 * Sum(468, 4) + .75 * Sum(466, 2) + (NonnegativeNumber(row[422 + shift]) ?? 0) / 2000;
        }

        internal static ParticipantExperience? ReadParticipantExperience(string path, string account, string player, string ship,
            CancellationToken token)
        {
            try
            {
                if (NativeReplay.ReadCached(path, token, out var replay)) return replay?.Participant(account, player, ship);
                return FindResult(path, (document, arena) =>
                    DecodeParticipantExperience(document, arena, account, player, ship), token);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Newtonsoft.Json.JsonException or
                ArgumentException or InvalidOperationException or InvalidCastException or InvalidDataException or OverflowException)
            { return null; }
        }

        // Period changes revisit the same files. Store just the answer for this
        // identity, never a roster or a failure to read an expected scoreboard.
        private readonly record struct RecentKey(string Path, string Account, string Player);
        private static readonly Dictionary<RecentKey, (string Revision, ParticipantExperience? Score)> Recent = new();
        private static readonly Queue<RecentKey> RecentOrder = new();

        private static ParticipantExperience? RecentScore(string path, string account, string player, CancellationToken token)
        {
            var key = new RecentKey(Path.GetFullPath(path), account, player);
            string revision = ReplayCatalog.Revision(new FileInfo(key.Path));
            lock (Recent)
                if (Recent.TryGetValue(key, out var hit) && hit.Revision == revision) return hit.Score;

            var arena = FileUtils.ReadReplayArenaInfo(key.Path);
            ParticipantExperience? result = null;
            if (HistoryResults.IsRandom(ReplayCatalog.MatchGroup(arena)))
            {
                if (arena["vehicles"] is not JArray vehicles ||
                    HistoryResults.Timestamp((string?)arena["dateTime"] ?? "") is not DateTime playedAt) return null;
                var entry = vehicles.OfType<JObject>().FirstOrDefault(vehicle =>
                    string.Equals((string?)vehicle["name"], player, StringComparison.OrdinalIgnoreCase));
                if (entry != null)
                {
                    if ((string?)entry["shipId"] is not string ship ||
                        ReadParticipantExperience(key.Path, account, player, ship, token) is not { } score) return null;
                    result = score with { PlayedAt = new DateTimeOffset(playedAt) };
                }
            }
            token.ThrowIfCancellationRequested();
            if (ReplayCatalog.Revision(new FileInfo(key.Path)) != revision) return null;
            lock (Recent)
            {
                if (!Recent.ContainsKey(key))
                {
                    if (Recent.Count >= 2048) Recent.Remove(RecentOrder.Dequeue());
                    RecentOrder.Enqueue(key);
                }
                Recent[key] = (revision, result);
            }
            return result;
        }

        internal static ParticipantExperience[] ReadRecentExperience(string[] paths, string account, string player, CancellationToken token)
        {
            var scores = new Dictionary<long, ParticipantExperience>();
            foreach (string path in paths)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    if (RecentScore(path, account, player, token) is { } score)
                        scores.TryAdd(score.ArenaId, score);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FileFormatException or
                    ArgumentException or InvalidCastException)
                { /* A moved or invalid replay can be skipped. */ }
            }
            return scores.Values.ToArray();
        }

        internal static T? FindResult<T>(string path, Func<JObject, long, T?> decode, CancellationToken token) where T : class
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
            if (row == null) return null;
            int shift = row.Count == 550 ? 12 : 0;
            if (Counter(row[404 + shift]) is not int experience) return null;
            int? winner = document["commonList"] is JArray { Count: >= 4 } common ? (int?)common[3] : null;
            return new ParticipantExperience(arena, ship, experience, DivisionSize(row, (JObject)document["playersPublicInfo"]!),
                Damage: Counter(row[426 + shift]), Frags: Counter(row[32]), Planes: AirKills(row, shift),
                Won: winner is -1 or 0 or 1 ? winner == (int?)row[6] : null);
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
            string outcome = (int?)common[3] switch
            {
                0 or 1 => JToken.DeepEquals(common[3], own[6]) ? "win" : "loss",
                -1 => "draw", _ => "unknown"
            };
            return new Result(outcome, Number(426 + shift), Number(32),
                Number(404 + shift) is > 0 and var xp ? xp : null, AirKills(own, shift), DivisionSize(own, roster));

        }

        private static int? Counter(JToken value) =>
            value.Type == JTokenType.Integer && value.Value<long>() is >= 0 and <= int.MaxValue ? value.Value<int>() : null;

        private static double? NonnegativeNumber(JToken value) =>
            value.Type is JTokenType.Integer or JTokenType.Float &&
            value.Value<double>() is >= 0 and <= int.MaxValue and var number ? number : null;

        private static int? AirKills(JArray row, int shift) =>
            Counter(row[280 + shift]) is int ship && Counter(row[281 + shift]) is int aircraft &&
            (long)ship + aircraft <= int.MaxValue ? ship + aircraft : null;
    }
}
