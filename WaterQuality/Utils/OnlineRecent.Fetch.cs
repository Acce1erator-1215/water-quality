using System;
using System.Diagnostics;
using System.Linq;
using System.Net.Http;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace WaterQuality.Utils;

internal static partial class NativeStatistics
{
    internal sealed record RecentPage(string Url, int ModeIndex, string Id, DateOnly? Month);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int RecentAttempt(nuint index);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int RecentStop();

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(SearchPath)]
    private static extern int water_recent_plan_v1(byte[] input, nuint length, [Out] byte[] output, nuint capacity);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(SearchPath)]
    private static extern int water_recent_run_v1(nuint count, RecentAttempt attempt, RecentStop stop);

    internal static RecentPage[]? PlanRecentPages(object request) => ReadRecentReply<RecentPage[]>(water_recent_plan_v1, request);

    internal static bool RunRecentPages(int count, Func<int, int> attempt, CancellationToken token)
    {
        try
        {
            int result = water_recent_run_v1((nuint)count, index => attempt((int)index), () => token.IsCancellationRequested ? 1 : 0);
            token.ThrowIfCancellationRequested();
            return result == 0;
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            LogUtils.WriteError("Online recent request runner", error);
            return false;
        }
    }
}

internal static partial class OnlineRecent
{
    internal static async Task<Mode[]> Load(string id, DateOnly today, CancellationToken token, bool includeShips = true)
    {
        if (WoWsNumbers.AccountId(id) != id) return [];
        var plan = NativeStatistics.PlanRecentPages(new { Kind = "Charts", Account = id });
        var pages = await Fetch(plan, token).ConfigureAwait(false);
        if (plan == null || pages == null) return [];
        var history = plan.Where((_, index) => index % 2 == 0).Select((page, index) =>
        {
            var day = pages[index * 2];
            var week = pages[index * 2 + 1];
            return new Mode(page.Id, Parse(day, today, false), Parse(week, today, true), ParseShips(day), ParseShips(week));
        }).ToArray();
        return includeShips ? await LoadShips(id, history, today, token).ConfigureAwait(false) : history;
    }

    internal static async Task<Mode[]> LoadShips(string id, Mode[] history, DateOnly today, CancellationToken token)
    {
        if (WoWsNumbers.AccountId(id) != id) return history;
        var plan = NativeStatistics.PlanRecentPages(new
        {
            Kind = "Ships", Account = id,
            Candidates = history.Select(mode => new
            {
                mode.Name, Ids = (mode.DailyShips ?? []).Concat(mode.WeeklyShips ?? []).Select(ship => ship.Id)
            })
        });
        var pages = await Fetch(plan, token).ConfigureAwait(false);
        if (plan == null || pages == null) return history;
        var trends = plan.Select((page, index) => (page.ModeIndex,
            Trend: new ShipTrend(page.Id, Parse(pages[index], today, false), Parse(pages[index], today, true))))
            .ToLookup(row => row.ModeIndex, row => row.Trend);
        return history.Select((mode, index) => mode with { Trends = trends[index].ToArray() }).ToArray();
    }

    internal static async Task<MonthlyShip[]> LoadMonths(string id, Mode[] modes, CancellationToken token)
    {
        if (WoWsNumbers.AccountId(id) != id) return [];
        var plan = NativeStatistics.PlanRecentPages(new
        {
            Kind = "Months", Account = id,
            Ends = modes.SelectMany(mode => mode.Weekly).Where(row => row.Battles > 0).Select(row => row.To.DayNumber)
        });
        var pages = await Fetch(plan, token).ConfigureAwait(false);
        if (plan == null || pages == null) return [];
        return plan.SelectMany((page, index) => ParseMonth(pages[index], id, page.Month!.Value)).ToArray();
    }

    internal static async Task<string> ReadPage(string url, CancellationToken token)
    {
        var pages = await ReadPages([url], token).ConfigureAwait(false);
        return pages?[0] ?? "";
    }

    private static Task<string[]?> Fetch(NativeStatistics.RecentPage[]? plan, CancellationToken token) =>
        plan == null ? Task.FromResult<string[]?>(null) : ReadPages(plan.Select(page => page.Url).ToArray(), token);

    internal static async Task<string[]?> ReadPages(string[] urls, CancellationToken token)
    {
        if (urls.Length == 0) return [];
        var pages = new string[urls.Length];
        var errors = new Exception?[urls.Length];
        ExceptionDispatchInfo? fatal = null;

        // The host supplies an individual transfer so Windows proxy selection and redirects retain their existing behavior.
        async Task<string> Transfer(string url)
        {
            long started = Stopwatch.GetTimestamp();
            var native = await NativeStatsHttp.Request(url, NativeStatsHttp.Service.OnlineRecent,
                Client.DefaultRequestHeaders.UserAgent.ToString(), token).ConfigureAwait(false);
            using var response = await NativeStatsHttp.CompleteGet(Client, url, HttpCompletionOption.ResponseContentRead, native, started, token)
                .ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
        }

        int Attempt(int index)
        {
            try
            {
                pages[index] = Transfer(urls[index]).GetAwaiter().GetResult();
                errors[index] = null;
                return 0;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return -2; }
            catch (Exception error) when (error is HttpRequestException or OperationCanceledException)
            {
                errors[index] = error;
                return error is HttpRequestException { StatusCode: { } code } ? (int)code : -1;
            }
            catch (Exception error)
            {
                Interlocked.CompareExchange(ref fatal, ExceptionDispatchInfo.Capture(error), null);
                return -3;
            }
        }

        bool completed = await Task.Run(() => NativeStatistics.RunRecentPages(urls.Length, Attempt, token), token).ConfigureAwait(false);
        fatal?.Throw();
        if (!completed) return null;
        for (int i = 0; i < pages.Length; i++)
        {
            if (errors[i] is Exception error) LogUtils.WriteError("Online recent player history", error);
            pages[i] ??= "";
        }
        return pages;
    }
}
