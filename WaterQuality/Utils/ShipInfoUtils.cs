using WaterQuality.Models;
using Newtonsoft.Json.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Linq;
using System.Text.Json;
using System.Globalization;
using System.IO;

namespace WaterQuality.Utils
{
    static internal class ShipInfoUtils
    {
        private sealed record Catalog(JObject? Ships, JObject Traditional)
        {
            public ConcurrentDictionary<Language, Lazy<Dictionary<string, (string? Full, string? Short)>?>> DisplayNames { get; } = new();
        }
        private static Lazy<Catalog> catalog = new(() => Load(Path.Combine(AppContext.BaseDirectory, "Resources", "Json", "ships.json")));
        private static JObject? ShipInfo => catalog.Value.Ships;
        private static JObject traditionalNames => catalog.Value.Traditional;

        internal static void ReadShipInfoFile(string filename)
        {
            var loaded = Load(filename);
            catalog = new Lazy<Catalog>(() => loaded);
        }

        private static Catalog Load(string filename)
        {
            using FileStream fs = new(filename, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using StreamReader sr = new(fs);
            var ships = JsonUtils.Parse(sr.ReadToEnd());
            string namesFile = Path.Combine(Path.GetDirectoryName(filename)!, "ships_zh-tw.json");
            return new Catalog(ships, File.Exists(namesFile) ? JObject.Parse(File.ReadAllText(namesFile)) : new JObject());
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int LCMapStringEx(string locale, uint flags, string source, int length,
            [Out] char[] target, int capacity, IntPtr version, IntPtr reserved, IntPtr sortHandle);

        internal static string ToTraditionalChinese(string name)
        {
            if (name.Length == 0) return name;
            var result = new char[name.Length * 2];
            const uint traditionalChinese = 0x04000000;
            int count = LCMapStringEx("zh-TW", traditionalChinese, name, name.Length, result, result.Length,
                IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            return count > 0 ? new string(result, 0, count) : name;
        }

        // Each language is embedded separately so normal lookups load only the selected catalog.
        private static readonly Dictionary<Language, Lazy<Dictionary<string, string[]>>> Names =
            Enum.GetValues<Language>().Where(l => l != Language.AUTO).ToDictionary(l => l,
                l => new Lazy<Dictionary<string, string[]>>(() =>
                {
                    using var stream = typeof(ShipInfoUtils).Assembly.GetManifestResourceStream($"shipnames.{l}.json")
                        ?? throw new InvalidDataException($"Missing ship names for {l}");
                    return JsonSerializer.Deserialize<Dictionary<string, string[]>>(stream)!;
                }));

        internal static Language ResolveShipLanguage(Language language, string interfaceLanguage) =>
            LanguageExt.Resolve(language == Language.AUTO ? LanguageExt.GetLanguageByName(interfaceLanguage) : language);

        public static string GetShipNameByID(string ID, Language language, string? originalName = null)
        {
            var settings = Properties.Settings.Default;
            return DisplayName(ID, ResolveShipLanguage(language, settings.Language),
                settings.ShortShipNames, originalName);
        }

        internal static string DisplayName(string ID, Language language, bool useShortName,
            string? originalName = null, bool useNative = true)
        {
            var current = catalog.Value;
            string fallback = HasRecordedName(originalName) ? originalName! : ID is "" or "-1" ? "—" : $"ID {ID}";
            if (current.Ships?["ships"]?[ID] is not JObject ship)
                return !HasRecordedName(originalName) && TestShips.Current.Ships.TryGetValue(ID, out var live)
                    ? live.Name : fallback;

            var names = useNative ? NativeDisplayNames(current, language) : null;
            return names != null && names.TryGetValue(ID, out var native)
                ? (useShortName ? native.Short : native.Full) ?? fallback
                : DisplayNameManaged(ID, ship, current.Traditional, language, useShortName, fallback);
        }

        internal static bool HasNativeDisplayNames(Language language) => NativeDisplayNames(catalog.Value, language) != null;

        private static Dictionary<string, (string? Full, string? Short)>? NativeDisplayNames(Catalog current, Language language) =>
            current.DisplayNames.GetOrAdd(language,
                lang => new Lazy<Dictionary<string, (string? Full, string? Short)>?>(() => BuildNativeDisplayNames(current, lang))).Value;

        private static Dictionary<string, (string? Full, string? Short)>? BuildNativeDisplayNames(Catalog current, Language language)
        {
            if (current.Ships?["ships"] is not JObject ships || ships.Count > 10000 ||
                !Names.TryGetValue(language == Language.ZH_TW ? Language.ZH_CN : language, out var lazy))
                return null;

            var localized = lazy.Value;
            var ids = new string[ships.Count];
            var originals = new string?[ids.Length];
            var candidates = new NativeStatistics.ShipNames[ids.Length];
            int i = 0;
            foreach (var entry in ships.Properties())
            {
                if (entry.Value is not JObject ship) return null;
                ids[i] = entry.Name;
                originals[i] = (string?)ship["name_en-us"];
                localized.TryGetValue(entry.Name, out var pair);
                candidates[i] = new NativeStatistics.ShipNames(
                    language == Language.ZH_TW ? (string?)ship["name_zh-tw"] ?? (string?)current.Traditional[entry.Name] : null,
                    (string?)ship["name_zh-cn"], pair?.ElementAtOrDefault(0), pair?.ElementAtOrDefault(1));
                i++;
            }
            var choices = NativeStatistics.SelectShipNames(language == Language.ZH_TW, language == Language.ZH_CN, candidates);
            if (choices == null || choices.Length != ids.Length) return null;
            var result = new Dictionary<string, (string?, string?)>(ids.Length, StringComparer.Ordinal);
            for (i = 0; i < ids.Length; i++)
            {
                if (choices[i] is not { Length: 2 } pair ||
                    !PickName(pair[0], out string? full) || !PickName(pair[1], out string? shortName)) return null;
                result.Add(ids[i], (full, shortName));
            }
            return result;

            bool PickName(int choice, out string? name)
            {
                var candidate = candidates[i];
                name = choice switch
                {
                    0 => originals[i],
                    1 or 9 => candidate.Full,
                    2 or 10 => candidate.Short,
                    3 => candidate.Local,
                    4 or 12 => candidate.Simplified,
                    _ => null
                };
                if (choice == 0) return true;
                if (name == null) return false;
                if (choice >= 8) name = ToTraditionalChinese(name);
                return true;
            }
        }

        private static string DisplayNameManaged(string ID, JObject ship, JObject traditional, Language language,
            bool useShortName, string fallback)
        {
            string original = (string?)ship["name_en-us"] ?? fallback;
            string? simplified = (string?)ship["name_zh-cn"];
            if (language == Language.ZH_TW)
            {
                // The game's TW catalog often contains the English spelling, even for Yamato.
                string? local = (string?)ship["name_zh-tw"] ?? (string?)traditional[ID];
                if (Names[Language.ZH_CN].Value.TryGetValue(ID, out var chinese))
                {
                    if (useShortName && chinese[1] != chinese[0] && chinese[1].Any(c => c is >= '一' and <= '鿿'))
                        return ToTraditionalChinese(chinese[1]);
                    if (chinese[0].Any(c => c is >= '一' and <= '鿿') &&
                        !(local ?? simplified ?? "").Any(c => c is >= '一' and <= '鿿'))
                        return ToTraditionalChinese(chinese[0]);
                }
                return local ?? (simplified != null ? ToTraditionalChinese(simplified) : original);
            }
            if (Names[language].Value.TryGetValue(ID, out var names))
                return names[useShortName ? 1 : 0];

            return language switch
            {
                Language.ZH_CN => simplified ?? original,
                _ => original,
            };
        }

        public static bool HasRecordedName(string? name) =>
            !string.IsNullOrWhiteSpace(name) && name is not ("未知艦艇" or "未知舰艇" or "Unknown Ship" or "—") &&
            !name.StartsWith("ID ", StringComparison.Ordinal);

        private static readonly Lazy<Dictionary<string, string?>> ShipIdsByName = new(() =>
        {
            var index = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            if (ShipInfo?["ships"] is not JObject ships) return index;

            void Add(string? alias, string id)
            {
                if (string.IsNullOrWhiteSpace(alias)) return;
                var key = AliasKey(alias);
                if (index.TryGetValue(key, out string? previous) && previous != id)
                    index[key] = null;
                else
                    index.TryAdd(key, id);
            }

            foreach (var entry in ships.Properties())
            {
                Add((string?)entry.Value["name_en-us"], entry.Name);
                Add((string?)entry.Value["name_zh-tw"], entry.Name);
                Add((string?)traditionalNames[entry.Name], entry.Name);
                if ((string?)entry.Value["name_zh-cn"] is string simplified)
                {
                    Add(simplified, entry.Name);
                    Add(ToTraditionalChinese(simplified), entry.Name);
                }
            }
            return index;
        });

        private static string AliasKey(string name)
        {
            try
            {
                name = name.Normalize(NormalizationForm.FormD);
            }
            catch (ArgumentException)
            {
                return name;
            }

            var key = new StringBuilder(name.Length);
            foreach (var character in name)
            {
                if (CharUnicodeInfo.GetUnicodeCategory(character) == UnicodeCategory.NonSpacingMark) continue;
                if (char.IsWhiteSpace(character))
                {
                    if (key.Length > 0 && key[^1] != ' ') key.Append(' ');
                }
                else
                {
                    key.Append(character);
                }
            }
            return key.ToString().TrimEnd();
        }

        // Older archives may only contain a name. Keep the original lookup first and
        // never infer an ID from ambiguous localized abbreviations.
        private static readonly Lazy<Dictionary<string, string?>> LocalizedAliases = new(() =>
        {
            var aliases = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            foreach (var catalog in Names.Values)
            foreach (var (id, pair) in catalog.Value)
            foreach (string name in pair)
            {
                string key = AliasKey(name);
                if (!aliases.TryAdd(key, id) && aliases[key] != id) aliases[key] = null;
            }
            return aliases;
        });

        private static string? ArchivedId(string key) =>
            ShipIdsByName.Value.TryGetValue(key, out var id) ? id : LocalizedAliases.Value.GetValueOrDefault(key);

        public static string? FindArchivedShipId(string name)
        {
            var normalized = AliasKey(name);
            var id = ArchivedId(normalized);
            if (id != null) return id;
            int parenthesis = normalized.IndexOfAny(['(', '（']);
            return parenthesis > 0 && normalized[^1] is ')' or '）'
                ? ArchivedId(normalized[..parenthesis].TrimEnd())
                : null;
        }

        public static string LocalizeArchivedName(string name, string? shipId = null)
        {
            string id = shipId is { Length: > 0 } and not ("-1" or "0") ? shipId : FindArchivedShipId(name) ?? "-1";
            return GetShipNameByID(id, LanguageExt.GetLanguageByName(Properties.Settings.Default.ShipNameLanguage), name);
        }

        public static string GetShipTypeByID(string ID) =>
            (string?)ShipInfo?["ships"]?[ID]?["type"] ?? (TestShips.Current.Ships.GetValueOrDefault(ID)?.Code[3] switch
            {
                'A' => "AirCarrier", 'B' => "Battleship", 'C' => "Cruiser",
                'D' => "Destroyer", 'S' => "Submarine", _ => "Unknown"
            });

        public static int GetShipTierByID(string ID) =>
            (int?)ShipInfo?["ships"]?[ID]?["tier"] ?? TestShips.Current.Ships.GetValueOrDefault(ID)?.Tier ?? 0;
    }
}
