using System;
using System.Runtime.InteropServices;

namespace WaterQuality.Utils;

internal static partial class NativeStatistics
{
    private static volatile bool snapshotDateUnavailable;
    private static volatile bool snapshotWindowUnavailable;

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(SearchPath)]
    private static extern int water_snapshot_date_v1(string date, nuint length);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(SearchPath)]
    private static extern int water_snapshot_window_v1(long baseline, long latest, long earliest, uint hasTime);

    internal static bool TrySnapshotDate(string value, out DateOnly? date)
    {
        date = null;
        if (snapshotDateUnavailable || value.Length != 10) return false;
        try
        {
            int key = water_snapshot_date_v1(value, (nuint)value.Length);
            if (key < 0) return false;
            if (key != 0) date = new DateOnly(key / 10000, key / 100 % 100, key % 100);
            return true;
        }
        catch (ArgumentOutOfRangeException) { return false; }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            snapshotDateUnavailable = true;
            return false;
        }
    }

    // Null means the legacy calculation owns the entire decision.
    internal static int? SnapshotWindow(long baseline, long latest, long earliest, bool hasTime)
    {
        if (snapshotWindowUnavailable) return null;
        try
        {
            int result = water_snapshot_window_v1(baseline, latest, earliest, hasTime ? 1u : 0u);
            return result is >= 0 and <= 2 ? result : null;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            snapshotWindowUnavailable = true;
            return null;
        }
    }
}
