using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using WaterQuality.Utils;

internal static partial class Program
{
    private const string ProbeRoot = "WATER_QUALITY_TEST_WATCH_ROOT";
    private const string RegistryPath = @"Software\WaterQuality.Integration\";
    private const string WatchValue = "WaterQuality.GameStartup";
    private const string AppName = "水質檢測器.exe";

    private static bool RunWindowsIntegration(string[] args)
    {
        switch (args)
        {
            case ["--verify-rust-career", string region, string name] when Enum.TryParse<WaterQuality.Models.Server>(region, out var server):
                int classes = RustDesktop.VerifyCareerData(server, name).GetAwaiter().GetResult();
                Check(classes > 0, "Native overall view rendered live account and ship-class counters");
                Console.WriteLine($"The native overall view rendered live totals with {classes} ship classes.");
                return true;
            case ["--verify-rust-ui-update", string oldZip, string payload, ..] when args.Length is 3 or 4:
                VerifyRustUiUpdate(oldZip, payload, args.Length == 4 && args[3] == "--explicit").GetAwaiter().GetResult();
                return true;
            case ["--rust-ui-update-parent", string install, string updateRoot, string package, string route]:
                Environment.ExitCode = RunRustUpdateParent(install, updateRoot, package, route);
                return true;
            case ["--rust-ui-update-apply", string payload, string updateRoot, string route]:
                Environment.ExitCode = ApplicationUpdate.Apply(payload, updateRoot, (target, mode) =>
                {
                    var args = route == "explicit" ? new[] { mode, "--rust-desktop" } : [mode];
                    using var child = StartProbe(target, args);
                    File.WriteAllText(Path.Combine(updateRoot, "rust-restart.json"), JsonSerializer.Serialize(
                        new RustUpdateReceipt(child.Id, mode)));
                });
                return true;
            case ["--verify-live-stats"]:
                Environment.ExitCode = VerifyLiveStats().GetAwaiter().GetResult() ? 0 : 1;
                return true;
            case ["--verify-update-live-parent", string oldZip, string preparedPayload]:
                VerifyUpdateLiveParent(oldZip, preparedPayload).GetAwaiter().GetResult();
                return true;
            case ["--verify-startup"]:
                VerifyGameStartup(null).GetAwaiter().GetResult();
                return true;
            case ["--verify-startup", string game]:
                VerifyGameStartup(game).GetAwaiter().GetResult();
                return true;
            case [GameStartup.WatchArgument, string folder] when Environment.GetEnvironmentVariable(ProbeRoot) is { } root:
                string watcher = Path.Combine(root, $"watch-{Environment.ProcessId}");
                File.WriteAllText(watcher, "");
                try
                {
                    GameStartup.Watch(folder, ProbeExecutable(), () =>
                        Registry.GetValue("HKEY_CURRENT_USER\\" + RegistryPath + Path.GetFileName(root), WatchValue, null) as string)
                        .GetAwaiter().GetResult();
                }
                finally { File.Delete(watcher); }
                return true;
            case [GameStartup.OpenArgument] when Environment.GetEnvironmentVariable(ProbeRoot) is { } root:
                using (var marker = GameStartup.MarkOpenWindow(autoLaunched: true))
                {
                    if (marker == null) return true;
                    using var closing = EventWaitHandle.OpenExisting(ClosingSignal(root));
                    File.WriteAllText(Path.Combine(root, $"opened-{Environment.ProcessId}"), "");
                    closing.WaitOne(TimeSpan.FromMinutes(2));
                }
                return true;
            case ["--wait-as-game", string signal]:
                using (var closing = EventWaitHandle.OpenExisting(signal)) closing.WaitOne(TimeSpan.FromMinutes(2));
                return true;
            case ["--verify-update-process", string previousZip]:
                VerifyUpdateProcess(previousZip).GetAwaiter().GetResult();
                return true;
            case ["--stage-official-update", string install, string updateRoot]:
                StageOfficialUpdate(install, updateRoot).GetAwaiter().GetResult();
                return true;
            case ["--apply-isolated-update", string payload, string updates]:
                Environment.ExitCode = ApplicationUpdate.Apply(payload, updates, (target, mode) =>
                {
                    using var child = StartProbe(ProbeExecutable(), "--record-update-restart", target, mode, updates);
                });
                return true;
            case ["--record-update-restart", string binary, string mode, string updates]:
                File.WriteAllText(Path.Combine(updates, "restart.json"), JsonSerializer.Serialize(
                    new UpdateReceipt(mode, FileVersionInfo.GetVersionInfo(binary).ProductVersion)));
                return true;
            default:
                return false;
        }
    }

