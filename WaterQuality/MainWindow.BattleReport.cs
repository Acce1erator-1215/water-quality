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
using WaterQuality.Models;
using WaterQuality.Utils;
using Newtonsoft.Json.Linq;

namespace WaterQuality
{
    partial class MainWindow
    {
        private void BattleReport_Click(object sender, RoutedEventArgs e) => ShowBattleReport(this, activeArchive);

        private sealed record ReplayHeadline(string Name, string Ship, string Outcome, long? Credits, double? Damage,
            int? Xp, int? Frags, double? Pr, double? Mc, long? Allied, long? Enemy, bool Masked);

        private static ReplayHeadline? Headline(ReplayPostBattle.Scoreboard board, BattlePerformance.Report report)
        {
            var player = report.Allies.Players.FirstOrDefault(row => row.Score.Account == board.OwnerAccount);
            if (player == null) return null;
            var score = player.Score;
            string name = score.Clan.Length == 0 ? score.Name : $"[{score.Clan}] {score.Name}";
            string result = board.Winner switch { -1 => "draw", null => "unknown",
                int winner when winner == board.OwnerTeam => "win", _ => "loss" };
            return new(name, score.Ship, result, board.NetCredits, score.Damage, score.Experience, score.Frags,
                player.Rating?.Value, player.Contribution, report.Allies.TotalDamage, report.Enemies.TotalDamage, player.Masked);
        }

        // A replay may end before the results packet arrives. Join the later game log by arena ID.
        private static ReplayHeadline? PartialHeadline(string path, string gamePath, MatchEntry? archive, bool developerMode)
        {
            var replay = ReplayCatalog.FromKnownFiles([path]).SingleOrDefault();
            if (replay == null) return null;
            var key = HistoryResults.MatchKey(replay.Stamp, replay.Player);
            if (archive == null || HistoryResults.MatchKey(archive.Stamp, archive.PlayerName) != key ||
                ShipId(archive) is string ship && ship != replay.Ship)
                archive = new MatchEntry(path, 0, replay.Stamp, replay.Map, replay.Player, false, "unknown", ReplayOnly: true,
                    ShipId: replay.Ship, MatchGroup: replay.MatchGroup);
            var entry = ResolveHistoryOutcomes([archive with { ReplayOnly = true, File = path }], gamePath)[0];
            var cached = HistoryStore.ReadReports(LocalDb).Values.FirstOrDefault(item =>
                item.Key.Stamp == key.Stamp && item.Key.Owner == key.Player && item.Revision == replay.Revision);
            if (cached != null) entry = ApplyCachedBattleReport(entry, cached.Report);
            if (!HistoryResults.IsKnown(entry.Outcome)) return null;
            bool masked = TestShips.Mask(replay.Ship, developerMode);
            double? pr = !masked && BattlePerformance.SupportsRating(replay.MatchGroup)
                ? PersonalRating.Calculate([new(replay.Ship, 1, entry.Outcome == "win" ? 1 : 0, entry.Damage, entry.Frags)],
                    PersonalRating.LocalExpected())?.Value : null;
            return new(replay.Player, replay.Ship, entry.Outcome, null, masked ? null : entry.Damage, entry.Experience, entry.Frags,
                pr.HasValue ? Math.Truncate(pr.Value) : null, null, null, null, masked);
        }

        private string? currentReplayRevision, summaryGamePath;
        private DateTime nextReplayCheck;
        private bool checkingCurrentReplay;
        private (JObject Arena, ReplayHeadline Header)? displayedSummary;

