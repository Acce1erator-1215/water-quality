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
        private sealed record Snapshot(HashSet<string> Participants, DateTime Expires);
        private static readonly Dictionary<(Server, string), Snapshot> Cache = new();

        internal static async Task Load(IEnumerable<Player> players, CancellationToken token)
        {
            var groups = players.Where(p => !p.IsHidden && p.Server != Server.AUTO &&
                WoWsNumbers.AccountId(p.ID) != null && WoWsNumbers.AccountId(p.ClanID) != null)
                .GroupBy(p => (p.Server, p.ClanID));
            await Task.WhenAll(groups.Select(async group =>
            {
                try
                {
                    await Slots.WaitAsync(token);
                    try
                    {
                        var snapshot = await Read(group.Key, token);
                        if (snapshot == null || token.IsCancellationRequested) return;
                        foreach (var player in group)
                            player.PlayedClanBattles = snapshot.Participants.Contains(player.ID);
                    }
                    finally { Slots.Release(); }
                }
                catch (Exception ex) when (ex is OperationCanceledException or HttpRequestException or Newtonsoft.Json.JsonException)
                {
                    // Optional stats. A failed lookup never means zero battles.
                }
            }));
        }

        // Called on the roster dispatcher. Keep only participant IDs, not the member profiles.
        private static async Task<Snapshot?> Read((Server Server, string Clan) key, CancellationToken token)
        {
            lock (Cache)
                if (Cache.TryGetValue(key, out var cached) && cached.Expires > DateTime.UtcNow) return cached;
            string host = ServerExt.GetFullUrlStringByServer(key.Server);
            string url = $"https://clans.{host}/api/members/{key.Clan}/?battle_type=cvc";
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(6));
            // Without an explicit season the API can return all zero counts.
            var index = await NetworkUtils.GetJson(url, timeout.Token).ConfigureAwait(false);
            int season = Members(index).Select(m => Number(m["season_id"]) ?? 0).DefaultIfEmpty().Max();
            if (season == 0) return null;
            var participants = new HashSet<string>();
            bool complete = true;
            for (int requested = season; requested > 0 && requested >= season - 1; requested--)
            {
                try
                {
                    var data = await NetworkUtils.GetJson($"{url}&season={requested}", timeout.Token).ConfigureAwait(false);
                    if (!Collect(data, season, participants)) complete = false;
                }
                catch (Exception ex) when (!token.IsCancellationRequested &&
                    ex is OperationCanceledException or HttpRequestException or Newtonsoft.Json.JsonException)
                {
                    complete = false;
                }
            }
            var result = new Snapshot(participants, DateTime.UtcNow.AddMinutes(20));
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
        internal static bool Collect(JObject data, int latest, HashSet<string> participants)
        {
            bool valid = false;
            foreach (var member in Members(data))
            {
                if (member["is_hidden_statistics"] is not JValue { Value: false } ||
                    Number(member["season_id"]) != latest ||
                    WoWsNumbers.AccountId(member["id"]?.ToString()) is not string id ||
                    Number(member["battles_count"]) is not int count) continue;
                valid = true;
                if (count > 0) participants.Add(id);
            }
            return valid;
        }
    }
}
