using System.Threading;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;

using System.IO;
using System.Diagnostics;
using System.Windows.Threading;

using WaterQuality.Models;
using WaterQuality.Utils;
using WaterQuality.Utils.Sorters;

using Newtonsoft.Json.Linq;
using System.Globalization;

namespace WaterQuality
{
    partial class MainWindow : Window
    {

        private void SwitchLanguage(Language language)
        {
            var previous = Application.Current.Resources.MergedDictionaries[0];
            Application.Current.Resources.MergedDictionaries[0] = LanguageExt.GetResourceDictionaryByLanguage(language);
            var messages = NotificationMessageUtils.NotificationMessageCollection;
            if (messages.Count > 0)
            {
                foreach (string key in previous.Keys.OfType<string>())
                    if (previous[key] is string oldText && TryFindResource(key) is string newText)
                        foreach (var message in messages)
                            if (ReferenceEquals(message.Message, oldText)) message.Message = newText;
                DataGridNotificationMessages.Items.Refresh();
                StatusLine.Text = messages[^1].Message;
            }
            RefreshReplayBatchText();
            LabelGamePathIsSetOrNot.GetBindingExpression(ContentProperty).UpdateTarget();

            ComboBoxLanguage.SelectionChanged -= ComboBoxLanguage_SelectionChanged;
            ComboBoxLanguage.ItemsSource = LanguageExt.InterfaceOptions();
            ComboBoxLanguage.SelectedValue = Properties.Settings.Default.Language;
            ComboBoxLanguage.SelectionChanged += ComboBoxLanguage_SelectionChanged;

            ComboBoxChartType.SelectionChanged -= ComboBoxChartType_SelectionChanged;
            ComboBoxChartType.Items.Clear();
            ComboBoxChartType.Items.Add(new ListItem() { Content = Application.Current.FindResource("ComboBoxItemChartTypeShipTypeAndShipTierAndWinrateDescending"), Value = "0" });
            ComboBoxChartType.Items.Add(new ListItem() { Content = Application.Current.FindResource("ComboBoxItemChartTypeShipTierAndShipTypeAndWinrateDescending"), Value = "1" });
            ComboBoxChartType.Items.Add(new ListItem() { Content = Application.Current.FindResource("ComboBoxItemChartTypeShipTypeAndWinrateDescending"), Value = "2" });
            ComboBoxChartType.Items.Add(new ListItem() { Content = Application.Current.FindResource("ComboBoxItemChartTypeShipTierAndWinrateDescending"), Value = "3" });
            ComboBoxChartType.Items.Add(new ListItem() { Content = Application.Current.FindResource("ComboBoxItemChartTypeWinrateDescending"), Value = "4" });
            ComboBoxChartType.Items.Add(new ListItem() { Content = Application.Current.FindResource("ComboBoxItemChartTypeWinrateAscending"), Value = "5" });
            ComboBoxChartType.SelectedValue = Properties.Settings.Default.WinrateChartType;
            ComboBoxChartType.SelectionChanged += ComboBoxChartType_SelectionChanged;

            ComboBoxMirrored.SelectionChanged -= ComboBoxMirrored_SelectionChanged;
            ComboBoxMirrored.Items.Clear();
            ComboBoxMirrored.Items.Add(new ListItem { Content = FindResource("Compact"), Value = "Overview" });
            ComboBoxMirrored.Items.Add(new ListItem() { Content = Application.Current.FindResource("ComboBoxItemMirroredDisplayDisabled"), Value = "False" });
            ComboBoxMirrored.Items.Add(new ListItem() { Content = Application.Current.FindResource("ComboBoxItemMirroredDisplayEnabled"), Value = "True" });
            ComboBoxMirrored.SelectedValue = Properties.Settings.Default.OverviewLayout ? "Overview" : Properties.Settings.Default.EnemiesDisplayMirrored.ToString();
            ComboBoxMirrored.SelectionChanged += ComboBoxMirrored_SelectionChanged;

            ComboBoxSortBy.SelectionChanged -= ComboBoxSortBy_SelectionChanged;
            ComboBoxSortBy.Items.Clear();
            ComboBoxSortBy.Items.Add(new ListItem() { Content = Application.Current.FindResource("ComboBoxItemSortByShipTypeAndShipTierAndWinrateDescending"), Value = "0" });
            ComboBoxSortBy.Items.Add(new ListItem() { Content = Application.Current.FindResource("ComboBoxItemSortByShipTierAndShipTypeAndWinrateDescending"), Value = "1" });
            ComboBoxSortBy.Items.Add(new ListItem() { Content = Application.Current.FindResource("ComboBoxItemSortByShipTypeAndWinrateDescending"), Value = "2" });
            ComboBoxSortBy.Items.Add(new ListItem() { Content = Application.Current.FindResource("ComboBoxItemSortByShipTierAndWinrateDescending"), Value = "3" });
            ComboBoxSortBy.Items.Add(new ListItem() { Content = Application.Current.FindResource("ComboBoxItemSortByWinrateDescending"), Value = "4" });
            ComboBoxSortBy.Items.Add(new ListItem() { Content = Application.Current.FindResource("ComboBoxItemSortByWinrateAscending"), Value = "5" });
            ComboBoxSortBy.Items.Add(new ListItem() { Content = Application.Current.FindResource("ComboBoxItemSortByBattlesDescending"), Value = "6" });
            ComboBoxSortBy.Items.Add(new ListItem() { Content = Application.Current.FindResource("ComboBoxItemSortByBattlesAscending"), Value = "7" });
            ComboBoxSortBy.SelectedValue = Properties.Settings.Default.PlayerListSortBy;
            ComboBoxSortBy.SelectionChanged += ComboBoxSortBy_SelectionChanged;

            ComboBoxPlayerNamesVisibility.SelectionChanged -= ComboBoxPlayerNamesVisibility_SelectionChanged;
            ComboBoxPlayerNamesVisibility.Items.Clear();
            ComboBoxPlayerNamesVisibility.Items.Add(new ListItem() { Content = Application.Current.FindResource("ComboBoxItemPlayerNamesVisible"), Value = "True" });
            ComboBoxPlayerNamesVisibility.Items.Add(new ListItem() { Content = Application.Current.FindResource("ComboBoxItemPlayerNamesHidden"), Value = "False" });
            ComboBoxPlayerNamesVisibility.SelectedValue = Properties.Settings.Default.PlayerNamesVisibility.ToString();
            ComboBoxPlayerNamesVisibility.SelectionChanged += ComboBoxPlayerNamesVisibility_SelectionChanged;
        }

