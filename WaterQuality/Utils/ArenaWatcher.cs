using System;
using System.IO;
using System.Linq;
using System.Threading;

namespace WaterQuality.Utils
{
    internal sealed class ArenaWatcher : IDisposable
    {
        private FileSystemWatcher? watcher;
        private string? root;
        private int changed = 1;
        public event Action? Changed;
        private DateTimeOffset nextScan;
        private (string Path, DateTime Updated, long Size)? last;
        private (string Path, DateTime Updated, long Size)? unreadable;
        
        public void SetGamePath(string gamePath)
        {
            string? folder = string.IsNullOrWhiteSpace(gamePath) ? null : Path.Combine(gamePath, "replays");
            if (string.Equals(folder, root, StringComparison.OrdinalIgnoreCase)) return;
            Dispose();
            root = folder;
            last = null;
            unreadable = null;
            Interlocked.Exchange(ref changed, 1);
        }

        public bool ScanDue()
        {
            var now = DateTimeOffset.UtcNow;
            if (Interlocked.Exchange(ref changed, 0) == 0 && now < nextScan) return false;
            nextScan = now.AddSeconds(45);
            if (watcher == null && Directory.Exists(root))
            {
                try
                {
                    watcher = new FileSystemWatcher(root!, "tempArenaInfo.json") { IncludeSubdirectories = true };
                    watcher.Created += OnChanged;
                    watcher.Changed += OnChanged;
                    watcher.Renamed += OnChanged;
                    watcher.Error += (_, _) => Interlocked.Exchange(ref changed, 1);
                    watcher.EnableRaisingEvents = true;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
                {
                    Dispose();
                }
            }
            return true;
        }

        public string? FindLatest(bool onlyNew)
        {
            if (!Directory.Exists(root)) return null;
            var file = Directory.EnumerateFiles(root!, "tempArenaInfo.json", new EnumerationOptions {
                RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint
            }).Select(path => new FileInfo(path)).Where(info => info.Exists).MaxBy(info => info.LastWriteTimeUtc);
            if (file == null) return null;
            var stamp = (file.FullName, file.LastWriteTimeUtc, file.Length);
            if (onlyNew && last == stamp) return null;
            try { FileUtils.ReadTempArenaInfoFile(file.FullName); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.IO.FileFormatException)
            {
                // The game may still be writing the roster when the watcher first sees it.
                if (onlyNew && unreadable != stamp) nextScan = DateTimeOffset.UtcNow.AddSeconds(2);
                unreadable = stamp;
                return onlyNew ? null : file.FullName;
            }
            last = stamp;
            unreadable = null;
            return file.FullName;
        }

        private void OnChanged(object sender, FileSystemEventArgs e)
        {
            if (Interlocked.Exchange(ref changed, 1) == 0) Changed?.Invoke();
        }

        public void Dispose()
        {
            watcher?.Dispose();
            watcher = null;
        }
    }
}
