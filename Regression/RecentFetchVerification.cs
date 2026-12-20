using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using WaterQuality.Utils;

internal static partial class Program
{
    private static async Task VerifyRecentFetch()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(100));
        var token = deadline.Token;
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        string root = $"http://{listener.LocalEndpoint}";
        var attempts = new ConcurrentDictionary<string, int>();
        var handled = new ConcurrentBag<Task>();
        var firstAttempt = new ConcurrentDictionary<string, long>();
        var repeatDelay = new ConcurrentDictionary<string, double>();
        var slowStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int inFlight = 0, exceeded = 0;

        async Task Serve(TcpClient socket)
        {
            using var client = socket;
            using var stream = client.GetStream();
            using var reader = new StreamReader(stream);
            string[] request = (await reader.ReadLineAsync(token) ?? "").Split(' ');
            if (request.Length < 2) return;
            while (await reader.ReadLineAsync(token) is { Length: > 0 }) { }
            string path = request[1];
            string name = path[(path.LastIndexOf('/') + 1)..];
            long now = Stopwatch.GetTimestamp();
            int count = attempts.AddOrUpdate(path, 1, (_, old) => old + 1);
            if (count == 1) firstAttempt[path] = now;
            else repeatDelay[path] = Stopwatch.GetElapsedTime(firstAttempt[path], now).TotalMilliseconds;
            int code = name switch { "missing" => 404, "forbidden" => 403, "busy" when count == 1 => 429,
                "failed" => 503, "retry" when count == 1 => 500, _ => 200 };
            if (Interlocked.Increment(ref inFlight) > 6) Interlocked.Exchange(ref exceeded, 1);
            try
            {
                if (name == "slow")
                {
                    slowStarted.TrySetResult();
                    await Task.Delay(1300, token);
                }
                else await Task.Delay(name is "retry" or "busy" or "failed" ? 5 : 60, token);
            }
            finally { Interlocked.Decrement(ref inFlight); }
            try
            {
                await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {code} Test\r\nContent-Length: {name.Length}\r\nConnection: close\r\n\r\n{name}"), token);
            }
            catch (IOException) when (name == "slow") { }
        }

        async Task Handle()
        {
            try
            {
                while (!token.IsCancellationRequested) handled.Add(Serve(await listener.AcceptTcpClientAsync(token)));
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        }

        var server = Handle();
        string[] names = ["ok", "missing", "forbidden", "busy", "failed", "retry", .. Enumerable.Range(0, 14).Select(i => $"page{i}")];
        string[] expected = names.Select(name => name is "missing" or "forbidden" or "failed" ? "" : name).ToArray();
        var first = OnlineRecent.ReadPages(names.Select(name => $"{root}/native/{name}").ToArray(), token);
        var other = OnlineRecent.ReadPages(Enumerable.Range(0, 18).Select(i => $"{root}/other/other{i}").ToArray(), token);
        var actual = await first;
        Check(actual != null && actual.SequenceEqual(expected), "Rust retains the verified ordered page results and final failures");
        Check((await other)?.Length == 18 && Volatile.Read(ref exceeded) == 0, "Concurrent batches share six active transfers");
        foreach (var name in names)
        {
            string route = $"/native/{name}";
            int expectedAttempts = name is "busy" or "failed" or "retry" ? 2 : 1;
            Check(attempts[route] == expectedAttempts, $"Attempt policy for {name}");
            if (expectedAttempts == 2) Check(repeatDelay[route] >= 440, $"Retry releases the slot and waits for {name}");
        }
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        var slow = OnlineRecent.ReadPages(Enumerable.Repeat($"{root}/cancel/slow", 24).ToArray(), stop.Token);
        await slowStarted.Task.WaitAsync(token);
        stop.Cancel();
        try { await slow.WaitAsync(TimeSpan.FromSeconds(1), token); throw new InvalidOperationException("Cancellation was ignored"); }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        await Task.WhenAll(handled);
        Check(attempts["/cancel/slow"] <= 6, "Queued pages did not start after cancellation");

        var end = new DateOnly(2024, 2, 29);
        var monthPlan = NativeStatistics.PlanRecentPages(new { Kind = "Months", Account = "100",
            Ends = new[] { end.DayNumber, end.AddDays(-1).DayNumber, end.AddMonths(-2).DayNumber, end.AddYears(-1).DayNumber } });
        Check(monthPlan != null && monthPlan.Select(page => page.Month).SequenceEqual(new DateOnly?[]
            { new(2024, 3, 1), new(2024, 2, 1), new(2023, 12, 1) }), "Leap day, year boundary and three-month limit");
        var shipPlan = NativeStatistics.PlanRecentPages(new { Kind = "Ships", Account = "100",
            Candidates = new[] { new { Name = "pvp_solo", Ids = new[] { "101", "202", "101" } }, new { Name = "pvp_div2", Ids = new[] { "101" } } } });
        Check(shipPlan != null && shipPlan.Select(page => (page.ModeIndex, page.Id)).SequenceEqual(new[]
            { (0, "101"), (0, "202"), (1, "101") }), "Ship requests preserve first occurrence within each mode");

        NetworkUtils.InitializeHttpClient();
        string id = await PublicBattleIntelFixture(token);
        var today = DateOnly.FromDateTime(DateTime.Today);
        var native = await OnlineRecent.Load(id, today, token, includeShips: false);
        Check(native.Select(mode => mode.Name).SequenceEqual(new[] { "pvp_solo", "pvp_div2", "pvp_div3" }) &&
            native.Any(mode => mode.Daily.Length > 0) && native.Any(mode => mode.Weekly.Length > 0),
            "Public Battle Intel daily and weekly requests returned both intervals");
        var limited = native.Select(mode => mode with { DailyShips = mode.DailyShips?.Take(2).ToArray(), WeeklyShips = [] }).ToArray();
        var trends = await OnlineRecent.LoadShips(id, limited, today, token);
        Check(trends.SelectMany(mode => mode.Trends ?? []).Any(row => row.Daily.Length + row.Weekly.Length > 0),
            "Public Battle Intel ship requests returned chart data");
        var months = await OnlineRecent.LoadMonths(id, native, token);
        Check(months.Length > 0, "Public Battle Intel monthly requests returned rows");
        deadline.Cancel();
        await server;
        Console.WriteLine($"Rust request coordination passed 20 loopback cases, live charts, ship trends and {months.Length} monthly rows. Retry, shared concurrency and cancellation passed.");
    }
}