        private void SwitchSorting(int sorting)
        {
            if (this.DataContext is not Battlefield battlefield)
            {
                return;
            }
            ListCollectionView? alliesCollectionView = CollectionViewSource.GetDefaultView(battlefield.Allies) as ListCollectionView;
            ListCollectionView? enemiesCollectionView = CollectionViewSource.GetDefaultView(battlefield.Enemies) as ListCollectionView;

            System.Collections.IComparer order = sorting switch
            {
                0 => new CustomSorterByShipTypeAndShipTierAndWinrateDescending(),
                1 => new CustomSorterByShipTierAndShipTypeAndWinrateDescending(),
                2 => new CustomSorterByShipTypeAndWinrateDescending(),
                3 => new CustomSorterByShipTierAndWinrateDescending(),
                4 => new CustomSorterByWinrateDescending(),
                5 => new CustomSorterByWinrateAscending(),
                6 => new CustomSorterByBattlesDescending(),
                7 => new CustomSorterByBattlesAscending(),
                _ => new CustomSorterByShipTypeAndShipTierAndWinrateDescending(),
            };
            alliesCollectionView!.CustomSort = new GroupedRosterComparer(battlefield.Allies, order);
            enemiesCollectionView!.CustomSort = new GroupedRosterComparer(battlefield.Enemies, order);
        }

        private sealed class GroupedRosterComparer : System.Collections.IComparer
        {
            private readonly Dictionary<Player, int> ranks;

            public GroupedRosterComparer(IEnumerable<Player> players, System.Collections.IComparer order)
            {
                var sorted = players.OrderBy(player => player, Comparer<Player>.Create(order.Compare));
                ranks = RosterOrdering.GroupShips(sorted, player => RosterOrdering.ShipKey(player.ShipID, player.ShipName))
                    .Select((player, rank) => (player, rank)).ToDictionary(entry => entry.player, entry => entry.rank);
            }

            public int Compare(object? x, object? y) =>
                x is Player a && y is Player b ? ranks[a].CompareTo(ranks[b]) : 0;
        }

        private void SwitchWinrateChartType(int chartType)
        {
            if (AnalysisView.Visibility == Visibility.Visible)
                RefreshBattleAnalysis(DataContext as Battlefield, chartType);
        }

        private void RefreshDataGridColumns(bool mirrored)
        {
            UpdateRosterHeight(DataGridAlliesList);
            UpdateRosterHeight(DataGridEnemiesList);
            if (Properties.Settings.Default.OverviewLayout)
            {
                SetOverviewColumns(DataGridAlliesList);
                SetOverviewColumns(DataGridEnemiesList);
                return;
            }
            DataGridAlliesList.Columns.Clear();
            DataGridAlliesList.Columns.Add(TryFindResource("AlliesNameColumn") as DataGridTemplateColumn);
            DataGridAlliesList.Columns.Add(TryFindResource("AlliesStatisticsColumn") as DataGridTemplateColumn);
            DataGridAlliesList.Columns.Add(TryFindResource("AlliesTagColumn") as DataGridTemplateColumn);
            if (mirrored)
            {
                DataGridEnemiesList.Columns.Clear();
                DataGridEnemiesList.Columns.Add(TryFindResource("EnemiesTagColumn") as DataGridTemplateColumn);
                DataGridEnemiesList.Columns.Add(TryFindResource("EnemiesStatisticsColumnMirrored") as DataGridTemplateColumn);
                DataGridEnemiesList.Columns.Add(TryFindResource("EnemiesNameColumnMirrored") as DataGridTemplateColumn);
            }
            else
            {
                DataGridEnemiesList.Columns.Clear();
                DataGridEnemiesList.Columns.Add(TryFindResource("EnemiesNameColumn") as DataGridTemplateColumn);
                DataGridEnemiesList.Columns.Add(TryFindResource("EnemiesStatisticsColumn") as DataGridTemplateColumn);
                DataGridEnemiesList.Columns.Add(TryFindResource("EnemiesTagColumn") as DataGridTemplateColumn);
            }
        }

