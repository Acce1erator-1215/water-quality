using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json.Serialization;
using System.Threading;

namespace WaterQuality.Utils;

internal static partial class NativeStatistics
{
    private static bool replayMetadataUnavailable;
    private static bool replaySpeakersUnavailable;
    private static bool replayDivisionUnavailable;

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(SearchPath)]
    private static extern int water_replay_directory_v1(byte[] input, nuint length, [Out] byte[] output, nuint capacity);

    internal sealed record ObservedReplay(string Path, long Size, long Ticks);

    internal static ObservedReplay[]? ObserveReplayDirectory(string directory) =>
        ReadRecentReply<ObservedReplay[]>(water_replay_directory_v1, new { Directory = directory });

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(SearchPath)]
    private static extern int water_replay_metadata_v1(byte[] input, nuint length, [Out] byte[] output, nuint capacity);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(SearchPath)]
    private static extern int water_replay_speakers_v1(byte[] input, nuint length, [Out] byte[] output, nuint capacity);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(SearchPath)]
    private static extern int water_replay_division_v1(byte[] input, nuint length, [Out] byte[] output, nuint capacity);

    internal sealed record ReplayHeader([property: JsonRequired] string? DateTime, [property: JsonRequired] string? PlayerName,
        [property: JsonRequired] string Map, [property: JsonRequired] string Ship, [property: JsonRequired] string? MatchGroup,
        [property: JsonRequired] string? GameType, [property: JsonRequired] string? Scenario, [property: JsonRequired] bool HasTwoTeams,
        string? CatalogStamp = null, string? CatalogGroup = null);
    internal sealed record ChatVehicle(int? Id, string? Name, string? Ship, int? Relation);
    internal sealed record ChatSpeaker([property: JsonRequired] int Id, [property: JsonRequired] string Name,
        [property: JsonRequired] string Ship, [property: JsonRequired] int Side);
    internal sealed record DivisionPlayer(string Key, int Width, string? Account, string? Name, int? NameKey, string? Ship,
        int? Team, long? Initial, long? Group);
    internal sealed record DivisionRequest(string Account, int NameKey, string Ship, DivisionPlayer[] Players);

    internal static ReplayHeader? ReplayMetadata(byte[] bytes)
    {
        if (Volatile.Read(ref replayMetadataUnavailable)) return null;
        var header = Invoke<ReplayHeader>(water_replay_metadata_v1, bytes, 16 * 1024, ref replayMetadataUnavailable);
        return header is { Map: not null, Ship: not null } ? header : null;
    }

    internal static ChatSpeaker[]? ReplaySpeakers(ChatVehicle[] rows)
    {
        if (Volatile.Read(ref replaySpeakersUnavailable) || rows.Length > 128) return null;
        var reply = Invoke<ChatSpeaker[]>(water_replay_speakers_v1, rows, 256 * 1024, ref replaySpeakersUnavailable);
        return reply != null && reply.Length <= rows.Length &&
            reply.All(row => row is { Name.Length: > 0, Ship: not null, Side: >= 0 and <= 3 }) &&
            reply.Select(row => row.Id).Distinct().Count() == reply.Length ? reply : null;
    }

    internal static string[]? ReplayDivision(DivisionRequest request)
    {
        if (Volatile.Read(ref replayDivisionUnavailable) || request.Players.Length > 128) return null;
        var reply = Invoke<string[]>(water_replay_division_v1, request, 4096, ref replayDivisionUnavailable);
        return reply is { Length: 0 or 2 or 3 } && reply.All(name => name != null) ? reply : null;
    }
}
