using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using Newtonsoft.Json.Linq;
using WaterQuality.Models;
using WaterQuality.Utils;
using Account = WaterQuality.Utils.ReplayStatsClient.AccountTotals;
using Mode = WaterQuality.Utils.ReplayStatsClient.AccountMode;
using Ship = WaterQuality.Utils.ReplayStatsClient.ShipMode;

internal static partial class Program
{
    private static bool SameSnapshot<T>(T first, T second) => JsonSerializer.SerializeToUtf8Bytes(first).AsSpan()
        .SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(second));

    private static PlayerReports.Recent VerifyPlayerSnapshots(string? copyPath)
    {
        if (copyPath != null) VerifyPlayerSnapshotCopy(copyPath);
        string fixture = Directory.CreateTempSubdirectory("water-player-snapshots-").FullName;
        var date = new DateOnly(2026, 1, 17);
        var now = new DateTimeOffset(date.ToDateTime(new TimeOnly(16, 0)));
        var beforeAt = now.AddHours(-2);
        var first = new DateOnly(2026, 1, 16);
        var current = new Mode("pvp", 12, 8, 120_000, 11, null, 17);
        var standard = new Ship("4276041424", current with { Xp = 14_400 }) { PremiumXp = 26_000, MaxBaseXp = 1600 };
        var legacy = new Ship("legacy/船", current with { Mode = "legacy_mode", Battles = 4, Wins = 2, Xp = 4_000 });
        var account = new Account("123", false, [current, legacy.Stats], [standard, legacy], "[Clan]", null, 12);
        var old = current with { Battles = 8, Wins = 5, Damage = 78_000, Frags = null, Xp = 9_600, Planes = 10 };
        var oldLegacy = legacy.Stats with { Battles = 2, Wins = 1, Xp = 2_000 };
        var previous = account with { Modes = [old, oldLegacy], Ships = [standard with { Stats = old }, legacy with { Stats = oldLegacy }] };
        var legacyPayload = new JObject
        {
            ["id"] = "123", ["hidden"] = "False",
            ["modes"] = JArray.FromObject(previous.Modes), ["ships"] = JArray.FromObject(previous.Ships)
        };
        ((JObject)legacyPayload["modes"]![0]!)["Battles"] = "8";
        ((JObject)legacyPayload["modes"]![0]!).Remove("Frags");
        ((JObject)legacyPayload["ships"]![0]!["Stats"]!)["Xp"] = "9600";
        string raw = legacyPayload.ToString(Newtonsoft.Json.Formatting.None);
        string canonical = NativeStatistics.EncodePlayerSnapshot(previous) ?? throw new InvalidOperationException("Missing encoded snapshot.");
        Check(canonical.StartsWith("{\"Id\":\"123\",\"Hidden\":false,\"Modes\":[{\"Mode\":\"legacy_mode\"", StringComparison.Ordinal) &&
            NativeStatistics.EncodePlayerSnapshot(account with { Id = "123\u2028\u0085" })?.Contains("123\\u2028\\u0085", StringComparison.Ordinal) == true,
            "Native encoding matches stored JSON bytes and preserves capture deduplication");

        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        void Record(PlayerReports.Recent? recent)
        {
            digest.AppendData(JsonSerializer.SerializeToUtf8Bytes(new
            {
                Hours = recent == null ? null : (double?)((now - recent.From).TotalHours), HasTime = recent?.HasTime,
                PartialWindow = recent?.PartialWindow, Totals = recent?.Totals
            }));
            digest.AppendData("\n"u8);
        }
        PlayerReports.Recent? report = null;
        const int cases = 96;
        for (int i = 0; i < cases; i++)
        {
            string db = Path.Combine(fixture, $"case-{i}.db");
            PlayerReports.Capture(Server.EU, previous, beforeAt, db);
            string recent = i % 3 == 0 ? raw : canonical;
            string older = (i % 5) switch
            {
                0 => "{broken", 1 => canonical, 2 => canonical.Replace("\"Id\":\"123\"", "\"Id\":\"777\""),
                3 => NativeStatistics.EncodePlayerSnapshot(previous with { Modes = [old with { Battles = 30 }, oldLegacy] })!,
                _ => NativeStatistics.EncodePlayerSnapshot(previous with { Modes = [old, old] })!
            };
            using (var connection = LegacySqliteFixture.Open(db, false))
            using (var query = connection.CreateCommand())
            {
                query.CommandText = """
                    INSERT INTO reports VALUES('ASIA','123',$day,$older);
                    INSERT INTO reports VALUES('ASIA','123','2026-01-16-invalid',$more);
                    INSERT INTO player_snapshots VALUES('ASIA','123',$seconds,$today,$more);
                    INSERT INTO player_snapshots VALUES('ASIA','123',$future,$today,$more);
                    """;
                query.Parameters.AddWithValue("$day", first.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                query.Parameters.AddWithValue("$today", date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                query.Parameters.AddWithValue("$seconds", beforeAt.ToUnixTimeSeconds());
                query.Parameters.AddWithValue("$future", now.ToUnixTimeSeconds());
                query.Parameters.AddWithValue("$more", recent);
                query.Parameters.AddWithValue("$older", older);
                query.ExecuteNonQuery();
            }

            var saved = PlayerReports.SavedSnapshots(Server.ASIA, account.Id, now, db);
            Check(saved.Length == (i % 5 is 1 or 3 ? 2 : 1) && saved[0] is { HasTime: true, Battles: 8 },
                "The picker offers timed and valid legacy snapshots in the original order");
            var rolling = PlayerReports.Compare(Server.ASIA, account, now, i % 2, db);
            var dateOnly = PlayerReports.Compare(Server.ASIA, account, date, i % 4, db);
            Record(rolling);
            Record(dateOnly);
            foreach (var selected in saved)
            {
                var projected = PlayerReports.CompareFrom(Server.ASIA, account, now, selected, db);
                Record(projected);
                if (selected.HasTime) report = projected;
            }
        }
        Check(report?.Totals.Modes.First().Battles == 4 && report.Totals.Modes.Last().Battles == 2,
            "The generalized Rust path preserves counter deltas for historical mode and ship keys");
        Check(NativeStatistics.TryComparePlayerSnapshot(account, previous, out var delta) && SameSnapshot(delta, report!.Totals),
            "The direct native legacy delta matches the normal snapshot path");
        Check(Convert.ToHexString(digest.GetHashAndReset()) == "EF6107A7E638F812E76A51FF436E84424E8456D2E71B7C50E00C85933AFDC60F",
            "The picker, rolling, date-based and exact-point results match the verified C# output");
        Console.WriteLine($"{cases} SQLite histories matched the verified picker, rolling, date-based and exact-point results.");

        string importDir = Directory.CreateDirectory(Path.Combine(fixture, "asia")).FullName;
        string filename = Path.Combine(importDir, account.Id + ".json");
        string stamp = beforeAt.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        var exportShip = new JObject { ["pvp"] = new JObject { ["battles_count"] = 8, ["wins"] = 5,
            ["damage_dealt"] = 78000, ["original_exp"] = 9600, ["premium_exp"] = 19000, ["planes_killed"] = 10 } };
        var data = new JObject { [stamp] = new JObject { [standard.ShipId] = exportShip } };
        File.WriteAllText(filename, new JObject { ["data"] = data }.ToString());
        string rustDb = Path.Combine(fixture, "rust-import.db");
        Check(PlayerReports.ImportIsac(filename, Server.ASIA, account, now, rustDb) == 1 &&
            PlayerReports.Compare(Server.ASIA, account, now, 1, rustDb)?.Totals.Modes.First() is { Battles: 4, Wins: 3, Xp: 4800, Planes: 7 } &&
            PlayerReports.ImportIsac(filename, Server.ASIA, account, now, rustDb) == 0, "ISAC import parity and repeat safety");
        data["invalid-second-timestamp"] = data[stamp]!.DeepClone();
        File.WriteAllText(filename, new JObject { ["data"] = data }.ToString());
        var failedDb = Path.Combine(fixture, "invalid-import.db");
        try { PlayerReports.ImportIsac(filename, Server.ASIA, account, now, failedDb); throw new InvalidOperationException("Accepted invalid ISAC timestamp"); }
        catch (InvalidDataException) { }
        Check(PlayerReports.SavedSnapshots(Server.ASIA, account.Id, now, failedDb).Length == 0, "Invalid ISAC import cannot partially write");
        Console.WriteLine("Legacy ISAC import, deduplication and all-or-nothing validation passed.");
        return report!;
    }

    private static void VerifyPlayerSnapshotCopy(string path)
    {
        using var db = LegacySqliteFixture.Open(path, true);
        using var query = db.CreateCommand();
        query.CommandText = "SELECT region,id,day,captured,totals FROM player_snapshots UNION ALL SELECT region,id,day,NULL,totals FROM reports";
        using var reader = query.ExecuteReader();
        var accounts = new Dictionary<(Server, string), List<(DateTimeOffset Time, Account Totals)>>();
        int legacy = 0, timed = 0, persisted = 0;
        while (reader.Read())
        {
            bool hasTime = !reader.IsDBNull(3);
            if (hasTime) timed++; else legacy++;
            if (!Enum.TryParse(reader.GetString(0), ignoreCase: true, out Server region)) continue;
            string id = reader.GetString(1);
            var time = hasTime ? DateTimeOffset.FromUnixTimeSeconds(reader.GetInt64(3)).ToLocalTime() :
                new DateTimeOffset(DateOnly.ParseExact(reader.GetString(2), "yyyy-MM-dd", CultureInfo.InvariantCulture).ToDateTime(TimeOnly.MinValue));
            var account = Newtonsoft.Json.JsonConvert.DeserializeObject<Account>(reader.GetString(4));
            if (account == null) continue;
            Check(NativeStatistics.EncodePlayerSnapshot(account) != null, "Real snapshot capture encoding is available");
            persisted++;
            var key = (region, id);
            if (!accounts.TryGetValue(key, out var rows)) accounts.Add(key, rows = []);
            rows.Add((time, account));
        }
        reader.Close();
        int listed = 0, comparisons = 0;
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var ((region, id), rows) in accounts)
        {
            var newest = rows.MaxBy(row => row.Time);
            var now = newest.Time.AddHours(1);
            var listing = PlayerReports.SavedSnapshots(region, id, now, path);
            listed += listing.Length;
            foreach (var selected in listing)
            {
                var actual = PlayerReports.CompareFrom(region, newest.Totals, now, selected, path);
                digest.AppendData(JsonSerializer.SerializeToUtf8Bytes(actual));
                comparisons++;
            }
        }
        Check(listed > 0 && comparisons > 0, "The copied database supplied actual historical comparisons");
        Console.WriteLine($"Read-only database copy: {legacy} legacy rows, {timed} timed rows, {persisted} encodings, {comparisons} comparisons. SHA256={Convert.ToHexString(digest.GetHashAndReset())}");
    }
}
