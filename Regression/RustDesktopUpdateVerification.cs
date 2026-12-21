using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using WaterQuality.Utils;

internal static partial class Program
{
    private sealed record RustUpdateReceipt(int Pid, string Mode);
    private const string RustWindowClass = "WaterQualityRustDesktop";

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint FindWindowEx(nint parent, nint after, string? className, string? title);
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out int pid);
    [DllImport("user32.dll")]
    private static extern nint GetDlgItem(nint window, int id);
    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")]
    private static extern bool PostMessageW(nint window, uint message, nint wparam, nint lparam);

    private static nint RustWindow(int pid)
    {
        nint window = 0;
        while ((window = FindWindowEx(0, window, RustWindowClass, null)) != 0)
        {
            GetWindowThreadProcessId(window, out int owner);
            if (owner == pid) return window;
        }
        return 0;
    }

    private static int RunRustUpdateParent(string install, string updates, string package, string route)
    {
        var release = new ApplicationUpdate.Release(ApplicationUpdate.Current, new Uri("https://github.com/isolated-fixture.zip"),
            FileHash(package), new FileInfo(package).Length);
        using var transport = new HttpClient(new UpdateHttpHandler((request, _) =>
        {
            var reply = new HttpResponseMessage(request.Method == HttpMethod.Head ? HttpStatusCode.MethodNotAllowed : HttpStatusCode.OK);
            if (request.Method != HttpMethod.Head) reply.Content = new StreamContent(File.OpenRead(package));
            return Task.FromResult(reply);
        }));
        return RustDesktop.VerifyUpdateWindow(_ => Task.FromResult<ApplicationUpdate.Release?>(release),
            async (version, progress, token) =>
            {
                try
                {
                    await ApplicationUpdate.Prepare(version, progress, token, install, updates,
                        (binary, _) =>
                        {
                            using var installer = StartProbe(ProbeExecutable(), "--rust-ui-update-apply",
                                Path.GetDirectoryName(binary)!, updates, route);
                        }, transport);
                }
                catch (Exception error)
                {
                    File.WriteAllText(Path.Combine(install, "fixture-stage-error.txt"), error.ToString());
                    throw;
                }
            });
    }

    private static async Task VerifyRustUiUpdate(string oldZip, string payloadDirectory, bool explicitRoute)
    {
        string root = Directory.CreateTempSubdirectory("water-rust-ui-update-").FullName;
        string updates = Path.Combine(root, "updates");
        string package = Path.Combine(root, "payload.zip");
        using (var archive = ZipFile.Open(package, ZipArchiveMode.Create))
        {
            foreach (string file in Directory.EnumerateFiles(payloadDirectory, "*", SearchOption.AllDirectories)
                .Where(file => !Path.GetExtension(file).Equals(".pdb", StringComparison.OrdinalIgnoreCase)))
                archive.CreateEntryFromFile(file, "水質檢測器/" + Path.GetRelativePath(payloadDirectory, file).Replace(Path.DirectorySeparatorChar, '/'),
                    CompressionLevel.Fastest);
        }
        ZipFile.ExtractToDirectory(oldZip, Path.Combine(root, "install"));
        string install = Path.Combine(root, "install", "水質檢測器");
        string binary = Path.Combine(install, AppName);
        var previous = FileVersionInfo.GetVersionInfo(binary).ProductVersion;
        var marker = Path.Combine(install, "keep.settings.txt");
        File.WriteAllText(marker, "existing local settings");
        using var parent = StartProbe(ProbeExecutable(), "--rust-ui-update-parent",
            install, updates, package, explicitRoute ? "explicit" : "default");
        nint parentWindow = 0;
        try
        {
            nint installButton = 0;
            await Until(() =>
            {
                parentWindow = RustWindow(parent.Id);
                if (parentWindow == 0) return false;
                installButton = GetDlgItem(parentWindow, 131);
                return installButton != 0 && IsWindowVisible(installButton);
            }, "Rust did not offer the update in its main window");
            Check(PostMessageW(installButton, 0x00f5, 0, 0), "Click the native Install now button with BM_CLICK");
            string errorFile = Path.Combine(install, "fixture-stage-error.txt");
            await Until(() => parent.HasExited || (File.Exists(errorFile) && new FileInfo(errorFile).Length > 0),
                "The native update button did not finish staging", TimeSpan.FromSeconds(35));
            if (File.Exists(errorFile)) throw new InvalidOperationException(File.ReadAllText(errorFile));
            Check(parent.ExitCode == 0, "The previous Rust host closed after staging the update");

            var receiptFile = Path.Combine(updates, "rust-restart.json");
            await Until(() => File.Exists(receiptFile) && new FileInfo(receiptFile).Length > 0,
                "The installer did not restart the app", TimeSpan.FromSeconds(35));
            var receipt = JsonSerializer.Deserialize<RustUpdateReceipt>(File.ReadAllText(receiptFile))!;
            using var child = Process.GetProcessById(receipt.Pid);
            nint restarted = 0;
            try
            {
                await Until(() => (restarted = RustWindow(child.Id)) != 0,
                    "The installed executable did not reopen the Rust desktop");
                Check(receipt.Mode == ApplicationUpdate.InstalledArgument &&
                    FileVersionInfo.GetVersionInfo(binary).ProductVersion?.Split('+')[0] == ApplicationUpdate.Current.ToString() &&
                    File.ReadAllText(marker) == "existing local settings", "Update version, restart reason and existing settings");
                Console.WriteLine($"Rust Install now: {previous} → {ApplicationUpdate.Current}, original local file kept, actual native window reopened ({(explicitRoute ? "explicit" : "default")}).");
            }
            finally
            {
                if (restarted != 0) PostMessageW(restarted, 0x0010, 0, 0);
            }
        }
        finally
        {
            if (!parent.HasExited && parentWindow != 0) PostMessageW(parentWindow, 0x0010, 0, 0);
        }
    }
}
