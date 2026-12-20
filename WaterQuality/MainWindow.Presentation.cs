using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using WaterQuality.Models;
using WaterQuality.Utils;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using SkiaSharp;
using CartesianChart = LiveChartsCore.SkiaSharpView.WPF.CartesianChart;

namespace WaterQuality
{
    partial class MainWindow
    {
        private void SetOverviewColumns(DataGrid grid)
        {
            grid.Columns.Clear();
            void AddIdentity(string header, string template, double weight, double minimum)
            {
                var column = new DataGridTemplateColumn {
                    HeaderTemplate = (DataTemplate)FindResource("ReportColumnCaption"),
                    CellTemplate = (DataTemplate)FindResource(template),
                    Width = new DataGridLength(weight, DataGridLengthUnitType.Star), MinWidth = minimum
                };
                column.SetValue(DataGridColumn.HeaderProperty, FindResource(header));
                grid.Columns.Add(column);
            }

            AddIdentity("DataGridHeaderPlayer", "RosterName", 1.9, 96);
            AddIdentity("ColShip", "RosterShip", 1.85, 110);
            foreach (var (header, path, format, minWidth) in new[] {
                ("ColBattles", "Battles", "F0", 49), ("ColWR", "AccountWinrate", "P1", 53),
                ("ColDmg", "AccountAvgDamage", "F0", 65), ("ColSB", "ShipBattles", "F0", 54),
                ("ColSW", "ShipWinrate", "P1", 56), ("ColSD", "ShipAvgDmgPerBattle", "F0", 65)
            })
            {
                var text = new Style(typeof(TextBlock));
                text.Setters.Add(new Setter(TextBlock.TextAlignmentProperty, TextAlignment.Right));
                text.Setters.Add(new Setter(VerticalAlignmentProperty, VerticalAlignment.Center));
                text.Setters.Add(new Setter(MarginProperty, new Thickness(2,0,5,0)));
                text.Setters.Add(new Setter(TextBlock.FontFamilyProperty, FindResource("StatisticsFont")));
                text.Setters.Add(new Setter(System.Windows.Documents.Typography.NumeralAlignmentProperty, FontNumeralAlignment.Tabular));
                text.Setters.Add(new Setter(TextBlock.FontWeightProperty, FontWeights.SemiBold));
                text.Setters.Add(new Setter(TextBlock.FontSizeProperty, new Binding("StatisticsColumnFontSize") { Source = Properties.Settings.Default }));
                var palette = (IValueConverter)FindResource("RosterMetric");
                text.Setters.Add(new Setter(TextBlock.ForegroundProperty,
                    new Binding(path) { Converter = palette, ConverterParameter = path }));
                if (Properties.Settings.Default.DarkMode)
                    text.Setters.Add(new Setter(EffectProperty, FindResource("StatShadow")));
                grid.Columns.Add(new DataGridTextColumn {
                    Header = FindResource(header), HeaderTemplate = (DataTemplate)FindResource("ReportColumnCaption"),
                    MinWidth = minWidth,
                    Width = new DataGridLength(1, DataGridLengthUnitType.Star), ElementStyle = text,
                    Binding = new Binding(path) { Mode = BindingMode.OneWay, StringFormat = format == "P1" ? null : format,
                        Converter = format == "P1" ? palette : (IValueConverter)FindResource("CvtBattleData"),
                        ConverterParameter = format == "P1" ? "Percent" : null }
                });
            }
        }

