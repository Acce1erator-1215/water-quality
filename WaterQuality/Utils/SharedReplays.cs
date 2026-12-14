using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;

namespace WaterQuality.Utils
{
    internal static class SharedReplays
    {
        private static readonly string Folder = Path.Combine(Path.GetDirectoryName(HistoryStore.LocalDb)!, "shared-replays");

        internal static string[] Paths(string? folder = null)
        {
            folder ??= Folder;
            return Directory.Exists(folder) ? Directory.GetFiles(folder, "*.wowsreplay") : [];
        }

        internal static int Import(IEnumerable<string> paths, CancellationToken token, string? folder = null)
        {
            folder ??= Folder;
            Directory.CreateDirectory(folder);
            int accepted = 0;
            foreach (var path in paths.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                token.ThrowIfCancellationRequested();
                var info = new FileInfo(path);
                if (!info.Exists || info.Length is < 12 or > 52_000_000 ||
                    !Path.GetExtension(path).Equals(".wowsreplay", StringComparison.OrdinalIgnoreCase) ||
                    ReplayCatalog.FromKnownFiles([path]) is not [var replay] ||
                    !HistoryResults.IsRandom(replay.MatchGroup)) continue;
                using var input = File.OpenRead(path);
                string destination = Path.Combine(folder, $"{Convert.ToHexString(SHA256.HashData(input))}.wowsreplay");
                if (!File.Exists(destination))
                {
                    string pending = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".tmp");
                    try
                    {
                        input.Position = 0;
                        using (var output = File.Create(pending)) input.CopyTo(output);
                        File.Move(pending, destination, overwrite: true);
                    }
                    finally { if (File.Exists(pending)) File.Delete(pending); }
                }
                accepted++;
            }
            return accepted;
        }
    }
}
