#if WATER_QUALITY_PACKAGED_ACCEPTANCE
using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using WaterQuality.Utils;

namespace WaterQuality;

// Supplied as the entry point only when building the isolated acceptance bundle.
internal static class PackagedAcceptanceEntry
{
    private const string RootVariable = "WATER_QUALITY_PACKAGED_TEST_ROOT";

    [STAThread]
    private static int Main(string[] args)
    {
        string? configured = Environment.GetEnvironmentVariable(RootVariable);
        if (configured == null || !Path.IsPathFullyQualified(configured)) return 2;
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(configured));
        if (!Path.GetFileName(root).StartsWith("water-packaged-restart-", StringComparison.Ordinal)) return 2;
        string updates = Path.Combine(root,"updates");
        string install = Path.Combine(root,"old","水質檢測器");
        if (args is [ApplicationUpdate.ApplyArgument])
        {
            string payload = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
            string? stage = Path.GetDirectoryName(payload);
            if (stage == null || !string.Equals(Path.GetDirectoryName(stage),updates,StringComparison.OrdinalIgnoreCase))
                return 2;
            using var job = JsonDocument.Parse(File.ReadAllText(Path.Combine(stage,"install.json")));
            if (!string.Equals(job.RootElement.GetProperty("Install").GetString(),install,StringComparison.OrdinalIgnoreCase))
                return 2;
            return ApplicationUpdate.Apply(payload, updates, ApplicationUpdate.Start);
        }
        if (args is [ApplicationUpdate.InstalledArgument])
        {
            if (!string.Equals(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory), install,
                    StringComparison.OrdinalIgnoreCase)) return 2;
            var app = new App(isolatedPreview: true);
            app.InitializeComponent();
            app.Startup += (_, _) => app.Dispatcher.BeginInvoke(() =>
            {
                var window = app.MainWindow;
                if (window?.IsVisible != true || new WindowInteropHelper(window).Handle == IntPtr.Zero)
                {
                    app.Shutdown(1);
                    return;
                }
                string result = JsonSerializer.Serialize(new
                {
                    version = ApplicationUpdate.Current.ToString(),
                    pid = Environment.ProcessId,
                    path = Environment.ProcessPath,
                    window = window.Title,
                    argument = args[0]
                });
                File.WriteAllText(Path.Combine(root,"window-ready.tmp"), result);
                File.Move(Path.Combine(root,"window-ready.tmp"), Path.Combine(root,"window-ready.json"));
                app.Shutdown();
            }, DispatcherPriority.ApplicationIdle);
            return app.Run();
        }
        if (args is not ["--prepare-packaged-update"]) return 2;

        var zip = Path.Combine(root,"candidate.zip");
        string digest;
        using (var content = File.OpenRead(zip)) digest = Convert.ToHexString(SHA256.HashData(content));
        var version = ApplicationUpdate.Current;
        var asset = new Uri($"https://github.com/{ApplicationUpdate.Repository}/releases/download/v{version}/water-quality-windows-x64.zip");
        using var client = new HttpClient(new PackageFixture(asset,zip));
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var release = new ApplicationUpdate.Release(version,asset,digest,new FileInfo(zip).Length);
        ApplicationUpdate.Prepare(release,new AcceptanceProgress(),timeout.Token,install,updates,
            ApplicationUpdate.Start,client).GetAwaiter().GetResult();
        return 0;
    }

    private sealed class AcceptanceProgress : IProgress<UpdateProgress>
    {
        public void Report(UpdateProgress _) { }
    }

    private sealed class PackageFixture(Uri asset, string zip) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (request.Method != HttpMethod.Get || request.RequestUri != asset)
                throw new InvalidOperationException("Unexpected package request in the isolated acceptance bundle.");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StreamContent(File.OpenRead(zip))
            });
        }
    }
}
#endif
