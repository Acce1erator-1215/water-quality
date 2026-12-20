using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace WaterQuality.Utils;

// The existing StreamWriter still owns the BOM, line endings and file lifetime.
internal sealed class HistoryCsvWriter(TextWriter writer)
{
    private const int BatchSize = 64;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static volatile bool unavailable;
    private readonly List<string[]> rows = new(BatchSize);

    [DllImport("water_replay.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.ApplicationDirectory | DllImportSearchPath.System32)]
    private static extern int water_csv_export_v1(byte[] input, nuint length, [Out] byte[] output, nuint capacity);

    private sealed record Cell(string Value, bool Prefix);
    private sealed record Batch(Cell[][] Rows, string NewLine);

    internal void Row(IEnumerable<string> values)
    {
        rows.Add(values.ToArray());
        if (rows.Count == BatchSize) Flush();
    }

    internal void Flush()
    {
        if (rows.Count == 0) return;
        if (FormatNative(rows, writer.NewLine) is string native)
            writer.Write(native);
        else
            foreach (var row in rows)
                writer.WriteLine(string.Join(",", row.Select(HistoryStore.CsvCell)));
        rows.Clear();
    }

    internal static string? FormatNative(IReadOnlyList<string[]> rows, string newLine)
    {
        if (unavailable || rows.Count > BatchSize || newLine is not ("\r\n" or "\n")) return null;
        byte[]? output = null;
        try
        {
            long length = 0;
            foreach (var row in rows)
            {
                if (row.Length > 64) return null;
                foreach (string field in row)
                {
                    // Strict UTF-8 keeps .NET's original path in charge of malformed UTF-16.
                    length += Utf8.GetByteCount(field);
                    if (length > 192 * 1024) return null;
                }
            }
            var request = new Batch(rows.Select(row => row.Select(field =>
                new Cell(field, HistoryStore.CsvPrefixRequired(field))).ToArray()).ToArray(), newLine);
            var input = JsonSerializer.SerializeToUtf8Bytes(request);
            if (input.Length > 512 * 1024) return null;
            int capacity = Math.Max(4096, input.Length * 2);
            output = ArrayPool<byte>.Shared.Rent(capacity);
            int count = water_csv_export_v1(input, (nuint)input.Length, output, (nuint)capacity);
            return count >= 0 && count <= capacity ? Utf8.GetString(output, 0, count) : null;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            unavailable = true;
            return null;
        }
        catch (Exception e) when (e is EncoderFallbackException or DecoderFallbackException) { return null; }
        finally { if (output != null) ArrayPool<byte>.Shared.Return(output, clearArray: true); }
    }
}
