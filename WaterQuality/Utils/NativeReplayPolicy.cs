using System;
using System.Globalization;
using System.Runtime.InteropServices;

namespace WaterQuality.Utils;

internal static class NativeReplayPolicy
{
    private const string Library = "water_replay.dll";
    private const DllImportSearchPath SearchPath = DllImportSearchPath.AssemblyDirectory
        | DllImportSearchPath.ApplicationDirectory | DllImportSearchPath.System32;
    internal const int BatchSize = 256;
    private static volatile bool indexUnavailable;
    private static volatile bool scheduleUnavailable;

    [StructLayout(LayoutKind.Sequential)]
    internal readonly struct Observation(long size, long ticks, long cachedSize, long cachedTicks)
    {
        public readonly long Size = size;
        public readonly long Ticks = ticks;
        public readonly long CachedSize = cachedSize;
        public readonly long CachedTicks = cachedTicks;

        public string Revision => FormatRevision(Size, Ticks);
    }

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(SearchPath)]
    private static extern int water_replay_index_reuse_v1([In] Observation[] input, nuint count, [Out] byte[] output);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(SearchPath)]
    private static extern long water_arena_schedule_v1(uint action, long now, long next, uint state);

    internal static bool TryReuse(Observation[] observations, int count, byte[] output)
    {
        if (indexUnavailable || count <= 0 || count > BatchSize || count > observations.Length || count > output.Length)
            return false;
        try
        {
            if (water_replay_index_reuse_v1(observations, (nuint)count, output) != 0) return false;
            return output.AsSpan(0, count).IndexOfAnyExceptInRange((byte)0, (byte)1) < 0;
        }
        catch (Exception ex) when (MissingNative(ex)) { indexUnavailable = true; return false; }
    }

    internal static string FormatRevision(long size, long ticks) =>
        string.Create(CultureInfo.InvariantCulture, $"{size:X}:{ticks:X}");

    internal static (long Size, long Ticks) ParseRevision(string revision)
    {
        int separator = revision.IndexOf(':');
        return separator >= 0 &&
            long.TryParse(revision.AsSpan(0, separator), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out long length) &&
            long.TryParse(revision.AsSpan(separator + 1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out long ticks) &&
            length >= 0 && ticks >= 0 && FormatRevision(length, ticks) == revision
            ? (length, ticks) : (-1, -1);
    }

    internal enum ArenaAction : uint { Poll, Inspect, Retry }

    internal static long? Arena(ArenaAction action, long now, long next, bool changedOrOnlyNew, bool sameStamp = false)
    {
        if (scheduleUnavailable) return null;
        try
        {
            uint state = (changedOrOnlyNew ? 1u : 0u) | (sameStamp ? 2u : 0u);
            long result = water_arena_schedule_v1((uint)action, now, next, state);
            return result >= 0 ? result : null;
        }
        catch (Exception ex) when (MissingNative(ex)) { scheduleUnavailable = true; return null; }
    }

    private static bool MissingNative(Exception ex) =>
        ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException;
}
