using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Enumeration;
using System.Linq;
using WaterQuality.Models;
using Newtonsoft.Json.Linq;

namespace WaterQuality.Utils
{
    internal static class ReplayCatalog
    {
        internal sealed record Item(string Path, string Stamp, string Player, string Map, string Ship, string Revision, string MatchGroup, string? ArenaId);
        private sealed record Cached(string Revision, Item? Item)
        {
            public object? Seen { get; set; }
        }
        private static readonly object Gate = new();
        private static readonly Dictionary<string, Cached> Files = new(StringComparer.OrdinalIgnoreCase);
        private static string? root;

        public static string Revision(FileInfo file) => $"{file.Length:X}:{file.LastWriteTimeUtc.Ticks:X}";

        internal static string? ResolveCurrent(string gamePath, string? linked, DateTime? stamp, string? player, string? ship)
        {
            bool Matches(Item item) => HistoryResults.Timestamp(item.Stamp) == stamp &&
                string.Equals(item.Player, player, StringComparison.OrdinalIgnoreCase) &&
                (string.IsNullOrEmpty(ship) || ship == "-1" || item.Ship == ship);

            if (linked != null && Path.IsPathFullyQualified(linked) && File.Exists(linked) &&
                string.Equals(Path.GetExtension(linked), ".wowsreplay", StringComparison.OrdinalIgnoreCase) &&
                FromKnownFiles([linked]).Any(Matches)) return linked;
            if (stamp == null || string.IsNullOrWhiteSpace(player)) return null;
            return Scan(gamePath).Where(Matches).OrderByDescending(item => File.GetLastWriteTimeUtc(item.Path))
                .FirstOrDefault()?.Path;
        }

        // Directory enumeration already provides the size and modification time.
        // Test the cached path and revision on the stack before allocating a FileInfo.
        private static bool NeedsRead(ref FileSystemEntry file, object scan)
        {
            if (file.IsDirectory || !file.FileName.EndsWith(".wowsreplay", StringComparison.OrdinalIgnoreCase)) return false;
            Span<char> path = stackalloc char[512];
            Span<char> revision = stackalloc char[33];
            if (!Path.TryJoin(file.Directory, file.FileName, path, out int length) ||
                !Files.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(path[..length], out var cached) ||
                !revision.TryWrite($"{file.Length:X}:{file.LastWriteTimeUtc.UtcTicks:X}", out int written) ||
                !revision[..written].SequenceEqual(cached.Revision)) return true;
            cached.Seen = scan;
            return false;
        }

        public static List<Item> Scan(string gamePath, string? cacheDb = null)
        {
            if (string.IsNullOrWhiteSpace(gamePath)) return [];
            string folder = Path.GetFullPath(Path.Combine(gamePath, "replays"));
            if (!Directory.Exists(folder)) return [];
            lock (Gate)
            {
                if (!string.Equals(root, folder, StringComparison.OrdinalIgnoreCase))
                {
                    Files.Clear();
                    root = folder;
                }
                // Only use metadata for paths enumerated below, with matching size and last write time.
                bool changed = false;
                if (cacheDb != null && Files.Count == 0)
                {
                    foreach (var saved in HistoryStore.ReadScanCache<Item[]>(cacheDb, "headers") ?? [])
                        if (saved is { Path.Length: > 0, Revision.Length: > 0, Stamp.Length: > 0, Player.Length: > 0,
                            Ship.Length: > 0, Map: not null, MatchGroup: not null })
                            Files[saved.Path] = new Cached(saved.Revision, saved);
                }
                var scan = new object();
                var changedFiles = new FileSystemEnumerable<FileInfo>(folder, (ref FileSystemEntry entry) => (FileInfo)entry.ToFileSystemInfo(),
                    new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint })
                {
                    ShouldIncludePredicate = (ref FileSystemEntry entry) => NeedsRead(ref entry, scan)
                };
                foreach (var file in changedFiles)
                {
                    string path = file.FullName;
                    changed = true;
                    try
                    {
                        var revision = Revision(file);
                        Files[path] = new Cached(revision, ReadItem(path, revision)) { Seen = scan };
                    }
                    catch (Exception ex) when (ex is FileFormatException or ArgumentException or InvalidCastException)
                    {
                        try { Files[path] = new Cached(Revision(new FileInfo(path)), null) { Seen = scan }; }
                        catch (Exception readError) when (readError is IOException or UnauthorizedAccessException) { Files.Remove(path); }
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    { Files.Remove(path); }
                }

                foreach (var pair in Files)
                    if (pair.Value.Seen != scan) changed |= Files.Remove(pair.Key);
                var items = Files.Values.Select(value => value.Item).OfType<Item>().ToList();
                if (changed && cacheDb != null) HistoryStore.SaveScanCache(cacheDb, "headers", items);
                return items;
            }
        }