        private void ForceUpdateDataGridColumnWidth()
        {
            foreach (DataGridColumn col in DataGridAlliesList.Columns)
            {
                col.Width = 0;
            }
            foreach (DataGridColumn col in DataGridEnemiesList.Columns)
            {
                col.Width = 0;
            }
            DataGridAlliesList.UpdateLayout();
            DataGridEnemiesList.UpdateLayout();
            foreach (DataGridColumn col in DataGridAlliesList.Columns)
            {
                col.Width = DataGridLength.Auto;
            }
            foreach (DataGridColumn col in DataGridEnemiesList.Columns)
            {
                col.Width = DataGridLength.Auto;
            }
        }

        internal static void ApplyEncounterDefault(Properties.Settings settings)
        {
            // Older releases persisted the former default even when the user never opened settings.
            if (settings.EncounterDefaultApplied) return;
            settings.RecordEncounters = true;
            settings.EncounterDefaultApplied = true;
        }

        public MainWindow() : this(isolatedPreview: false) { }

        internal MainWindow(bool isolatedPreview)
        {
            InitializeComponent();
            SourceInitialized += (_, _) => App.ThemeCaption(this);

            if (Properties.Settings.Default.DebugMode)
            {
                LogUtils.SetLogLevel(log4net.Core.Level.Debug);
            }
            else
            {
                LogUtils.SetLogLevel(log4net.Core.Level.Info);
            }

            LogUtils.WriteDebug("Debug Mode");
            LogUtils.WriteInfo($"SoftwareVersion: {ApplicationUpdate.Current}");
            LogUtils.WriteInfo($"SoftwareDate: {Properties.Settings.Default.SoftwareDate}");

            LogUtils.WriteInfo($"OS Version: {Environment.OSVersion.VersionString}");
            Version currentVersion = Environment.OSVersion.Version;
            if (currentVersion.CompareTo(new Version("6.2")) < 0)
            {
                LogUtils.WriteInfo($"OS is Windows 7 or earlier. Some emoji chars may be displayed incorrectly.");
            }

            if (!isolatedPreview && !Properties.Settings.Default.SettingsUpgradeDone)
            {
                LogUtils.WriteInfo($"Settings Upgrade Done");
                Properties.Settings.Default.Upgrade();
                Properties.Settings.Default.SettingsUpgradeDone = true;
            }

            if (!isolatedPreview) ApplyEncounterDefault(Properties.Settings.Default);

            //solve old version settings migration problem
            try
            {
                LanguageExt.GetLanguageByName(Properties.Settings.Default.Language);
            }
            catch
            {
                Properties.Settings.Default.Language = LanguageExt.GetNameByLanguage(Models.Language.AUTO);
            }

            try
            {
                LanguageExt.GetLanguageByName(Properties.Settings.Default.ShipNameLanguage);
            }
            catch
            {
                Properties.Settings.Default.ShipNameLanguage = LanguageExt.GetNameByLanguage(Models.Language.AUTO);
            }

            try
            {
                ServerExt.GetServerByName(Properties.Settings.Default.Server);
            }
            catch
            {
                Properties.Settings.Default.Server = ServerExt.GetNameByServer(Server.AUTO);
            }

            try
            {
                ServerExt.GetServerByName(Properties.Settings.Default.SecondaryServer);
            }
            catch
            {
                Properties.Settings.Default.SecondaryServer = ServerExt.GetNameByServer(Server.RU);
            }

            if (!isolatedPreview)
            {
                Properties.Settings.Default.Save();
                ((App)Application.Current).WindowPlace.Register(this);
            }

            NotificationMessageUtils.InitializeNotificationMessageDataGrid(DataGridNotificationMessages);
            NotificationMessageUtils.NotificationMessageCollection.CollectionChanged += (_, _) =>
                StatusLine.Text = NotificationMessageUtils.NotificationMessageCollection.LastOrDefault()?.Message ?? "";
            NetworkUtils.InitializeHttpClient();

            SwitchLanguage(LanguageExt.GetLanguageByName(Properties.Settings.Default.Language));
            if (Properties.Settings.Default.RecordEncounters)
                NotificationMessageUtils.CreateMessage(MessageType.INFO, FindResource("EncounterRecordingNotice") as string);
            ApplyTheme();
            RefreshPresentation();
            ExportButton.IsEnabled = false;
            SetPage(true);
            DataContextChanged += (_, args) =>
            {
                RefreshCurrentReplaySummary(reset: true);
                SwitchWinrateChartType(Properties.Settings.Default.WinrateChartType);
                if (!isolatedPreview)
                {
                    _ = LoadCareerRatings(args.NewValue as Battlefield);
                    _ = LoadClanBattleStars(args.NewValue as Battlefield);
                }
            };
            if (isolatedPreview) return;

            var args = Environment.GetCommandLineArgs();
            if (args.Length == 2 && File.Exists(args[1]) &&
                (Path.GetExtension(args[1]).Equals(".wowsreplay", StringComparison.OrdinalIgnoreCase) ||
                 Path.GetExtension(args[1]).Equals(".json", StringComparison.OrdinalIgnoreCase)))
                ContentRendered += async (_, _) => await OpenSelectedMatch(args[1]);
            Loaded += (_, _) =>
            {
                RefreshShipCatalog();
                StartAutomaticReplayLookup();
                StartUpdateChecks();
                StartFavoriteSnapshots();
                if (args.Contains(ApplicationUpdate.InstalledArgument, StringComparer.Ordinal) ||
                    args.Contains(ApplicationUpdate.FailedArgument, StringComparer.Ordinal))
                {
                    try { GameStartup.ResumeConfiguredWatcher(Properties.Settings.Default.GamePath); }
                    catch (Exception ex) when (GameStartup.IsConfigurationError(ex))
                    { LogUtils.WriteError("Restart game startup monitor", ex); }
                }
            };
            ContentRendered += StartUsageReporting;

            DispatcherTimer timer = new()
            {
                Interval = TimeSpan.FromSeconds(1)
            };
            // Wake up on a new roster without increasing the idle polling rate.
            arenaWatcher.Changed += () => Dispatcher.InvokeAsync(CheckArena);
            timer.Tick += (_, _) =>
            {
                if (DateTime.UtcNow >= nextCatalogCheck) RefreshShipCatalog();
                RefreshCurrentReplaySummary();
                CheckArena();
            };
            Closed += (_, _) => { timer.Stop(); arenaWatcher.Dispose(); rosterHistory.Cancel(); liveRequest?.Cancel(); careerRatingRequest?.Cancel(); clanStarRequest?.Cancel(); };
            timer.Start();
            LogUtils.WriteInfo("Timer Start");
        }

