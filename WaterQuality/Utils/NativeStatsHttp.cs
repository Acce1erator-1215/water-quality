using System;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace WaterQuality.Utils;

internal static class NativeStatsHttp
{
    private static volatile bool unavailable;
    private static volatile bool serviceUnavailable;
    private static volatile bool redirectUnavailable;
    internal enum Service { SharedHistory = 1, OnlineRecent = 2 }

    [StructLayout(LayoutKind.Sequential)]
    private struct Response
    {
        public int Status;
        public IntPtr Body;
        public nuint BodyLength;
        public IntPtr ContentType;
        public nuint ContentTypeLength;
        public IntPtr RetryAfter;
        public nuint RetryAfterLength;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Cancelled(IntPtr state);

    private static readonly Cancelled IsCancelled =
        state => ((CancellationToken)GCHandle.FromIntPtr(state).Target!).IsCancellationRequested ? 1 : 0;

    [DllImport("water_replay.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.ApplicationDirectory)]
    private static extern int water_stats_get_v1(byte[] url, nuint length, uint flags, Cancelled stop,
        IntPtr state, out IntPtr response);

    [DllImport("water_replay.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.ApplicationDirectory)]
    private static extern int water_stats_send_v2(byte[] url, nuint length, uint profile, byte[] agent,
        nuint agentLength, Cancelled stop, IntPtr state, out IntPtr response);

    [DllImport("water_replay.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.ApplicationDirectory)]
    private static extern void water_stats_response_v1(IntPtr response, out Response view);

    [DllImport("water_replay.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.ApplicationDirectory)]
    private static extern IntPtr water_stats_redirect_v1(IntPtr response, out nuint length);

    [DllImport("water_replay.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.ApplicationDirectory)]
    private static extern void water_stats_free_v1(IntPtr response);

    internal static Task<HttpResponseMessage?> Get(string url, bool fleet, bool ajax, CancellationToken token) =>
        Start(url, fleet, ajax, null, "", token);

    internal static Task<HttpResponseMessage?> Request(string url, Service service, string agent, CancellationToken token) =>
        Start(url, false, false, service, agent, token);

    internal static async Task<HttpResponseMessage> CompleteGet(HttpClient managed, string url, HttpCompletionOption completion,
        HttpResponseMessage? native, long started, CancellationToken token)
    {
        if (native == null) return await managed.GetAsync(url, completion, token).ConfigureAwait(false);
        if (native.Headers.Location is not { IsAbsoluteUri: true } next) return native;
        // Rust already sent the original request. Keep the original deadline and
        // give only the new origin to the managed transport's proxy handling.
        native.Dispose();
        var remaining = managed.Timeout - Stopwatch.GetElapsedTime(started);
        if (remaining <= TimeSpan.Zero) throw new TaskCanceledException("Stats redirect timed out.");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(remaining);
        return await managed.GetAsync(next, completion, deadline.Token).ConfigureAwait(false);
    }

    private static Task<HttpResponseMessage?> Start(string url, bool fleet, bool ajax, Service? service, string agent, CancellationToken token)
    {
        if (unavailable || (service != null && serviceUnavailable) ||
            !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.UserInfo.Length != 0 ||
            !(uri.Scheme == "https" || uri.Scheme == "http" && uri.Host == "127.0.0.1"))
            return Task.FromResult<HttpResponseMessage?>(null);
        string? mode = Environment.GetEnvironmentVariable("WATER_QUALITY_NATIVE_HTTP");
        if (mode != "1" && !(string.IsNullOrEmpty(mode) && IsVerifiedRoute(uri, service, fleet)))
            return Task.FromResult<HttpResponseMessage?>(null);
        return Task.Run(() => DirectRoute(uri) ? Send(uri.AbsoluteUri, fleet, ajax, service, agent, token) : null, token);
    }

    internal static bool IsVerifiedPublicRoute(Uri uri) => IsVerifiedRoute(uri, null, fleet: false);

    internal static bool IsVerifiedRoute(Uri uri, Service? service, bool fleet)
    {
        if (uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort || uri.UserInfo.Length != 0) return false;
        string[] parts = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (service == Service.SharedHistory)
            return uri.IdnHost == "water-quality-recent.water-quality-usage.workers.dev" &&
                parts is ["v1", "asia" or "eu" or "na", var id] && WoWsNumbers.UInt32Id(id) == id;
        if (service == Service.OnlineRecent)
            return uri.IdnHost == "api.battleintel.net" && parts is ["GlobalReports", "Player", var account, ..] &&
                WoWsNumbers.AccountId(account) == account &&
                (parts.Length == 3 || parts is [_, _, _, "Ship", var ship] && WoWsNumbers.UInt32Id(ship) == ship ||
                 parts is [_, _, _, "Month", var month] && DateOnly.TryParseExact(month + "-01", "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                     System.Globalization.DateTimeStyles.None, out _));
        return uri.IdnHost switch
        {
            "api.worldofwarships.asia" or "api.worldofwarships.eu" => !fleet &&
                parts is ["wows", "account", "list" or "info"] or
                    ["wows", "clans", "accountinfo"] or ["wows", "ships", "stats"],
            "clans.worldofwarships.asia" or "clans.worldofwarships.eu" or "clans.worldofwarships.com" or
                "clans.korabli.su" or "clans.wowsgame.cn" => !fleet &&
                (parts is ["api", "search", "autocomplete" or "clans"] ||
                 parts is ["api", "members", var clanId] && WoWsNumbers.AccountId(clanId) == clanId),
            "vortex.worldofwarships.asia" or "vortex.worldofwarships.eu" or "vortex.worldofwarships.com" or
                "vortex.korabli.su" or "vortex.wowsgame.cn" => VortexRoute(parts, fleet),
            _ => false,
        };
    }

    private static bool VortexRoute(string[] parts, bool fleet)
    {
        if (parts is not ["api", "accounts", var account, ..]) return false;
        if (parts is [_, _, "search", _]) return !fleet;
        if (WoWsNumbers.AccountId(account) != account) return false;
        return parts switch
        {
            [_, _, _] or [_, _, _, "clans"] => !fleet,
            [_, _, _, "ships", "pvp" or "pvp_solo" or "pvp_div2" or "pvp_div3"] => true,
            [_, _, _, "ships", var ship, "pvp"] => !fleet && WoWsNumbers.UInt32Id(ship) == ship,
            _ => false,
        };
    }

    private static bool DirectRoute(Uri uri)
    {
        if (uri.IsLoopback) return true;
        try
        {
            var proxy = HttpClient.DefaultProxy;
            return proxy.IsBypassed(uri) || proxy.GetProxy(uri) is not { } endpoint || endpoint == uri;
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    private static HttpResponseMessage? Send(string url, bool fleet, bool ajax, Service? service, string agent, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var state = GCHandle.Alloc(token);
        IntPtr native = IntPtr.Zero;
        try
        {
            var uri = Encoding.UTF8.GetBytes(url);
            int result;
            if (service is Service profile)
            {
                var userAgent = Encoding.UTF8.GetBytes(agent);
                result = water_stats_send_v2(uri, (nuint)uri.Length, (uint)profile, userAgent,
                    (nuint)userAgent.Length, IsCancelled, GCHandle.ToIntPtr(state), out native);
            }
            else
                result = water_stats_get_v1(uri, (nuint)uri.Length, (fleet ? 1u : 0u) | (ajax ? 2u : 0u),
                    IsCancelled, GCHandle.ToIntPtr(state), out native);
            token.ThrowIfCancellationRequested();
            if (result == -1) return null;
            if (result == 1) throw new TaskCanceledException("Stats request timed out.");
            if (result != 0) throw new HttpRequestException(result == 4
                ? "Stats response exceeded the buffer limit." : "Stats transfer failed.");

            water_stats_response_v1(native, out var view);
            var body = new byte[(int)view.BodyLength];
            if (body.Length != 0) Marshal.Copy(view.Body, body, 0, body.Length);
            var response = new HttpResponseMessage((HttpStatusCode)view.Status) { Content = new ByteArrayContent(body) };
            AddHeader(response.Content.Headers, "Content-Type", view.ContentType, view.ContentTypeLength);
            AddHeader(response.Headers, "Retry-After", view.RetryAfter, view.RetryAfterLength);
            if (!redirectUnavailable && view.Status is 300 or 301 or 302 or 303 or 307 or 308)
            {
                try
                {
                    IntPtr redirect = water_stats_redirect_v1(native, out nuint length);
                    if (length is > 0 and <= 8192 &&
                        Uri.TryCreate(Marshal.PtrToStringUTF8(redirect, (int)length), UriKind.Absolute, out var location))
                        response.Headers.Location = location;
                }
                catch (EntryPointNotFoundException) { redirectUnavailable = true; }
            }
            return response;
        }
        catch (Exception ex) when (native == IntPtr.Zero && ex is
            (DllNotFoundException or EntryPointNotFoundException or BadImageFormatException))
        {
            if (service != null && ex is EntryPointNotFoundException) serviceUnavailable = true;
            else unavailable = true;
            return null;
        }
        finally
        {
            state.Free();
            if (native != IntPtr.Zero) water_stats_free_v1(native);
        }
    }

    private static void AddHeader(System.Net.Http.Headers.HttpHeaders headers, string name, IntPtr buffer, nuint length)
    {
        if (length != 0)
            headers.TryAddWithoutValidation(name, Marshal.PtrToStringUTF8(buffer, (int)length)!);
    }
}
