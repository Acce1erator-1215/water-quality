using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace WaterQuality.Utils;

internal static class LocalStorage
{
    internal enum Query
    {
        Favorites, PlayerSnapshots, PlayerWindow, CachedReports, ScanCache, LocalMatches, ImportedMatches,
        ImportedHeaders, LocalRoster, ImportedRoster, LocalRosters, ImportedRosters, Outcomes, ReplayIndex, ReplaySnapshots, OneReplay, TeamRanks
    }

    internal enum Mutation { Favorite, Unfavorite, FavoriteChecked, Capture, Import, Battle, Reports, ScanCache, ReplaySnapshot, Outcomes, TeamRank }

    private const string Library = "water_replay.dll";
    private const DllImportSearchPath Search = DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.ApplicationDirectory;

    private sealed class Cursor : SafeHandleZeroOrMinusOneIsInvalid
    {
        public Cursor() : base(true) { }
        protected override bool ReleaseHandle()
        {
            water_storage_close_v1(handle);
            return true;
        }
    }

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(Search)]
    private static extern int water_storage_read_v1(byte[] input, nuint length, out Cursor cursor);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(Search)]
    private static extern int water_storage_next_v1(Cursor cursor, out IntPtr row, out nuint length);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(Search)]
    private static extern void water_storage_close_v1(IntPtr cursor);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(Search)]
    private static extern int water_storage_write_v1(byte[] input, nuint length, out int changed);

    internal static IEnumerable<JsonElement[]> Read(string path, Query query, params object?[] args)
    {
        var request = JsonSerializer.SerializeToUtf8Bytes(new { Path = path, Operation = query.ToString(), Args = args });
        using var cursor = Open(request, query);
        while (true)
        {
            int status = water_storage_next_v1(cursor, out IntPtr row, out nuint length);
            if (status == 101) yield break;
            if (status != 100) throw new StorageException(query.ToString(), status);
            yield return ReadRow(row, length);
        }
    }

    private static Cursor Open(byte[] request, Query query)
    {
        try
        {
            int status = water_storage_read_v1(request, (nuint)request.Length, out var cursor);
            if (status == 0 && !cursor.IsInvalid) return cursor;
            cursor.Dispose();
            throw new StorageException(query.ToString(), status);
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        { throw new IOException("The Rust database library could not be loaded.", error); }
    }

    private static JsonElement[] ReadRow(IntPtr row, nuint length)
    {
        var bytes = new byte[checked((int)length)];
        Marshal.Copy(row, bytes, 0, bytes.Length);
        return JsonSerializer.Deserialize<JsonElement[]>(bytes) ?? throw new InvalidDataException("The database returned an invalid row.");
    }

    internal static int Write(string path, Mutation operation, params object?[] row) => WriteBatch(path, operation, [row]);

    internal static int WriteBatch(string path, Mutation operation, object?[][] rows)
    {
        var request = JsonSerializer.SerializeToUtf8Bytes(new { Path = path, Operation = operation.ToString(), Rows = rows });
        try
        {
            int status = water_storage_write_v1(request, (nuint)request.Length, out int changed);
            return status == 0 ? changed : throw new StorageException(operation.ToString(), status);
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        { throw new IOException("The Rust database library could not be loaded.", error); }
    }

    internal sealed class StorageException(string operation, int code) : IOException($"SQLite {operation} failed with code {code}.")
    {
        public int Code { get; } = code;
    }
}