    private static string ProbeExecutable()
    {
        var exe = Environment.ProcessPath ?? throw new InvalidOperationException("Missing Windows apphost.");
        if (!string.Equals(Path.GetFileName(exe), "WaterQuality.Regression.exe", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Run this integration check using WaterQuality.Regression.exe.");
        return exe;
    }

    private static Process StartProbe(string exe, params string[] args)
    {
        var launch = new ProcessStartInfo(exe)
        {
            WorkingDirectory = Path.GetDirectoryName(exe)!, UseShellExecute = false, CreateNoWindow = true
        };
        foreach (string arg in args) launch.ArgumentList.Add(arg);
        return Process.Start(launch) ?? throw new InvalidOperationException("Unable to start integration process.");
    }

    private static string ClosingSignal(string root) => @"Local\WaterQuality.Integration.Close." + Path.GetFileName(root);

    private static async Task Until(Func<bool> check, string message, TimeSpan? timeout = null)
    {
        var clock = Stopwatch.StartNew();
        while (!check())
        {
            if (clock.Elapsed >= (timeout ?? TimeSpan.FromSeconds(14))) throw new InvalidOperationException(message);
            await Task.Delay(75).ConfigureAwait(false);
        }
    }

    private static async Task VerifyGameStartup(string? actualFolder)
    {
        var root = Directory.CreateTempSubdirectory("water-startup-").FullName;
        string exe = ProbeExecutable();
        string keyPath = RegistryPath + Path.GetFileName(root);
        using var closing = new EventWaitHandle(false, EventResetMode.AutoReset, ClosingSignal(root));
        string stopGameName = @"Local\WaterQuality.Integration.Game." + Path.GetFileName(root);
        using var stopGame = new EventWaitHandle(false, EventResetMode.ManualReset, stopGameName);
        Process? game = null;
        string folder = actualFolder != null ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(actualFolder))
            : Path.Combine(root, "測試遊戲 Game");
        if (actualFolder == null)
        {
            Directory.CreateDirectory(folder);
            foreach (string file in Directory.EnumerateFiles(AppContext.BaseDirectory))
                if (!string.Equals(exe, file, StringComparison.OrdinalIgnoreCase))
                    File.Copy(file, Path.Combine(folder, Path.GetFileName(file)));
            File.Copy(exe, Path.Combine(folder, "WorldOfWarships.exe"));
            File.Copy(exe, Path.Combine(folder, "WorldOfWarships64.exe"));
        }

        string[] Opened() => Directory.GetFiles(root, "opened-*");
        int Count() => Opened().Length;
        async Task CloseProbe()
        {
            var latest = Opened().OrderBy(File.GetLastWriteTimeUtc).LastOrDefault();
            if (latest == null || !int.TryParse(Path.GetFileName(latest)["opened-".Length..], out int pid)) return;
            try
            {
                using var process = Process.GetProcessById(pid);
                if (process.HasExited || !string.Equals(process.MainModule?.FileName, exe, StringComparison.OrdinalIgnoreCase))
                    return;
                closing.Set();
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                await process.WaitForExitAsync(deadline.Token).ConfigureAwait(false);
            }
            catch (ArgumentException) { }
        }

        void StartGame()
        {
            if (actualFolder != null)
            {
                if (!GameStartup.GameIsRunning(folder))
                {
                    game = Process.Start(new ProcessStartInfo(Path.Combine(folder, "WorldOfWarships.exe"))
                    {
                        UseShellExecute = true, WorkingDirectory = folder
                    });
                }
            }
            else
            {
                stopGame.Reset();
                game = StartProbe(Path.Combine(folder, "WorldOfWarships64.exe"), "--wait-as-game", stopGameName);
            }
        }

        Environment.SetEnvironmentVariable(ProbeRoot, root);
        using var run = Registry.CurrentUser.CreateSubKey(keyPath);
        try
        {
            Check(GameStartup.IsGameFolder(folder), "Expected a World of Warships launcher at the specified path");
            GameStartup.Configure(true, folder, exe, run);
            await Until(() => Directory.GetFiles(root, "watch-*").Length == 1, "Watcher did not start");
            string? command = run.GetValue(WatchValue) as string;
            Check(command != null && command.StartsWith($"\"{exe}\" --watch-game \"", StringComparison.Ordinal) &&
                command.EndsWith("\"", StringComparison.Ordinal), "Windows registry command preserves executable and folder quoting");
            GameStartup.Configure(false, folder, exe + ".other", run);
            Check(Equals(command, run.GetValue(WatchValue)), "Do not delete a different installation's startup command");
            if (actualFolder == null)
            {
                Check(Count() == 0, "Watcher opened before the game process");
                Check(GameStartup.IsBootstrapLauncher(Path.Combine(folder, "WorldOfWarships.exe"), folder),
                    "Fixture launcher has the bootstrap file version");
                using (var launcher = StartProbe(Path.Combine(folder, "WorldOfWarships.exe"), "--wait-as-game", stopGameName))
                {
                    await Task.Delay(2500).ConfigureAwait(false);
                    Check(Count() == 0 && !GameStartup.GameIsRunning(folder),
                        "Launcher-only startup must not open the application");
                    stopGame.Set();
                    using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                    await launcher.WaitForExitAsync(stop.Token).ConfigureAwait(false);
                }
                GameStartup.Configure(true, folder, exe, run);
            }
            StartGame();
            await Until(() => Count() == 1, "Watcher did not open the application for the game",
                actualFolder == null ? null : TimeSpan.FromSeconds(65));
            Check(GameStartup.GameIsRunning(folder), "Watcher observed a Windows process from the configured game directory");
            if (actualFolder != null)
                Check(GameStartup.IsBootstrapLauncher(Path.Combine(folder, "WorldOfWarships.exe"), folder),
                    "The installed entry point is the bootstrap, not the client");
            await CloseProbe();
            await Task.Delay(4400).ConfigureAwait(false);
            Check(Count() == 1, "The watcher reopened while the same game was running");

            if (actualFolder == null)
            {
                stopGame.Set();
                using (var stop = new CancellationTokenSource(TimeSpan.FromSeconds(8)))
                    await game!.WaitForExitAsync(stop.Token).ConfigureAwait(false);
                await Task.Delay(4400).ConfigureAwait(false);
                game.Dispose();
                StartGame();
                await Until(() => Count() == 2, "Closing and restarting the game did not rearm the watcher");
                await CloseProbe();

                using (GameStartup.PauseForUpdate(exe))
                    await Until(() => Directory.GetFiles(root, "watch-*").Length == 0,
                        "Watcher did not yield to the installer");
                using (GameStartup.MarkOpenWindow(autoLaunched: false))
                {
                    string registered = (string)run.GetValue(WatchValue)!;
                    string prefix = $"\"{exe}\" ";
                    Check(registered.StartsWith(prefix, StringComparison.OrdinalIgnoreCase),
                        "Registered command is for the isolated executable");
                    var start = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true,
                        WorkingDirectory = Path.GetDirectoryName(exe)!, Arguments = registered[prefix.Length..] };
                    using (var fromRegistry = Process.Start(start) ?? throw new InvalidOperationException("Could not start registered watcher"))
                    {
                        await Until(() => Directory.GetFiles(root, "watch-*").Length == 1,
                            "The exact registered command did not start the watcher");
                        await Task.Delay(2300).ConfigureAwait(false);
                        Check(Count() == 2, "The registered command must not open a second window");
                        using (GameStartup.PauseForUpdate(exe))
                        using (var wait = new CancellationTokenSource(TimeSpan.FromSeconds(8)))
                            await fromRegistry.WaitForExitAsync(wait.Token).ConfigureAwait(false);
                    }
                    GameStartup.ResumeConfiguredWatcher(folder, exe, run.GetValue(WatchValue) as string);
                    await Until(() => Directory.GetFiles(root, "watch-*").Length == 1,
                        "Updated app did not restart the configured watcher");
                    await Task.Delay(4400).ConfigureAwait(false);
                    Check(Count() == 2, "Resumed watcher must not open a duplicate app window");
                }
                stopGame.Set();
                Console.WriteLine("Startup on Windows: stored command, separate install, singleton watcher, game restart, installer pause and watcher resume passed.");
            }
            else
            {
                Console.WriteLine("Startup on Windows: an actual World of Warships process triggered exactly one child launch.");
            }
        }
        finally
        {
            GameStartup.Configure(false, folder, exe, run);
            closing.Set();
            stopGame.Set();
            Environment.SetEnvironmentVariable(ProbeRoot, null);
            await Until(() => Directory.GetFiles(root, "watch-*").Length == 0, "Disabled watcher did not stop");
            Check(run.GetValue(WatchValue) == null, "Temporary startup registration was removed");
            run.Dispose();
            Registry.CurrentUser.DeleteSubKey(keyPath, throwOnMissingSubKey: false);
            if (actualFolder != null && game is { HasExited: false }) game.CloseMainWindow();
            game?.Dispose();
        }
    }

