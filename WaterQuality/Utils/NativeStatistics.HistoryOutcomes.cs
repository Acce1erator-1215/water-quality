using System.Runtime.InteropServices;
using System.Text.Json.Serialization;
using System.Threading;

namespace WaterQuality.Utils;

internal static partial class NativeStatistics
{
    private static bool historyOutcomesUnavailable;
    private static bool sharedHistoryUnavailable;
    private static bool gameLogUnavailable;

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(SearchPath)]
    private static extern int water_game_log_results_v1(byte[] input, nuint length, [Out] byte[] output, nuint capacity);

    internal sealed record LogResult([property: JsonRequired] string Arena, [property: JsonRequired] string Outcome,
        [property: JsonRequired] long? Damage, [property: JsonRequired] int? Frags);

    internal static LogResult?[]? ReadGameLog(string[] lines)
    {
        if (Volatile.Read(ref gameLogUnavailable) || lines.Length is 0 or > 64) return null;
        var reply = Invoke<LogResult?[]>(water_game_log_results_v1, lines, 128 * 1024, ref gameLogUnavailable);
        return reply?.Length == lines.Length && System.Linq.Enumerable.All(reply, row => row == null ||
            (row is { Arena.Length: > 0 } && HistoryResults.IsKnown(row.Outcome))) ? reply : null;
    }

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(SearchPath)]
    private static extern int water_shared_history_v1(byte[] input, nuint length, [Out] byte[] output, nuint capacity);

    internal sealed record SharedSnapshot([property: JsonRequired] ReplayStatsClient.AccountMode[] Modes,
        [property: JsonRequired] ReplayStatsClient.ShipMode[] Ships);

    internal static SharedSnapshot? ProjectSharedHistory(long[][] rows)
    {
        if (Volatile.Read(ref sharedHistoryUnavailable) || rows.Length is 0 or > 20000) return null;
        var reply = Invoke<SharedSnapshot>(water_shared_history_v1, rows, 256 * 1024, ref sharedHistoryUnavailable);
        return reply is { Modes.Length: 4, Ships: not null } ? reply : null;
    }

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(SearchPath)]
    private static extern int water_history_outcomes_v1(byte[] input, nuint length, [Out] byte[] output, nuint capacity);

    internal sealed record ConfirmedOutcome(byte Outcome, long? Damage, int? Frags);
    internal sealed record HistoryOutcomeRow(int Key, bool CanSearch, bool OutcomeKnown, double? Damage,
        int? Frags, ConfirmedOutcome? Saved);
    internal sealed record HistoryVerdict([property: JsonRequired] byte? Outcome,
        [property: JsonRequired] double? Damage, [property: JsonRequired] int? Frags);
    internal sealed record HistoryOutcomes([property: JsonRequired] int[] Wanted, [property: JsonRequired] HistoryVerdict[] Merged);
    private sealed record OutcomeRequest(HistoryOutcomeRow[] Rows, bool SelectLogs);

    internal static HistoryOutcomes? ResolveHistory(HistoryOutcomeRow[] rows, bool selectLogs) =>
        Volatile.Read(ref historyOutcomesUnavailable) || rows.Length > 16000 ? null :
            Invoke<HistoryOutcomes>(water_history_outcomes_v1, new OutcomeRequest(rows, selectLogs),
                256 * 1024, ref historyOutcomesUnavailable);
}
