using System;
using System.Runtime.InteropServices;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace WaterQuality.Utils;

internal static class NativeSqlite
{
    private static volatile bool unavailable;

    [StructLayout(LayoutKind.Sequential)]
    private struct Parameter
    {
        internal IntPtr Name;
        internal IntPtr Text;
        internal long Integer;
        internal int NameLength;
        internal int TextLength;
    }

    [DllImport("water_replay.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.ApplicationDirectory)]
    private static extern int water_sqlite_write_v1(sqlite3 connection,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string sql, [In] Parameter[] parameters, nuint count, out int changed);

    internal static int ExecuteWrite(this SqliteCommand command) =>
        TryWrite(command) ?? command.ExecuteNonQuery();

    // The command owns schema, connection, and transaction. Rust owns this statement only.
    internal static int? TryWrite(SqliteCommand command)
    {
        if (unavailable || command.Connection?.Handle is not { IsInvalid: false, IsClosed: false } db ||
            command.Parameters.Count is < 1 or > 16 || command.CommandText.Contains('\0'))
            return null;

        var parameters = new Parameter[command.Parameters.Count];
        var pinned = new GCHandle[2 * parameters.Length];
        try
        {
            for (int i = 0; i < parameters.Length; i++)
            {
                var field = command.Parameters[i];
                if (field.ParameterName.Length is < 2 or > 63) return null;
                pinned[2 * i] = GCHandle.Alloc(field.ParameterName, GCHandleType.Pinned);
                ref Parameter parameter = ref parameters[i];
                parameter.Name = pinned[2 * i].AddrOfPinnedObject();
                parameter.NameLength = field.ParameterName.Length;
                switch (field.Value)
                {
                    case string text when field.SqliteType == SqliteType.Text && (field.Size == -1 || field.Size >= text.Length):
                        pinned[2 * i + 1] = GCHandle.Alloc(text, GCHandleType.Pinned);
                        parameter.Text = pinned[2 * i + 1].AddrOfPinnedObject();
                        parameter.TextLength = text.Length;
                        break;
                    case long or int or bool when field.SqliteType == SqliteType.Integer:
                        parameter.Integer = Convert.ToInt64(field.Value);
                        parameter.TextLength = -1;
                        break;
                    case DBNull:
                        parameter.TextLength = -2;
                        break;
                    default:
                        return null;
                }
            }
            int rc = water_sqlite_write_v1(db, command.CommandText, parameters, (nuint)parameters.Length, out int changed);
            // Give the provider its normal lock-wait behavior. Any other SQLite failure
            // belongs to the original transaction and must not replay the statement.
            if (rc < 0 || command.Transaction == null && (rc & 0xff) is 5 or 6) return null;
            SqliteException.ThrowExceptionForRC(rc, db);
            return changed;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            unavailable = true;
            return null;
        }
        finally
        {
            foreach (var handle in pinned)
                if (handle.IsAllocated) handle.Free();
        }
    }
}