    private sealed record UpdateReceipt(string Mode, string? Version);
    private sealed record TestUpdateJob(string Install, int ParentId, long ParentStart, string Version);

    private static async Task StageOfficialUpdate(string install, string updates)
    {
        var previous = new Version(FileVersionInfo.GetVersionInfo(Path.Combine(install, AppName)).ProductVersion!.Split('+')[0]);
        using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var release = await ApplicationUpdate.Latest(client, previous, false, timeout.Token).ConfigureAwait(false);
        Check(release?.Version == ApplicationUpdate.Current, "Official release must match the version of the integration runner");
        await ApplicationUpdate.Prepare(release!, new LiveUpdateProgress(), timeout.Token, install, updates, (file, verb) =>
        {
            Check(verb == ApplicationUpdate.ApplyArgument && File.Exists(file), "Updater was handed an extracted verified executable");
            using var worker = StartProbe(ProbeExecutable(), "--apply-isolated-update", Path.GetDirectoryName(file)!, updates);
        }).ConfigureAwait(false);
    }

    private sealed class LiveUpdateProgress : IProgress<UpdateProgress>
    {
        private UpdatePhase? last;
        public void Report(UpdateProgress value)
        {
            if (value.Phase == last) return;
            last = value.Phase;
            Console.WriteLine($"Real update: {value.Phase} ({value.Received}/{value.Total})");
        }
    }

