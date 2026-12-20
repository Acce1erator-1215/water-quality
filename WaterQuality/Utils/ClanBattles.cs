using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using WaterQuality.Models;

namespace WaterQuality.Utils
{
    internal static class ClanBattles
    {
        private static readonly SemaphoreSlim Slots = new(2);
        private static readonly SemaphoreSlim IdentitySlots = new(4);
        private sealed record Snapshot(HashSet<string> Participants, HashSet<string> Verified, DateTime Expires);
        private static readonly Dictionary<(Server, string), Snapshot> Cache = new();

        internal static bool Eligible(Player player) =>
            !player.IsHidden && player.Server != Server.AUTO && WoWsNumbers.IsPlayer(player.Name);

        // Resolve missing archive fields without rewriting the original roster or clan tag.
        private sealed record Member(Player Player, string Id, string Clan);
        private static async Task<Member?> Resolve(Player player, ReplayStatsClient? lookup, CancellationToken token)
        {
            string? id = WoWsNumbers.AccountId(player.ID);
            string? clan = WoWsNumbers.AccountId(player.ClanID);
            if (id != null && clan != null) return new(player, id, clan);
            if (lookup == null) return null;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            try
            {
                await IdentitySlots.WaitAsync(token);
                try
                {
                    timeout.CancelAfter(TimeSpan.FromSeconds(6));
                    id ??= await lookup.LookupAccountId(player.Server, player.Name, timeout.Token);
                    if (id == null) return null;
                    clan ??= await lookup.LookupClanId(player.Server, id, timeout.Token);
                    return clan == null ? null : new(player, id, clan);
                }
                finally { IdentitySlots.Release(); }
            }
            catch (Exception ex) when (LookupFailed(ex)) { return null; }
        }

        private static bool LookupFailed(Exception ex) =>
            ex is OperationCanceledException or HttpRequestException or Newtonsoft.Json.JsonException;

        internal static async Task<int> Load(IEnumerable<Player> players, CancellationToken token,
            ReplayStatsClient? archiveLookup = null, bool refresh = false,
            Func<string, CancellationToken, Task<JObject>>? getJson = null)
        {
            var candidates = players.Where(Eligible).Where(p => refresh ||
                !string.IsNullOrWhiteSpace(p.ClanTag) || WoWsNumbers.AccountId(p.ClanID) != null);
            var members = await Task.WhenAll(candidates.Select(p => Resolve(p, archiveLookup, token)));
            var groups = members.OfType<Member>().GroupBy(m => (m.Player.Server, m.Clan));
            var counts = await Task.WhenAll(groups.Select(async group =>
            {
                try
                {
                    await Slots.WaitAsync(token);
                    try
                    {
                        var snapshot = await Read(group.Key, token, refresh, getJson ?? NetworkUtils.GetJson);
                        if (snapshot == null || token.IsCancellationRequested) return 0;
                        int verified = 0;
                        foreach (var member in group)
                        {
                            bool played = snapshot.Participants.Contains(member.Id);
                            if (!played && !snapshot.Verified.Contains(member.Id)) continue;
                            member.Player.PlayedClanBattles = played;
                            verified++;
                        }
                        return verified;
                    }
                    finally { Slots.Release(); }
                }
                catch (Exception ex) when (LookupFailed(ex)) { return 0; }
            }));
            return counts.Sum();
        }

        // Called on the roster dispatcher. Keep only participant IDs, not the member profiles.
        private static async Task<Snapshot?> Read((Server Server, string Clan) key, CancellationToken token,
            bool refresh, Func<string, CancellationToken, Task<JObject>> getJson)
        {
            lock (Cache)
                if (!refresh && Cache.TryGetValue(key, out var cached) && cached.Expires > DateTime.UtcNow) return cached;
            string host = ServerExt.GetFullUrlStringByServer(key.Server);
            string url = $"https://clans.{host}/api/members/{key.Clan}/?battle_type=cvc";
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(6));
            // Without an explicit season the API can return all zero counts.
            var index = await getJson(url, timeout.Token).ConfigureAwait(false);
            int season = Members(index).Select(m => Number(m["season_id"]) ?? 0).DefaultIfEmpty().Max();
            if (season == 0) return null;
            async Task<JObject?> GetSeason(int requested)
            {
                try { return await getJson($"{url}&season={requested}", timeout.Token).ConfigureAwait(false); }
                catch (Exception ex) when (!token.IsCancellationRequested && LookupFailed(ex)) { return null; }
            }

            var pages = await Task.WhenAll(Enumerable.Range(0, Math.Min(2, season))
                .Select(offset => GetSeason(season - offset))).ConfigureAwait(false);
            var participants = new HashSet<string>();
            // A single positive is conclusive. Clearing an existing star needs both seasons.
            HashSet<string>? verified = null;
            bool complete = true;
            foreach (var data in pages)
            {
                var observed = new HashSet<string>();
                if (data == null || !Collect(data, season, participants, observed)) complete = false;
                if (verified == null) verified = observed;
                else verified.IntersectWith(observed);
            }
            token.ThrowIfCancellationRequested();
            var result = new Snapshot(participants, complete && verified != null ? verified : new(), DateTime.UtcNow.AddMinutes(20));
            if (!complete) return result;
            lock (Cache)
            {
                if (Cache.Count >= 256) Cache.Clear();
                Cache[key] = result;
            }
            return result;
        }

        private static int? Number(JToken? token) =>
            token?.Type == JTokenType.Integer && int.TryParse(token.ToString(), out int n) && n >= 0 ? n : null;

        private static IEnumerable<JObject> Members(JObject data) =>
            data["status"]?.ToString() == "ok" && data["is_hidden_statistics"] is JValue { Value: false }
                && data["items"] is JArray items ? items.OfType<JObject>() : Array.Empty<JObject>();

        // season_id identifies the latest season even when the requested counts are for its predecessor.
        internal static bool Collect(JObject data, int latest, HashSet<string> participants, HashSet<string>? observed = null)
        {
            if (NativeClanSeason.Read(data, latest) is not { } result)
                return CollectManaged(data, latest, participants, observed);
            // Apply only after validating the whole native reply. A valid empty
            // page still cannot clear existing stars.
            participants.UnionWith(result.Participants.Select(NativeClanSeason.Season.Id));
            observed?.UnionWith(result.Observed.Select(NativeClanSeason.Season.Id));
            return result.Observed.Length != 0;
        }

        internal static bool CollectManaged(JObject data, int latest, HashSet<string> participants, HashSet<string>? observed = null)
        {
            bool valid = false;
            foreach (var member in Members(data))
            {
                if (member["is_hidden_statistics"] is not JValue { Value: false } ||
                    Number(member["season_id"]) != latest ||
                    WoWsNumbers.AccountId(member["id"]?.ToString()) is not string id ||
                    Number(member["battles_count"]) is not int count) continue;
                observed?.Add(id);
                valid = true;
                if (count > 0) participants.Add(id);
            }
            return valid;
        }
    }
}
