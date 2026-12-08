using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using ApeRadar.Models;
using ApeRadar.Utils;
using Newtonsoft.Json.Linq;

namespace ApeRadar
{
    partial class MainWindow
    {
        private void BattleReport_Click(object sender, RoutedEventArgs e) => ShowBattleReport(this, activeArchive);

        private string? currentReplayRevision;
        private DateTime nextReplayCheck;
        private bool checkingCurrentReplay;

        private (string? Link, DateTime? Stamp, string? Player, string? Ship) CurrentReplayContext(MatchEntry? archive)
        {
            if (archive != null) return (archive.LookupPath, HistoryResults.Timestamp(archive.Stamp), archive.PlayerName, ShipId(archive));
            var battle = DataContext as Battlefield;
            var owner = battle?.Allies.FirstOrDefault(row => row.Relation == "0");
            return (lastOpenedBattle, battle?.BattleStartTime.LocalDateTime, owner?.Name, owner?.ShipID);
        }

        private async void RefreshCurrentReplaySummary(bool reset = false)
        {
            if (reset)
            {
                CurrentReplayBanner.Visibility = Visibility.Collapsed;
                CurrentReplayMetrics.Children.Clear();
                currentReplayRevision = null;
                nextReplayCheck = DateTime.MinValue;
            }
            if (checkingCurrentReplay || DateTime.UtcNow < nextReplayCheck || DataContext is not Battlefield battle) return;
            var context = CurrentReplayContext(activeArchive);
            string gamePath = Properties.Settings.Default.GamePath;
            string? revision = currentReplayRevision;
            checkingCurrentReplay = true;
            nextReplayCheck = DateTime.UtcNow.AddSeconds(6);
            try
            {
                var result = await Task.Run(() =>
                {
                    string? path = ReplayCatalog.ResolveCurrent(gamePath, context.Link, context.Stamp, context.Player, context.Ship);
                    if (path == null) return (Revision: (string?)null, Owner: (BattlePerformance.Player?)null);
                    string key = path + "|" + ReplayCatalog.Revision(new FileInfo(path));
                    if (key == revision) return (Revision: key, Owner: (BattlePerformance.Player?)null);
                    var board = ReplayPostBattle.ReadScoreboard(path);
                    if (board == null) return (Revision: key, Owner: (BattlePerformance.Player?)null);
                    var report = BattlePerformance.Build(board, ReplayCatalog.MatchGroup(FileUtils.ReadReplayArenaInfo(path)),
                        PersonalRating.LocalExpected());
                    return (Revision: key, Owner: report.Allies.Players.FirstOrDefault(row => row.Score.Account == board.OwnerAccount));
                });
                if (!ReferenceEquals(DataContext, battle) || result.Revision == currentReplayRevision) return;
                currentReplayRevision = result.Revision;
                if (result.Owner == null)
                {
                    CurrentReplayBanner.Visibility = Visibility.Collapsed;
                    return;
                }
                FillReplayMetrics(CurrentReplayMetrics, result.Owner, compact: true);
                CurrentReplayBanner.Visibility = Visibility.Visible;
            }
            catch (Exception ex) when (ex is IOException or FileFormatException or UnauthorizedAccessException or ArgumentException)
            { LogUtils.WriteError("Load current match summary", ex); }
            finally { checkingCurrentReplay = false; }
        }