    private static async Task VerifyUpdateProcess(string previousZip)
    {
        var root = Directory.CreateTempSubdirectory("water-update-process-").FullName;
        string updates = Path.Combine(root, "updates");
        string exe = ProbeExecutable();
        ZipFile.ExtractToDirectory(previousZip, Path.Combine(root, "upgrade"));
        string install = Path.Combine(root, "upgrade", "水質檢測器");
        string marker = Path.Combine(install, "local-fixture.txt");
        File.WriteAllText(marker, "preserve");
        using (var parent = StartProbe(exe, "--stage-official-update", install, updates))
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(4));
            await parent.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            Check(parent.ExitCode == 0, "Official release discovery, download, digest and staging failed");
        }
        string receipt = Path.Combine(updates, "restart.json");
        await Until(() => ReadReceipt(receipt) != null, "The updater did not restart the replaced app", TimeSpan.FromSeconds(35));
        Check(ReadReceipt(receipt) is { Mode: ApplicationUpdate.InstalledArgument, Version: { } version } &&
            version.Split('+')[0] == ApplicationUpdate.Current.ToString() &&
            File.ReadAllText(marker) == "preserve", "Verified official package is installed and unrelated files remain intact");
        Console.WriteLine($"Official update applied from v2.5.17 to {ApplicationUpdate.Current}; restart argument and preserved file passed.");

        string source = Directory.GetDirectories(updates).Single(dir => Directory.Exists(Path.Combine(dir, "payload")));
        string rollback = Path.Combine(root, "rollback");
        ZipFile.ExtractToDirectory(previousZip, rollback);
        string rollbackInstall = Path.Combine(rollback, "水質檢測器");
        string lockedBinary = Path.Combine(rollbackInstall, AppName);
        string readme = Path.Combine(rollbackInstall, "README.txt");
        File.WriteAllText(readme, "preserve on failure");
        string oldHash = FileHash(lockedBinary);
        string rollbackRoot = Path.Combine(root, "rollback-updates");
        string stage = Path.Combine(rollbackRoot, Guid.NewGuid().ToString("N"));
        string payload = Path.Combine(stage, "payload");
        foreach (string file in Directory.EnumerateFiles(Path.Combine(source, "payload"), "*", SearchOption.AllDirectories))
        {
            string target = Path.Combine(payload, Path.GetRelativePath(Path.Combine(source, "payload"), file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
        // Match an already-closed, non-existent parent; the success case uses a real parent PID.
        File.WriteAllText(Path.Combine(stage, "install.json"), JsonSerializer.Serialize(
            new TestUpdateJob(rollbackInstall, int.MaxValue, 0, ApplicationUpdate.Current.ToString())));
        using (var locked = File.Open(lockedBinary, FileMode.Open, FileAccess.Read, FileShare.Read))
        using (var worker = StartProbe(exe, "--apply-isolated-update", payload, rollbackRoot))
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            await worker.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            Check(worker.ExitCode == 1, "A permanently locked binary must not report installation success");
        }
        string failedReceipt = Path.Combine(rollbackRoot, "restart.json");
        await Until(() => ReadReceipt(failedReceipt) != null, "Rollback did not issue the recovery restart");
        Check(ReadReceipt(failedReceipt) is { Mode: ApplicationUpdate.FailedArgument } &&
            FileHash(lockedBinary) == oldHash && File.ReadAllText(readme) == "preserve on failure",
            "Rollback restores earlier files and restarts the unchanged previous executable");
        Console.WriteLine("An actual Windows file lock triggered rollback and the recovery restart.");
    }

    private static async Task VerifyUpdateLiveParent(string previousZip, string preparedPayload)
    {
        var root = Directory.CreateTempSubdirectory("water-update-live-parent-").FullName;
        ZipFile.ExtractToDirectory(previousZip, Path.Combine(root, "install"));
        string install = Path.Combine(root, "install", "水質檢測器");
        string oldHash = FileHash(Path.Combine(install, AppName));
        string updates = Path.Combine(root, "updates");
        string stage = Path.Combine(updates, Guid.NewGuid().ToString("N"));
        string payload = Path.Combine(stage, "payload");
        foreach (string file in Directory.EnumerateFiles(preparedPayload, "*", SearchOption.AllDirectories))
        {
            string dest = Path.Combine(payload, Path.GetRelativePath(preparedPayload, file));
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(file, dest);
        }
        using var current = Process.GetCurrentProcess();
        File.WriteAllText(Path.Combine(stage, "install.json"), JsonSerializer.Serialize(new TestUpdateJob(install,
            current.Id, current.StartTime.ToUniversalTime().Ticks, ApplicationUpdate.Current.ToString())));
        using var worker = StartProbe(ProbeExecutable(), "--apply-isolated-update", payload, updates);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(55));
        await worker.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        Check(worker.ExitCode == 1 && FileHash(Path.Combine(install, AppName)) == oldHash &&
            !File.Exists(Path.Combine(updates, "restart.json")),
            "A still-running parent must leave installation unchanged without launching a duplicate window");
        Console.WriteLine("Parent shutdown timeout on Windows: the previous app remained intact and no duplicate restart was issued.");
    }

    private static UpdateReceipt? ReadReceipt(string path)
    {
        try { return File.Exists(path) ? JsonSerializer.Deserialize<UpdateReceipt>(File.ReadAllText(path)) : null; }
        catch (Exception ex) when (ex is IOException or JsonException) { return null; }
    }

    private static string FileHash(string path)
    {
        using var file = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(file));
    }
}
