using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WaterQuality.Utils;

internal static partial class Program
{
    private static async Task VerifyNativeServices()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var queue = new NativeQueryControl.Queue(2);
        using var first = await queue.Enter(deadline.Token);
        using var second = await queue.Enter(deadline.Token);
        using var abandoned = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
        var cancelled = queue.Enter(abandoned.Token);
        var waiting = queue.Enter(deadline.Token);
        Check(!waiting.IsCompleted && !cancelled.IsCompleted, "Native query queue honors its limit");
        abandoned.Cancel();
        try { await cancelled; throw new InvalidOperationException("Queued request was not cancelled"); }
        catch (OperationCanceledException) when (abandoned.IsCancellationRequested) { }
        first.Dispose();
        using var third = await waiting.WaitAsync(deadline.Token);
        Check(NativeQueryControl.Retry(0, 429, 5_000) == 5_000 && NativeQueryControl.Retry(0, 429, 30_001) == -2 &&
            NativeQueryControl.Retry(2, 503) == -1 && NativeQueryControl.Retry(0, 403) == -1 &&
            NativeQueryControl.Retry(1, 408) is >= 1000 and <= 1249,
            "Native retry policy preserves server wait, final attempt and terminal statuses");

        string root = Directory.CreateTempSubdirectory("water-native-services-").FullName;
        string archive = Path.Combine(root, "release.zip");
        string staged = Directory.CreateDirectory(Path.Combine(root, "staging")).FullName;
        using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
        {
            Write(zip, "水質檢測器/Resources/Json/ships.json", "[]");
            Write(zip, "水質檢測器/README.txt", "updated");
            Write(zip, "水質檢測器/水質檢測器.exe", "new executable fixture");
        }
        NativeFileServices.ExtractUpdate(archive, staged, deadline.Token);
        string install = Directory.CreateDirectory(Path.Combine(root, "installed")).FullName;
        string backup = Path.Combine(root, "backup");
        File.WriteAllText(Path.Combine(install, "README.txt"), "old");
        File.WriteAllText(Path.Combine(install, "settings.txt"), "keep");
        ApplicationUpdate.InstallFiles(staged, install, backup);
        Check(File.ReadAllText(Path.Combine(install, "README.txt")) == "updated" &&
            File.ReadAllText(Path.Combine(backup, "README.txt")) == "old" &&
            File.ReadAllText(Path.Combine(install, "settings.txt")) == "keep", "Native installation replaces only release files and keeps a rollback copy");

        string rejected = Path.Combine(root, "unexpected.zip");
        using (var zip = ZipFile.Open(rejected, ZipArchiveMode.Create)) Write(zip, "other/README.txt", "wrong prefix");
        try { NativeFileServices.ExtractUpdate(rejected, staged, deadline.Token); throw new InvalidOperationException("Unexpected archive root was accepted"); }
        catch (InvalidDataException) { }

        string replayFolder = Directory.CreateDirectory(Path.Combine(root, "replays", "回放")).FullName;
        string replay = Path.Combine(replayFolder, "樣本.WOWSREPLAY");
        byte[] payload = """{"dateTime":"20.12.2026 15:33:15","playerName":"Captain","mapName":"map","vehicles":[{"name":"Captain","relation":0,"shipId":1}]}"""u8.ToArray();
        using (var writer = new BinaryWriter(File.Create(replay)))
        {
            writer.Write(0x11343212u);
            writer.Write(1u);
            writer.Write(payload.Length);
            writer.Write(payload);
        }
        Check(FileUtils.ReadReplayArenaInfo(replay)["playerName"]?.ToString() == "Captain" &&
            ReplayCatalog.Scan(root).Single().Path == replay, "Native inventory and plain header work through the ordinary replay entry points");
        using (new FileStream(replay, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
            Check(FileUtils.ReadReplayArenaInfo(replay)["mapName"]?.ToString() == "map", "Native replay header shares a file still held by the game");
        Console.WriteLine("Query admission and cancellation, update extraction and installation, and Unicode replay file I/O passed.");

        static void Write(ZipArchive zip, string name, string text)
        {
            using var writer = new StreamWriter(zip.CreateEntry(name).Open());
            writer.Write(text);
        }
    }
}
