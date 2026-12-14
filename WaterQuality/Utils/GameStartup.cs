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
        private static readonly string CommandPrefix = $"\"{Executable}\" {WatchArgument} ";
        private static readonly string WindowMarker = MutexName("Window", Executable);
        private static readonly string[] GameProcesses = ["WorldOfWarships64", "WorldOfWarships32", "WorldOfWarships"];

        public static bool IsEnabled => ReadCommand()?.StartsWith(CommandPrefix, StringComparison.OrdinalIgnoreCase) == true;

        public static bool IsGameFolder(string path) =>
            Path.IsPathFullyQualified(path) && File.Exists(Path.Combine(path, "WorldOfWarships.exe"));

        public static bool IsConfigurationError(Exception error) =>
            error is IOException or UnauthorizedAccessException or SecurityException or Win32Exception or InvalidOperationException;

        public static void Configure(bool enabled, string gamePath)
        {
            if (!enabled && !IsEnabled) return;
            using var run = Registry.CurrentUser.CreateSubKey(RunKey);
            if (!enabled)
            {
                run.DeleteValue(ValueName, throwOnMissingValue: false);
                return;
            }

            string folder = CanonicalFolder(gamePath);
            string command = Command(folder);
            if (command.Length > 260) throw new PathTooLongException();
            string? previous = run.GetValue(ValueName) as string;

            run.SetValue(ValueName, command, RegistryValueKind.String);
            try
            {
                Start(WatchArgument, folder);
            }
            catch
            {
                if (previous == null) run.DeleteValue(ValueName, throwOnMissingValue: false);
                else run.SetValue(ValueName, previous, RegistryValueKind.String);
                throw;
            }
        }

        internal static Mutex PauseForUpdate(string executable) => new(false, MutexName("Update", executable));

        internal static void ResumeConfiguredWatcher(string gamePath)
        {
            if (IsGameFolder(gamePath) && string.Equals(ReadCommand(), Command(CanonicalFolder(gamePath)), StringComparison.OrdinalIgnoreCase))
                Start(WatchArgument, CanonicalFolder(gamePath));
        }

        public static Mutex? MarkOpenWindow(bool autoLaunched)
        {
            var marker = new Mutex(false, WindowMarker, out bool first);
            if (!autoLaunched || first) return marker;
            marker.Dispose();
            return null;
        }

        public static async Task Watch(string configuredFolder)
        {
            string folder = CanonicalFolder(configuredFolder);
            string command = Command(folder);
            using var singleWatcher = new Mutex(false, MutexName("Watcher", command), out bool first);
            if (!first) return;

            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
            bool seenGame = false;
            int stoppedPolls = 0;
            do
            {
                if (!string.Equals(ReadCommand(), command, StringComparison.OrdinalIgnoreCase)) return;
                if (Mutex.TryOpenExisting(MutexName("Update", Executable), out var updating))
                {
                    updating.Dispose();
                    return;
                }

                if (GameIsRunning(folder))
                {
                    stoppedPolls = 0;
                    if (!seenGame)
                    {
                        try
                        {
                            if (Mutex.TryOpenExisting(WindowMarker, out var marker)) marker.Dispose();
                            else Start(OpenArgument);
                            seenGame = true;
                        }
                        catch (Exception ex) when (IsConfigurationError(ex))
                        {
                            LogUtils.WriteError("Open with World of Warships", ex);
                        }
                    }
                }
                else if (++stoppedPolls >= 2)
                {
                    seenGame = false;
                }
            }
            while (await timer.WaitForNextTickAsync().ConfigureAwait(false));
        }

        private static bool GameIsRunning(string folder)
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
                            if (process.MainModule?.FileName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) == true)
                                return true;
                        }
                        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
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

        private static string CanonicalFolder(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

        private static string Command(string folder) =>
            CommandPrefix + $"\"{(Path.EndsInDirectorySeparator(folder) ? folder + Path.DirectorySeparatorChar : folder)}\"";

        private static string? ReadCommand() =>
            Registry.GetValue(@"HKEY_CURRENT_USER\" + RunKey, ValueName, null) as string;

        private static string MutexName(string kind, string value) =>
            @"Local\WaterQuality." + kind + "." +
            Convert.ToHexString(SHA256.HashData(Encoding.Unicode.GetBytes(value.ToUpperInvariant())));

        private static void Start(string mode, string? folder = null)
        {
            var launch = new ProcessStartInfo(Executable)
            {
                UseShellExecute = false,
                WorkingDirectory = AppContext.BaseDirectory
            };
            launch.ArgumentList.Add(mode);
            if (folder != null) launch.ArgumentList.Add(folder);
            using var process = Process.Start(launch);
            if (process == null) throw new InvalidOperationException("Could not start water quality monitor");
        }
    }
}