        private readonly RosterHistory rosterHistory = new();
        private DateTimeOffset recordNewReplaysFrom = DateTimeOffset.Now;
        private readonly ArenaWatcher arenaWatcher = new();
        private bool checkingArena;
        private CancellationTokenSource? liveRequest;
        private string? lastOpenedBattle;

        private async void StartUsageReporting(object? sender, EventArgs e)
        {
            ContentRendered -= StartUsageReporting;
            if (UsageReporting.Service is not Uri service) return;

            using var stop = new CancellationTokenSource();
            Closed += (_, _) => stop.Cancel();
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(1), stop.Token);
                await UsageReporting.RunAsync(service, stop.Token);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }

        private DateTime nextCatalogCheck;
        private Task catalogUpdate = Task.CompletedTask;

        private async void RefreshShipCatalog()
        {
            nextCatalogCheck = DateTime.UtcNow.AddMinutes(1);
            var before = TestShips.Current;
            catalogUpdate = TestShips.RefreshAsync(Properties.Settings.Default.GamePath);
            await catalogUpdate;
            if (IsLoaded && !ReferenceEquals(before, TestShips.Current))
                RefreshCurrentReplaySummary(reset: true);
        }

        private async void CheckArena()
        {
            if (!IsLoaded || checkingArena) return;
            arenaWatcher.SetGamePath(Properties.Settings.Default.GamePath);
            if (!arenaWatcher.ScanDue()) return;

            checkingArena = true;
            string? path;
            try { path = await Task.Run(() => arenaWatcher.FindLatest(onlyNew: true)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; }
            finally { checkingArena = false; }

            if (!IsLoaded || path == null) return;
            if (activeArchive == null)
                await ReadPlayersListAndGetDataFromServer(path, live: true);
            else if (Properties.Settings.Default.RecordEncounters)
                await ReadPlayersListAndGetDataFromServer(path, live: true, watchOnly: true);
        }

        internal async Task<ReplayStatsClient.RosterResult> QueryLiveRoster(JArray roster, Server primary,
            Server? secondary, string matchGroup, DateTimeOffset start, CancellationToken token)
        {
            // Keep incomplete rows in the grids only. History, charts, exports and encounter
            // tracking consume the completed result once, never a snapshot of pending players.
            var slots = roster.OfType<JObject>().Select(v => ReplayStatsClient.RosterPlayer(v, primary, secondary)).ToList();
            var preview = new Battlefield(matchGroup, start, slots);
            var allies = new ObservableCollection<Player>(preview.Allies);
            var enemies = new ObservableCollection<Player>(preview.Enemies);
            var left = new { Allies = allies };
            var right = new { Enemies = enemies };
            var progress = new Progress<(int Index, Player Player)>(row =>
            {
                if (token.IsCancellationRequested || !ReferenceEquals(DataGridAlliesList.DataContext, left)) return;
                var slot = slots[row.Index];
                var team = slot.Relation is "0" or "1" ? allies : enemies;
                var player = row.Player;
                player.ShipName = slot.ShipName;
                player.ShipType = slot.ShipType;
                player.ShipTier = slot.ShipTier;
                team[team.IndexOf(slot)] = player;
                slots[row.Index] = player;
            });

            DataContext = null;
            ExportButton.IsEnabled = false;
            DataGridAlliesList.DataContext = left;
            DataGridEnemiesList.DataContext = right;
            try
            {
                var lookup = replayLookupClient.QueryRoster(roster, primary, secondary, true, token, progress: progress);
                // Overlap the PR benchmark refresh with the short roster requests.
                if (slots.Any(p => WoWsNumbers.IsPlayer(p.Name))) _ = PersonalRating.Expected();
                return await lookup;
            }
            finally
            {
                if (ReferenceEquals(DataGridAlliesList.DataContext, left))
                {
                    DataGridAlliesList.ClearValue(DataContextProperty);
                    DataGridEnemiesList.ClearValue(DataContextProperty);
                }
            }
        }

        private async Task ReadPlayersListAndGetDataFromServer(string filename, bool live = false, bool watchOnly = false)
        {
            using var request = new CancellationTokenSource();
            if (!watchOnly)
            {
                liveRequest?.Cancel();
                liveRequest = request;
                BtnRefresh.IsEnabled = false;
                BtnOpen.IsEnabled = false;
            }
            var token = request.Token;
            try
            {
                var settings = Properties.Settings.Default;
                var server = ServerExt.GetServerByName(settings.Server);
                if (server == Server.AUTO)
                    server = await Task.Run(() => ServerExt.AutoDetectServer(Path.Combine(settings.GamePath, "profile", "clientrunner.log")), token);
                var apiType = APITypeExt.GetAPITypeByName(settings.APITypeSelection);
                var arena = await Task.Run(() => FileUtils.ReadTempArenaInfoFile(filename), token);
                string matchGroup = ReplayCatalog.MatchGroup(arena);
                Server? secondary = ResolveRosterSecondaryServer(matchGroup, server);
                var roster = (JArray)arena["vehicles"]!;
                if (!DateTimeOffset.TryParseExact((string?)arena["dateTime"], "dd.MM.yyyy HH:mm:ss",
                    CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var start))
                    throw new FileFormatException("FileFormatIncorrect");

                if (watchOnly)
                {
                    if (!settings.RecordEncounters || !RosterHistory.IsRecent(start, DateTimeOffset.Now)) return;
                    var lookup = await replayLookupClient.QueryRoster(roster, server, secondary,
                        includeShipStats: false, token, background: true);
                    if (settings.RecordEncounters && IsLoaded) _ = rosterHistory.Record(lookup.Players, start);
                    return;
                }

                token.ThrowIfCancellationRequested();
                NotificationMessageUtils.CreateMessage(MessageType.INFO, FindResource("NotificationMessageRetrivingData") as string);
                bool useWg = server is not (Server.RU or Server.CN) && secondary is not (Server.RU or Server.CN) &&
                    (apiType == APIType.WG_PUBLIC_WITH_YUYUKO_PROXY ||
                     apiType == APIType.WG_PUBLIC && !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("WATER_QUALITY_WG_APP_ID")));
                List<Player>? players = null;
                bool complete = false;
                if (useWg)
                {
                    bool proxy = apiType == APIType.WG_PUBLIC_WITH_YUYUKO_PROXY;
                    var primary = ApiUtils.WgPublicApiGetPlayersStatistics(roster.Count, secondary.HasValue ? 1 : 0,
                        arena, server, proxy, token);
                    var sides = secondary is Server other
                        ? await Task.WhenAll(primary, ApiUtils.WgPublicApiGetPlayersStatistics(roster.Count, 2, arena, other, proxy, token))
                        : new[] { await primary };
                    if (sides.All(side => side != null))
                    {
                        players = sides.SelectMany(side => side!).ToList();
                        complete = players.All(player => !WoWsNumbers.IsPlayer(player.Name) || player.IsHidden ||
                            player.HasAccountStatistics && player.ShipBattles >= 0);
                    }
                    else LogUtils.WriteInfo($"Roster provider unavailable ({apiType}); trying Vortex.");
                }
                if (players == null)
                {
                    useWg = false;
                    var result = live && activeArchive == null
                        ? await QueryLiveRoster(roster, server, secondary, matchGroup, start, token)
                        : await replayLookupClient.QueryRoster(roster, server, secondary, includeShipStats: true, token);
                    players = result.Players;
                    complete = result.Complete;
                }

                token.ThrowIfCancellationRequested();
                if (live && settings.RecordEncounters) _ = rosterHistory.Record(players, start);
                var battle = new Battlefield(matchGroup, start, players);
                if (!complete)
                {
                    int resolvedAllies = battle.Allies.Count(player => player.IsHidden || player.HasAccountStatistics);
                    int resolvedEnemies = battle.Enemies.Count(player => player.IsHidden || player.HasAccountStatistics);
                    LogUtils.WriteInfo($"Partial roster ({(useWg ? apiType.ToString() : "VORTEX")}, {matchGroup}): " +
                        $"allies {server} {resolvedAllies}/{battle.Allies.Count}, enemies {secondary ?? server} {resolvedEnemies}/{battle.Enemies.Count}");
                }
                lastOpenedBattle = filename;
                activeArchive = null;
                HistoryMatchBanner.Visibility = Visibility.Collapsed;
                DataContext = battle;
                ExportButton.IsEnabled = true;
                var clanLookup = LoadClanColors(battle, Server.AUTO, historical: false);
                var strikesLookup = LoadDevastatingStrikes(battle, token);
                TxtOutputText.Text = TextUtils.GenerateGeneralStatisticsOutputText(battle);
                if (settings.OutputTextAutoCopy && settings.OutputTextUnlock) Clipboard.SetDataObject(TxtOutputText.Text);
                SwitchSorting(settings.PlayerListSortBy);
                SwitchWinrateChartType(settings.WinrateChartType);

                await Task.WhenAll(clanLookup, strikesLookup);
                // Capture a completed result before writing history off the UI thread.
                var saved = CreateHistoryRecord(battle, (string?)arena["mapDisplayName"] ?? "");
                await Task.Run(() => HistoryStore.Save(saved));
                if (!token.IsCancellationRequested)
                    NotificationMessageUtils.CreateMessage(MessageType.INFO, FindResource(complete ? "NotificationMessageDataRetrieved" : "ReplayStatsPartial") as string);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex)
            {
                if (token.IsCancellationRequested) return;
                LogUtils.WriteError("Match lookup", ex);
                if (watchOnly) return;
                string key = ex.Message switch
                {
                    "FileFormatIncorrect" => "NotificationMessageFileError",
                    "ServerAutoDetectionFailed" => "NotificationMessageServerAutoDetectionFailed",
                    "HttpRequestFailed" => "NotificationMessageConnectionError",
                    _ => "NotificationMessageOtherError"
                };
                NotificationMessageUtils.CreateMessage(MessageType.ERROR, FindResource(key) as string);
            }
            finally
            {
                if (ReferenceEquals(liveRequest, request))
                {
                    liveRequest = null;
                    BtnRefresh.IsEnabled = BtnOpen.IsEnabled = true;
                }
            }
        }

