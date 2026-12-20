using System.Runtime.InteropServices;
using System.Text.Json.Serialization;
using System.Threading;

namespace WaterQuality.Utils;

internal static partial class NativeStatistics
{
    internal const int CachedReportBatchSize = 256;
    private static bool applyReportsUnavailable;
    private static bool decodeReportsUnavailable;

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(SearchPath)]
    private static extern int water_decode_cached_reports_v1(byte[] input, nuint length, [Out] byte[] output, nuint capacity);

    internal static ReplayPostBattle.Result?[]? DecodeCachedReports(string[] rows)
    {
        if (Volatile.Read(ref decodeReportsUnavailable) || rows.Length is 0 or > CachedReportBatchSize) return null;
        int count = 0;
        foreach (string row in rows)
        {
            if (row.Length > 16384) return null;
            count += row.Length;
            if (count > 256 * 1024) return null;
            // Keep ill-formed UTF-16 on the original reader path.
            for (int i = 0; i < row.Length; i++)
            {
                if (!char.IsSurrogate(row[i])) continue;
                if (i + 1 >= row.Length || !char.IsSurrogatePair(row, i)) return null;
                i++;
            }
        }
        var reply = Invoke<ReplayPostBattle.Result?[]>(water_decode_cached_reports_v1,
            rows, 128 * 1024, ref decodeReportsUnavailable);
        return reply?.Length == rows.Length ? reply : null;
    }

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(SearchPath)]
    private static extern int water_apply_cached_reports_v1(byte[] input, nuint length, [Out] byte[] output, nuint capacity);

    internal sealed record ReportFields([property: JsonRequired] byte Outcome, double? Damage, int? Frags,
        int? Experience, int? Planes, int? Division)
    {
        internal static byte OutcomeCode(string? outcome) => outcome switch
        {
            "win" => 1,
            "loss" => 2,
            "draw" => 3,
            _ => 0
        };

        internal string OutcomeText(string fallback) => Outcome switch
        {
            1 => "win",
            2 => "loss",
            3 => "draw",
            _ => fallback
        };
    }

    internal sealed record ReportSource(ReportFields Current, ReportFields? Report, bool HasPath, bool HasRevision, bool RevisionMatches);
    internal sealed record ReportApplication([property: JsonRequired] ReportFields Fields, [property: JsonRequired] bool NeedsReplay);

    internal static ReportApplication[]? ApplyCachedReports(ReportSource[] rows) =>
        Volatile.Read(ref applyReportsUnavailable) || rows.Length is 0 or > CachedReportBatchSize ? null :
            Invoke<ReportApplication[]>(water_apply_cached_reports_v1, rows, 64 * 1024, ref applyReportsUnavailable);
}
