using System;
using System.Runtime.InteropServices;

namespace WaterQuality.Utils;

internal static class NativeWindowsStartup
{
    private const string Library = "water_replay.dll";
    private const DllImportSearchPath SearchPath = DllImportSearchPath.AssemblyDirectory
        | DllImportSearchPath.ApplicationDirectory | DllImportSearchPath.System32;
    private static volatile bool watchUnavailable;
    private static volatile bool launcherUnavailable;

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(SearchPath)]
    private static extern int water_windows_watch_v1(uint running, uint seen, uint stoppedPolls);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(SearchPath)]
    private static extern int water_replay_launcher_v1(uint buildFolder, uint otherBuilds, uint buildExe);

    internal readonly record struct WatchStep(int StoppedPolls, bool SeenGame, bool TryOpen);
    internal enum ReplayLauncher { Root, RecordedBuild, MissingBuild }

    internal static WatchStep? Watch(bool gameRunning, bool seenGame, int stoppedPolls)
    {
        if (watchUnavailable || stoppedPolls < 0) return null;
        try
        {
            return water_windows_watch_v1(Flag(gameRunning), Flag(seenGame), (uint)stoppedPolls) switch
            {
                1 => new WatchStep(1, false, false),
                2 => new WatchStep(2, false, false),
                4 => new WatchStep(0, true, false),
                5 => new WatchStep(1, true, false),
                8 => new WatchStep(0, false, true),
                _ => null
            };
        }
        catch (Exception ex) when (MissingNative(ex)) { watchUnavailable = true; return null; }
    }

    internal static ReplayLauncher? Launcher(bool buildFolder, bool otherBuilds, bool buildExe)
    {
        if (launcherUnavailable) return null;
        try
        {
            int value = water_replay_launcher_v1(Flag(buildFolder), Flag(otherBuilds), Flag(buildExe));
            return value is >= 0 and <= 2 ? (ReplayLauncher)value : null;
        }
        catch (Exception ex) when (MissingNative(ex)) { launcherUnavailable = true; return null; }
    }

    private static uint Flag(bool value) => value ? 1u : 0u;
    private static bool MissingNative(Exception ex) =>
        ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException;
}
