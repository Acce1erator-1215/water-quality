using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using System.Collections.Frozen;

namespace WaterQuality.Utils
{
    internal static class TestShips
    {
        // Offline fallback for installations without a readable game package.
        private static readonly FrozenSet<string> Fallback = new string[]
        {
            "3246831056", // PRSS999
            "3247355344", // PRSC999
            "3488528080", // PJSC769: withdrawn, not released
            "3352246256", // PASB899
            "3331274736", // PASB919
            "3330226160", // PASB920
            "3256825840", // PASB990
            "3249485808", // PASB997
            "3248437232", // PASB998
            "3521034224", // PASC738
            "3352180720", // PASD899
            "3340154864", // PASS910
            "3445569488", // PBSB810
            "3330193360", // PBSC920
            "3341760336", // PFSB909
            "3435018064", // PFSD820
            "4178556720", // PGSA111
            "3760174896", // PGSA510
            "3256858416", // PGSA990
            "3426694960", // PGSB828
            "3332323120", // PGSB918
            "3257874224", // PGSB989
            "3256760112", // PGSD990
            "4284430096", // PHSB010
            "4278138640", // PHSB016
            "4277090064", // PHSB017
            "4276041488", // PHSB018
            "4274992912", // PHSB019
            "3529422608", // PHSC730
            "3258890000", // PHSC988
            "3256792848", // PHSC990
            "3248404240", // PHSC998
            "3256825584", // PISB990
            "3342776048", // PISC908
            "3256792816", // PISC990
            "3550394064", // PJSC710
            "3256858064", // PRSA990
            "3530503632", // PRSB729
            "3437180368", // PRSB818
            "3720263120", // PRSC548
            "3267278288", // PRSC980
            "3256792528", // PRSC990
            "3550361040", // PRSD710
            "3550426544", // PSSB710
            "3540923824", // PSSD719
            "3249452400", // PUSC997
            "3542037840", // PVSB718
            "3539940688", // PVSB720
            "3256825168", // PVSB990
            "3530437936", // PWSD729
            "3256759600", // PWSD990
            "3550426320", // PZSB710
        }.ToFrozenSet();

        // These released event ships still carry a test group in the live client.
        // Match only these exact variants, never their parent ships or names.
        private static bool ReleasedEventShip(string id) => id is
            "3750639568" or "3765352432" or "3752802096" or "3709777872"; // Somme, Rattlehead, AL P. Heinrich, AL Cheshire

        internal sealed record Snapshot(string Stamp, FrozenSet<string> Ids, IReadOnlyDictionary<string, GameShipCatalog.Ship> Ships)
        {
            internal bool Mask(string? id, bool developerMode) => !developerMode && id != null && Ids.Contains(id);
        }

        internal static readonly Snapshot Bundled = new("", Fallback, new Dictionary<string, GameShipCatalog.Ship>());
        private static readonly SemaphoreSlim RefreshGate = new(1);
        private static string? source;
        private static Snapshot active = Bundled;
        internal static Snapshot Current => Volatile.Read(ref active);
        internal static bool Mask(string? shipId, bool developerMode) => Current.Mask(shipId, developerMode);

        internal static GameShipCatalog.Disposition ManagedDisposition(string id, GameShipCatalog.Ship ship) =>
        ship.Released || ReleasedEventShip(id) ? GameShipCatalog.Disposition.Released :
        ship.Testing ? GameShipCatalog.Disposition.Testing : GameShipCatalog.Disposition.Keep;

    internal static Snapshot Merge(Snapshot previous, string stamp, Dictionary<string, GameShipCatalog.Ship> ships)
        {
            // Disappearing from the data, disabled and notForBattle are not evidence of release.
            var ids = new HashSet<string>(previous.Ids);
            foreach (var (id, ship) in ships)
            {
                var disposition = ship.NativeDisposition ?? ManagedDisposition(id, ship);
                if (disposition == GameShipCatalog.Disposition.Released) ids.Remove(id);
                else if (disposition == GameShipCatalog.Disposition.Testing) ids.Add(id);
            }
            return new(stamp, ids.ToFrozenSet(), ships);
        }

