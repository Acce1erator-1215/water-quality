using System;
using System.IO;
using ApeRadar.Utils;

namespace ApeRadar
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

            var app = new App();
            app.InitializeComponent();
            app.Run();
        }
    }
}
