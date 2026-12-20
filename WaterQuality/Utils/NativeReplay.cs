using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using Newtonsoft.Json.Linq;
using static WaterQuality.Utils.ReplayPostBattle;

namespace WaterQuality.Utils;

// The DLL owns no pointers after returning. Only validated, immutable-by-convention
// projections of completed files enter this small cache, never errors or cancellations.
internal sealed record NativeReplay(long Arena, string Owner, int? Winner, PlayerScore[] Players,
    long?[] Divisions, JsonElement Economy, long? NetCredits = null)
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Cancel();

    [DllImport("water_replay.dll", CallingConvention = CallingConvention.Cdecl,
        CharSet = CharSet.Unicode, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.ApplicationDirectory | DllImportSearchPath.System32)]
    private static extern int water_replay_v1(string path, nuint length, [Out] byte[] buffer,
        nuint capacity, Cancel cancelled, out ulong allocated);

    private static volatile bool unavailable;
    private static readonly Dictionary<string, (string Revision, NativeReplay Value)> Cache =
        new(StringComparer.OrdinalIgnoreCase);

    private static readonly Queue<string> Order = new();

    internal static bool ReadCached(string path, CancellationToken token, out NativeReplay? value)
    {
        value = null;
        token.ThrowIfCancellationRequested();
        if (unavailable) return false;
        string revision = ReplayCatalog.Revision(new FileInfo(path));
        lock (Cache)
        {
            if (Cache.TryGetValue(path, out var hit) && hit.Revision == revision)
            {
                value = hit.Value;
                return true;
            }
        }
        if (!TryRead(path, token, out value, out _)) return false;
        if (revision != ReplayCatalog.Revision(new FileInfo(path)))
            throw new IOException("Replay changed during parsing.");
        if (value != null)
        {
            lock (Cache)
            {
                if (!Cache.ContainsKey(path))
                {
                    if (Cache.Count >= 8) Cache.Remove(Order.Dequeue());
                    Order.Enqueue(path);
                }
                Cache[path] = (revision, value);
            }
        }
        return true;
    }

    // False requests an independent scan by the original managed implementation.
    internal static bool TryRead(string path, CancellationToken token, out NativeReplay? value, out ulong allocated)
    {
        value = null;
        allocated = 0;
        token.ThrowIfCancellationRequested();
        if (unavailable || path.Contains('\0')) return false;
        var buffer = ArrayPool<byte>.Shared.Rent(256 * 1024);
        try
        {
            int n = water_replay_v1(path, (nuint)path.Length, buffer, (nuint)buffer.Length,
                () => token.IsCancellationRequested ? 1 : 0, out allocated);
            token.ThrowIfCancellationRequested();
            if (n == 0) return true;
            if (n < 0 || n > buffer.Length) return false;
            var report = JsonSerializer.Deserialize<NativeReplay>(buffer.AsSpan(0, n));
            if (report?.Players is not { Length: > 0 and <= 128 } rows ||
                report.Divisions?.Length != rows.Length || WoWsNumbers.AccountId(report.Owner) != report.Owner ||
                report.Index(report.Owner) < 0 || Array.Exists(rows, p => WoWsNumbers.UInt32Id(p.Ship) != p.Ship))
                return false;
            value = report;
            return true;
        }
        catch (Exception ex) when (ex is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
        {
            unavailable = true;
            return false;
        }
        catch (JsonException) { return false; }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }

    private int Index(string account) => Array.FindIndex(Players, p => p.Account == account && p.Team is 0 or 1);

    internal Scoreboard Board()
    {
        long? credits = NetCredits ?? (Economy.ValueKind == JsonValueKind.Array
            ? ReadNetCredits(new JObject { ["privateDataList"] = JArray.Parse(Economy.GetRawText()) }) : null);
        return new(Players[Index(Owner)].Team, Winner, Players, Owner, credits);
    }

    private int? Division(int index)
    {
        if (Divisions[index] is not long group) return null;
        if (group == 0) return 1;
        int members = 0;
        for (int i = 0; i < Players.Length; i++)
            if (Players[i].Team == Players[index].Team && Divisions[i] == group) members++;
        return members is 2 or 3 ? members : null;
    }

    internal ParticipantExperience? Participant(string account, string player, string ship)
    {
        int i = Index(account);
        if (i < 0 || Players[i] is not { Experience: int xp } row || row.Ship != ship ||
            !string.Equals(row.Name, player, StringComparison.OrdinalIgnoreCase)) return null;
        return new(Arena, ship, xp, Division(i), Damage: row.Damage, Frags: row.Frags, Planes: row.Planes,
            Won: Winner is -1 or 0 or 1 ? Winner == row.Team : null);
    }

    internal Result? Own(string player, string ship)
    {
        int i = Index(Owner);
        var row = Players[i];
        if (row.Ship != ship || !string.Equals(row.Name, player, StringComparison.OrdinalIgnoreCase)) return null;
        string outcome = Winner switch
        {
            0 or 1 => Winner == row.Team ? "win" : "loss",
            -1 => "draw", _ => "unknown"
        };
        return new(outcome, row.Damage, row.Frags, row.Experience is > 0 ? row.Experience : null, row.Planes, Division(i));
    }
}
