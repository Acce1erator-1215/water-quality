using System;
using System.Globalization;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using WaterQuality.Models;
using WaterQuality.Properties;
using WaterQuality.Utils;
using CartesianChart = LiveChartsCore.SkiaSharpView.WPF.CartesianChart;

internal static partial class Program
{
    private static void VerifyAnalysisWindow(string language, bool? dark)
    {
        Settings.Default.Language = language;
        Settings.Default.ShipNameLanguage = language;
        Settings.Default.WinrateTypeUsed = 0;
        Settings.Default.WinrateChartType = 5;
        if (dark.HasValue) Settings.Default.DarkMode = dark.Value;
        ShipInfoUtils.ReadShipInfoFile(System.IO.Path.Combine(AppContext.BaseDirectory,"Resources","Json","ships.json"));

        var app = new WaterQuality.App(isolatedPreview: true);
        app.InitializeComponent();
        Exception? failure = null;
        double screenDpi = 0;
        app.Startup += (_, _) => app.Dispatcher.BeginInvoke(() =>
        {
            try
            {
                var main = (WaterQuality.MainWindow)app.MainWindow;
                screenDpi = VisualTreeHelper.GetDpi(main).PixelsPerInchX;
                Check(screenDpi > 0 && main.FindResource("InterfaceFont") is FontFamily,
                    "Comparison host applies the current screen DPI and interface font");
                var plots = (Grid)main.FindName("AnalysisPlots");
                var empty = (TextBlock)main.FindName("AnalysisEmpty");
                var summary = (TextBlock)main.FindName("AnalysisAllies");
                string Text(string key) => (string)main.FindResource(key);
                void Invoke(string control)
                {
                    var button = (Button)main.FindName(control);
                    var peer = new ButtonAutomationPeer(button);
                    Check(button.IsEnabled && peer.IsKeyboardFocusable() && !string.IsNullOrWhiteSpace(peer.GetName()),
                        $"{control} is operable by keyboard and named for automation");
                    ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
                    main.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
                    main.UpdateLayout();
                }

                Invoke("AnalysisNav");
                Check(empty.IsVisible && empty.Text == Text("AnalysisNoBattle"), "Comparison starts with a localized empty state");
                Check(!plots.Children.OfType<CartesianChart>().Any(), "Opening an empty comparison does not allocate charts");

                static Player Member(string name, string side, double rate, int battles) =>
                    new(name,Server.ASIA,side,"4276041424")
                    {
                        AccountWinrate = rate, WeightedWinrate = rate, Battles = battles, AccountAvgDamage = 50000,
                        ShipType = "Battleship", ShipTier = 10, ShipName = "Yamato"
                    };
                var at = DateTimeOffset.UtcNow;
                var allies = Member("Player A","0",.5,10);
                var rival = Member("Player B","2",.6,10);
                main.DataContext = new Battlefield("pvp",at,[allies, Member("Unrated","1",0,0), rival],archived:true);
                main.UpdateLayout();
                string expected = string.Format(Text("AnalysisTeamDistribution"),Text("LabelAllies"),1,2,
                    .5.ToString("0.0%",CultureInfo.CurrentCulture),.5.ToString("0.0%",CultureInfo.CurrentCulture),
                    50000.ToString("N0",CultureInfo.CurrentCulture));
                var charts = plots.Children.OfType<CartesianChart>().ToArray();
                Check(!empty.IsVisible && plots.IsVisible && summary.Text == expected && charts.Length == 2,
                    "Comparison refreshes when a roster arrives while its page is open");
                foreach (var chart in charts)
                    Check(chart.Series.Count() == 2 && !string.IsNullOrWhiteSpace(AutomationProperties.GetName(chart)),
                        "Both series are visible and the chart has an accessibility name");

                for (int i = 0; i < 3; i++) Invoke("ZoomIn");
                Check(((ScaleTransform)main.FindName("ContentScale")).ScaleX == 1.3, "130% in-app zoom is applied to the chart host");
                Check(charts.All(chart => chart.ActualWidth > 0 && chart.ActualHeight > 0), "Chart layout stays measurable after scaling");
                Invoke("ZoomReset");

                main.DataContext = new Battlefield("pvp",at,[Member("Unrated","0",0,0)],archived:true);
                Check(!plots.IsVisible && empty.IsVisible && empty.Text == Text("AnalysisNoRates") &&
                    charts.All(chart => !chart.Series.Any()), "A roster without ratings clears previous chart data");

                main.DataContext = null;
                Check(empty.IsVisible && empty.Text == Text("AnalysisNoBattle") && summary.Text.Length == 0,
                    "Removing the roster clears chart summaries");
                Invoke("TeamsNav");
                Check(((FrameworkElement)main.FindName("TeamsView")).IsVisible && !plots.IsVisible, "Keyboard navigation returns to Teams");
            }
            catch (Exception error) { failure = error; }
            finally { app.Shutdown(); }
        }, DispatcherPriority.ApplicationIdle);
        app.Run();
        if (failure != null) ExceptionDispatchInfo.Capture(failure).Throw();
        Console.WriteLine($"{language}, {(Settings.Default.DarkMode ? "dark" : "light")}, screen DPI {screenDpi:0}: comparison, keyboard and automation, 130% scaling, and roster transitions passed.");
    }
}