        private void RenderCurrentSummary()
        {
            if (displayedSummary is not { } data) return;
            CurrentReplayBanner.Background = ReplayHeading(SummaryResult, SummaryDetails, data.Arena, data.Header);
            FillReplayMetrics(CurrentReplayMetrics, data.Header);
        }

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
                displayedSummary = null;
                CurrentReplayMetrics.Children.Clear();
                currentReplayRevision = summaryReplayPath = null;
                nextReplayCheck = DateTime.MinValue;
            }
            if (checkingCurrentReplay || DateTime.UtcNow < nextReplayCheck || DataContext is not Battlefield battle) return;
            var archive = activeArchive;
            var context = CurrentReplayContext(archive);
            string gamePath = Properties.Settings.Default.GamePath;
            string? revision = currentReplayRevision;
            string? previousPath = summaryGamePath == gamePath && (context.Link == null || context.Link == summaryReplayPath)
                ? summaryReplayPath : null;
            bool developerMode = Properties.Settings.Default.DeveloperMode;
            checkingCurrentReplay = true;
            nextReplayCheck = DateTime.UtcNow.AddSeconds(6);
            try
            {
                await catalogUpdate;
                var catalog = TestShips.Current;
                var result = await Task.Run(() =>
                {
                    // The banner already matched this battle. Avoid enumerating every
                    // replay every six seconds until the linked file changes or moves.
                    if (previousPath != null && File.Exists(previousPath) &&
                        previousPath + "|" + ReplayCatalog.Revision(new FileInfo(previousPath)) == revision) return null;
                    string? path = ReplayCatalog.ResolveCurrent(gamePath, context.Link, context.Stamp, context.Player, context.Ship);
                    if (path == null) return null;
                    string key = path + "|" + ReplayCatalog.Revision(new FileInfo(path));
                    if (key == revision) return null;
                    var board = ReplayPostBattle.ReadScoreboard(path);
                    var arena = FileUtils.ReadReplayArenaInfo(path);
                    var header = board == null ? PartialHeadline(path, gamePath, archive, developerMode)
                        : Headline(board, BattlePerformance.Build(board, ReplayCatalog.MatchGroup(arena), PersonalRating.LocalExpected(), developerMode));
                    return new { key, path, arena, header };
                });
                if (catalog != TestShips.Current || developerMode != Properties.Settings.Default.DeveloperMode || !ReferenceEquals(DataContext, battle) || result == null || result.key == currentReplayRevision) return;
                if (result.header == null)
                {
                    // Results may arrive via python.log without a change to the replay file.
                    nextReplayCheck = DateTime.UtcNow.AddSeconds(30);
                    summaryReplayPath = null;
                    CurrentReplayBanner.Visibility = Visibility.Collapsed;
                    return;
                }
                currentReplayRevision = result.key;
                summaryGamePath = gamePath;
                summaryReplayPath = result.path;
                summaryBuild = ((string?)result.arena["clientVersionFromExe"])?.Split(',').LastOrDefault();
                displayedSummary = (result.arena, result.header);
                RenderCurrentSummary();
                CurrentReplayBanner.Visibility = Visibility.Visible;
            }
            catch (Exception ex) when (ex is IOException or FileFormatException or UnauthorizedAccessException or ArgumentException or Microsoft.Data.Sqlite.SqliteException or Newtonsoft.Json.JsonException)
            { LogUtils.WriteError("Load current match summary", ex); }
            finally { checkingCurrentReplay = false; }
        }

        private void ShowBattleReport(Window parent, MatchEntry? archive, string? selectedPath = null)
        {
            var context = CurrentReplayContext(archive);
            string gamePath = Properties.Settings.Default.GamePath;
            var language = LanguageExt.GetLanguageByName(Properties.Settings.Default.ShipNameLanguage);
            var window = new Window { Title = T("BattleReport"), Owner = parent, Width = Math.Max(740, Math.Min(1920, parent.ActualWidth)),
                Height = Math.Max(470, Math.Min(1050, parent.ActualHeight)), MinWidth = 690, MinHeight = 420,
                WindowStartupLocation = WindowStartupLocation.CenterOwner };
            window.SetResourceReference(BackgroundProperty, "Canvas");
            window.SetResourceReference(ForegroundProperty, "Ink");
            window.SetResourceReference(FontFamilyProperty, "InterfaceFont");
            window.SourceInitialized += (_, _) => App.ThemeCaption(window);
            var body = new DockPanel { Margin = new Thickness(10) };
            body.SetResourceReference(Panel.BackgroundProperty, "Canvas");
            window.Content = body;
            var top = new DockPanel { Margin = new Thickness(4, 4, 4, 3) };
            DockPanel.SetDock(top, Dock.Top);
            body.Children.Add(top);
            var toolbar = new WrapPanel { MaxWidth = 560 };
            DockPanel.SetDock(toolbar, Dock.Right);
            top.Children.Add(toolbar);
            var play = new Button { Content = T("BattleReportPlay"), Margin = new Thickness(0, 0, 8, 0), IsEnabled = false };
            var reveal = new Button { Content = T("BattleReportLocate"), IsEnabled = false };
            toolbar.Children.Add(play);
            toolbar.Children.Add(reveal);
            string? loadedPath = null;
            string? replayBuild = null;
            var detail = new CheckBox { Content = T("BattleReportMoreStats"), IsChecked = window.Width >= 950, Margin = new Thickness(12, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center, IsEnabled = false };
            toolbar.Children.Add(detail);
            var chat = new Button { Content = T("ReportChat"), Margin = new Thickness(10, 0, 0, 0), IsEnabled = false };
            chat.Click += (_, _) => { if (loadedPath != null) ShowBattleChat(window, loadedPath); };
            toolbar.Children.Add(chat);
            var title = new TextBlock { VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap, FontSize = 23, Margin = new Thickness(6, 3, 3, 3) };
            title.Margin = new Thickness(0);
            top.Children.Add(new Border { Child = title, HorizontalAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(10, 2, 10, 2), Margin = new Thickness(5, 0, 0, 0), CornerRadius = new CornerRadius(5) });
            var personal = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(10, 0, 3, 8),
                FontWeight = FontWeights.SemiBold, FontSize = 14 };
            DockPanel.SetDock(personal, Dock.Top);
            body.Children.Add(personal);
            var metrics = new WrapPanel { Margin = new Thickness(9, 0, 0, 8) };
            DockPanel.SetDock(metrics, Dock.Top);
            body.Children.Add(metrics);
            var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 6, 4, 0) };
            status.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            DockPanel.SetDock(status, Dock.Bottom);
            body.Children.Add(status);
            var teams = new System.Windows.Controls.Primitives.UniformGrid { Columns = 1 };
            body.Children.Add(teams);
            void ArrangeTeams()
            {
                double minimum = detail.IsChecked == true ? 920 : 680;
                teams.Columns = teams.ActualWidth >= 2 * minimum && teams.ActualHeight < 760 ? 2 : 1;
            }
            teams.SizeChanged += (_, _) => ArrangeTeams();
            using var closing = new CancellationTokenSource();
            window.Closed += (_, _) => closing.Cancel();
            var token = closing.Token;

            string? ownerAccount = null;
            void RenderTeam(BattlePerformance.Team team, bool allies)
            {
                string side = T(allies ? "LabelAllies" : "LabelEnemies");
                var group = new DockPanel { Margin = new Thickness(3, 3, 3, 3) };
                teams.Children.Add(group);
                var card = new Border { BorderThickness = new Thickness(4, 0, 0, 0), Padding = new Thickness(10, 5, 6, 5) };
                card.SetResourceReference(Border.BackgroundProperty, "Surface");
                card.SetResourceReference(Border.BorderBrushProperty, allies ? "AnalysisAllyInk" : "AnalysisEnemyInk");
                DockPanel.SetDock(card, Dock.Top);
                group.Children.Add(card);
                var labels = new DockPanel();
                var heading = new TextBlock { Text = side, FontSize = 14, FontWeight = FontWeights.Bold,
                    VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 18, 0) };
                heading.SetResourceReference(TextBlock.ForegroundProperty, allies ? "AnalysisAllyInk" : "AnalysisEnemyInk");
                labels.Children.Add(heading);
                var summary = new TextBlock
                {
                    Text = string.Format(T("BattleReportTeamCompact"), team.Rating.Label, team.Experience.Label,
                        team.TotalDamage?.ToString("N0") ?? "—"),
                    ToolTip = string.Format(T("BattleReportTeam"), side, team.Rating.Label,
                        team.MedianRating?.ToString("N0") ?? "—", team.Experience.Label, team.Damage.Label, team.TotalDamage?.ToString("N0") ?? "—"),
                    TextWrapping = TextWrapping.Wrap, FontSize = 13, VerticalAlignment = VerticalAlignment.Center
                };
                labels.Children.Add(summary);
                card.Child = labels;
                var grid = BattleReportGrid(team, language, T, allies ? ownerAccount : null);
                grid.ColumnHeaderHeight = 29;
                grid.CanUserResizeRows = false;
                grid.SizeChanged += (_, _) =>
                {
                    double available = grid.ActualHeight - grid.ColumnHeaderHeight - 5;
                    grid.RowHeight = Math.Clamp(Math.Floor(available / Math.Max(1, team.Players.Length)), 24, 42);
                };
                group.Children.Add(grid);
            }

            void UpdateColumns()
            {
                ArrangeTeams();
                foreach (var grid in teams.Children.OfType<DockPanel>().SelectMany(p => p.Children.OfType<DataGrid>()))
                    foreach (var column in grid.Columns.Where(column => column.SortMemberPath is "Spotting" or "Potential" or "Planes"))
                        column.Visibility = detail.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            }
            detail.Checked += (_, _) => UpdateColumns();
            detail.Unchecked += (_, _) => UpdateColumns();
            async Task Load()
            {
                bool developerMode = Properties.Settings.Default.DeveloperMode;
                status.Text = T("BattleReportLoading");
                try
                {
                    var refreshCatalog = TestShips.RefreshAsync(gamePath);
                    var data = await Task.Run(() =>
                    {
                        var replay = selectedPath ?? ReplayCatalog.ResolveCurrent(gamePath, context.Link, context.Stamp, context.Player, context.Ship);
                        if (replay == null || !File.Exists(replay)) return (Path: (string?)null, Arena: (JObject?)null, Board: (ReplayPostBattle.Scoreboard?)null);
                        return (Path: replay, Arena: FileUtils.ReadReplayArenaInfo(replay), Board: ReplayPostBattle.ReadScoreboard(replay, token));
                    }, token);
                    await refreshCatalog.WaitAsync(token);
                    if (token.IsCancellationRequested) return;
                    if (data.Arena != null)
                    {
                        loadedPath = data.Path;
                        replayBuild = ((string?)data.Arena["clientVersionFromExe"])?.Split(',').LastOrDefault();
                        play.IsEnabled = chat.IsEnabled = reveal.IsEnabled = loadedPath != null;
                    }
                    if (data.Arena == null || data.Board == null)
                    {
                        if (data.Arena != null && data.Path != null &&
                            await Task.Run(() => PartialHeadline(data.Path, gamePath, archive, developerMode), token) is { } partial)
                        {
                            if (token.IsCancellationRequested) return;
                            body.Background = ReplayHeading(title, personal, data.Arena, partial);
                            FillReplayMetrics(metrics, partial);
                            status.Text = "";
                            return;
                        }
                        status.Text = T(data.Arena == null ? "BattleReportNoLinkedReplay" : "BattleReportNoScoreboard");
                        return;
                    }
                    string mode = ReplayCatalog.MatchGroup(data.Arena);
                    bool rated = BattlePerformance.SupportsRating(mode);
                    ownerAccount = data.Board.OwnerAccount;
                    void Render(JObject? reference)
                    {
                        var report = BattlePerformance.Build(data.Board, mode, reference, developerMode);
                        if (Headline(data.Board, report) is { } header)
                        {
                            var accent = ReplayHeading(title, personal, data.Arena, header);
                            body.Background = new LinearGradientBrush(accent.GradientStops[0].Color, accent.GradientStops[1].Color, 90)
                            {
                                MappingMode = BrushMappingMode.Absolute, StartPoint = new Point(0, 0), EndPoint = new Point(0, 165)
                            };
                            FillReplayMetrics(metrics, header);
                        }
                        teams.Children.Clear();
                        RenderTeam(report.Allies, true);
                        RenderTeam(report.Enemies, false);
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
                catch (Exception ex) when (ex is IOException or FileFormatException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException or Newtonsoft.Json.JsonException)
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
                if (loadedPath != null) RevealReplay(loadedPath, () => status.Text = T("BattleReportPlayFailed"));
            };
            window.Loaded += async (_, _) => await Load();
            window.ShowDialog();
        }

        private static void RevealReplay(string path, Action failed)
        {
            if (!File.Exists(path)) { failed(); return; }
            try
            {
                using var process = Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { failed(); }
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
                bool buildFolder = Directory.Exists(version);
                bool otherBuilds = !buildFolder && Directory.EnumerateDirectories(versions).Any(path => uint.TryParse(Path.GetFileName(path), out _));
                var exact = Path.Combine(version, "bin64", "WorldOfWarships64.exe");
                bool buildExe = !otherBuilds && File.Exists(exact);
                var route = NativeWindowsStartup.Launcher(buildFolder, otherBuilds, buildExe) ??
                    (otherBuilds ? NativeWindowsStartup.ReplayLauncher.MissingBuild :
                     buildExe ? NativeWindowsStartup.ReplayLauncher.RecordedBuild : NativeWindowsStartup.ReplayLauncher.Root);
                if (route == NativeWindowsStartup.ReplayLauncher.MissingBuild) return false;
                if (route == NativeWindowsStartup.ReplayLauncher.RecordedBuild) launcher = exact;
            }
            if (!File.Exists(launcher)) throw new FileNotFoundException();
            var start = new ProcessStartInfo(launcher) { WorkingDirectory = gamePath, UseShellExecute = false };
            start.ArgumentList.Add(path);
            using var process = Process.Start(start);
            return true;
        }

        private string? summaryReplayPath, summaryBuild;

        private void SummaryPlay_Click(object sender, RoutedEventArgs e)
        {
            if (summaryReplayPath == null) return;
            try
            {
                if (!StartBoundReplay(summaryReplayPath, Properties.Settings.Default.GamePath, summaryBuild))
                    MessageBox.Show(this, string.Format(T("BattleReportReplayVersionMissing"), summaryBuild));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException)
            { MessageBox.Show(this, T("BattleReportPlayFailed")); }
        }

        private void SummaryChat_Click(object sender, RoutedEventArgs e)
        {
            if (summaryReplayPath != null) ShowBattleChat(this, summaryReplayPath);
        }

        private void SummaryActions_Click(object sender, RoutedEventArgs e)
        {
            if (summaryReplayPath is not string path) return;
            var menu = new ContextMenu { PlacementTarget = (Button)sender, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
            var report = new MenuItem { Header = T("BattleReport") };
            report.Click += (_, _) => ShowBattleReport(this, activeArchive, path);
            var locate = new MenuItem { Header = T("BattleReportLocate"), IsEnabled = File.Exists(path) };
            locate.Click += (_, _) => RevealReplay(path, () => MessageBox.Show(this, T("BattleReportPlayFailed")));
            menu.Items.Add(report);
            menu.Items.Add(locate);
            menu.IsOpen = true;
        }

        private LinearGradientBrush ReplayHeading(TextBlock title, TextBlock detail, JObject arena,
            ReplayHeadline header)
        {
            bool dark = Properties.Settings.Default.DarkMode;
            var (label, color) = header.Outcome switch
            {
                "draw" => ("HistoryDraw", dark ? "#F5CD76" : "#825400"),
                "unknown" => ("HistoryNoResult", dark ? "#C5CDD5" : "#505860"),
                "win" => ("HistoryWin", dark ? "#69E197" : "#096A39"),
                _ => ("HistoryLoss", dark ? "#FF818A" : "#AD1D35")
            };
            var accent = (SolidColorBrush)BrushFrom(color);
            bool decisive = label is "HistoryWin" or "HistoryLoss";
            if (title.Parent is Border badge) badge.Background = decisive ? accent : Brushes.Transparent;
            title.Foreground = decisive ? (dark ? BrushFrom("#111820") : Brushes.White) : accent;
            title.Text = T(label);
            if (label is "HistoryWin" or "HistoryLoss")
                title.Inlines.InsertBefore(title.Inlines.FirstInline, new System.Windows.Documents.Run(label == "HistoryWin" ? "🏆  " : "☹  ")
                    { FontFamily = new FontFamily("Segoe UI Symbol"), FontWeight = FontWeights.Normal });
            string? version = (string?)arena["clientVersionFromExe"];
            string map = (string?)arena["mapDisplayName"] ?? Path.GetFileName((string?)arena["mapName"]) ?? "";
            map = map switch
            {
                "15_NE_north" => "North", "16_OC_bees_to_honey" => "Hotspot", "19_OC_prey" => "Trap",
                "20_NE_two_brothers" => "Two Brothers", "17_NA_fault_line" => "Fault Line",
                "35_NE_north_winter" => "Northern Lights", "00_CO_ocean" => "Ocean", "13_OC_new_dawn" => "New Dawn",
                "44_Path_warrior" => "Warrior’s Path", "18_NE_ice_islands" => "Islands of Ice",
                _ => System.Text.RegularExpressions.Regex.Replace(map, @"^[0-9]+_", "").Replace('_', ' ')
            };
            string? scenario = (string?)arena["scenario"];
            string? rule = scenario switch
            {
                "domination_2point" => T("ReportStandard"), "armsrace" => T("ReportArmsRace"),
                _ when scenario?.StartsWith("domination_") == true => T("ReportDomination"), _ => scenario
            };
            string name = header.Name;
            string mode = ReplayCatalog.MatchGroup(arena);
            var ship = ShipInfoUtils.GetShipNameByID(header.Ship, LanguageExt.GetLanguageByName(Properties.Settings.Default.ShipNameLanguage));
            detail.Text = string.Join("  ·  ", new[] { name, ship, HistoryResults.IsRandom(mode) ? T("HistoryModeRandom") : mode,
                version == null ? null : string.Join(".", version.Split(',', StringSplitOptions.TrimEntries).Take(3)),
                rule, map, HistoryResults.DisplayStamp((string?)arena["dateTime"] ?? "") }.Where(s => !string.IsNullOrWhiteSpace(s)));
            var tint = accent.Color;
            var surface = dark ? Color.FromRgb(40, 42, 53) : Color.FromRgb(244, 246, 249);
            byte Mix(byte value, byte channel) => (byte)((value + channel * 10) / 11);
            var start = Color.FromRgb(Mix(tint.R, surface.R), Mix(tint.G, surface.G), Mix(tint.B, surface.B));
            if (decisive)
            {
                string background = label == "HistoryWin" ? (dark ? "#09593D" : "#B7F1CE") : (dark ? "#792839" : "#FFC6CB");
                start = ((SolidColorBrush)BrushFrom(background)).Color;
            }
            return new LinearGradientBrush(start, surface, 0);
        }

        private void FillReplayMetrics(WrapPanel panel, ReplayHeadline header)
        {
            panel.Children.Clear();
            bool dark = Properties.Settings.Default.DarkMode;
            string Grade(string name, double? score)
            {
                if (!score.HasValue) return name;
                string grade = new PersonalRating.Rating(score.Value, 1, 1).Color switch
                {
                    "Violet" => "Super Unicum", "Purple" => "Unicum", "Cyan" => "Great", "DeepGreen" => "Very Good",
                    "Green" => "Good", "Gold" => "Average", "Orange" => "Below Average", _ => "Bad"
                };
                return name + " · " + grade;
            }
            void Card(string label, double? value, bool rated = false, bool masked = false)
            {
                var stack = new StackPanel();
                var caption = new TextBlock { Text = rated ? Grade(label, value) : label, FontSize = 13 };
                caption.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
                stack.Children.Add(caption);
                stack.Children.Add(new TextBlock { Text = masked ? "NDA" : value?.ToString("N0") ?? "—", FontSize = 19,
                    FontWeight = FontWeights.Bold, Foreground = ReplayRatingInk(rated ? value : null) });
                var card = new Border { Child = stack, Padding = new Thickness(10, 3, 10, 4), MinWidth = 76,
                    CornerRadius = new CornerRadius(7), Margin = new Thickness(0, 0, 7, 4), BorderThickness = new Thickness(1) };
                if (dark) card.Background = BrushFrom("#343746");
                else card.SetResourceReference(Border.BackgroundProperty, "Surface");
                card.SetResourceReference(Border.BorderBrushProperty, "Edge");
                panel.Children.Add(card);
            }
            if (header.Allied == null && header.Enemy == null && header.Mc == null && header.Credits == null)
            {
                if (header.Masked || header.Damage.HasValue) Card(T("BattleReportDamage"), header.Damage, masked: header.Masked);
                if (header.Xp.HasValue) Card(T("PersonalBaseXp"), header.Xp);
                if (header.Frags.HasValue) Card(T("HistoryBattleFrags"), header.Frags);
                if (header.Pr.HasValue) Card("PR", header.Pr, true);
                panel.Children.Add(new TextBlock { Text = T("ReportPartial"), TextWrapping = TextWrapping.Wrap,
                    VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(5, 0, 0, 6) });
                return;
            }
            Card(T("ReportCredits"), header.Credits);
            Card(T("BattleReportDamage"), header.Damage, masked: header.Masked);
            Card(T("PersonalBaseXp"), header.Xp);
            Card(T("HistoryBattleFrags"), header.Frags);
            Card("PR", header.Pr, true);
            Card("MC*", header.Mc, true);
            ((Border)panel.Children[^1]).ToolTip = T("BattleReportRatingHelp");

            if (header.Allied is not long allied || header.Enemy is not long enemy) return;
            var damage = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(4, 4, 0, 6) };
            var green = BrushFrom(dark ? "#72E398" : "#096A39");
            var red = BrushFrom(dark ? "#FF848E" : "#AD1D35");
            damage.Children.Add(new TextBlock { Text = T("ReportTeamDamage") + "   ", FontSize = 13 });
            damage.Children.Add(new TextBlock { Text = $"{allied:N0}", Foreground = green, FontWeight = FontWeights.SemiBold });
            if (allied + enemy > 0)
            {
                var bar = new Grid { Width = 156, Height = 7, Margin = new Thickness(8, 0, 8, 0) };
                foreach (long amount in new[] { allied, enemy })
                    bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(amount, GridUnitType.Star) });
                bar.Children.Add(new Border { Background = green, CornerRadius = new CornerRadius(3, 0, 0, 3) });
                var end = new Border { Background = red, CornerRadius = new CornerRadius(0, 3, 3, 0) };
                Grid.SetColumn(end, 1);
                bar.Children.Add(end);
                damage.Children.Add(bar);
            }
            damage.Children.Add(new TextBlock { Text = $"{enemy:N0}", Foreground = red, FontWeight = FontWeights.SemiBold });
            var total = new TextBlock { Text = $"  ({allied + enemy:N0})" };
            total.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            damage.Children.Add(total);
            panel.Children.Add(damage);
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
                    row.Score.Spotting, row.Score.Potential, row.Score.Planes,
                    DamageText = row.Masked ? "NDA" : row.Score.Damage?.ToString("N0"),
                    SpottingText = row.Masked ? "NDA" : row.Score.Spotting?.ToString("N0"),
                    PotentialText = row.Masked ? "NDA" : row.Score.Potential?.ToString("N0"),
                    PlanesText = row.Masked ? "NDA" : row.Score.Planes?.ToString("N0")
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
                // Sort on the sanitized nullable numbers, never on formatted strings.
                bool protectedColumn = field is "Damage" or "Spotting" or "Potential" or "Planes";
                var display = new Binding(protectedColumn ? field + "Text" : field)
                    { TargetNullValue = "—", StringFormat = numeric && !protectedColumn ? "{0:N0}" : null };
                if (field is "Damage" or "PR" or "Experience")
                    style.Setters.Add(new Setter(TextBlock.FontWeightProperty, FontWeights.SemiBold));
                grid.Columns.Add(new DataGridTextColumn { Header = text(label),
                    HeaderTemplate = Application.Current?.TryFindResource("ReportColumnCaption") as DataTemplate,
                    Binding = display, ElementStyle = style, SortMemberPath = field,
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