        private void RefreshPresentation()
        {
            var lang = LanguageExt.GetLanguageByName(Properties.Settings.Default.ShipNameLanguage);
            if (CurrentReplayBanner.Visibility == Visibility.Visible) RenderCurrentSummary();
            foreach (var snapshot in replayStats.Values)
                ArchivedShips.Restore(snapshot.Rows, lang);

            if (DataContext is Battlefield battle)
            {
                foreach (var player in battle.Allies.Concat(battle.Enemies))
                {
                    string shipId = player.ShipID != "-1" ? player.ShipID : ShipInfoUtils.FindArchivedShipId(player.ShipName) ?? "-1";
                    player.ShipName = ShipInfoUtils.GetShipNameByID(shipId, lang, player.ShipName);
                }
                if (activeArchive is MatchEntry entry)
                    UpdateHistoryBanner(entry, battle);
                DataGridAlliesList.Items.Refresh();
                DataGridEnemiesList.Items.Refresh();
                TxtOutputText.Text = TextUtils.GenerateGeneralStatisticsOutputText(battle);
                SwitchWinrateChartType(Properties.Settings.Default.WinrateChartType);
            }
            foreach (var value in new[] { AllyAvgAccountWinrateValue, EnemyAvgAccountWinrateValue, AllyAvgDamageValue, EnemyAvgDamageValue })
                value.GetBindingExpression(System.Windows.Documents.TextElement.ForegroundProperty)?.UpdateTarget();
            RefreshDataGridColumns(Properties.Settings.Default.EnemiesDisplayMirrored);
        }

        private void RosterFrame_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            var frame = (FrameworkElement)sender;
            frame.Clip = new RectangleGeometry(new Rect(e.NewSize), 10, 10);
        }

