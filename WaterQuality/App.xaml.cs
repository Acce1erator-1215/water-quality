using System.Windows;
using RestoreWindowPlace;
using System;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Threading;
using WaterQuality.Utils;

namespace WaterQuality
{
    /// <summary>
    /// Interaction logic for App.xaml
    /// </summary>
    public partial class App : Application
    {
        private Mutex? windowMarker;
        private readonly bool isolatedPreview;
        public WindowPlace WindowPlace { get; private set; } = null!;

        public App() : this(isolatedPreview: false) { }

        internal App(bool isolatedPreview)
        {
            this.isolatedPreview = isolatedPreview;
            System.IO.Directory.SetCurrentDirectory(System.AppContext.BaseDirectory);
        }

        protected override void OnStartup(StartupEventArgs e)
        {
            if (!isolatedPreview)
            {
                windowMarker = GameStartup.MarkOpenWindow(e.Args.Length == 1 && e.Args[0] == GameStartup.OpenArgument);
                if (windowMarker == null)
                {
                    Shutdown();
                    return;
                }
                WindowPlace = new WindowPlace("placement.config");
            }
            base.OnStartup(e);
            MainWindow = new MainWindow(isolatedPreview);
            MainWindow.Show();
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        internal static void ThemeCaption(Window window)
        {
            var handle = new WindowInteropHelper(window).Handle;
            if (handle != IntPtr.Zero && OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763))
            {
                int dark = WaterQuality.Properties.Settings.Default.DarkMode ? 1 : 0;
                DwmSetWindowAttribute(handle, 20, ref dark, sizeof(int));
                if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
                {
                    int caption = dark == 1 ? 0x002A2A2A : -1;
                    DwmSetWindowAttribute(handle, 35, ref caption, sizeof(int));
                }
            }
        }

        protected override void OnExit(ExitEventArgs e)
        {
            base.OnExit(e);
            WindowPlace?.Save();
            windowMarker?.Dispose();
        }
    }
}