        private static Server? ResolveRosterSecondaryServer(string matchGroup, Server primary)
        {
            var settings = Properties.Settings.Default;
            return settings.SecondaryServerEnabled
                ? ReplayCatalog.RosterSecondaryServer(matchGroup, primary, WoWsNumbers.ReadServer(settings.SecondaryServer))
                : null;
        }

        private CancellationTokenSource? clanStarRequest;

        private async Task<int> LoadClanBattleStars(Battlefield? battle, bool refresh = false)
        {
            clanStarRequest?.Cancel();
            if (battle == null || !Properties.Settings.Default.ShowClanBattleStar) return 0;
            using var request = new CancellationTokenSource();
            clanStarRequest = request;
            try
            {
                bool archived = battle.BattleType == "history";
                if (archived && !refresh) await Task.Delay(180, request.Token);
                var lookup = !archived ? null : refresh ? new ReplayStatsClient() : replayLookupClient;
                return await ClanBattles.Load(battle.Allies.Concat(battle.Enemies), request.Token, lookup, refresh);
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested) { return 0; }
            finally { if (ReferenceEquals(clanStarRequest, request)) clanStarRequest = null; }
        }

        private CancellationTokenSource? careerRatingRequest;

        private async Task LoadCareerRatings(Battlefield? battle)
        {
            careerRatingRequest?.Cancel();
            if (battle == null) return;
            using var request = new CancellationTokenSource();
            careerRatingRequest = request;
            try
            {
                var players = battle.Allies.Concat(battle.Enemies).Where(player => player.CareerRating == null &&
                    !player.IsHidden && player.Server != Server.AUTO && player.Battles != 0 &&
                    WoWsNumbers.IsPlayer(player.Name)).ToArray();
                if (players.Length == 0) return;
                var expected = await PersonalRating.Expected().WaitAsync(request.Token);
                await Task.WhenAll(players.Select(async player =>
                {
                    var rating = await replayLookupClient.QueryCareerRating(player.Server, player.Name, player.ID,
                        player.Battles > 0 ? (long)player.Battles : null, expected, request.Token);
                    if (!request.IsCancellationRequested) player.CareerRating = rating;
                }));
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested) { }
            finally { if (ReferenceEquals(careerRatingRequest, request)) careerRatingRequest = null; }
        }

