using System;
using System.IO;
using System.Linq;
using WaterQuality.Utils;

namespace WaterQuality
{
    internal static class Program
    {
        [STAThread]
        public static void Main(string[] args)
        {
            if (args.Length == 1 && args[0] == ApplicationUpdate.ApplyArgument)
            {
                Environment.ExitCode = ApplicationUpdate.Apply();
                return;
            }

            if (args.Length > 0 && args[0] == GameStartup.WatchArgument)
            {
                try
                {
                    if (args.Length == 2 && Path.IsPathFullyQualified(args[1]))
                        GameStartup.Watch(args[1]).GetAwaiter().GetResult();
                }
                catch (Exception ex) when (GameStartup.IsConfigurationError(ex) || ex is ArgumentException)
                {
                    LogUtils.WriteError("World of Warships startup monitor", ex);
                }
                return;
            }

            if (!Properties.SettingsMigration.Run()) return;
            if (!args.Contains("--wpf-desktop", StringComparer.Ordinal))
            {
                string? file = args.FirstOrDefault(path => File.Exists(path) &&
                    (Path.GetExtension(path).Equals(".wowsreplay", StringComparison.OrdinalIgnoreCase) ||
                     Path.GetExtension(path).Equals(".json", StringComparison.OrdinalIgnoreCase)));
                if (file != null) file = Path.GetFullPath(file);
                Directory.SetCurrentDirectory(AppContext.BaseDirectory);
                using var window = GameStartup.MarkOpenWindow(args.Contains(GameStartup.OpenArgument, StringComparer.Ordinal));
                if (window == null) return;
                if (args.Contains(ApplicationUpdate.InstalledArgument, StringComparer.Ordinal) ||
                    args.Contains(ApplicationUpdate.FailedArgument, StringComparer.Ordinal))
                {
                    try { GameStartup.ResumeConfiguredWatcher(Properties.Settings.Default.GamePath); }
                    catch (Exception ex) when (GameStartup.IsConfigurationError(ex))
                    { LogUtils.WriteError("Restart game startup monitor", ex); }
                }
                try
                {
                    if (RustDesktop.Run(file) == 0) return;
                    LogUtils.WriteInfo("Rust desktop did not open; using the WPF desktop.");
                }
                catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
                {
                    LogUtils.WriteError("Open Rust desktop", ex);
                }
            }
            var app = new App();
            app.InitializeComponent();
            app.Run();
        }
    }
}
