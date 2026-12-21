using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace WaterQuality.Utils;

internal static class NativeQueryControl
{
    private const string Library = "water_replay.dll";
    private const DllImportSearchPath Search = DllImportSearchPath.ApplicationDirectory | DllImportSearchPath.AssemblyDirectory;
    private sealed record Pending(TaskCompletionSource<Lease> Result, CancellationToken Token);

    internal sealed class Lease : SafeHandleZeroOrMinusOneIsInvalid
    {
        internal Lease(IntPtr handle) : base(true) => SetHandle(handle);
        protected override bool ReleaseHandle()
        {
            water_query_release_v1(handle);
            return true;
        }
    }

    internal sealed class Queue : SafeHandleZeroOrMinusOneIsInvalid
    {
        internal Queue(uint limit) : base(true)
        {
            SetHandle(water_query_queue_open_v1(limit));
            if (IsInvalid) throw new IOException("The native query queue could not be opened.");
        }

        internal Task<Lease> Enter(CancellationToken token) => Acquire(state =>
            water_query_queue_enter_v1(this, Stop, Finish, state), token);

        protected override bool ReleaseHandle() { water_query_queue_close_v1(handle); return true; }
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int CheckStop(IntPtr state);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void Complete(IntPtr state, IntPtr lease);

    private static readonly CheckStop Stop = state => ((Pending)GCHandle.FromIntPtr(state).Target!).Token.IsCancellationRequested ? 1 : 0;
    private static readonly Complete Finish = (state, lease) =>
    {
        var handle = GCHandle.FromIntPtr(state);
        var pending = (Pending)handle.Target!;
        handle.Free();
        if (lease != IntPtr.Zero) pending.Result.SetResult(new Lease(lease));
        else if (pending.Token.IsCancellationRequested) pending.Result.SetCanceled(pending.Token);
        else pending.Result.SetException(new IOException("The native query queue closed."));
    };

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(Search)]
    private static extern int water_query_acquire_v1(uint kind, uint delay, CheckStop stop, Complete complete, IntPtr state);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(Search)]
    private static extern IntPtr water_query_queue_open_v1(uint limit);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(Search)]
    private static extern int water_query_queue_enter_v1(Queue queue, CheckStop stop, Complete complete, IntPtr state);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(Search)]
    private static extern void water_query_queue_close_v1(IntPtr queue);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(Search)]
    private static extern void water_query_release_v1(IntPtr permit);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(Search)]
    private static extern int water_query_retry_v1(uint attempt, int status, uint jitter, long retryAfterMs);

    internal static Task<Lease> Enter(bool fleet, int delay, CancellationToken token) =>
        Acquire(state => water_query_acquire_v1(fleet ? 1u : 0u, (uint)delay, Stop, Finish, state), token);

    private static Task<Lease> Acquire(Func<IntPtr, int> begin, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var completion = new TaskCompletionSource<Lease>(TaskCreationOptions.RunContinuationsAsynchronously);
        var state = GCHandle.Alloc(new Pending(completion, token));
        try
        {
            if (begin(GCHandle.ToIntPtr(state)) == 0)
                return completion.Task;
            throw new IOException("The native query queue is unavailable.");
        }
        catch
        {
            state.Free();
            throw;
        }
    }

    internal static int Retry(int attempt, int status, long retryAfter = 0) =>
        water_query_retry_v1((uint)attempt, status, (uint)Random.Shared.Next(250), retryAfter);
}