        private async Task LoadDevastatingStrikes(Battlefield battle, CancellationToken token = default)
        {
            var settings = Properties.Settings.Default;
            if (!settings.ShowDevastatingStrikes) return;

            Server archiveServer = activeArchive is MatchEntry entry ? ResolveArchiveServer(entry) : Server.AUTO;

            await Task.WhenAll(battle.Allies.Concat(battle.Enemies)
                .Where(player => !player.IsHidden && player.DevastatingStrikeCount == null &&
                    !string.IsNullOrWhiteSpace(player.Name) && !player.Name.StartsWith(":"))
                .Select(async player =>
                {
                    var server = player.Server == Server.AUTO ? archiveServer : player.Server;
                    if (server is Server.ASIA or Server.EU or Server.NA or Server.CN or Server.RU)
                        player.DevastatingStrikeCount = await replayLookupClient.QueryDevastatingStrikes(player, server, token);
                }));
        }

        private void BtnConfig_Click(object sender, RoutedEventArgs e)
        {
            ConfigWindow configWindow = new()
            {
                Owner = this
            };
            var settings = Properties.Settings.Default;
            string previousGamePath = settings.GamePath;
            bool wasDeveloper = settings.DeveloperMode;
            bool wasShowingStars = settings.ShowClanBattleStar;
            bool wasShowingDevastatingStrikes = settings.ShowDevastatingStrikes;
            string previousLanguage = settings.Language;
            bool wasRecording = settings.RecordEncounters;
            if (configWindow.ShowDialog() != true) return;
            if (previousGamePath != settings.GamePath) RefreshShipCatalog();
            if (wasDeveloper != settings.DeveloperMode) RefreshCurrentReplaySummary(reset: true);
            if (!settings.RecordEncounters) rosterHistory.Cancel();
            else if (!wasRecording) recordNewReplaysFrom = DateTimeOffset.Now;
            if (previousLanguage != settings.Language)
                SwitchLanguage(LanguageExt.GetLanguageByName(settings.Language));
            ApplyAppearance();
            RefreshPresentation();
            if (wasShowingStars != settings.ShowClanBattleStar)
                _ = LoadClanBattleStars(DataContext as Battlefield);
            if (!wasShowingDevastatingStrikes && DataContext is Battlefield battle)
                _ = LoadDevastatingStrikes(battle);
            if (!Properties.Settings.Default.OverviewLayout) ForceUpdateDataGridColumnWidth();
        }

