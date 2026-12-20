using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Newtonsoft.Json.Linq;

namespace WaterQuality.Utils;

internal static partial class NativeStatistics
{
    private static readonly UTF8Encoding StrictManifestUtf8 = new(false, true);
    private static bool updateManifestUnavailable;
    private static bool updateRangesUnavailable;
    private static bool updatePrefixUnavailable;

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(SearchPath)]
    private static extern int water_update_ranges_v1(byte[] input, nuint length, [Out] byte[] output, nuint capacity);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(SearchPath)]
    private static extern int water_update_prefix_v1(byte[] input, nuint length, [Out] byte[] output, nuint capacity);

    private sealed record UpdateTransfer(long Offset, long Bytes, int Segments);
    private sealed record UpdatePartial(long Offset, long SegmentSize, long[] Written);
    internal sealed record UpdateRange(long Start, long End);

    internal static UpdateRange[]? UpdateRanges(long offset, long bytes, int segments)
    {
        if (Volatile.Read(ref updateRangesUnavailable) || offset < 0 || bytes <= offset || segments is < 1 or > 16)
            return null;
        long size = (bytes - offset) / segments;
        if (size == 0) return null;
        var reply = Invoke<UpdateRange[]>(water_update_ranges_v1,
            new UpdateTransfer(offset, bytes, segments), 1024, ref updateRangesUnavailable);
        if (reply?.Length != segments) return null;
        long next = offset;
        for (int i = 0; i < reply.Length; i++)
        {
            var range = reply[i];
            long end = i == segments - 1 ? bytes - 1 : next + size - 1;
            if (range == null || range.Start != next || range.End != end) return null;
            next = end + 1;
        }
        return reply;
    }

    internal static long? UpdatePrefix(long offset, long bytes, long segmentSize, long[] written)
    {
        if (Volatile.Read(ref updatePrefixUnavailable) || written.Length > 16) return null;
        var result = Invoke<System.Text.Json.Nodes.JsonValue>(water_update_prefix_v1,
            new UpdatePartial(offset, segmentSize, written), 128, ref updatePrefixUnavailable);
        return result != null && result.TryGetValue<long>(out long prefix) && prefix >= offset && prefix <= bytes
            ? prefix : null;
    }

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(SearchPath)]
    private static extern int water_update_manifest_v1(byte[] input, nuint length,
        [Out] byte[] output, nuint capacity);

    // Match GitHub's field spelling so the existing release selector can
    // continue to validate the tag, URL, digest and package size.
    private sealed record Manifest(string? tag_name, bool? draft, bool? prerelease, Asset[]? assets);
    private sealed record Asset(string? name, string? digest, long? size, string? browser_download_url);

    internal static JObject? UpdateManifest(string raw)
    {
        if (Volatile.Read(ref updateManifestUnavailable) || raw.Length > 1_000_000) return null;
        Manifest? result;
        try
        {
            var bytes = StrictManifestUtf8.GetBytes(raw);
            if (bytes.Length > 1_000_000) return null;
            result = Invoke<Manifest>(water_update_manifest_v1, bytes, 128 * 1024, ref updateManifestUnavailable);
        }
        catch (EncoderFallbackException) { return null; }
        if (result == null) return null;
        var manifest = new JObject
        {
            ["tag_name"] = result.tag_name,
            ["draft"] = result.draft,
            ["prerelease"] = result.prerelease
        };
        if (result.assets != null)
        {
            var assets = new JArray();
            foreach (var asset in result.assets)
            {
                if (asset == null) return null;
                assets.Add(new JObject
                {
                    ["name"] = asset.name,
                    ["digest"] = asset.digest,
                    ["size"] = asset.size,
                    ["browser_download_url"] = asset.browser_download_url
                });
            }
            manifest["assets"] = assets;
        }
        return manifest;
    }
}
