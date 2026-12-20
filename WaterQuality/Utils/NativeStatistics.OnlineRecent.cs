using System;
using System.Buffers;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WaterQuality.Utils;

internal static partial class NativeStatistics
{
    private const int OnlineRecentMessageLimit = 64 * 1024 * 1024;

    private static readonly JsonSerializerOptions OnlineRecentJson = new()
    {
        Converters = { new DayNumberConverter() }
    };

    private sealed class DayNumberConverter : JsonConverter<DateOnly>
    {
        public override DateOnly Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
            DateOnly.FromDayNumber(reader.GetInt32());

        public override void Write(Utf8JsonWriter writer, DateOnly date, JsonSerializerOptions options) =>
            writer.WriteNumberValue(date.DayNumber);
    }

    private sealed record OnlineRecentRequest(OnlineRecent.Mode[] Source, int Start, int Today,
        int? Before, bool AllDays, bool IncludeWeekly);
    private sealed record OnlineCounters([property: JsonRequired] long Battles, [property: JsonRequired] long Wins,
        [property: JsonRequired] long? Damage, [property: JsonRequired] long? Frags)
    {
        internal ReplayStatsClient.AccountMode ForMode(string mode) => new(mode, Battles, Wins, Damage, Frags, null, null);
    }
    private sealed record OnlineShip(string Id, OnlineCounters Stats, OnlineRecent.Bucket[] Intervals);
    private sealed record OnlineDivision(string Name, OnlineCounters Stats, OnlineRecent.Bucket[] Intervals, OnlineShip[] Ships);
    private sealed record OnlineSummary([property: JsonRequired] DateOnly From, [property: JsonRequired] DateOnly To,
        [property: JsonRequired] bool Partial, [property: JsonRequired] int CompleteDays, OnlineDivision[] Divisions);
    private sealed record OnlineRecentReply([property: JsonRequired] OnlineSummary? Summary);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(SearchPath)]
    private static extern int water_online_recent_v1(byte[] input, nuint length, [Out] byte[] output, nuint capacity);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(SearchPath)]
    private static extern int water_recent_replays_v1(byte[] input, nuint length, [Out] byte[] output, nuint capacity);

    private sealed record RecentMode(string Name, long Battles, OnlineRecent.Bucket[] Periods);
    private sealed record RecentShip(string Mode, string Id, long Battles, OnlineRecent.Bucket[] Periods);
    private sealed record RecentKey(string Mode, string Id);
    private sealed record RecentReplay(long ArenaId, string ShipId, string? Mode, int? Day);
    private sealed record RecentReplayRequest(bool CoverageOnly, RecentMode[] Modes, RecentShip[] Ships,
        RecentKey[] KnownShips, RecentReplay[] Replays);
    internal sealed record RecentSamples([property: JsonRequired] string Name,
        [property: JsonRequired] long Battles, [property: JsonRequired] int[] Indexes);
    internal sealed record RecentReplayReply([property: JsonRequired] int[] Outside,
        [property: JsonRequired] RecentSamples[] Modes, [property: JsonRequired] RecentSamples[] Ships,
        [property: JsonRequired] int[] Matched);

    internal static RecentReplayReply? RecentReplayMatches(OnlineRecent.Summary summary,
        ReplayPostBattle.ParticipantExperience[] replays, bool coverageOnly)
    {
        var modes = coverageOnly
            ? summary.ModeIntervals.Select(pair => new RecentMode(pair.Key, 0, pair.Value)).ToArray()
            : summary.Modes.Select(row => new RecentMode(row.Mode, row.Battles, summary.ModeIntervals.GetValueOrDefault(row.Mode) ?? [])).ToArray();
        var request = new RecentReplayRequest(coverageOnly, modes,
            coverageOnly ? [] : summary.Ships.Select(ship => new RecentShip(ship.Stats.Mode, ship.ShipId, ship.Stats.Battles,
                summary.ShipIntervals.GetValueOrDefault((ship.Stats.Mode, ship.ShipId)) ?? [])).ToArray(),
            coverageOnly ? [] : summary.ShipIntervals.Keys.Select(key => new RecentKey(key.Mode, key.ShipId)).ToArray(),
            replays.Select(replay => new RecentReplay(replay.ArenaId, replay.ShipId, replay.Mode,
                replay.PlayedAt is DateTimeOffset time ? OnlineRecent.PlayedDay(time).DayNumber : null)).ToArray());
        var result = ReadRecentReply<RecentReplayReply>(water_recent_replays_v1, request);
        bool Valid(int[]? indexes) => indexes != null && indexes.All(index => (uint)index < (uint)replays.Length);
        bool ValidGroup(RecentSamples[]? groups) => groups != null && groups.All(s => s is { Name: not null } && Valid(s.Indexes));
        return result != null && Valid(result.Outside) && Valid(result.Matched) &&
            ValidGroup(result.Modes) && ValidGroup(result.Ships) ? result : null;
    }

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(SearchPath)]
    private static extern int water_recent_enrichment_v1(byte[] input, nuint length, [Out] byte[] output, nuint capacity);

    private sealed record EnrichmentShip(string Id, ReplayStatsClient.AccountMode Stats, OnlineRecent.Bucket[]? Periods);
    private sealed record EnrichmentCard(string Id, int From, int Until, long Battles, long Wins, long AvgDamage, long Frags);
    private sealed record EnrichmentPatch([property: JsonRequired] int Index, [property: JsonRequired] long? Frags,
        [property: JsonRequired] long? Planes, [property: JsonRequired] long? Xp);

    internal static OnlineRecent.Summary? RecentMonthFrags(OnlineRecent.Summary summary, OnlineRecent.MonthlyShip[] cards) =>
        EnrichRecent(summary, new
        {
            Kind = "Monthly",
            Ships = EnrichmentShips(summary),
            Cards = cards.Select(card => new EnrichmentCard(card.Id, card.Month.DayNumber, card.Month.AddMonths(1).DayNumber,
                card.Battles, card.Wins, card.AvgDamage, card.Frags)).ToArray()
        });

    internal static OnlineRecent.Summary? RecentSavedCounters(OnlineRecent.Summary summary,
        ReplayStatsClient.ShipMode[] saved, ReplayStatsClient.ShipMode[]? excluded, DateOnly firstDay) =>
        EnrichRecent(summary, new
        {
            Kind = "Snapshot",
            Ships = EnrichmentShips(summary),
            Saved = saved.Select(ship => new EnrichmentShip(ship.ShipId, ship.Stats, null)).ToArray(),
            Excluded = (excluded ?? []).Select(ship => new RecentKey(ship.Stats.Mode, ship.ShipId)).ToArray(),
            FirstDay = firstDay.DayNumber
        });

    private static EnrichmentShip[] EnrichmentShips(OnlineRecent.Summary summary) =>
        summary.Ships.Select(ship => new EnrichmentShip(ship.ShipId, ship.Stats,
            summary.ShipIntervals.GetValueOrDefault((ship.Stats.Mode, ship.ShipId)))).ToArray();

    private static OnlineRecent.Summary? EnrichRecent(OnlineRecent.Summary summary, object request)
    {
        var patches = ReadRecentReply<EnrichmentPatch[]>(water_recent_enrichment_v1, request);
        if (patches == null) return null;
        var ships = (ReplayStatsClient.ShipMode[])summary.Ships.Clone();
        int previous = -1;
        foreach (var patch in patches)
        {
            if (patch == null || patch.Index <= previous || patch.Index >= ships.Length) return null;
            var ship = ships[patch.Index];
            var stats = ship.Stats;
            if ((stats.Frags.HasValue && stats.Frags != patch.Frags) ||
                (stats.Planes.HasValue && stats.Planes != patch.Planes) ||
                (stats.Xp.HasValue && stats.Xp != patch.Xp)) return null;
            ships[patch.Index] = ship with { Stats = stats with { Frags = patch.Frags, Planes = patch.Planes, Xp = patch.Xp } };
            previous = patch.Index;
        }
        return summary with { Ships = ships };
    }

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(SearchPath)]
    private static extern int water_recent_policy_v1(byte[] input, nuint length, [Out] byte[] output, nuint capacity);

    private sealed record RecentDecision([property: JsonRequired] bool Allow);

    private static object RecentModeCounts(ReplayStatsClient.AccountMode[] rows) =>
        rows.Select(row => new { row.Mode, row.Battles }).ToArray();

    internal static bool? RecentCanAppend(ReplayStatsClient.AccountTotals totals) =>
        ReadRecentReply<RecentDecision>(water_recent_policy_v1, new
        {
            Kind = "CanAppend",
            Modes = RecentModeCounts(totals.Modes),
            Ships = totals.Ships.Select(row => new { row.Stats.Mode, row.Stats.Battles }).ToArray()
        })?.Allow;

    internal static bool? RecentKeepsEarlier(OnlineRecent.Summary complete, OnlineRecent.Summary earlier,
        PlayerReports.Recent snapshot) => ReadRecentReply<RecentDecision>(water_recent_policy_v1, new
        {
            Kind = "KeepsEarlier",
            Complete = RecentModeCounts(complete.Modes),
            Earlier = RecentModeCounts(earlier.Modes),
            Later = RecentModeCounts(snapshot.Totals.Modes)
        })?.Allow;

    internal static bool? RecentPreferOnline(PlayerReports.Recent snapshot, OnlineRecent.Summary online) =>
        ReadRecentReply<RecentDecision>(water_recent_policy_v1, new
        {
            Kind = "PreferOnline",
            SnapshotBattles = snapshot.Totals.Modes.First(row => row.Mode == "pvp").Battles,
            Online = online.Modes.Select(row => row.Battles).ToArray(),
            Partial = snapshot.PartialWindow,
            DurationTicks = (snapshot.To - snapshot.From).Ticks,
            online.CompleteDays,
            OnlineFrom = online.From.DayNumber,
            SnapshotFrom = DateOnly.FromDateTime(snapshot.From.LocalDateTime).DayNumber
        })?.Allow;

    internal static bool? RecentAcceptSupplement(OnlineRecent.Summary? remote, OnlineRecent.Summary? earlier,
        OnlineRecent.Summary? existing, bool hasTail, long snapshotCount, YuyukoHistory.Period supplement,
        ReplayPostBattle.ParticipantExperience[] samples) => ReadRecentReply<RecentDecision>(water_recent_policy_v1, new
    {
        Kind = "AcceptSupplement", Remote = RecentModeCounts(remote?.Modes ?? []), Earlier = RecentModeCounts(earlier?.Modes ?? []),
        Existing = RecentModeCounts(existing?.Modes ?? []), HasTail = hasTail, SnapshotCount = snapshotCount, Start = supplement.Start.UtcTicks,
        Ships = supplement.Ships.Select(ship => new { Ship = ship.ShipId, ship.Stats.Mode, ship.Stats.Battles }),
        Replays = samples.Select(row => new { Ship = row.ShipId, row.Mode, At = row.PlayedAt?.UtcTicks })
    })?.Allow;

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(SearchPath)]
    private static extern int water_battle_intel_v1(byte[] input, nuint length, [Out] byte[] output, nuint capacity);

    internal static OnlineRecent.Bucket[]? BattleIntelChart(string html, DateOnly today, bool weekly)
    {
        var latest = today.AddDays(weekly ? 7 : 0);
        return ReadRecentReply<OnlineRecent.Bucket[]>(water_battle_intel_v1, new
        {
            Kind = "Chart", Html = html, Today = today.DayNumber, Latest = latest.DayNumber, LatestYear = latest.Year,
            Weekly = weekly
        });
    }

    internal static OnlineRecent.ShipRow[]? BattleIntelShipRows(string html) =>
        ReadRecentReply<OnlineRecent.ShipRow[]>(water_battle_intel_v1, new { Kind = "Ships", Html = html });

    internal static OnlineRecent.MonthlyShip[]? BattleIntelMonth(string html, string id, DateOnly month) =>
        ReadRecentReply<OnlineRecent.MonthlyShip[]>(water_battle_intel_v1, new
        {
            Kind = "Month", Html = html, Account = id, Month = month.DayNumber,
            Title = month.ToString("MMMM yyyy", System.Globalization.CultureInfo.InvariantCulture)
        });

    private static T? ReadRecentReply<T>(Calculate call, object request) where T : class
    {
        byte[]? output = null;
        try
        {
            byte[] input = JsonSerializer.SerializeToUtf8Bytes(request, OnlineRecentJson);
            if (input.Length > OnlineRecentMessageLimit) return null;
            int capacity = Math.Clamp(input.Length, 4096, 1024 * 1024);
            output = ArrayPool<byte>.Shared.Rent(capacity);
            int length = call(input, (nuint)input.Length, output, (nuint)capacity);
            if (length is <= 0 or > OnlineRecentMessageLimit) return null;
            if (length > capacity)
            {
                capacity = length;
                var larger = ArrayPool<byte>.Shared.Rent(capacity);
                ArrayPool<byte>.Shared.Return(output);
                output = larger;
                length = call(input, (nuint)input.Length, output, (nuint)capacity);
                if (length <= 0 || length > capacity) return null;
            }
            return JsonSerializer.Deserialize<T>(output.AsSpan(0, length), OnlineRecentJson);
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or
            BadImageFormatException or JsonException or ArgumentException)
        {
            return null;
        }
        finally
        {
            if (output != null) ArrayPool<byte>.Shared.Return(output);
        }
    }

    internal static bool TryOnlineRecent(OnlineRecent.Mode[] source, DateOnly today, int days, DateOnly? before,
        out OnlineRecent.Summary? summary)
    {
        summary = null;
        var start = days == 0 ? DateOnly.MinValue : today.AddDays(1 - days);
        var request = new OnlineRecentRequest(source, start.DayNumber, today.DayNumber, before?.DayNumber,
            days == 0, days is 0 or > 7);
        var reply = ReadRecentReply<OnlineRecentReply>(water_online_recent_v1, request);
        if (reply == null) return false;
        if (reply.Summary is not { } projected) return true;
        if (projected.From > projected.To || projected.CompleteDays < 0 ||
            projected.Divisions == null || projected.Divisions.Length == 0) return false;

        var modes = new List<ReplayStatsClient.AccountMode>();
        var ships = new List<ReplayStatsClient.ShipMode>();
        var modeIntervals = new Dictionary<string, OnlineRecent.Bucket[]>();
        var shipIntervals = new Dictionary<(string Mode, string ShipId), OnlineRecent.Bucket[]>();
        foreach (var division in projected.Divisions)
        {
            if (division is not { Name: not null, Stats: not null, Intervals: not null, Ships: not null })
                return false;
            modeIntervals[division.Name] = division.Intervals;
            modes.Add(division.Stats.ForMode(division.Name));
            foreach (var ship in division.Ships)
            {
                if (ship is not { Id: not null, Stats: not null, Intervals: not null }) return false;
                ships.Add(new(ship.Id, ship.Stats.ForMode(division.Name)));
                shipIntervals[(division.Name, ship.Id)] = ship.Intervals;
            }
        }
        summary = new(projected.From, projected.To, modes.ToArray(), projected.Partial, ships.ToArray(),
            projected.CompleteDays, modeIntervals, shipIntervals);
        return true;
    }
}
