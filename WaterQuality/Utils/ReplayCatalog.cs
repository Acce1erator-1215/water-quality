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
        private sealed record Cached(string Path, string Revision, Item? Item)
        {
            public (long Size, long Ticks) NumericRevision { get; } = NativeReplayPolicy.ParseRevision(Revision);
            public object? Seen { get; set; }
        }
        private readonly record struct Observed(string Path, Cached? Previous);
        private static readonly object Gate = new();
        private static readonly Dictionary<string, Cached> Files = new(StringComparer.OrdinalIgnoreCase);
        private static string? root;

        public static string Revision(FileInfo file) => NativeReplayPolicy.FormatRevision(file.Length, file.LastWriteTimeUtc.Ticks);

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

        // The managed path index owns Windows ordinal matching. Only numeric
        // file observations cross into Rust, at most one call per batch.
        private static Observed Observe(ref FileSystemEntry file)
        {
            Span<char> path = stackalloc char[512];
            if (!Path.TryJoin(file.Directory, file.FileName, path, out int length) ||
                !Files.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(path[..length], out var cached))
                return new(file.ToFullPath(), null);
            return new(path[..length].SequenceEqual(cached.Path) ? cached.Path : file.ToFullPath(), cached);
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
                    foreach (var saved in HistoryStore.ReadScanCache<Item[]>(cacheDb, "headers", NativeStatistics.PersistedReplayHeaders) ?? [])
                        if (saved is { Path.Length: > 0, Revision.Length: > 0, Stamp.Length: > 0, Player.Length: > 0,
                            Ship.Length: > 0, Map: not null, MatchGroup: not null })
                            Files[saved.Path] = new Cached(saved.Path, saved.Revision, saved);
                }
                var scan = new object();
                var files = new FileSystemEnumerable<(Observed File, long Size, long Ticks)>(folder,
                    (ref FileSystemEntry entry) => (Observe(ref entry), entry.Length, entry.LastWriteTimeUtc.UtcTicks),
                    new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint })
                {
                    ShouldIncludePredicate = (ref FileSystemEntry entry) =>
                        !entry.IsDirectory && entry.FileName.EndsWith(".wowsreplay", StringComparison.OrdinalIgnoreCase)
                };
                var observed = new Observed[NativeReplayPolicy.BatchSize];
                var revisions = new NativeReplayPolicy.Observation[observed.Length];
                var reusable = new byte[observed.Length];
                int count = 0;

                void Flush()
                {
                    if (count == 0) return;
                    bool native = NativeReplayPolicy.TryReuse(revisions, count, reusable);
                    bool updatedBatch = false;
                    for (int i = 0; i < count; i++)
                    {
                        var file = observed[i];
                        var cached = file.Previous;
                        // An alias encountered earlier in this batch may have
                        // replaced the original cache entry.
                        if (updatedBatch) Files.TryGetValue(file.Path, out cached);
                        if (cached != null &&
                            (native && ReferenceEquals(cached, file.Previous)
                                ? reusable[i] == 1 : revisions[i].Revision == cached.Revision))
                        {
                            cached.Seen = scan;
                            continue;
                        }
                        updatedBatch = true;
                        changed = true;
                        string path = file.Path;
                        try
                        {
                            var revision = revisions[i].Revision;
                            Files[path] = new Cached(path, revision, ReadItem(path, revision)) { Seen = scan };
                        }
                        catch (Exception ex) when (ex is FileFormatException or ArgumentException or InvalidCastException)
                        {
                            try { Files[path] = new Cached(path, Revision(new FileInfo(path)), null) { Seen = scan }; }
                            catch (Exception readError) when (readError is IOException or UnauthorizedAccessException) { Files.Remove(path); }
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                        { Files.Remove(path); }
                    }
                    count = 0;
                }

                foreach (var (file, size, ticks) in files)
                {
                    observed[count] = file;
                    var (oldSize, oldTicks) = file.Previous?.NumericRevision ?? (-1L, -1L);
                    revisions[count++] = new(size, ticks, oldSize, oldTicks);
                    if (count == observed.Length) Flush();
                }
                Flush();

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
            if (arena.PlayerName is not { Length: > 0 } player) return null;
            string? stamp = arena.CatalogStamp;
            if (stamp == null)
            {
                if (!DateTime.TryParseExact(arena.DateTime, "dd.MM.yyyy HH:mm:ss",
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) return null;
                stamp = date.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            }
            return new Item(path, stamp, player, arena.Map, arena.Ship, revision,
                arena.CatalogGroup ?? MatchGroup(arena.MatchGroup?.Trim(), arena.GameType?.Trim(), arena.Scenario, ""), arenaId);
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

        internal static string MatchGroup(string? group, string? type, string? scenario, string fallback)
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