        private void ShowBattleReport(Window parent, MatchEntry? archive, string? selectedPath = null)
        {
            var context = CurrentReplayContext(archive);
            string gamePath = Properties.Settings.Default.GamePath;
            var language = LanguageExt.GetLanguageByName(Properties.Settings.Default.ShipNameLanguage);
            var window = new Window { Title = T("BattleReport"), Owner = parent, Width = Math.Max(740, Math.Min(1250, parent.ActualWidth)),
                Height = Math.Max(470, Math.Min(780, parent.ActualHeight)), MinWidth = 690, MinHeight = 420,
                WindowStartupLocation = WindowStartupLocation.CenterOwner };
            window.SetResourceReference(BackgroundProperty, "Canvas");
            window.SetResourceReference(ForegroundProperty, "Ink");
            window.SetResourceReference(FontFamilyProperty, "InterfaceFont");
            window.SourceInitialized += (_, _) => App.ThemeCaption(window);
            var body = new DockPanel { Margin = new Thickness(20, 14, 20, 14) };
            body.SetResourceReference(Panel.BackgroundProperty, "Canvas");
            window.Content = body;
            var toolbar = Toolbar(body);
            var play = new Button { Content = T("BattleReportPlay"), Margin = new Thickness(0, 0, 8, 0), IsEnabled = false };
            var reveal = new Button { Content = T("BattleReportLocate"), IsEnabled = false };
            toolbar.Children.Add(play);
            toolbar.Children.Add(reveal);
            string? loadedPath = null;
            string? replayBuild = null;
            var detail = new CheckBox { Content = T("BattleReportMoreStats"), Margin = new Thickness(12, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center, IsEnabled = false };
            toolbar.Children.Add(detail);
            var title = new TextBlock { VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap, FontSize = 23, Margin = new Thickness(3, 9, 3, 3) };
            DockPanel.SetDock(title, Dock.Top);
            body.Children.Add(title);
            var personal = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(3, 0, 3, 8),
                FontWeight = FontWeights.SemiBold, FontSize = 14 };
            DockPanel.SetDock(personal, Dock.Top);
            body.Children.Add(personal);
            var metrics = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
            DockPanel.SetDock(metrics, Dock.Top);
            body.Children.Add(metrics);
            var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 6, 4, 0) };
            status.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            DockPanel.SetDock(status, Dock.Bottom);
            body.Children.Add(status);
            var comparison = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2, Margin = new Thickness(0, 0, 0, 8) };
            DockPanel.SetDock(comparison, Dock.Top);
            body.Children.Add(comparison);
            var teams = new TabControl { HorizontalContentAlignment = HorizontalAlignment.Stretch };
            body.Children.Add(teams);
            using var closing = new CancellationTokenSource();
            window.Closed += (_, _) => closing.Cancel();
            var token = closing.Token;

            string? ownerAccount = null;
            void RenderTeam(BattlePerformance.Team team, bool allies)
            {
                string side = T(allies ? "LabelAllies" : "LabelEnemies");
                var card = new Border { BorderThickness = new Thickness(3, 0, 0, 0), Padding = new Thickness(12, 7, 5, 7),
                    CornerRadius = new CornerRadius(7), Margin = new Thickness(0, 0, 8, 0) };
                card.SetResourceReference(Border.BackgroundProperty, "Surface");
                card.SetResourceReference(Border.BorderBrushProperty, allies ? "AnalysisAllyInk" : "AnalysisEnemyInk");
                var labels = new StackPanel();
                var heading = new TextBlock { Text = side, FontSize = 14, FontWeight = FontWeights.Bold };
                heading.SetResourceReference(TextBlock.ForegroundProperty, allies ? "AnalysisAllyInk" : "AnalysisEnemyInk");
                labels.Children.Add(heading);
                var summary = new TextBlock
                {
                    Text = string.Format(T("BattleReportTeamCompact"), team.Rating.Label, team.Experience.Label,
                        team.TotalDamage?.ToString("N0") ?? "—"),
                    ToolTip = string.Format(T("BattleReportTeam"), side, team.Rating.Label,
                        team.MedianRating?.ToString("N0") ?? "—", team.Experience.Label, team.Damage.Label, team.TotalDamage?.ToString("N0") ?? "—"),
                    TextWrapping = TextWrapping.Wrap, FontSize = 14, Margin = new Thickness(0, 3, 3, 0)
                };
                labels.Children.Add(summary);
                card.Child = labels;
                comparison.Children.Add(card);
                var grid = BattleReportGrid(team, language, T, allies ? ownerAccount : null);
                teams.Items.Add(new TabItem { Header = side, Content = grid,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch });
            }

            void UpdateColumns()
            {
                foreach (var grid in teams.Items.OfType<TabItem>().Select(tab => tab.Content).OfType<DataGrid>())
                    foreach (var column in grid.Columns.Where(column => column.SortMemberPath is "Spotting" or "Potential" or "Planes"))
                        column.Visibility = detail.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            }
            detail.Checked += (_, _) => UpdateColumns();
            detail.Unchecked += (_, _) => UpdateColumns();
            async Task Load()
            {
                status.Text = T("BattleReportLoading");
                try
                {
                    var data = await Task.Run(() =>
                    {
                        var replay = selectedPath ?? ReplayCatalog.ResolveCurrent(gamePath, context.Link, context.Stamp, context.Player, context.Ship);
                        if (replay == null || !File.Exists(replay)) return (Path: (string?)null, Arena: (JObject?)null, Board: (ReplayPostBattle.Scoreboard?)null);
                        return (Path: replay, Arena: FileUtils.ReadReplayArenaInfo(replay), Board: ReplayPostBattle.ReadScoreboard(replay, token));
                    }, token);
                    if (token.IsCancellationRequested) return;
                    if (data.Arena != null)
                    {
                        loadedPath = data.Path;
                        replayBuild = ((string?)data.Arena["clientVersionFromExe"])?.Split(',').LastOrDefault();
                        play.IsEnabled = reveal.IsEnabled = loadedPath != null;
                    }
                    if (data.Arena == null || data.Board == null)
                    {
                        status.Text = T(data.Arena == null ? "BattleReportNoLinkedReplay" : "BattleReportNoScoreboard");
                        return;
                    }
                    string mode = ReplayCatalog.MatchGroup(data.Arena);
                    bool rated = BattlePerformance.SupportsRating(mode);
                    string map = (string?)data.Arena["mapDisplayName"] ?? (string?)data.Arena["mapName"] ?? "";
                    string outcome = data.Board.Winner switch { -1 => "HistoryDraw", null => "HistoryUnknown",
                        int winner when winner == data.Board.OwnerTeam => "HistoryWin", _ => "HistoryLoss" };
                    title.Text = $"{HistoryResults.DisplayStamp((string?)data.Arena["dateTime"] ?? "")}  ·  {map}  ·  {T(outcome)}";
                    ownerAccount = data.Board.OwnerAccount;
                    void Render(JObject? reference)
                    {
                        var report = BattlePerformance.Build(data.Board, mode, reference);
                        var owner = report.Allies.Players.FirstOrDefault(row => row.Score.Account == data.Board.OwnerAccount);
                        if (owner != null)
                        {
                            personal.Text = $"{ShipInfoUtils.GetShipNameByID(owner.Score.Ship, language)}  ·  {owner.Score.Name}";
                            FillReplayMetrics(metrics, owner);
                        }
                        int selectedSide = Math.Max(teams.SelectedIndex, 0);
                        teams.Items.Clear();
                        comparison.Children.Clear();
                        RenderTeam(report.Allies, true);
                        RenderTeam(report.Enemies, false);
                        teams.SelectedIndex = selectedSide;
                        detail.IsEnabled = true;
                        UpdateColumns();
                    }
                    var cached = rated ? PersonalRating.LocalExpected() : null;
                    Render(cached);
                    status.Text = T(!rated ? "BattleReportOtherModes" : cached == null ? "BattleReportNoBenchmarks" : "BattleReportRatingHelp");
                    if (rated)
                    {
                        var expected = await PersonalRating.Expected().WaitAsync(token);
                        if (token.IsCancellationRequested || expected == null) return;
                        if (!JToken.DeepEquals(expected, cached)) Render(expected);
                        status.Text = T("BattleReportRatingHelp");
                    }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { }
                catch (Exception ex) when (ex is IOException or FileFormatException or UnauthorizedAccessException or Newtonsoft.Json.JsonException)
                {
                    LogUtils.WriteError("Load battle scoreboards", ex);
                    status.Text = T("BattleReportNoScoreboard");
                }
            }

            play.Click += (_, _) =>
            {
                if (loadedPath == null) return;
                try
                {
                    if (!StartBoundReplay(loadedPath, gamePath, replayBuild))
                        status.Text = string.Format(T("BattleReportReplayVersionMissing"), replayBuild);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException)
                { status.Text = T("BattleReportPlayFailed"); }
            };
            reveal.Click += (_, _) =>
            {
                if (loadedPath == null || !File.Exists(loadedPath)) return;
                try
                {
                    using var process = Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{loadedPath}\"") { UseShellExecute = true });
                }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
                { status.Text = T("BattleReportPlayFailed"); }
            };
            window.Loaded += async (_, _) => await Load();
            window.ShowDialog();
        }

        private static bool StartBoundReplay(string path, string gamePath, string? build)
        {
            if (!File.Exists(path)) throw new FileNotFoundException();
            if (!File.Exists(Path.Combine(gamePath, "WorldOfWarships.exe")))
                for (var folder = new FileInfo(path).Directory; folder != null; folder = folder.Parent)
                    if (folder.Name.Equals("replays", StringComparison.OrdinalIgnoreCase) && folder.Parent != null)
                    {
                        gamePath = folder.Parent.FullName;
                        break;
                    }
            string launcher = Path.Combine(gamePath, "WorldOfWarships.exe");
            string versions = Path.Combine(gamePath, "bin");
            if (uint.TryParse(build, out var number) && Directory.Exists(versions))
            {
                string version = Path.Combine(versions, number.ToString());
                if (!Directory.Exists(version) && Directory.EnumerateDirectories(versions).Any(path => uint.TryParse(Path.GetFileName(path), out _)))
                    return false;
                var exact = Path.Combine(version, "bin64", "WorldOfWarships64.exe");
                if (File.Exists(exact)) launcher = exact;
            }
            if (!File.Exists(launcher)) throw new FileNotFoundException();
            var start = new ProcessStartInfo(launcher) { WorkingDirectory = gamePath, UseShellExecute = false };
            start.ArgumentList.Add(path);
            using var process = Process.Start(start);
            return true;
        }

        private void FillReplayMetrics(WrapPanel panel, BattlePerformance.Player player, bool compact = false)
        {
            panel.Children.Clear();
            string Number(int? value) => value?.ToString("N0") ?? "—";
            foreach (var (label, value, tint) in new[]
            {
                ("BattleReportDamage", Number(player.Score.Damage), (double?)null),
                ("BattleReportPR", player.Rating?.Value.ToString("N0") ?? "—", player.Rating?.Value),
                ("PersonalBaseXp", Number(player.Score.Experience), (double?)null),
                ("BattleReportContribution", player.Contribution?.ToString("N0") ?? "—", player.Contribution)
            })
            {
                var labelBlock = new TextBlock { Text = T(label), FontSize = compact ? 12 : 14, FontWeight = FontWeights.SemiBold };
                labelBlock.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
                var valueBlock = new TextBlock { Text = value, FontSize = compact ? 23 : 34, FontWeight = FontWeights.Bold };
                valueBlock.Foreground = ReplayRatingInk(tint);
                var stack = new StackPanel();
                stack.Children.Add(labelBlock);
                stack.Children.Add(valueBlock);
                var card = new Border { Child = stack, Padding = compact ? new Thickness(10, 2, 12, 2) : new Thickness(16, 9, 16, 9),
                    MinWidth = compact ? 102 : 175, CornerRadius = new CornerRadius(8), Margin = new Thickness(0, 0, 8, 4) };
                card.SetResourceReference(Border.BackgroundProperty, "Surface");
                card.SetResourceReference(Border.BorderBrushProperty, "Edge");
                card.BorderThickness = new Thickness(1);
                panel.Children.Add(card);
            }
        }

        internal static DataGrid BattleReportGrid(BattlePerformance.Team team, Language language, Func<string, string> text,
            string? ownerAccount = null)
        {
            var grid = new DataGrid { IsReadOnly = true, AutoGenerateColumns = false, CanUserAddRows = false,
                CanUserDeleteRows = false, HeadersVisibility = DataGridHeadersVisibility.Column, RowHeight = 35, ColumnHeaderHeight = 36,
                GridLinesVisibility = DataGridGridLinesVisibility.Horizontal, FontSize = 14,
                ItemsSource = team.Players.Select(row => new
                {
                    IsOwner = row.Score.Account == ownerAccount,
                    Name = row.Score.Clan.Length == 0 ? row.Score.Name : $"[{row.Score.Clan}] {row.Score.Name}",
                    Ship = ShipInfoUtils.GetShipNameByID(row.Score.Ship, language),
                    PR = row.Rating?.Value, row.Contribution, row.Score.Experience, row.Score.Damage, row.Score.Frags,
                    row.Score.Spotting, row.Score.Potential, row.Score.Planes
                }).ToArray() };
            grid.SetResourceReference(DataGrid.RowBackgroundProperty, "Surface");
            grid.SetResourceReference(DataGrid.AlternatingRowBackgroundProperty, "Canvas");
            grid.SetResourceReference(DataGrid.HorizontalGridLinesBrushProperty, "Edge");
            var rowStyle = new Style(typeof(DataGridRow));
            var owner = new DataTrigger { Binding = new Binding("IsOwner"), Value = true };
            owner.Setters.Add(new Setter(Control.BackgroundProperty, new DynamicResourceExtension("Focus")));
            owner.Setters.Add(new Setter(Control.FontWeightProperty, FontWeights.Bold));
            rowStyle.Triggers.Add(owner);
            grid.RowStyle = rowStyle;
            void Column(string label, string field, int min, double width, bool numeric = true)
            {
                var style = new Style(typeof(TextBlock));
                style.Setters.Add(new Setter(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center));
                style.Setters.Add(new Setter(TextBlock.MarginProperty, new Thickness(6, 0, 6, 0)));
                style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
                style.Setters.Add(new Setter(FrameworkElement.ToolTipProperty, new Binding(field)));
                if (numeric) style.Setters.Add(new Setter(TextBlock.TextAlignmentProperty, TextAlignment.Right));
                if (field is "PR" or "Contribution")
                    style.Setters.Add(new Setter(TextBlock.ForegroundProperty, new Binding(field) { Converter = new BattleRatingColor() }));
                var display = new Binding(field) { TargetNullValue = "—", StringFormat = numeric ? "{0:N0}" : null };
                if (field is "Damage" or "PR" or "Experience")
                    style.Setters.Add(new Setter(TextBlock.FontWeightProperty, FontWeights.SemiBold));
                grid.Columns.Add(new DataGridTextColumn { Header = text(label), Binding = display, ElementStyle = style, SortMemberPath = field,
                    MinWidth = min, Width = new DataGridLength(width, DataGridLengthUnitType.Star) });
            }
            Column("DataGridHeaderPlayer", "Name", 155, 2, false);
            Column("ColShip", "Ship", 125, 1.6, false);
            Column("BattleReportDamage", "Damage", 88, 1);
            Column("BattleReportPR", "PR", 55, .7);
            Column("PersonalBaseXp", "Experience", 74, .85);
            Column("BattleReportContribution", "Contribution", 74, .82);
            Column("ReportHeaderPersonalFrags", "Frags", 50, .65);
            Column("BattleReportSpotting", "Spotting", 82, 1);
            Column("BattleReportPotential", "Potential", 87, 1.1);
            Column("ReportHeaderPersonalPlanes", "Planes", 56, .7);
            return grid;
        }

        private sealed class BattleRatingColor : IValueConverter
        {
            public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
            {
                if (value is not double score) return DependencyProperty.UnsetValue;
                return ReplayRatingInk(score);
            }
            public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
                throw new NotSupportedException();
        }

        private static Brush ReplayRatingInk(double? score)
        {
            string color = score is double value ? new PersonalRating.Rating(value, 1, 1).Color : "Ink";
            string? highContrast = Properties.Settings.Default.DarkMode ? color switch
            {
                "Violet" => "#DCACFF", "Purple" => "#F2A0F5", "DeepGreen" => "#A0DD78",
                "Green" => "#8BE2A9", "Orange" => "#FFAA63", "Red" => "#FF888D", _ => null
            } : null;
            return highContrast != null ? BrushFrom(highContrast) :
                Application.Current?.TryFindResource(color) as Brush ?? Brushes.White;
        }
    }
}
