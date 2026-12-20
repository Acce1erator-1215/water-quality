using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace WaterQuality.Utils
{
    internal static partial class ApplicationUpdate
    {
        public const string Repository = "Acce1erator-1215/water-quality";
        public const string ApplyArgument = "--apply-update";
        public const string InstalledArgument = "--update-installed";
        public const string FailedArgument = "--update-failed";
        private const string ExecutableName = "水質檢測器.exe";
        private const long MaxAsset = 200_000_000;
        private static readonly string Updates = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "水質檢測器", "updates");
        private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(30) };

        internal sealed record Release(Version Version, Uri Asset, string Digest, long Bytes);
        private sealed record Handoff(string Install, int ParentId, long ParentStart, string Version);

        public static Version Current => ReadVersion(typeof(ApplicationUpdate).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion)
            ?? new Version(0, 0, 0);

        private static Version? ReadVersion(string? text) =>
            Version.TryParse(text?.TrimStart('v').Split('+')[0], out var version) && version.Build >= 0
                ? new Version(version.Major, version.Minor, version.Build) : null;

        internal static Release? Select(JObject release, Version current, bool lite)
        {
            string? tag = (string?)release["tag_name"];
            var version = ReadVersion(tag);
            if (version == null || version <= current || (bool?)release["draft"] == true || (bool?)release["prerelease"] == true)
                return null;
            string name = lite ? "water-quality-windows-x64-lite.zip" : "water-quality-windows-x64.zip";
            foreach (var asset in (release["assets"] as JArray ?? new JArray()).OfType<JObject>())
            {
                if ((string?)asset["name"] != name || (string?)asset["digest"] is not string digest ||
                    !digest.StartsWith("sha256:", StringComparison.Ordinal) || digest.Length != 71 || !digest[7..].All(Uri.IsHexDigit) ||
                    (long?)asset["size"] is not long bytes || bytes is <= 0 or > MaxAsset ||
                    !Uri.TryCreate((string?)asset["browser_download_url"], UriKind.Absolute, out var url) || !Https(url) ||
                    url.Host != "github.com" || url.AbsolutePath != $"/{Repository}/releases/download/{tag}/{name}")
                    continue;
                return new Release(version, url, digest[7..], bytes);
            }
            throw new InvalidDataException("The release has no Windows package with a verified checksum.");
        }

        public static Task Prepare(Release release, IProgress<UpdateProgress> progress, CancellationToken token) =>
            Prepare(release, progress, token, AppContext.BaseDirectory, Updates, Start);

        internal static async Task Prepare(Release release, IProgress<UpdateProgress> progress, CancellationToken token,
            string install, string updates, Action<string, string> launch, HttpClient? transport = null)
        {
            using (new FileStream(Path.Combine(install, $"{Guid.NewGuid():N}.update"), FileMode.CreateNew,
                FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose)) { }

            string stage = Path.Combine(updates, Guid.NewGuid().ToString("N"));
            string payload = Path.Combine(stage, "payload");
            Directory.CreateDirectory(payload);
            string zip = Path.Combine(stage, "release.zip");
            try
            {
                await Download(release, zip, progress, token, transport).ConfigureAwait(false);
                progress.Report(new UpdateProgress(UpdatePhase.Extract));
                await Task.Run(() => Extract(zip, payload, release.Version, token), token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();

                using var parent = Process.GetCurrentProcess();
                var job = new Handoff(install, parent.Id, parent.StartTime.ToUniversalTime().Ticks, release.Version.ToString());
                await File.WriteAllTextAsync(Path.Combine(stage, "install.json"), JsonSerializer.Serialize(job), token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                launch(Path.Combine(payload, ExecutableName), ApplyArgument);
            }
            catch
            {
                try { Directory.Delete(stage, recursive: true); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                { LogUtils.WriteError("Remove incomplete update", ex); }
                throw;
            }
            finally { DeleteTempFile(zip); }
        }

        private static bool Https(Uri uri) => uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && uri.UserInfo.Length == 0;
        private static HttpRequestMessage Request(Uri uri)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.UserAgent.ParseAdd("WaterQuality/2.2");
            return request;
        }

        private static void Extract(string zipPath, string payload, Version version, CancellationToken token)
        {
            using var zip = ZipFile.OpenRead(zipPath);
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long total = 0;
            foreach (var entry in zip.Entries)
            {
                token.ThrowIfCancellationRequested();
                const string prefix = "水質檢測器/";
                if (!entry.FullName.StartsWith(prefix, StringComparison.Ordinal)) throw new InvalidDataException("Unexpected archive directory.");
                string path = entry.FullName[prefix.Length..];
                if (entry.Name.Length == 0) continue;
                if (!IsReleasePath(path) || !paths.Add(path) || (total += entry.Length) > 400_000_000 || paths.Count > 600)
                    throw new InvalidDataException("Unexpected archive contents.");
                string file = Path.Combine(payload, path);
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                entry.ExtractToFile(file);
            }
            if (!File.Exists(Path.Combine(payload, "Resources", "Json", "ships.json")) || BinaryVersion(Path.Combine(payload, ExecutableName)) != version)
                throw new InvalidDataException("The package does not match its release version.");
        }

        private static bool IsReleasePath(string path) =>
            path.Split('/').All(p => p is not ("" or "." or "..") && p.TrimEnd('.', ' ') == p && p.IndexOfAny(Path.GetInvalidFileNameChars()) < 0) &&
            (path is ExecutableName or "edition-lite" or "README.txt" or "LICENSE.txt" or "log4net.config" or "水質檢測器.dll.config" ||
             !path.Contains('/') && path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ||
             path.StartsWith("Resources/Json/", StringComparison.Ordinal) && path.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ||
             path.StartsWith("ThirdParty/", StringComparison.Ordinal));

        private static Version? BinaryVersion(string path) => File.Exists(path) ? ReadVersion(FileVersionInfo.GetVersionInfo(path).ProductVersion) : null;

        public static int Apply() => Apply(AppContext.BaseDirectory, Updates, Start);

        internal static int Apply(string payload, string updates, Action<string, string> restart)
        {
            payload = Path.TrimEndingDirectorySeparator(payload);
            string? stage = Path.GetDirectoryName(payload);
            if (stage == null || Path.GetFileName(payload) != "payload" || !Guid.TryParseExact(Path.GetFileName(stage), "N", out _) ||
                !string.Equals(Path.GetDirectoryName(stage), updates, StringComparison.OrdinalIgnoreCase)) return 1;
            string? target = null;
            bool installed = false;
            try
            {
                var job = JsonSerializer.Deserialize<Handoff>(File.ReadAllText(Path.Combine(stage, "install.json"))) ?? throw new InvalidDataException();
                if (!Path.IsPathFullyQualified(job.Install) || ReadVersion(job.Version) != Current) throw new InvalidDataException();
                string expected = Path.Combine(job.Install, ExecutableName);
                using (var updating = GameStartup.PauseForUpdate(expected))
                {
                    if (!WaitForInstaller(updating)) return 1;
                    try
                    {
                        if (BinaryVersion(expected) is not Version previous) throw new InvalidDataException();
                        if (previous >= Current) return 0;
                        WaitForParent(job);
                        // Never open a second window on failure while the original parent is still alive.
                        target = expected;
                        InstallFiles(payload, job.Install, Path.Combine(stage, "backup"));
                        installed = true;
                    }
                    finally { updating.ReleaseMutex(); }
                }
                restart(expected, InstalledArgument);
                return 0;
            }
            catch (Exception ex) when (Recoverable(ex))
            {
                LogUtils.WriteError("Install program update", ex);
                if (target != null && !installed)
                {
                    try { restart(target, FailedArgument); }
                    catch (Exception restartError) when (Recoverable(restartError)) { LogUtils.WriteError("Restart after update", restartError); }
                }
                return 1;
            }
        }

        private static bool WaitForInstaller(Mutex updating)
        {
            try { return updating.WaitOne(TimeSpan.FromSeconds(45)); }
            catch (AbandonedMutexException) { return true; }
        }

        private static void WaitForParent(Handoff job)
        {
            try
            {
                using var process = Process.GetProcessById(job.ParentId);
                if (process.StartTime.ToUniversalTime().Ticks == job.ParentStart && !process.WaitForExit(30_000))
                    throw new IOException("Application must exit before updating.");
            }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
        }

        internal static void InstallFiles(string payload, string installation, string backup)
        {
            installation = Path.TrimEndingDirectorySeparator(installation);
            var changes = new List<(string File, string? Backup)>();
            try
            {
                foreach (string file in Directory.GetFiles(payload, "*", SearchOption.AllDirectories).OrderBy(p => Path.GetFileName(p) == ExecutableName))
                {
                    string relative = Path.GetRelativePath(payload, file);
                    if (!IsReleasePath(relative.Replace('\\', '/'))) throw new InvalidDataException("Unexpected update file.");
                    string target = Path.Combine(installation, relative);
                    string parent = Path.GetDirectoryName(target)!;
                    for (var folder = new DirectoryInfo(parent); folder != null && !string.Equals(folder.FullName, installation, StringComparison.OrdinalIgnoreCase); folder = folder.Parent)
                        if (folder.Exists && folder.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new IOException("Linked update directory.");
                    if (File.Exists(target) && File.GetAttributes(target).HasFlag(FileAttributes.ReparsePoint)) throw new IOException("Linked update file.");
                    Directory.CreateDirectory(parent);
                    string? saved = null;
                    if (File.Exists(target))
                    {
                        bool matches = false;
                        RetryFileOperation(() => matches = SameContents(file, target));
                        if (matches) continue;
                        saved = Path.Combine(backup, relative);
                        Directory.CreateDirectory(Path.GetDirectoryName(saved)!);
                        RetryFileOperation(() => File.Copy(target, saved, overwrite: true));
                    }

                    string temporary = target + "." + Guid.NewGuid().ToString("N") + ".update";
                    try
                    {
                        RetryFileOperation(() => File.Copy(file, temporary, overwrite: true));
                        RetryFileOperation(() => File.Move(temporary, target, overwrite: true));
                        changes.Add((target, saved));
                    }
                    finally { DeleteTempFile(temporary); }
                }
            }
            catch
            {
                foreach (var change in changes.AsEnumerable().Reverse())
                {
                    try
                    {
                        if (change.Backup == null) RetryFileOperation(() => File.Delete(change.File));
                        else RetryFileOperation(() => File.Move(change.Backup, change.File, overwrite: true));
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    { LogUtils.WriteError("Restore update backup", ex); }
                }
                throw;
            }
        }

        private static bool SameContents(string source, string target)
        {
            using var first = File.OpenRead(source);
            using var second = File.OpenRead(target);
            return first.Length == second.Length && SHA256.HashData(first).AsSpan().SequenceEqual(SHA256.HashData(second));
        }

        private static void RetryFileOperation(Action operation)
        {
            for (int attempt = 0; ; attempt++)
            {
                try { operation(); return; }
                catch (Exception ex) when (attempt < 15 &&
                    (ex is UnauthorizedAccessException || ex is IOException && (ex.HResult & 0xffff) is 5 or 32 or 33))
                { Thread.Sleep(500); }
            }
        }

        private static void DeleteTempFile(string path)
        {
            try { File.Delete(path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { LogUtils.WriteError("Remove temporary update file", ex); }
        }

        internal static void Start(string executable, string argument)
        {
            var launch = new ProcessStartInfo(executable) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(executable)! };
            launch.ArgumentList.Add(argument);
            using var process = Process.Start(launch) ?? throw new InvalidOperationException("Could not restart the application.");
        }

        public static void PruneOldStages()
        {
            try
            {
                var root = new DirectoryInfo(Updates);
                if (!root.Exists || root.Attributes.HasFlag(FileAttributes.ReparsePoint)) return;
                foreach (var stage in root.EnumerateDirectories())
                {
                    if (!Guid.TryParseExact(stage.Name, "N", out _) || stage.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
                        stage.CreationTimeUtc >= DateTime.UtcNow.AddDays(-2))
                        continue;
                    try { stage.Delete(recursive: true); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    { LogUtils.WriteError("Remove old update staging", ex); }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { LogUtils.WriteError("Find old update staging", ex); }
        }

        public static bool Recoverable(Exception ex) => ex is IOException or InvalidDataException or UnauthorizedAccessException or HttpRequestException or
            OperationCanceledException or JsonException or Newtonsoft.Json.JsonException or ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception;
    }
}
