using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace ApeRadar.Utils
{
    internal static class ApplicationUpdate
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

        public static async Task<Release?> Latest(CancellationToken token)
        {
            using var request = Request(new Uri($"https://api.github.com/repos/{Repository}/releases/latest"));
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
            if (response.StatusCode == HttpStatusCode.NotFound) throw new IOException("No public release is available.");
            response.EnsureSuccessStatusCode();
            await response.Content.LoadIntoBufferAsync(1_000_000, token);
            return Select(JObject.Parse(await response.Content.ReadAsStringAsync(token)), Current,
                File.Exists(Path.Combine(AppContext.BaseDirectory, "edition-lite")));
        }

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

        public static async Task Prepare(Release release, CancellationToken token)
        {
            string stage = Path.Combine(Updates, Guid.NewGuid().ToString("N"));
            string payload = Path.Combine(stage, "payload");
            Directory.CreateDirectory(payload);
            string zip = Path.Combine(stage, "release.zip");
            try
            {
                await Download(release, zip, token);
                await Task.Run(() => Extract(zip, payload, release.Version), token);
            }
            finally { File.Delete(zip); }
            using var parent = Process.GetCurrentProcess();
            var job = new Handoff(AppContext.BaseDirectory, parent.Id, parent.StartTime.ToUniversalTime().Ticks, release.Version.ToString());
            await File.WriteAllTextAsync(Path.Combine(stage, "install.json"), JsonSerializer.Serialize(job), token);
            Start(Path.Combine(payload, ExecutableName), ApplyArgument);
        }

        private static async Task Download(Release release, string file, CancellationToken token)
        {
            var uri = release.Asset;
            for (int redirects = 0; redirects < 4; redirects++)
            {
                using var request = Request(uri);
                using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
                if ((int)response.StatusCode is >= 300 and < 400 && response.Headers.Location is Uri location)
                {
                    uri = new Uri(uri, location);
                    if (!Https(uri) || uri.Host is not ("github.com" or "release-assets.githubusercontent.com" or "objects.githubusercontent.com"))
                        throw new InvalidDataException("Unexpected asset host.");
                    continue;
                }
                response.EnsureSuccessStatusCode();
                await using var input = await response.Content.ReadAsStreamAsync(token);
                await using var output = File.Create(file, 65536, FileOptions.Asynchronous);
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                byte[] buffer = new byte[65536];
                long received = 0;
                int read;
                while ((read = await input.ReadAsync(buffer.AsMemory(), token)) != 0)
                {
                    received += read;
                    if (received > release.Bytes) throw new InvalidDataException("Unexpected asset size.");
                    hash.AppendData(buffer, 0, read);
                    await output.WriteAsync(buffer.AsMemory(0, read), token);
                }
                if (received != release.Bytes || !string.Equals(Convert.ToHexString(hash.GetHashAndReset()), release.Digest, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("The download did not match the release checksum.");
                return;
            }
            throw new InvalidDataException("Too many asset redirects.");
        }

        private static bool Https(Uri uri) => uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && uri.UserInfo.Length == 0;
        private static HttpRequestMessage Request(Uri uri)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.UserAgent.ParseAdd("WaterQuality/2.2");
            return request;
        }

        private static void Extract(string zipPath, string payload, Version version)
        {
            using var zip = ZipFile.OpenRead(zipPath);
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long total = 0;
            foreach (var entry in zip.Entries)
            {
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

        public static int Apply()
        {
            string payload = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
            string? stage = Path.GetDirectoryName(payload);
            if (stage == null || Path.GetFileName(payload) != "payload" || !Guid.TryParseExact(Path.GetFileName(stage), "N", out _) ||
                !string.Equals(Path.GetDirectoryName(stage), Updates, StringComparison.OrdinalIgnoreCase)) return 1;
            string? target = null;
            bool installed = false;
            try
            {
                var job = JsonSerializer.Deserialize<Handoff>(File.ReadAllText(Path.Combine(stage, "install.json"))) ?? throw new InvalidDataException();
                if (!Path.IsPathFullyQualified(job.Install) || ReadVersion(job.Version) != Current) throw new InvalidDataException();
                string expected = Path.Combine(job.Install, ExecutableName);
                if (BinaryVersion(expected) is not Version previous || previous >= Current) throw new InvalidDataException();
                target = expected;
                using (GameStartup.PauseForUpdate(target))
                {
                    WaitForParent(job, target);
                    InstallFiles(payload, job.Install, Path.Combine(stage, "backup"));
                }
                installed = true;
                Start(target, InstalledArgument);
                return 0;
            }
            catch (Exception ex) when (Recoverable(ex))
            {
                LogUtils.WriteError("Install program update", ex);
                if (target != null && !installed)
                {
                    try { Start(target, FailedArgument); }
                    catch (Exception restart) when (Recoverable(restart)) { LogUtils.WriteError("Restart after update", restart); }
                }
                return 1;
            }
        }

        private static void WaitForParent(Handoff job, string target)
        {
            try
            {
                using var process = Process.GetProcessById(job.ParentId);
                if (process.StartTime.ToUniversalTime().Ticks == job.ParentStart &&
                    string.Equals(process.MainModule?.FileName, target, StringComparison.OrdinalIgnoreCase) && !process.WaitForExit(18_000))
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
                        saved = Path.Combine(backup, relative);
                        Directory.CreateDirectory(Path.GetDirectoryName(saved)!);
                        File.Copy(target, saved);
                    }

                    string temporary = target + "." + Guid.NewGuid().ToString("N") + ".update";
                    try
                    {
                        File.Copy(file, temporary);
                        for (int attempt = 0; ; attempt++)
                        {
                            try { File.Move(temporary, target, overwrite: true); break; }
                            catch (IOException) when (attempt < 7) { Thread.Sleep(500); }
                        }
                        changes.Add((target, saved));
                    }
                    finally { File.Delete(temporary); }
                }
            }
            catch
            {
                foreach (var change in changes.AsEnumerable().Reverse())
                    if (change.Backup == null) File.Delete(change.File);
                    else File.Move(change.Backup, change.File, overwrite: true);
                throw;
            }
        }

        private static void Start(string executable, string argument)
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

        public static bool Recoverable(Exception ex) => ex is IOException or UnauthorizedAccessException or HttpRequestException or
            OperationCanceledException or JsonException or Newtonsoft.Json.JsonException or ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception;
    }
}
