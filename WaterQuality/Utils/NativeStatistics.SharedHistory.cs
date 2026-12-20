using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Serialization;
using WaterQuality.Models;
using static WaterQuality.Utils.ReplayStatsClient;

namespace WaterQuality.Utils;

internal static partial class NativeStatistics
{
    private static readonly UTF8Encoding SharedHistoryUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private sealed record SharedRecentShip(int Index, AccountMode Stats);
    private sealed record SharedRecentDelta(AccountMode[] Modes, SharedRecentShip[] Ships);
    private sealed record SharedRecentReport(long Baseline, SharedRecentDelta? Delta);
    private sealed record SharedRecentReply([property: JsonRequired] SharedRecentReport? Report);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(SearchPath)]
    private static extern int water_shared_recent_v1(byte[] input, nuint length, [Out] byte[] output, nuint capacity);

    internal static bool? RecentPreferCloud(PlayerReports.Recent cloud, PlayerReports.Recent? local) =>
        ReadRecentReply<RecentDecision>(water_recent_policy_v1, new
        {
            Kind = "PreferCloud", CloudFrom = cloud.From.UtcTicks, LocalFrom = local?.From.UtcTicks,
            CloudBattles = cloud.Totals.Modes.First(mode => mode.Mode == "pvp").Battles,
            LocalBattles = local?.Totals.Modes.First(mode => mode.Mode == "pvp").Battles ?? 0
        })?.Allow;

    internal static bool TryReadSharedRecent(byte[] payload, Server server, AccountTotals account, DateTimeOffset observed,
        int days, out SharedHistory.Result? result)
    {
        result = null;
        string json;
        try { json = SharedHistoryUtf8.GetString(payload); }
        catch (DecoderFallbackException) { return true; }
        var reply = ReadRecentReply<SharedRecentReply>(water_shared_recent_v1, new
        {
            Payload = json, Region = server.ToString().ToLowerInvariant(), account.Id, account.Hidden,
            Observed = observed.UtcTicks - DateTimeOffset.UnixEpoch.UtcTicks, Days = days, account.Modes, account.Ships
        });
        if (reply == null) return false;
        if (reply.Report is not { } report) return true;
        var baseline = DateTimeOffset.FromUnixTimeSeconds(report.Baseline).ToLocalTime();
        if (report.Delta is not { } delta)
        {
            result = new(baseline, null);
            return true;
        }
        var ships = new ShipMode[delta.Ships.Length];
        int last = -1;
        for (int i = 0; i < ships.Length; i++)
        {
            var row = delta.Ships[i];
            if (row.Index <= last || row.Index >= account.Ships.Length || row.Stats.Mode != account.Ships[row.Index].Stats.Mode)
                return false;
            last = row.Index;
            ships[i] = account.Ships[row.Index] with { Stats = row.Stats };
        }
        var totals = account with { Modes = delta.Modes, Ships = ships };
        result = new(baseline, new PlayerReports.Recent(baseline, observed, totals, true, true));
        return true;
    }
}