        private void Roster_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            UpdateRosterHeight((DataGrid)sender);
        }

        private static void UpdateRosterHeight(DataGrid grid)
        {
            if (grid.ActualHeight <= 50) return;
            // WPF rounds each row at the monitor DPI. Round down once so twelve rows fit.
            double scale = VisualTreeHelper.GetDpi(grid).DpiScaleY;
            double available = grid.ActualHeight - grid.ColumnHeaderHeight - grid.BorderThickness.Top - grid.BorderThickness.Bottom;
            double rowPixels = Math.Floor(available * scale / 12);
            grid.RowHeight = Math.Max(Properties.Settings.Default.OverviewLayout ? Math.Max(38, Properties.Settings.Default.PlayerColumnFontSize * 1.4 + 18) : 66, rowPixels / scale);
        }

        private void Navigation_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            var items = (StackPanel)sender;
            bool compact = items.ActualWidth < 124;
            items.Tag = compact ? "Compact" : "Expanded";
            ZoomBar.MaxWidth = compact ? 44 : items.ActualWidth;
        }

        private double expandedSidebarWidth = 164;
        private void ToggleSidebar_Click(object sender, RoutedEventArgs e)
        {
            bool hide = SidebarPanel.Visibility == Visibility.Visible;
            if (hide) expandedSidebarWidth = SidebarColumn.ActualWidth;
            SidebarColumn.MinWidth = hide ? 0 : 78;
            SidebarColumn.Width = new GridLength(hide ? 0 : expandedSidebarWidth);
            GripColumn.Width = new GridLength(hide ? 0 : 6);
            SidebarPanel.Visibility = SidebarGrip.Visibility = hide ? Visibility.Collapsed : Visibility.Visible;
            ShowSidebarButton.Visibility = hide ? Visibility.Visible : Visibility.Collapsed;
            StatusLine.Margin = new Thickness(hide ? 50 : 6, 0, 0, 0);
            AnalysisToolbar.Margin = new Thickness(hide ? 50 : 0, 0, 0, 12);
            (hide ? ShowSidebarButton : HideSidebarButton).Focus();
        }

        private int zoomPercent = 100;
        private void ChangeZoom(int step)
        {
            zoomPercent = step == 0 ? 100 : Math.Clamp(zoomPercent + step * 10, 70, 160);
            ContentScale.ScaleX = ContentScale.ScaleY = zoomPercent / 100.0;
            ZoomReset.Content = $"{zoomPercent}%";
            ZoomOut.IsEnabled = zoomPercent > 70;
            ZoomIn.IsEnabled = zoomPercent < 160;
            UpdateRosterHeight(DataGridAlliesList);
            UpdateRosterHeight(DataGridEnemiesList);
        }

        private void Zoom_Click(object sender, RoutedEventArgs e) =>
            ChangeZoom(int.Parse((string)((Button)sender).Tag));

        private void Content_Wheel(object sender, System.Windows.Input.MouseWheelEventArgs e)
        {
            if (!System.Windows.Input.Keyboard.Modifiers.HasFlag(System.Windows.Input.ModifierKeys.Control)) return;
            ChangeZoom(Math.Sign(e.Delta));
            e.Handled = true;
        }

        private void SetPage(bool teams)
        {
            TeamsView.Visibility = teams ? Visibility.Visible : Visibility.Collapsed;
            AnalysisView.Visibility = teams ? Visibility.Collapsed : Visibility.Visible;
            TeamsNav.FontWeight = teams ? FontWeights.SemiBold : FontWeights.Normal;
            AnalysisNav.FontWeight = teams ? FontWeights.Normal : FontWeights.SemiBold;
            TeamsNav.SetResourceReference(BackgroundProperty, teams ? "Focus" : "Rail");
            AnalysisNav.SetResourceReference(BackgroundProperty, teams ? "Rail" : "Focus");
            TeamsNav.SetResourceReference(ForegroundProperty, teams ? "Accent" : "Muted");
            AnalysisNav.SetResourceReference(ForegroundProperty, teams ? "Muted" : "Accent");
        }

        private void Teams_Click(object sender, RoutedEventArgs e) => SetPage(true);
        private void Analysis_Click(object sender, RoutedEventArgs e)
        {
            RefreshBattleAnalysis(DataContext as Battlefield, Properties.Settings.Default.WinrateChartType);
            SetPage(false);
        }

        private sealed record AnalysisShipRow(string ShipClass, string Allies, string Enemies);

        private CartesianChart? winrateChart;
        private CartesianChart? distributionChart;

        // Keep Skia surfaces out of startup and live roster updates until the analysis is requested.
        [System.Diagnostics.CodeAnalysis.MemberNotNull(nameof(winrateChart), nameof(distributionChart))]
        private void EnsureAnalysisCharts()
        {
            if (winrateChart != null && distributionChart != null) return;
            winrateChart = (CartesianChart)((DataTemplate)AnalysisPlots.Resources["WinratePlot"]).LoadContent();
            distributionChart = (CartesianChart)((DataTemplate)AnalysisPlots.Resources["DistributionPlot"]).LoadContent();
            System.Windows.Data.BindingOperations.SetBinding(winrateChart, System.Windows.Automation.AutomationProperties.NameProperty,
                new System.Windows.Data.Binding(nameof(TextBlock.Text)) { Source = AnalysisPlotTitle });
            distributionChart.SetResourceReference(System.Windows.Automation.AutomationProperties.NameProperty, "AnalysisDistribution");
            winrateChart.XAxes = new Axis[] { new Axis { IsVisible = false } };
            winrateChart.YAxes = new Axis[] { new Axis { Labeler = d => d.ToString("0%"), MinLimit = 0, MaxLimit = 1, MinStep = .025 } };
            distributionChart.XAxes = new Axis[] { new Axis { Labeler = d => d.ToString("0.#%"), MinLimit = 0, MaxLimit = 1, MinStep = .025 } };
            distributionChart.YAxes = new Axis[] { new Axis { IsVisible = false } };

            AnalysisPlots.Children.Add(winrateChart);
            AnalysisPlots.Children.Add(distributionChart);
            ApplyChartTheme();
        }

        private void RefreshBattleAnalysis(Battlefield? battle, int chartType)
        {
            string metric = T(Properties.Settings.Default.WinrateTypeUsed == 0 ? "ListItemAccountWinrate" : "ListItemWeightedWinrate");
            AnalysisPlotTitle.Text = metric;
            AnalysisMatch.Text = battle == null ? "" : activeArchive != null ? HistoryMatchCaption.Text :
                $"{battle.BattleStartTime.LocalDateTime.ToString(HistoryResults.DateFormat + " HH:mm", System.Globalization.CultureInfo.InvariantCulture)} · {T("AnalysisLiveRoster")}";
            string Summary(IEnumerable<Player> team, string label)
            {
                var stats = Battlefield.AnalyzeTeam(team);
                return string.Format(T("AnalysisTeamDistribution"), label, stats.Rated, stats.Players,
                    stats.Mean?.ToString("0.0%") ?? "—", stats.Median?.ToString("0.0%") ?? "—",
                    stats.MeanDamage?.ToString("N0") ?? "—");
            }
            AnalysisAllies.Text = battle == null ? "" : Summary(battle.Allies, T("LabelAllies"));
            AnalysisEnemies.Text = battle == null ? "" : Summary(battle.Enemies, T("LabelEnemies"));
            AnalysisShipComparison.Visibility = battle == null ? Visibility.Collapsed : Visibility.Visible;
            AnalysisShipClasses.ItemsSource = battle == null ? null : new[] { "Destroyer", "Cruiser", "Battleship", "AirCarrier", "Submarine", "" }
                .Select(type =>
                {
                    string key = type.Length == 0 ? "AnalysisUnknownShipClass" : ClassLabelKey(type);
                    bool Matches(Player player) => type.Length == 0
                        ? ClassLabelKey(player.ShipType) == "HistoryUnknown" : player.ShipType == type;
                    var allies = battle.Allies.Where(Matches).ToArray();
                    var enemies = battle.Enemies.Where(Matches).ToArray();
                    return (Count: allies.Length + enemies.Length, Row: new AnalysisShipRow(T(key), PerClass(allies), PerClass(enemies)));
                }).Where(row => row.Count > 0).Select(row => row.Row).ToArray();
            string PerClass(Player[] team)
            {
                var stats = Battlefield.AnalyzeTeam(team);
                return string.Format(T("AnalysisClassSummary"), team.Length, stats.Mean?.ToString("0.0%") ?? "—", stats.Rated);
            }
            var valid = battle?.Allies.Concat(battle.Enemies).Select(Battlefield.ChartWinrate).Where(rate => rate >= 0).ToArray() ?? [];
            AnalysisPlots.Visibility = valid.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            AnalysisEmpty.Visibility = valid.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            AnalysisEmpty.Text = T(battle == null ? "AnalysisNoBattle" : "AnalysisNoRates");
            if (battle == null || valid.Length == 0)
            {
                if (winrateChart == null || distributionChart == null) return;
                winrateChart.Series = [];
                winrateChart.Sections = [];
                distributionChart.Series = [];
                return;
            }

            EnsureAnalysisCharts();
            double lower = Math.Max(0, Math.Floor((valid.Min() - .035) * 20) / 20);
            double upper = Math.Min(1, Math.Ceiling((valid.Max() + .035) * 20) / 20);
            foreach (Axis axis in winrateChart.YAxes.Concat(distributionChart.XAxes))
            {
                axis.MinLimit = lower;
                axis.MaxLimit = upper;
            }
            winrateChart.Series = ChartUtils.GetWinrateChartSeries(battle, chartType);
            winrateChart.Sections = ChartUtils.GetWinrateChartSections(battle, chartType);
            distributionChart.Series = ChartUtils.GetKDEChartSeries(battle, lower, upper);
        }

        private void ApplyTheme()
        {
            bool dark = Properties.Settings.Default.DarkMode;
            App.ThemeCaption(this);
            ThemeToggle.IsChecked = dark;
            string name = dark ? "Dark" : "Light";
            Application.Current.Resources.MergedDictionaries[1] = new ResourceDictionary {
                Source = new Uri($"/{typeof(MainWindow).Assembly.GetName().Name};component/Resources/Themes/{name}.xaml", UriKind.Relative)
            };
            ApplyAppearance();
            SwitchWinrateChartType(Properties.Settings.Default.WinrateChartType);
        }

        private void ApplyChartTheme()
        {
            if (winrateChart == null || distributionChart == null) return;
            bool dark = Properties.Settings.Default.DarkMode;
            var chartFont = ((FontFamily)FindResource("InterfaceFont")).Source.Split(',')[0];
            winrateChart.TooltipTextPaint = new SolidColorPaint { Color = SKColors.Black, SKTypeface = SKTypeface.FromFamilyName(chartFont) };
            var text = dark ? new SKColor(192,205,215) : new SKColor(58,78,93);
            var grid = dark ? new SKColor(57,70,80) : new SKColor(206,216,221);
            foreach (Axis axis in winrateChart.YAxes.Concat(distributionChart.XAxes))
            {
                axis.LabelsPaint = new SolidColorPaint(text);
                axis.SeparatorsPaint = new SolidColorPaint(grid);
            }
        }

        private void ApplyAppearance()
        {
            var settings = Properties.Settings.Default;
            var resources = Application.Current.Resources;
            foreach (string key in new[] { "InterfaceFont", "StatisticsFont", "Canvas", "Panel", "Surface", "Rail", "TeamStripe" })
                resources.Remove(key);

            if (settings.UseCustomFont)
            {
                var font = Appearance.Font(settings.CustomFont);
                resources["InterfaceFont"] = font;
                resources["StatisticsFont"] = font;
            }

            var theme = resources.MergedDictionaries[1];
            Color BaseColor(string key) => ((SolidColorBrush)theme[key]).Color;
            var selectedColor = BaseColor("Canvas");
            bool customColor = settings.UseBackgroundColor && Appearance.TryColor(settings.BackgroundColor, out selectedColor);
            if (!customColor) selectedColor = BaseColor("Canvas");

            WallpaperImage.Source = settings.UseBackgroundImage ? Appearance.ReadImage(settings.BackgroundImagePath) : null;
            bool hasImage = WallpaperImage.Source != null;
            WallpaperImage.Visibility = hasImage ? Visibility.Visible : Visibility.Collapsed;
            double imageVisibility = Math.Clamp(settings.BackgroundImageOpacity / 100, 0.1, 1);
            WallpaperImage.Opacity = imageVisibility;
            resources["RosterRowOpacityFloor"] = hasImage ? (int)Math.Round(188 - 75 * imageVisibility) : 188;
            WallpaperImage.Effect = settings.UseGlass && hasImage && imageVisibility < 1
                ? new System.Windows.Media.Effects.BlurEffect {
                    Radius = 7 * (1 - imageVisibility),
                    RenderingBias = System.Windows.Media.Effects.RenderingBias.Quality
                } : null;
            GlassHighlight.Visibility = settings.UseGlass ? Visibility.Visible : Visibility.Collapsed;
            WallpaperShade.Visibility = hasImage ? Visibility.Visible : Visibility.Collapsed;
            if (hasImage)
            {
                Color shade = Appearance.Mix(BaseColor("Canvas"), selectedColor, 0.25);
                Color Shade(byte alpha) => Color.FromArgb(alpha, shade.R, shade.G, shade.B);
                WallpaperShade.Background = new LinearGradientBrush(
                    new GradientStopCollection
                    {
                        new(Shade(143), 0),
                        new(Shade(16), 0.20),
                        new(Shade(5), 0.60),
                        new(Shade(48), 1)
                    }, new Point(0, 0), new Point(0, 1));
            }

            if (customColor || hasImage || settings.UseGlass)
            {
                double transparency = settings.UseGlass ? Math.Clamp(settings.GlassTransparency / 100, 0.15, 0.60) : hasImage ? 0.16 : 0;
                Background = new SolidColorBrush(Appearance.Mix(BaseColor("Canvas"), selectedColor, 0.62));
                resources["Canvas"] = new SolidColorBrush(Appearance.Mix(BaseColor("Canvas"), selectedColor, 0.32)) { Opacity = 1 - transparency };
                double panelTransparency = hasImage ? Math.Max(transparency * 0.86, 0.16 + 0.60 * imageVisibility) : transparency * 0.86;
                SetTint("Panel", "Panel", panelTransparency);
                SetTint("Surface", "Surface", transparency * 0.58);
                SetTint("Rail", "Rail", transparency * 0.56);
                SetTint("TeamStripe", "Surface", transparency * 0.45);

                void SetTint(string key, string baseKey, double layerTransparency)
                {
                    var color = Appearance.Mix(BaseColor(baseKey), selectedColor, customColor ? 0.23 : 0);
                    color.A = (byte)Math.Round(255 * (1 - layerTransparency));
                    resources[key] = new SolidColorBrush(color);
                }
            }
            else
            {
                SetResourceReference(BackgroundProperty, "Canvas");
            }
            if (winrateChart != null) ApplyChartTheme();
        }

        private void Theme_Changed(object sender, RoutedEventArgs e)
        {
            bool dark = ((CheckBox)sender).IsChecked == true;
            if (Properties.Settings.Default.DarkMode == dark) return;
            Properties.Settings.Default.DarkMode = dark;
            Properties.Settings.Default.Save();
            ApplyTheme();
            RefreshPresentation();
            DataGridNotificationMessages.Items.Refresh();
        }
    }
}
