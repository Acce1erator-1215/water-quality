using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace ApeRadar.Utils
{
    internal static class ReplayCatalog
    {
        internal sealed record Item(string Path, string Stamp, string Player, string Map, string Ship, string Revision);
        private sealed record Cached(string Revision, Item? Item);
        private static readonly object Gate = new();
        private static readonly Dictionary<string, Cached> Files = new(StringComparer.OrdinalIgnoreCase);
        private static string? root;

        public static string Revision(FileInfo file) => $"{file.Length:X}:{file.LastWriteTimeUtc.Ticks:X}";

        public static List<Item> Scan(string gamePath)
        {
            if (string.IsNullOrWhiteSpace(gamePath)) return [];
            string folder = Path.Combine(gamePath, "replays");
            if (!Directory.Exists(folder)) return [];
            lock (Gate)
            {
                if (!string.Equals(root, folder, StringComparison.OrdinalIgnoreCase))
                {
                    Files.Clear();
                    root = folder;
                }
                var current = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var path in Directory.EnumerateFiles(folder, "*.wowsreplay", new EnumerationOptions {
                    RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint
                }))
                {
                    current.Add(path);
                    try
                    {
                        var revision = Revision(new FileInfo(path));
                        if (Files.TryGetValue(path, out var existing) && existing.Revision == revision) continue;
                        Files[path] = new Cached(revision, ReadItem(path, revision));
                    }
                    catch (Exception ex) when (ex is FileFormatException or ArgumentException or InvalidCastException)
                    {
                        try { Files[path] = new Cached(Revision(new FileInfo(path)), null); }
                        catch (Exception readError) when (readError is IOException or UnauthorizedAccessException) { Files.Remove(path); }
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    { Files.Remove(path); }
                }

                foreach (var path in Files.Keys.Where(path => !current.Contains(path)).ToArray()) Files.Remove(path);
                return Files.Values.Select(value => value.Item).OfType<Item>().ToList();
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
                    if (ReadItem(path, revision) is Item item) items.Add(item);
                }
                catch (Exception ex) when (ex is IOException or FileFormatException or ArgumentException or UnauthorizedAccessException)
                { /* Archived files may have been moved or removed. */ }
            }
            return items;
        }

        private static Item? ReadItem(string path, string revision)
        {
            var arena = FileUtils.ReadReplayArenaInfo(path);
            if ((string?)arena["playerName"] is not { Length: > 0 } player ||
                !DateTime.TryParseExact((string?)arena["dateTime"], "dd.MM.yyyy HH:mm:ss",
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                return null;

            var vehicles = (JArray)arena["vehicles"]!;
            string ship = (string?)vehicles.FirstOrDefault(vehicle => (int?)vehicle["relation"] == 0)?["shipId"] ?? "-1";
            string map = (string?)arena["mapDisplayName"] ?? (string?)arena["mapName"] ?? "";
            return new Item(path, date.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture), player, map, ship, revision);
        }
    }
}
