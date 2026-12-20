using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using ShipMode = WaterQuality.Utils.ReplayStatsClient.ShipMode;

namespace WaterQuality.Utils;

internal static partial class NativeStatistics
{
    private sealed record YuyukoPeriod(long Start, ShipMode[] Ships, ShipMode[]? VerifiedScores, ShipMode[]? InferredScores)
    {
        internal YuyukoHistory.Period ToPeriod(DateTimeOffset start) => new(start, Ships, VerifiedScores, InferredScores);
    }

    private sealed record YuyukoSelection([property: JsonRequired] YuyukoPeriod? Period);
    internal sealed record YuyukoInference([property: JsonRequired] long? Xp);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(SearchPath)]
    private static extern int water_yuyuko_history_v1(byte[] input, nuint length, [Out] byte[] output, nuint capacity);

    internal static YuyukoHistory.Period[]? ReadYuyuko(JsonElement data, string region, string account)
        => ReadYuyukoPeriods(new { Kind = "Parse", Data = data, Region = region, Account = account });

    private static YuyukoHistory.Period[]? ReadYuyukoPeriods(object request) =>
        ReadRecentReply<YuyukoPeriod[]>(water_yuyuko_history_v1, request)?.Select(row =>
            row.ToPeriod(DateTimeOffset.FromUnixTimeMilliseconds(row.Start))).ToArray();

    internal static YuyukoHistory.Period[]? ReadYuyukoResponse(string payload, string region, string account) =>
        ReadYuyukoPeriods(new { Kind = "Response", Payload = payload, Region = region, Account = account });

    internal static bool TrySelectYuyuko(YuyukoHistory.Period[] periods, DateOnly first, DateTimeOffset now,
        ReplayStatsClient.AccountTotals? account, PlayerReports.Recent? snapshot, out YuyukoHistory.Period? result)
    {
        result = null;
        var selection = ReadRecentReply<YuyukoSelection>(water_yuyuko_history_v1, new
        {
            Kind = "Select", First = first.DayNumber, Now = now.UtcTicks, Account = account?.Id, Career = account?.Ships ?? [],
            Periods = periods.Select(row => new { Start = row.Start.UtcTicks, Day = DateOnly.FromDateTime(row.Start.LocalDateTime).DayNumber, row.Ships }),
            Snapshot = snapshot == null ? null : new
            {
                snapshot.Totals.Id, From = snapshot.From.UtcTicks, To = snapshot.To.UtcTicks, snapshot.HasTime, snapshot.Totals.Ships
            }
        });
        if (selection == null) return false;
        if (selection.Period is { } period)
        {
            // The original interval controls its displayed local date and preserves its original offset.
            var start = periods.First(row => row.Start.UtcTicks == period.Start).Start;
            result = period.ToPeriod(start);
        }
        return true;
    }

    internal static YuyukoInference? InferYuyuko(ShipMode game, ShipMode? career) =>
        ReadRecentReply<YuyukoInference>(water_yuyuko_history_v1, new { Kind = "Infer", Game = game, Career = career });
}