        // Use installed, not available: the launcher may be preloading the next version.
        internal static string Build(string folder)
        {
            string manifest = Path.Combine(folder, "game_info.xml");
            if (File.Exists(manifest))
            {
                using var file = File.OpenRead(manifest);
                using var xml = XmlReader.Create(file, new XmlReaderSettings { MaxCharactersInDocument = 1_000_000 });
                while (xml.Read())
                    if (xml.NodeType == XmlNodeType.Element && xml.LocalName == "version" && xml.GetAttribute("name") == "client"
                        && xml.GetAttribute("installed")?.Split('.')[^1] is string build && Valid(build))
                        return build;
            }
            // Some Steam installations do not have the WGC manifest.
            return Directory.EnumerateDirectories(Path.Combine(folder, "bin"))
                .Where(dir => Valid(Path.GetFileName(dir)) && File.Exists(Path.Combine(dir, "idx", "system_data.idx")))
                .Select(dir => Path.GetFileName(dir)).MaxBy(s => uint.Parse(s, CultureInfo.InvariantCulture))
                ?? throw new InvalidDataException("No installed build");

            static bool Valid(string value) => uint.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n > 0;
        }

        private static string Stamp(string folder, string build)
        {
            var index = new FileInfo(Path.Combine(folder, "bin", build, "idx", "system_data.idx"));
            return $"{build}-{index.Length}-{index.LastWriteTimeUtc.Ticks}";
        }

        private static bool Recoverable(Exception ex) => ex is IOException or InvalidDataException or UnauthorizedAccessException
            or ArgumentException or NotSupportedException or XmlException or JsonException or OverflowException
            or InvalidOperationException or IndexOutOfRangeException;

        public static async Task RefreshAsync(string folder)
        {
            await RefreshGate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (string.IsNullOrWhiteSpace(folder))
                {
                    source = null;
                    Volatile.Write(ref active, Bundled);
                    return;
                }
                await Task.Run(() => Refresh(folder)).ConfigureAwait(false);
            }
            catch (Exception ex) when (Recoverable(ex)) { LogUtils.WriteError("Keep previous ship catalog", ex); }
            finally { RefreshGate.Release(); }
        }

        private static void Refresh(string folder)
        {
            string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
            var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(root.ToUpperInvariant())))[..16];
            string cache = Path.Combine(Path.GetDirectoryName(HistoryStore.LocalDb)!, $"ship-groups-v1-{key}.bin");
            if (source != key)
            {
                source = key;
                Volatile.Write(ref active, ReadCache(cache) ?? Bundled);
            }
            var updated = Update(root, Current);
            if (ReferenceEquals(Current, updated)) return;
            Volatile.Write(ref active, updated);
            LogUtils.WriteInfo($"Ship catalog {updated.Stamp}: {updated.Ships.Count} ships, {updated.Ids.Count} masked");
            try { SaveCache(cache, updated); }
            catch (Exception ex) when (Recoverable(ex)) { LogUtils.WriteError("Save ship catalog", ex); }
        }

        internal static Snapshot Update(string root, Snapshot previous)
        {
            try
            {
                string build = Build(root);
                string stamp = Stamp(root, build);
                if (previous.Stamp == stamp) return previous;
                var ships = GameShipCatalog.Read(root, build);
                if (Build(root) != build || Stamp(root, build) != stamp) return previous;
                return Merge(previous, stamp, ships);
            }
            catch (Exception ex) when (Recoverable(ex))
            {
                LogUtils.WriteError("Keep previous ship catalog", ex);
                return previous;
            }
        }

        private sealed record Cache(string Stamp, string[] Ids, Dictionary<string, GameShipCatalog.Ship> Ships);

        internal static Snapshot? ReadCache(string path)
        {
            try
            {
                var file = new FileInfo(path);
                if (!file.Exists || file.Length is < 33 or > 2_000_000) return null;
                var bytes = File.ReadAllBytes(path);
                var json = bytes.AsSpan(32);
                if (!SHA256.HashData(json).AsSpan().SequenceEqual(bytes.AsSpan(0, 32))) return null;
                var cache = JsonSerializer.Deserialize<Cache>(json);
                if (cache is not { Stamp.Length: > 0, Ids: not null, Ships.Count: >= 700 } ||
                    cache.Ships.Values.Any(s => s is not { Group: not null, Code.Length: 7, Name: not null })) return null;
                return new(cache.Stamp, cache.Ids.ToFrozenSet(), cache.Ships);
            }
            catch (Exception ex) when (Recoverable(ex)) { return null; }
        }

        internal static void SaveCache(string path, Snapshot snapshot)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var json = JsonSerializer.SerializeToUtf8Bytes(new Cache(snapshot.Stamp, snapshot.Ids.ToArray(),
                new Dictionary<string, GameShipCatalog.Ship>(snapshot.Ships)));
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
            {
                output.Write(SHA256.HashData(json));
                output.Write(json);
            }
            File.Move(temp, path, overwrite: true);
        }
    }
}
