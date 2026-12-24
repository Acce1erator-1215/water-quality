using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace WaterQuality.Utils;

internal static class NativeFileServices
{
    private const string Library = "water_replay.dll";
    private const DllImportSearchPath Search = DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.ApplicationDirectory;

    private sealed class ReplayHeader : SafeHandleZeroOrMinusOneIsInvalid
    {
        public ReplayHeader() : base(true) { }
        protected override bool ReleaseHandle() { water_plain_replay_close_v1(handle); return true; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct View { internal IntPtr Data; internal nuint DataLength; internal IntPtr Arena; internal nuint ArenaLength; }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Stop(IntPtr state);

    private static readonly Stop IsStopped = state => ((CancellationToken)GCHandle.FromIntPtr(state).Target!).IsCancellationRequested ? 1 : 0;

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(Search)]
    private static extern int water_plain_replay_open_v1(string filename, nuint length, uint mode, out ReplayHeader header);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(Search)]
    private static extern void water_plain_replay_view_v1(ReplayHeader header, out View view);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(Search)]
    private static extern void water_plain_replay_close_v1(IntPtr header);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(Search)]
    private static extern int water_update_files_v1(byte[] request, nuint len, Stop stop, IntPtr state);

    internal sealed class UpdateOutput : SafeHandleZeroOrMinusOneIsInvalid
    {
        public UpdateOutput() : base(true) { }

        internal static UpdateOutput Open(string path, bool truncate)
        {
            int status = water_update_output_open_v1(path, (nuint)path.Length, truncate ? 1u : 0u, out var output);
            if (status == 0 && !output.IsInvalid) return output;
            output.Dispose();
            throw new IOException("The update download file could not be opened.", new Win32Exception(status));
        }

        internal void Resize(long bytes) => Check(water_update_output_resize_v1(this, checked((ulong)bytes)));
        internal void Write(byte[] buffer, int count, long offset) =>
            Check(water_update_output_write_v1(this, buffer, checked((nuint)count), checked((ulong)offset)));

        private static void Check(int status)
        {
            if (status != 0) throw new IOException("The update download could not be saved.", new Win32Exception(status));
        }

        protected override bool ReleaseHandle() { water_update_output_close_v1(handle); return true; }
    }

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(Search)]
    private static extern int water_update_output_open_v1(string path, nuint len, uint truncate, out UpdateOutput output);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(Search)]
    private static extern int water_update_output_resize_v1(UpdateOutput output, ulong len);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(Search)]
    private static extern int water_update_output_write_v1(UpdateOutput output, byte[] buffer, nuint count, ulong offset);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(Search)]
    private static extern void water_update_output_close_v1(IntPtr output);

    internal enum HeaderMode : uint { Replay, ArenaOrReplay, Catalog }

    internal static byte[] ReadHeader(string filename, HeaderMode mode, out string? arenaId)
    {
        int status;
        ReplayHeader handle;
        try { status = water_plain_replay_open_v1(filename, (nuint)filename.Length, (uint)mode, out handle); }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        { throw new IOException("The Rust file service is unavailable.", ex); }
        using (handle)
        {
            if (status == -1) throw new FileFormatException("FileFormatIncorrect");
            if (status == 5) throw new UnauthorizedAccessException("The replay file cannot be opened.");
            if (status != 0 || handle.IsInvalid) throw new IOException("Could not read the replay header.", new Win32Exception(status));
            water_plain_replay_view_v1(handle, out var view);
            var bytes = new byte[checked((int)view.DataLength)];
            Marshal.Copy(view.Data, bytes, 0, bytes.Length);
            arenaId = view.ArenaLength == 0 ? null : Marshal.PtrToStringAnsi(view.Arena, (int)view.ArenaLength);
            return bytes;
        }
    }

    internal static void ExtractUpdate(string archive, string payload, CancellationToken token) =>
        Update(new { Kind = "Extract", Archive = Path.GetFullPath(archive), Payload = Path.GetFullPath(payload) }, token);

    internal static void InstallUpdate(string payload, string installation, string backup) =>
        Update(new { Kind = "Install", Payload = Path.GetFullPath(payload), Installation = Path.GetFullPath(installation),
            Backup = Path.GetFullPath(backup) }, CancellationToken.None);

    private static void Update(object job, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var request = JsonSerializer.SerializeToUtf8Bytes(job);
        var handle = GCHandle.Alloc(token);
        try
        {
            int status = water_update_files_v1(request, (nuint)request.Length, IsStopped, GCHandle.ToIntPtr(handle));
            if (status == -2) throw new OperationCanceledException(token);
            if (status == -1) throw new InvalidDataException("Unexpected update package contents or linked update directory.");
            if (status != 0) throw new IOException("The updater could not extract or replace its files.",
                status > 0 ? new Win32Exception(status) : null);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        { throw new IOException("The Rust update file service is unavailable.", ex); }
        finally { handle.Free(); }
    }
}
