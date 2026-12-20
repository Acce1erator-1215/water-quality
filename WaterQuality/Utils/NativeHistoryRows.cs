using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;

namespace WaterQuality.Utils;

internal static class NativeHistoryRows
{
    private const int InputLimit = 256 * 1024;
    private const int OutputLimit = 512 * 1024;
    private const int ColumnCount = 20;
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private static volatile bool unavailable;

    [DllImport("water_replay.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.ApplicationDirectory | DllImportSearchPath.System32)]
    private static extern int water_history_rows_v1(byte[] input, nuint length, [Out] byte[] output, nuint capacity);

    internal static bool TryDecode(string raw, out string[][][] rows)
    {
        rows = [];
        if (unavailable || raw.Length is < 1 or > InputLimit) return false;
        byte[]? input = null, output = null;
        try
        {
            int length = Utf8.GetByteCount(raw);
            if (length > InputLimit) return false;
            int capacity = Math.Min(OutputLimit, Math.Max(4096, length * 2));
            input = ArrayPool<byte>.Shared.Rent(length);
            output = ArrayPool<byte>.Shared.Rent(capacity);
            Utf8.GetBytes(raw.AsSpan(), input.AsSpan(0, length));
            int read = water_history_rows_v1(input, (nuint)length, output, (nuint)capacity);
            if (read < 8 || read > capacity) return false;
            return ReadReply(output.AsSpan(0, read), out rows);
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            unavailable = true;
            return false;
        }
        catch (Exception e) when (e is EncoderFallbackException or DecoderFallbackException) { return false; }
        finally
        {
            if (input != null) ArrayPool<byte>.Shared.Return(input, clearArray: true);
            if (output != null) ArrayPool<byte>.Shared.Return(output, clearArray: true);
        }
    }

    private static bool ReadReply(ReadOnlySpan<byte> reply, out string[][][] rows)
    {
        rows = [];
        var teams = new string[2][][];
        for (int i = 0; i < teams.Length; i++)
        {
            if (!TakeCount(ref reply, out int count) || count > 128 || count * ColumnCount * 4 > reply.Length)
                return false;
            var team = new string[count][];
            for (int j = 0; j < team.Length; j++)
            {
                var row = new string[ColumnCount];
                for (int k = 0; k < row.Length; k++)
                {
                    if (!TakeCount(ref reply, out int length) || length > reply.Length) return false;
                    row[k] = Utf8.GetString(reply[..length]);
                    reply = reply[length..];
                }
                team[j] = row;
            }
            teams[i] = team;
        }
        if (!reply.IsEmpty) return false;
        rows = teams;
        return true;
    }

    private static bool TakeCount(ref ReadOnlySpan<byte> span, out int count)
    {
        if (!BinaryPrimitives.TryReadInt32LittleEndian(span, out count) || count < 0) return false;
        span = span[4..];
        return true;
    }
}
