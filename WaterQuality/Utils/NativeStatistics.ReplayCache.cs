using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace WaterQuality.Utils;

internal static partial class NativeStatistics
{
    private static bool persistedHeadersUnavailable;
    private static bool queryExpiryUnavailable;
    private static readonly UTF8Encoding CacheUtf8 = new(false, true);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(SearchPath)]
    private static extern int water_replay_index_cache_v1(byte[] input, nuint length, [Out] byte[] output, nuint capacity);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(SearchPath)]
    private static extern int water_query_cache_expiry_v1(byte[] input, nuint length, [Out] byte[] output, nuint capacity);

    internal static ReplayCatalog.Item[]? PersistedReplayHeaders(string json)
    {
        if (Volatile.Read(ref persistedHeadersUnavailable) || json.Length > 750_000) return null;
        try
        {
            return Invoke<ReplayCatalog.Item[]>(water_replay_index_cache_v1, CacheUtf8.GetBytes(json),
                256 * 1024, ref persistedHeadersUnavailable);
        }
        catch (EncoderFallbackException) { return null; }
    }

    private sealed record QueryExpiry(long[] Ticks, int Limit);

    internal static int[]? ExpiringQueries(long[] ticks, int limit)
    {
        if (Volatile.Read(ref queryExpiryUnavailable) || ticks.Length > 8192 || limit is < 1 or > 64) return null;
        var indexes = Invoke<int[]>(water_query_cache_expiry_v1, new QueryExpiry(ticks, limit), 1024, ref queryExpiryUnavailable);
        return indexes != null && indexes.Length == System.Math.Min(limit, ticks.Length) &&
            indexes.All(i => (uint)i < ticks.Length) && indexes.Distinct().Count() == indexes.Length ? indexes : null;
    }
}
