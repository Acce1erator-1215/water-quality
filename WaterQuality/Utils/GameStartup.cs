using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace WaterQuality.Utils
{
    internal static class GameStartup
    {
        public const string WatchArgument = "--watch-game";
        public const string OpenArgument = "--opened-with-game";
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string ValueName = "WaterQuality.GameStartup";
        private static readonly string Executable = Environment.ProcessPath!;

        private static readonly string WindowMarker = MutexName("Window", Executable);
        private static readonly string[] GameProcesses = ["WorldOfWarships64", "WorldOfWarships32", "WorldOfWarships"];

        public static bool IsEnabled => OwnsCommand(ReadCommand(), Executable);

        public static bool IsGameFolder(string path) =>
            Path.IsPathFullyQualified(path) && File.Exists(Path.Combine(path, "WorldOfWarships.exe"));

        public static bool IsConfigurationError(Exception error) =>
            error is IOException or UnauthorizedAccessException or SecurityException or Win32Exception or InvalidOperationException;

        public static void Configure(bool enabled, string gamePath)
        {
            if (!enabled && !IsEnabled) return;
            using var run = Registry.CurrentUser.CreateSubKey(RunKey);
            Configure(enabled, gamePath, Executable, run);
        }

        internal static void Configure(bool enabled, string gamePath, string executable, RegistryKey run)
        {
            string? previous = run.GetValue(ValueName) as string;
            if (!enabled)
            {
                if (OwnsCommand(previous, executable)) run.DeleteValue(ValueName, throwOnMissingValue: false);
                return;
            }

            string folder = CanonicalFolder(gamePath);
            string command = Command(executable, folder);
            if (command.Length > 260) throw new PathTooLongException();

            run.SetValue(ValueName, command, RegistryValueKind.String);
            try
            {
                Start(executable, WatchArgument, folder);
            }
            catch
            {
                if (previous == null) run.DeleteValue(ValueName, throwOnMissingValue: false);
                else run.SetValue(ValueName, previous, RegistryValueKind.String);
                throw;
            }
        }

        internal static Mutex PauseForUpdate(string executable) => new(false, MutexName("Update", executable));

        internal static void ResumeConfiguredWatcher(string gamePath) => ResumeConfiguredWatcher(gamePath, Executable, ReadCommand());

        internal static void ResumeConfiguredWatcher(string gamePath, string executable, string? registeredCommand)
        {
            if (!IsGameFolder(gamePath)) return;
            string folder = CanonicalFolder(gamePath);
            if (string.Equals(registeredCommand, Command(executable, folder), StringComparison.OrdinalIgnoreCase))
                Start(executable, WatchArgument, folder);
        }

        public static Mutex? MarkOpenWindow(bool autoLaunched)
        {
            var marker = new Mutex(false, WindowMarker, out bool first);
            if (!autoLaunched || first) return marker;
            marker.Dispose();
            return null;
        }

        public static Task Watch(string configuredFolder) =>
            Watch(configuredFolder, Executable, ReadCommand);

        internal static async Task Watch(string configuredFolder, string executable, Func<string?> readCommand)
        {
            string folder = CanonicalFolder(configuredFolder);
            string command = Command(executable, folder);
            string windowMarker = MutexName("Window", executable);
            using var singleWatcher = new Mutex(false, MutexName("Watcher", command), out bool first);
            if (!first) return;

            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
            bool seenGame = false;
            int stoppedPolls = 0;
            do
            {
                if (!string.Equals(readCommand(), command, StringComparison.OrdinalIgnoreCase)) return;
                if (Mutex.TryOpenExisting(MutexName("Update", executable), out var updating))
                {
                    updating.Dispose();
                    return;
                }

                var step = DecideWatchStep(GameIsRunning(folder), seenGame, stoppedPolls);
                stoppedPolls = step.StoppedPolls;
                seenGame = step.SeenGame;
                if (step.TryOpen)
                {
                    try
                    {
                        if (Mutex.TryOpenExisting(windowMarker, out var marker)) marker.Dispose();
                        else Start(executable, OpenArgument);
                        seenGame = true;
                    }
                    catch (Exception ex) when (IsConfigurationError(ex))
                    {
                        LogUtils.WriteError("Open with World of Warships", ex);
                    }
                }
            }
            while (await timer.WaitForNextTickAsync().ConfigureAwait(false));
        }

        internal static NativeWindowsStartup.WatchStep DecideWatchStep(bool gameRunning, bool seenGame, int stoppedPolls) =>
            NativeWindowsStartup.Watch(gameRunning, seenGame, stoppedPolls) ??
            DecideWatchStepManaged(gameRunning, seenGame, stoppedPolls);

        internal static NativeWindowsStartup.WatchStep DecideWatchStepManaged(bool gameRunning, bool seenGame, int stoppedPolls)
        {
            if (gameRunning) return new(0, seenGame, !seenGame);
            int missed = stoppedPolls >= 1 ? 2 : 1;
            return new(missed, seenGame && missed < 2, false);
        }

        internal static bool GameIsRunning(string folder)
        {
            string prefix = Path.EndsInDirectorySeparator(folder) ? folder : folder + Path.DirectorySeparatorChar;
            foreach (string name in GameProcesses)
            {
                var processes = Process.GetProcessesByName(name);
                try
                {
                    foreach (var process in processes)
                    {
                        try
                        {
                            string? path = process.MainModule?.FileName;
                            if (path?.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) == true &&
                                !IsBootstrapLauncher(path, folder))
                                return true;
                        }
                        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
                        { /* The process may have exited or be inaccessible. */ }
                    }
                }
                finally
                {
                    foreach (var process in processes) process.Dispose();
                }
            }
            return false;
        }

        internal static bool IsBootstrapLauncher(string executable, string folder)
        {
            // Current Windows installations have a 1.0.0.0 entry point that
            // hands off to Game Center before the versioned client starts.
            if (!string.Equals(executable, Path.Combine(folder, "WorldOfWarships.exe"),
                    StringComparison.OrdinalIgnoreCase)) return false;
            var version = FileVersionInfo.GetVersionInfo(executable);
            return version.FileMajorPart == 1 && version.FileMinorPart == 0 &&
                version.FileBuildPart == 0 && version.FilePrivatePart == 0;
        }

        private static string CanonicalFolder(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

        private static string CommandPrefix(string executable) => $"\"{executable}\" {WatchArgument} ";

        private static bool OwnsCommand(string? command, string executable) =>
            command?.StartsWith(CommandPrefix(executable), StringComparison.OrdinalIgnoreCase) == true;

        private static string Command(string executable, string folder) =>
            CommandPrefix(executable) + $"\"{(Path.EndsInDirectorySeparator(folder) ? folder + Path.DirectorySeparatorChar : folder)}\"";

        private static string? ReadCommand() =>
            Registry.GetValue(@"HKEY_CURRENT_USER\" + RunKey, ValueName, null) as string;

        private static string MutexName(string kind, string value) =>
            @"Local\WaterQuality." + kind + "." +
            Convert.ToHexString(SHA256.HashData(Encoding.Unicode.GetBytes(value.ToUpperInvariant())));

        private static void Start(string executable, string mode, string? folder = null)
        {
            var launch = new ProcessStartInfo(executable)
            {
                UseShellExecute = false,
                WorkingDirectory = Path.GetDirectoryName(executable)!
            };
            launch.ArgumentList.Add(mode);
            if (folder != null) launch.ArgumentList.Add(folder);
            using var process = Process.Start(launch);
            if (process == null) throw new InvalidOperationException("Could not start water quality monitor");
        }
    }
}