        public static List<Item> FromKnownFiles(IEnumerable<string> paths)
        {
            var items = new List<Item>();
            foreach (var path in paths)
            {
                if (!Path.IsPathFullyQualified(path)) continue;
                try
                {
                    var revision = Revision(new FileInfo(path));
                    lock (Gate)
                    {
                        if (Files.TryGetValue(path, out var hit) && hit.Revision == revision && hit.Item != null)
                        {
                            items.Add(hit.Item);
                            continue;
                        }
                    }
                    if (ReadItem(path, revision) is Item item) items.Add(item);
                }
                catch (Exception ex) when (ex is IOException or FileFormatException or ArgumentException or UnauthorizedAccessException)
                { /* Archived files may have been moved or removed. */ }
            }
            return items;
        }

        internal static string? LogArenaId(string path)
        {
            string revision = Revision(new FileInfo(path));
            lock (Gate)
                if (Files.TryGetValue(path, out var existing) && existing.Revision == revision && existing.Item != null)
                    return existing.Item.ArenaId;
            FileUtils.ReadCatalogHeader(path, out var arenaId);
            return arenaId;
        }

        private static Item? ReadItem(string path, string revision)
        {
            var arena = FileUtils.ReadCatalogHeader(path, out var arenaId);
            if ((string?)arena["playerName"] is not { Length: > 0 } player ||
                !DateTime.TryParseExact((string?)arena["dateTime"], "dd.MM.yyyy HH:mm:ss",
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                return null;

            var vehicles = (JArray)arena["vehicles"]!;
            string ship = (string?)vehicles.FirstOrDefault(vehicle => (int?)vehicle["relation"] == 0)?["shipId"] ?? "-1";
            string map = (string?)arena["mapDisplayName"] ?? (string?)arena["mapName"] ?? "";
            return new Item(path, date.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture), player, map, ship, revision,
                MatchGroup(arena), arenaId);
        }

        internal static string MatchGroup(string raw, string fallback)
        {
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(raw);
                var arena = doc.RootElement;
                return MatchGroup(arena.Scalar("matchGroup")?.Trim(), arena.Scalar("gameType")?.Trim(), arena.Scalar("scenario"), fallback);
            }
            catch (System.Text.Json.JsonException) { return MatchGroup(JObject.Parse(raw), fallback); }
        }

        internal static string MatchGroup(JObject arena, string fallback = "") =>
            MatchGroup(ArchivedShips.Scalar(arena["matchGroup"])?.Trim(), ArchivedShips.Scalar(arena["gameType"])?.Trim(),
                ArchivedShips.Scalar(arena["scenario"]), fallback);

        private static string MatchGroup(string? group, string? type, string? scenario, string fallback)
        {
            // ST_Test training replays can carry RandomBattle / pvp even with human-defined bots.
            if (string.Equals(scenario, "ST_Test", StringComparison.OrdinalIgnoreCase) ||
                type?.StartsWith("Training", StringComparison.OrdinalIgnoreCase) == true) return "training";
            if (IsClanBattle(type)) return type!;
            if (string.IsNullOrEmpty(group))
            {
                if (string.Equals(type, "RandomBattle", StringComparison.OrdinalIgnoreCase)) return "pvp";
                return string.IsNullOrEmpty(type) ? fallback : type;
            }
            if (HistoryResults.IsRandom(group) && !string.IsNullOrWhiteSpace(type) &&
                !string.Equals(type, "RandomBattle", StringComparison.OrdinalIgnoreCase)) return type;
            return group;
        }

        internal static Server? RosterSecondaryServer(string matchGroup, Server primary, Server configured) =>
            configured != Server.AUTO && configured != primary && IsClanBattle(matchGroup) ? configured : null;

        private static bool IsClanBattle(string? mode) =>
            mode?.Trim().ToLowerInvariant() is "clan" or "clanbattle" or "clanbattles" or "clanwar" or "clanwars" or "cw";
    }
}