        private void ComboBoxLanguage_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            Properties.Settings.Default.Language = ComboBoxLanguage.SelectedValue.ToString()!;
            Properties.Settings.Default.Save();
            SwitchLanguage(LanguageExt.GetLanguageByName(Properties.Settings.Default.Language));
            ApplyAppearance();
            RefreshPresentation();
        }

        private async void BtnRefresh_Click(object sender, RoutedEventArgs e)
        {
            arenaWatcher.SetGamePath(Properties.Settings.Default.GamePath);
            string? latestFileName;
            try { latestFileName = await Task.Run(() => arenaWatcher.FindLatest(onlyNew: false)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                LogUtils.WriteError("Read match directory", ex);
                return;
            }
            if (latestFileName != null)
            {
                await ReadPlayersListAndGetDataFromServer(latestFileName, live: true);
            }
            else if (lastOpenedBattle != null && File.Exists(lastOpenedBattle))
                await ReadPlayersListAndGetDataFromServer(lastOpenedBattle);
            else
                NotificationMessageUtils.CreateMessage(MessageType.INFO, FindResource("NoBattleToRefresh") as string);
        }

        private async void BtnOpen_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "World of Warships (*.wowsreplay;*.json)|*.wowsreplay;*.json" };
            if (dialog.ShowDialog(this) == true) await OpenSelectedMatch(dialog.FileName);
        }

        internal async Task OpenSelectedMatch(string path)
        {
            if (string.Equals(Path.GetExtension(path), ".wowsreplay", StringComparison.OrdinalIgnoreCase))
                ShowBattleReport(this, null, path);
            else
                await ReadPlayersListAndGetDataFromServer(path);
        }

        private async void Roster_DoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (e.ClickCount != 2 || e.ChangedButton != System.Windows.Input.MouseButton.Left ||
                sender is not DataGrid grid || FindPlayerRow(e.OriginalSource as DependencyObject, grid) is not DataGridRow row)
                return;

            var owner = Window.GetWindow(grid) ?? this;
            e.Handled = true;
            if (row.Item is Player player)
                await OpenWoWsNumbers(owner, player.Name, player.ID, player.Server);
            else if (row.Item is HistoryPlayer history)
                await OpenWoWsNumbers(owner, history.PlayerName, history.AccountId, history.AccountServer);
        }

        private static DataGridRow? FindPlayerRow(DependencyObject? source, DataGrid grid)
        {
            while (source != null && !ReferenceEquals(source, grid))
            {
                if (source is DataGridRow row && ReferenceEquals(ItemsControl.ItemsControlFromItemContainer(row), grid))
                    return row;
                source = source switch
                {
                    Visual or System.Windows.Media.Media3D.Visual3D => VisualTreeHelper.GetParent(source),
                    FrameworkContentElement content => content.Parent,
                    _ => LogicalTreeHelper.GetParent(source),
                };
            }
            return null;
        }

        private async void ContextMenuCheckOnWoWSNumbers_Click(object sender, RoutedEventArgs e)
        {
            if (sender is MenuItem { DataContext: Player player })
                await OpenWoWsNumbers(this, player.Name, player.ID, player.Server);
        }

        private readonly HashSet<(Server Server, string Name)> openingProfiles = new();

        private async Task OpenWoWsNumbers(Window owner, string name, string? accountId, Server server)
        {
            if (!WoWsNumbers.IsPlayer(name) || !openingProfiles.Add((server, name))) return;
            try
            {
                if (!WoWsNumbers.IsSupported(server))
                {
                    ShowProfileMessage(server == Server.AUTO ? "WoWsNumbersServerUnknown" : "WoWsNumbersServerUnavailable");
                    return;
                }

                accountId = WoWsNumbers.AccountId(accountId);
                if (accountId == null)
                {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
                    accountId = await replayLookupClient.LookupAccountId(server, name, timeout.Token);
                }
                if (!owner.IsLoaded) return;

                if (WoWsNumbers.Profile(server, name, accountId) is Uri page)
                    using (Process.Start(new ProcessStartInfo(page.AbsoluteUri) { UseShellExecute = true })) { }
                else
                    ShowProfileMessage("WoWsNumbersPlayerNotFound");
            }
            catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or OperationCanceledException or
                Newtonsoft.Json.JsonException or System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                LogUtils.WriteError("Open WoWS Numbers profile", ex);
                ShowProfileMessage("WoWsNumbersOpenFailed");
            }
            finally { openingProfiles.Remove((server, name)); }

            void ShowProfileMessage(string key)
            {
                if (owner.IsLoaded)
                    MessageBox.Show(owner, T(key), "WoWS Numbers", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }

        private void ContextMenuCheckOnWoWSOfficialSite_Click(object sender, RoutedEventArgs e)
        {
            MenuItem? menu = sender as MenuItem;
            Player? p = menu!.DataContext as Player;
            Process.Start("explorer.exe", $"https://profile.{ServerExt.GetFullUrlStringByServer(p!.Server)}/statistics/{p.ID}/");
        }

        private void BtnScreenshot_Click(object sender, RoutedEventArgs e)
        {
            int gridH = (int)MainWindowGrid.ActualHeight;
            int gridW = (int)MainWindowGrid.ActualWidth;
            RenderTargetBitmap bitmap = new(gridW, gridH, 96, 96, PixelFormats.Default);
            Rect rect = new(0, 0, gridW, gridH);
            DrawingVisual drawingVisual = new();
            using (DrawingContext drawingContext = drawingVisual.RenderOpen())
            {
                drawingContext.DrawRectangle(Background, null, rect);
            }
            bitmap.Render(drawingVisual);
            bitmap.Render(MainWindowGrid);
            PngBitmapEncoder encoder = new();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            string datetimestr = DateTimeOffset.Now.ToString("yyyyMMdd_HHmmss_ffff");
            string filePath = $@".\Screenshot\{datetimestr}.png";
            try
            {
                Directory.CreateDirectory(@".\Screenshot\");
                using FileStream fs = new(filePath, FileMode.Create);
                encoder.Save(fs);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                LogUtils.WriteError("Save screenshot", ex);
                MessageBox.Show(this, ex.Message, T("BtnScreenshot"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            NotificationMessageUtils.CreateMessage(MessageType.INFO, $"{FindResource("NotificationMessageScreenshotIsSavedTo") as string}{filePath}{FindResource("NotificationMessagePeriod") as string}");
        }

        //drag and drop a replay file on the window to open it
        private async void Window_Drop(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                object? files = e.Data.GetData(DataFormats.FileDrop);
                if (files is not null)
                {
                    if ((files as string[])!.Length == 1)
                    {
                        await OpenSelectedMatch((files as string[])![0]);
                    }
                }
            }
        }

        private void ContextMenuCopyPlayerStatistics_Click(object sender, RoutedEventArgs e)
        {
            MenuItem? menu = sender as MenuItem;
            Player? p = menu!.DataContext as Player;
            Clipboard.SetDataObject(TextUtils.GenerateParticularPlayerStatisticsOutputText(p!));
        }

        private void ComboBoxChartType_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            Properties.Settings.Default.WinrateChartType = Convert.ToInt32(ComboBoxChartType.SelectedValue);
            Properties.Settings.Default.Save();
            SwitchWinrateChartType(Properties.Settings.Default.WinrateChartType);
        }

        private void ComboBoxMirrored_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            Properties.Settings.Default.OverviewLayout = (string)ComboBoxMirrored.SelectedValue == "Overview";
            if (!Properties.Settings.Default.OverviewLayout)
                Properties.Settings.Default.EnemiesDisplayMirrored = Convert.ToBoolean(ComboBoxMirrored.SelectedValue);
            Properties.Settings.Default.Save();
            RefreshDataGridColumns(Properties.Settings.Default.EnemiesDisplayMirrored);
        }

        private void ComboBoxSortBy_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            Properties.Settings.Default.PlayerListSortBy = Convert.ToInt32(ComboBoxSortBy.SelectedValue);
            Properties.Settings.Default.Save();
            SwitchSorting(Properties.Settings.Default.PlayerListSortBy);
        }

        private void ComboBoxPlayerNamesVisibility_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            Properties.Settings.Default.PlayerNamesVisibility = Convert.ToBoolean(ComboBoxPlayerNamesVisibility.SelectedValue);
            Properties.Settings.Default.Save();

            //force the datagrid to refresh. a dumb way but it works
            object tmpDataContext = this.DataContext;
            this.DataContext = null;
            this.DataContext = tmpDataContext;
        }

    }
}
