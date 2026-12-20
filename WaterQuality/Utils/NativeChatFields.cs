using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace WaterQuality.Utils;

internal static class NativeChatFields
{
    internal const int BatchSize = 64;
    private const int OutputRowSize = 20;
    internal readonly record struct Result(int Index, int Sender, ReplayChat.Channel Channel, int Offset, int Length);
    private static volatile bool unavailable;

    [DllImport("water_replay.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.ApplicationDirectory | DllImportSearchPath.System32)]
    private static extern int water_chat_fields_v1(byte[] input, nuint length, [Out] byte[] output, nuint capacity);

    internal static bool TryRead(IReadOnlyList<ReplayPackets.Packet> packets, out Result[] rows)
    {
        rows = [];
        if (unavailable || packets.Count is < 1 or > BatchSize) return false;
        int length = 0;
        foreach (var packet in packets)
        {
            if (packet.Payload.Length is < 19 or > 8256) return false;
            length += 8 + packet.Payload.Length;
        }
        var input = ArrayPool<byte>.Shared.Rent(length);
        var output = ArrayPool<byte>.Shared.Rent(BatchSize * OutputRowSize);
        try
        {
            int at = 0;
            foreach (var packet in packets)
            {
                BinaryPrimitives.WriteSingleLittleEndian(input.AsSpan(at), packet.Seconds);
                BinaryPrimitives.WriteInt32LittleEndian(input.AsSpan(at + 4), packet.Payload.Length);
                packet.Payload.AsSpan().CopyTo(input.AsSpan(at + 8));
                at += 8 + packet.Payload.Length;
            }
            int count = water_chat_fields_v1(input, (nuint)length, output, BatchSize * OutputRowSize);
            if (count < 0 || count > packets.Count * OutputRowSize || count % OutputRowSize != 0) return false;
            var results = new Result[count / OutputRowSize];
            int previous = -1;
            for (int i = 0; i < results.Length; i++)
            {
                at = i * OutputRowSize;
                var row = new Result(BinaryPrimitives.ReadInt32LittleEndian(output.AsSpan(at)),
                    BinaryPrimitives.ReadInt32LittleEndian(output.AsSpan(at + 4)),
                    (ReplayChat.Channel)BinaryPrimitives.ReadInt32LittleEndian(output.AsSpan(at + 8)),
                    BinaryPrimitives.ReadInt32LittleEndian(output.AsSpan(at + 12)),
                    BinaryPrimitives.ReadInt32LittleEndian(output.AsSpan(at + 16)));
                if (row.Index <= previous || row.Index >= packets.Count || row.Channel is < ReplayChat.Channel.All or > ReplayChat.Channel.Division ||
                    row.Length < 0 || row.Offset < 0 || row.Offset > packets[row.Index].Payload.Length - row.Length) return false;
                results[i] = row;
                previous = row.Index;
            }
            rows = results;
            return true;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            unavailable = true;
            return false;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(input, clearArray: true);
            ArrayPool<byte>.Shared.Return(output);
        }
    }
}
