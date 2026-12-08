using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using ApeRadar.Models;
using ApeRadar.Utils;
using LiveChartsCore;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using LiveChartsCore.SkiaSharpView.WPF;
using Newtonsoft.Json.Linq;
using SkiaSharp;

namespace ApeRadar
{
    partial class MainWindow
    {
        private static readonly Lazy<ResourceDictionary> EnglishReportText = new(() =>
            LanguageExt.GetResourceDictionaryByLanguage(Models.Language.EN_US));
        private static string R(string key) => (string)EnglishReportText.Value[key];

        private async void StartFavoriteSnapshots()
        {
            using var stop = new CancellationTokenSource();
            void Stop(object? sender, EventArgs args) => stop.Cancel();
            Closed += Stop;
            using var timer = new PeriodicTimer(TimeSpan.FromHours(1));
            try
            {
                do
                {
                    PlayerReports.Favorite[] favorites;
                    try
                    {
                        var day = DateOnly.FromDateTime(DateTime.Today);
                        favorites = await Task.Run(() => PlayerReports.Favorites(uncheckedOn: day), stop.Token);
                    }
                    catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or System.IO.IOException or UnauthorizedAccessException)
                    {
                        LogUtils.WriteError("Read tracked favorite players", ex);
                        continue;
                    }
                    foreach (var favorite in favorites)
                    {
                        stop.Token.ThrowIfCancellationRequested();
                        try
                        {
                            var account = await replayLookupClient.QueryAccountTotals(favorite.Region, favorite.Name, stop.Token,
                                includeIdentity: false);
                            var observed = DateTimeOffset.Now;
                            if (account is { Hidden: false })
                                await Task.Run(() => PlayerReports.Capture(favorite.Region, account, observed), stop.Token);
                            await Task.Run(() => PlayerReports.MarkChecked(favorite, DateOnly.FromDateTime(observed.LocalDateTime)), stop.Token);
                        }
                        catch (Exception ex) when (!stop.IsCancellationRequested &&
                            ex is System.Net.Http.HttpRequestException or OperationCanceledException or Newtonsoft.Json.JsonException or
                                Microsoft.Data.Sqlite.SqliteException or System.IO.IOException or UnauthorizedAccessException)
                        { LogUtils.WriteError("Capture favorite Vortex stats", ex); }
                    }
                } while (await timer.WaitForNextTickAsync(stop.Token));
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            finally { Closed -= Stop; }
        }

        private sealed record HistoryAccount(string? Name, Server Region, string Label)
        {
            public bool Matches(MatchEntry entry) => Name == null ? !WoWsNumbers.IsPlayer(entry.PlayerName) :
                string.Equals(Name, entry.PlayerName, StringComparison.OrdinalIgnoreCase) && WoWsNumbers.ReadServer(entry.Region) == Region;
        }

        private sealed class HistoryEntryTemplates(DataTemplate match, DataTemplate day) : DataTemplateSelector
        {
            public override DataTemplate SelectTemplate(object item, DependencyObject container) => item is HistoryDay ? day : match;
        }

        private sealed class HistoryDay(string date, HistoryResults results, bool expanded, Action<HistoryDay> onClick)
        {
            public string Date => date;
            public HistoryResults Results => results;
            public bool IsExpanded { get; set; } = expanded;
            public bool IsHeader => true;
            public Action<HistoryDay> OnClick => onClick;
            public Brush OutcomeFill => Brushes.Transparent;
            public Geometry Arrow => Geometry.Parse(IsExpanded ? "M0,2 L4,6 L8,2" : "M2,0 L6,4 L2,8");
            public string DayLabel => $"{Date}  ({Results.Total})";
            public string ResultLabel => OutcomeCounts(Results);
            public string Headline => $"{DayLabel}  ·  {ResultLabel}";
            public string Rate => Results.Known == 0 ? "—" : $"({Results.Rate("0%")})";
            public Brush RateBrush => (Brush)Application.Current.FindResource(Results.WinRate switch
            {
                >= .5 => "HistoryRateWin",
                < .5 => "HistoryRateLoss",
                _ => "Muted"
            });
            public override string ToString() => Headline;
        }

        private void HistoryDay_Click(object sender, RoutedEventArgs args)
        {
            if (sender is Button { DataContext: HistoryDay day })
            {
                args.Handled = true;
                day.IsExpanded = !day.IsExpanded;
                day.OnClick(day);
            }
        }

        private static string OutcomeCounts(HistoryResults results)
        {
            string Format(string key, int value) => string.Format((string)Application.Current.FindResource(key), value);
            string text = $"{Format("HistoryWinsCount", results.Wins)} / {Format("HistoryLossesCount", results.Losses)}";
            if (results.Draws > 0) text += $" / {Format("HistoryDrawsCount", results.Draws)}";
            if (results.Unknown > 0) text += $" / {Format("HistoryUnknownCount", results.Unknown)}";
            return text;
        }

        private (TabItem Recent, TabItem Overall, Action<List<MatchEntry>> SetMatches)
            CreatePersonalHistory(Window window, TabControl tabs, ComboBox accountChoice, WrapPanel accountBar)
        {
            List<MatchEntry> matches = [];
            var recentPanel = new DockPanel();
            var overallPanel = new DockPanel();
            recentPanel.Background = overallPanel.Background = ReportCanvas;
            var recent = new TabItem { Header = R("PersonalRecent"), Content = recentPanel,
                HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
            var overall = new TabItem { Header = R("PersonalOverall"), Content = overallPanel,
                HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };

            var playerBar = new WrapPanel { Visibility = Visibility.Collapsed };
            accountBar.Children.Add(playerBar);
            playerBar.Children.Add(new Label { Content = R("PersonalOtherPlayer"), VerticalAlignment = VerticalAlignment.Center });
            var playerName = new TextBox { Width = 155, MaxLength = 32, VerticalAlignment = VerticalAlignment.Center };
            System.Windows.Automation.AutomationProperties.SetName(playerName, R("PersonalOtherPlayer"));
            playerBar.Children.Add(playerName);
            var otherRealm = Choice(playerBar, "PersonalServer", 84, english: true);
            otherRealm.ItemsSource = new[] { Server.ASIA, Server.EU, Server.NA };
            otherRealm.SelectedItem = Server.ASIA;
            Button PlayerButton(string label)
            {
                var button = new Button { Content = R(label), Margin = new Thickness(0, 0, 8, 0),
                    VerticalAlignment = VerticalAlignment.Center };
                playerBar.Children.Add(button);
                return button;
            }
            var findPlayer = PlayerButton("PersonalFindPlayer");
            var useLocal = PlayerButton("PersonalUseLocal");
            var favorites = Choice(playerBar, "PersonalFavorites", 150, english: true);
            favorites.DisplayMemberPath = nameof(PlayerReports.Favorite.Label);
            var favoriteButton = PlayerButton("PersonalSaveFavorite");
            favoriteButton.IsEnabled = false;
            var playerNote = new TextBlock { Foreground = ReportMuted, VerticalAlignment = VerticalAlignment.Center };
            playerBar.Children.Add(playerNote);
            HistoryAccount? other = null;
            ReplayStatsClient.AccountTotals? onlineTotals = null;
            string? profileId = null;
            DateTimeOffset onlineObservedAt = default;
            string onlineStatus = "PersonalQueryHint";
            OnlineRecent.Mode[]? onlineHistory = null;
            CancellationTokenSource? historyRequest = null;
            bool? onlineOverride = null;
            bool showingOnline = false;
            bool canSwitchSource = false;
            CancellationTokenSource? replayExperienceRequest = null;
            (string Account, int Days, int Matches)? replayExperienceKey = null;
            ReplayPostBattle.ParticipantExperience[] replayExperience = [];
            bool updatingFavorites = false;
            HistoryAccount? ReportAccount() => other ?? accountChoice.SelectedItem as HistoryAccount;
            bool IsStoreError(Exception ex) => ex is Microsoft.Data.Sqlite.SqliteException or System.IO.IOException or
                UnauthorizedAccessException or Newtonsoft.Json.JsonException;
            void ReadFavorites()
            {
                updatingFavorites = true;
                try { favorites.ItemsSource = PlayerReports.Favorites(); }
                catch (Exception ex) when (IsStoreError(ex))
                {
                    LogUtils.WriteError("Read favorite players", ex);
                    playerNote.Text = R("PersonalStorageFailed");
                }
                finally { updatingFavorites = false; }
            }
            void UpdateFavorite()
            {
                bool saved = other?.Name != null && favorites.ItemsSource is PlayerReports.Favorite[] list &&
                    list.Any(p => p.Region == other.Region && string.Equals(p.Name, other.Name, StringComparison.OrdinalIgnoreCase));
                favoriteButton.Content = R(saved ? "PersonalRemoveFavorite" : "PersonalSaveFavorite");
                favoriteButton.Tag = saved;
                favoriteButton.IsEnabled = saved || other != null && onlineTotals != null;
                useLocal.IsEnabled = other != null;
            }
            ReadFavorites();
            UpdateFavorite();

            var recentBar = Toolbar(recentPanel);
            recentBar.Margin = new Thickness(13, 12, 13, 6);
            var periods = Choice(recentBar, "PersonalPeriod", 126, english: true);
            var customPeriod = new ComboBoxItem { Content = R("PersonalSnapshotComparison"), Tag = -1,
                Visibility = Visibility.Collapsed };
            periods.ItemsSource = Enumerable.Range(1, 30).Select(days =>
                new ComboBoxItem { Content = string.Format(R("PersonalDays"), days), Tag = days })
                .Append(new ComboBoxItem { Content = R("PersonalAllRecorded"), Tag = 0 }).Append(customPeriod).ToArray();
            periods.MaxDropDownHeight = 360;
            periods.SelectedIndex = 6;
            var dateRange = new TextBlock { Foreground = ReportMuted, VerticalAlignment = VerticalAlignment.Center };
            recentBar.Children.Add(dateRange);
            var webRecent = new Button { Content = R("PersonalOnlineRecent"), Margin = new Thickness(10, 0, 0, 0),
                Visibility = Visibility.Collapsed, VerticalAlignment = VerticalAlignment.Center };
            recentBar.Children.Add(webRecent);
            var importIsac = new Button { Content = R("PersonalImportIsac"), Margin = new Thickness(10, 0, 0, 0),
                Visibility = Visibility.Collapsed, VerticalAlignment = VerticalAlignment.Center };
            recentBar.Children.Add(importIsac);
            var findSharedReplay = new Button { Content = R("PersonalFindSharedReplay"), Margin = new Thickness(8, 0, 0, 0) };
            var importSharedReplay = new Button { Content = R("PersonalImportSharedReplay"), Margin = new Thickness(8, 0, 0, 0) };
            recentBar.Children.Add(findSharedReplay);
            recentBar.Children.Add(importSharedReplay);
            var browseSnapshots = new Button { Content = R("PersonalSavedSnapshots"), Margin = new Thickness(10, 0, 0, 0),
                Visibility = Visibility.Collapsed, VerticalAlignment = VerticalAlignment.Center };
            recentBar.Children.Add(browseSnapshots);
            PlayerReports.SavedSnapshot? selectedSnapshot = null;
            var recentReport = Report(recentPanel, minimumHeightScale: .82);
            JObject? expected = null;
            bool expectedLoaded = false;
            bool expectedLoading = false;
            var recentClans = new Dictionary<HistoryAccount, (string? Tag, string? Color, ImageSource? Avatar)>();
            CancellationTokenSource? clanRequest = null;

            PersonalRating.Rating? RecentRating(MatchEntry[] records) => PersonalRating.Calculate(records
                .Select(entry => new PersonalRating.ShipResult(ShipId(entry), 1, entry.Outcome switch
                {
                    "win" => 1, "loss" or "draw" => 0, _ => -1
                }, entry.Damage, entry.Frags)), expected, records.Length);

            void RenderRecent()
            {
                if (tabs.SelectedItem != recent) return;
                recentReport.Children.Clear();
                dateRange.Text = "";
                importIsac.Visibility = browseSnapshots.Visibility =
                    other != null && onlineTotals is { Hidden: false } ? Visibility.Visible : Visibility.Collapsed;
                webRecent.Visibility = selectedSnapshot == null ? browseSnapshots.Visibility : Visibility.Collapsed;
                findSharedReplay.Visibility = importSharedReplay.Visibility = other != null && profileId != null && onlineTotals?.Hidden != true
                    ? Visibility.Visible : Visibility.Collapsed;
                showingOnline = canSwitchSource = false;
                if (other is { Name: string otherName } && periods.SelectedItem is ComboBoxItem { Tag: int otherDays })
                {
                    if (onlineTotals?.Hidden == true || profileId == null)
                    {
                        ReportText(recentReport, R(onlineStatus), 16);
                        return;
                    }
                    var avatar = recentClans.GetValueOrDefault(other).Avatar;
                    ReportIdentity(recentReport, otherName, other.Region, onlineTotals?.Clan, onlineTotals?.ClanColor, null, avatar, compact: true);
                    ReportText(recentReport, otherDays < 0 ? R("PersonalSnapshotComparison") : otherDays == 0 ? R("PersonalAllRecordedTitle") :
                        string.Format(R("PersonalRecentTitle"), otherDays), 34);
                    PlayerReports.Recent? report = null;
                    try
                    {
                        if (onlineTotals is { } current)
                            report = selectedSnapshot == null ? PlayerReports.Compare(other.Region, current, onlineObservedAt, otherDays) :
                                PlayerReports.CompareFrom(other.Region, current, onlineObservedAt, selectedSnapshot);
                    }
                    catch (Exception ex) when (IsStoreError(ex))
                    {
                        LogUtils.WriteError("Read recent player snapshots", ex);
                        playerNote.Text = R("PersonalStorageFailed");
                    }
                    if (selectedSnapshot == null && (report is null or { PartialWindow: true }) && onlineOverride != false)
                        LoadOnlineRecent();

                    var remote = onlineHistory == null || selectedSnapshot != null ? null :
                        OnlineRecent.Select(onlineHistory, DateOnly.FromDateTime(onlineObservedAt.LocalDateTime), otherDays);
                    canSwitchSource = report != null && remote != null;
                    showingOnline = remote != null && (report == null || (onlineOverride ?? OnlineRecent.PreferOnline(report, remote)));
                    webRecent.Content = canSwitchSource && showingOnline ? R("PersonalShowSnapshots") : R("PersonalOnlineRecent");
                    webRecent.IsEnabled = historyRequest == null || canSwitchSource;
                    if (selectedSnapshot == null) LoadReplayExperience(other, profileId, otherDays);
                    var firstDay = otherDays > 0 ? onlineObservedAt.LocalDateTime.Date.AddDays(1 - otherDays) : DateTime.MinValue;
                    var localSamples = replayExperience.Where(sample => sample.PlayedAt?.LocalDateTime >= firstDay).ToArray();
                    if (showingOnline && remote != null)
                    {
                        dateRange.Text = string.Format(R("PersonalOnlineAvailable"), ReportDates(remote.From, remote.To));
                        var extra = OnlineRecent.UncoveredReplays(remote, localSamples);
                        RenderOnlineRecent(recentReport, remote, expected, otherDays, replayExperience, extra);
                        ShowSupplementalExperience(recentReport, report, localSamples, replayExperienceRequest != null);
                        if (localSamples.Length == 0 && replayExperienceRequest == null && report?.Totals.Modes
                            .First(mode => mode.Mode == "pvp").Xp == null)
                            ReportText(recentReport, R("PersonalOnlineBxpUnavailable"), 12, "Muted");
                    }
                    else if (report != null && !(historyRequest != null && remote == null && report.PartialWindow &&
                        onlineOverride != false && report.Totals.Modes.First(mode => mode.Mode == "pvp").Battles == 0))
                    {
                        string fromFormat = report.HasTime ? HistoryResults.TimestampFormat : HistoryResults.DateFormat;
                        dateRange.Text = $"{report.From.ToString(fromFormat, CultureInfo.InvariantCulture)} – " +
                            report.To.ToString(HistoryResults.TimestampFormat, CultureInfo.InvariantCulture);
                        var samples = report.HasTime && selectedSnapshot == null ? replayExperience.Where(sample =>
                            sample.PlayedAt > report.From && sample.PlayedAt <= report.To).ToArray() : [];
                        RenderPlayerRecent(recentReport, report, expected, samples);
                        if (selectedSnapshot == null && (localSamples.Length > samples.Length ||
                            report.Totals.Modes.First(mode => mode.Mode == "pvp").Xp == null))
                            ShowSupplementalExperience(recentReport, null, localSamples, replayExperienceRequest != null);
                    }
                    else
                    {
                        ReportText(recentReport, R(selectedSnapshot != null ? "PersonalSnapshotIncompatible" :
                            historyRequest != null ? "PersonalLoadingOnlineHistory" : "PersonalNoPlayerSnapshot"), 15);
                        if (selectedSnapshot == null)
                            ShowSupplementalExperience(recentReport, null, localSamples, replayExperienceRequest != null);
                    }
                    return;
                }
                if (accountChoice.SelectedItem is not HistoryAccount { Name: string name } account ||
                    periods.SelectedItem is not ComboBoxItem { Tag: int days })
                {
                    ReportText(recentReport, R("PersonalNoAccount"), 16);
                    return;
                }

                var today = DateOnly.FromDateTime(DateTime.Today);
                var since = days > 0 ? today.AddDays(1 - days) : DateOnly.MinValue;
                var period = matches.Where(entry => entry.IsRandom && account.Matches(entry) &&
                    (days == 0 || entry.Day is DateOnly day && day >= since && day <= today)).ToArray();
                string todayLabel = today.ToString(HistoryResults.DateFormat, CultureInfo.InvariantCulture);
                if (days == 0)
                {
                    var dates = period.Select(entry => entry.Day).OfType<DateOnly>().ToArray();
                    if (dates.Length > 0)
                        dateRange.Text = $"{dates.Min().ToString(HistoryResults.DateFormat, CultureInfo.InvariantCulture)} – {dates.Max().ToString(HistoryResults.DateFormat, CultureInfo.InvariantCulture)}";
                }
                else dateRange.Text = since == today ? todayLabel :
                    $"{since.ToString(HistoryResults.DateFormat, CultureInfo.InvariantCulture)} – {todayLabel}";
                var counts = HistoryResults.Count(period.Select(entry => entry.Outcome));
                var clan = recentClans.GetValueOrDefault(account);
                ReportIdentity(recentReport, name, AccountRealm(account), clan.Tag, clan.Color, null, clan.Avatar, compact: true);
                ReportText(recentReport, days == 0 ? R("PersonalAllRecordedTitle") : string.Format(R("PersonalRecentTitle"), days), 34);
                if (period.Length == 0)
                {
                    ReportText(recentReport, R("PersonalNoRecent"), 15);
                    return;
                }
                var rating = RecentRating(period);
                RatingStrip(recentReport, rating);
                var damage = RecordedAverage(period.Select(entry => entry.Damage), counts.Total, "0");
                var frags = RecordedAverage(period.Select(entry => (double?)entry.Frags), counts.Total, "0.##");
                var planes = RecordedAverage(period.Select(entry => (double?)entry.Planes), counts.Total, "0.##");
                ReportMetrics(recentReport, counts.Total.ToString(), counts.Rate("0.##%"), damage, frags, planes);
                ReportSection(recentReport, R("PersonalByDivision"), compact: true);
                var divisionTable = ModeTable();
                divisionTable.ItemsSource = period.GroupBy(entry => entry.Division).OrderBy(group => group.Key ?? 4).Select(group =>
                {
                    var battles = group.ToArray();
                    var result = HistoryResults.Count(battles.Select(battle => battle.Outcome));
                    return new PersonalMode(DivisionLabel(group.Key), result.Total.ToString(),
                        RecordedAverage(battles.Select(battle => (double?)battle.Experience), result.Total, "0"),
                        RecentRating(battles)?.Label ?? "—", result.Rate("0.##%"),
                        RecordedAverage(battles.Select(battle => battle.Damage), result.Total, "0"),
                        RecordedAverage(battles.Select(battle => (double?)battle.Frags), result.Total, "0.##"),
                        RecordedAverage(battles.Select(battle => (double?)battle.Planes), result.Total, "0.##"));
                }).ToArray();
                recentReport.Children.Add(ReportTable(divisionTable));
                ReportSection(recentReport, R("PersonalByShip"), compact: true);
                var shipTable = StatsTable(("PersonalTier", nameof(RecentShip.Tier), .65), ("ColShip", nameof(RecentShip.Ship), 2.1),
                    ("ColBattles", nameof(RecentShip.Battles), 1), ("PersonalBaseXp", nameof(RecentShip.Xp), 1),
                    ("PersonalRating", nameof(RecentShip.Rating), 1), ("ColWR", nameof(RecentShip.WinRate), 1),
                    ("ColDmg", nameof(RecentShip.Damage), 1), ("PersonalFrags", nameof(RecentShip.Frags), 1),
                    ("PersonalPlanes", nameof(RecentShip.Planes), 1));
                shipTable.ItemsSource = period.GroupBy(entry => RosterOrdering.ShipKey(ShipId(entry), entry.RecordedShip))
                    .Select(ship =>
                    {
                        var battles = ship.ToArray();
                        var sample = battles.FirstOrDefault(entry => ShipId(entry) != null) ?? battles[0];
                        var results = HistoryResults.Count(battles.Select(entry => entry.Outcome));
                        string label = ShipInfoUtils.GetShipNameByID(ShipId(sample) ?? "-1", Models.Language.EN_US, sample.RecordedShip);
                        return new RecentShip(TierLabel(ShipInfoUtils.GetShipTierByID(ShipId(sample) ?? "")),
                            label, results.Total, RecordedAverage(battles.Select(entry => (double?)entry.Experience), battles.Length, "0"),
                            RecentRating(battles)?.Label ?? "—", results.Rate("0.##%"),
                            RecordedAverage(battles.Select(entry => entry.Damage), battles.Length, "0"),
                            RecordedAverage(battles.Select(entry => (double?)entry.Frags), battles.Length, "0.##"),
                            RecordedAverage(battles.Select(entry => (double?)entry.Planes), battles.Length, "0.##"));
                    }).OrderByDescending(ship => ship.Battles).ThenBy(ship => ship.Ship).ToArray();
                divisionTable.RowHeight = shipTable.RowHeight = 34;
                divisionTable.ColumnHeaderHeight = shipTable.ColumnHeaderHeight = 34;
                recentReport.Children.Add(ReportTable(shipTable));
                ReportText(recentReport, $"{counts.Wins}W / {counts.Losses}L / {counts.Draws}D" +
                    (counts.Unknown > 0 ? $" / {counts.Unknown} unknown" : ""), 12, "Muted");
                ReportText(recentReport, R("PersonalCoverage"), 12, "Muted");
            }

            async void LoadOnlineRecent()
            {
                if (tabs.SelectedItem != recent || other == null || onlineTotals?.Hidden == true || profileId is not string accountId ||
                    historyRequest != null || onlineHistory != null) return;
                using var request = new CancellationTokenSource();
                historyRequest = request;
                var today = DateOnly.FromDateTime(onlineObservedAt.LocalDateTime);
                try
                {
                    await Task.Yield();
                    var reports = await OnlineRecent.Load(accountId, today, request.Token, includeShips: false);
                    if (request.IsCancellationRequested || !window.IsLoaded) return;
                    onlineHistory = reports;
                    RenderRecent();
                    var detailed = await OnlineRecent.LoadShips(accountId, reports, today, request.Token);
                    if (!request.IsCancellationRequested && window.IsLoaded) onlineHistory = detailed;
                }
                catch (OperationCanceledException) when (request.IsCancellationRequested) { }
                catch (System.Text.RegularExpressions.RegexMatchTimeoutException ex)
                {
                    LogUtils.WriteError("Read online recent chart", ex);
                    if (!request.IsCancellationRequested) onlineHistory ??= [];
                }
                finally
                {
                    if (historyRequest == request)
                    {
                        historyRequest = null;
                        if (!request.IsCancellationRequested && window.IsLoaded) RenderRecent();
                    }
                }
            }

            async void LoadReplayExperience(HistoryAccount player, string id, int days)
            {
                if (player.Name is not string name) return;
                var key = (id, days, matches.Count);
                if (replayExperienceKey == key) return;
                replayExperienceRequest?.Cancel();
                replayExperienceKey = key;
                replayExperience = [];
                using var request = new CancellationTokenSource();
                replayExperienceRequest = request;
                var latest = onlineObservedAt.LocalDateTime;
                var earliest = days > 0 ? latest.Date.AddDays(-days - 1) : DateTime.MinValue;
                string gamePath = Properties.Settings.Default.GamePath;
                bool InRange(MatchEntry entry)
                {
                    var region = WoWsNumbers.ReadServer(entry.Region);
                    return (region == Server.AUTO || region == player.Region) &&
                        HistoryResults.Timestamp(entry.Stamp) is DateTime date && date >= earliest && date <= latest;
                }
                var paths = matches.Where(InRange)
                    .Select(entry => entry.LookupPath).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                try
                {
                    await Task.Yield();
                    var scores = await Task.Run(() =>
                    {
                        var current = ReplayCatalog.Scan(gamePath).Where(replay => HistoryResults.IsRandom(replay.MatchGroup) &&
                            HistoryResults.Timestamp(replay.Stamp) is DateTime stamp && stamp >= earliest && stamp <= latest).Select(replay => replay.Path);
                        var shared = ReplayCatalog.FromKnownFiles(SharedReplays.Paths()).Where(replay =>
                            HistoryResults.Timestamp(replay.Stamp) is DateTime stamp && stamp >= earliest && stamp <= latest)
                            .Select(replay => replay.Path);
                        var candidates = paths.Concat(current).Concat(shared).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                        return ReplayPostBattle.ReadRecentExperience(candidates, id, name, request.Token);
                    }, request.Token);
                    if (!request.IsCancellationRequested && window.IsLoaded) replayExperience = scores;
                }
                catch (OperationCanceledException) when (request.IsCancellationRequested) { }
                catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or ArgumentException)
                { LogUtils.WriteError("Read recent replay scoreboards", ex); }
                finally
                {
                    if (replayExperienceRequest == request)
                    {
                        replayExperienceRequest = null;
                        if (!request.IsCancellationRequested && window.IsLoaded) RenderRecent();
                    }
                }
            }

            void ResetOnlineRecent()
            {
                historyRequest?.Cancel();
                historyRequest = null;
                onlineHistory = null;
                onlineOverride = null;
                replayExperienceRequest?.Cancel();
                replayExperienceRequest = null;
                replayExperienceKey = null;
                replayExperience = [];
            }

            Server AccountRealm(HistoryAccount account) => account.Region != Server.AUTO ? account.Region :
                matches.Any(entry => string.Equals(entry.PlayerName, account.Name, StringComparison.OrdinalIgnoreCase) &&
                    WoWsNumbers.ReadServer(entry.Region) != Server.AUTO) ? Server.AUTO : ResolveConfiguredArchiveServer();

            async void LoadRating()
            {
                if (expectedLoading || expectedLoaded) return;
                expectedLoading = true;
                expected = await PersonalRating.Expected();
                expectedLoaded = expected != null;
                expectedLoading = false;
                if (window.IsLoaded) RenderRecent();
            }
            async void LoadRecentClan()
            {
                clanRequest?.Cancel();
                if (accountChoice.SelectedItem is not HistoryAccount { Name: string name } account ||
                    recentClans.ContainsKey(account) || !WoWsNumbers.IsSupported(AccountRealm(account))) return;
                using var request = new CancellationTokenSource();
                clanRequest = request;
                try
                {
                    var clan = await replayLookupClient.QueryClanIdentity(AccountRealm(account), name, request.Token);
                    if (request.IsCancellationRequested || !window.IsLoaded) return;
                    var avatar = await PlayerEmblem.Get(clan.Emblem).WaitAsync(request.Token);
                    if (request.IsCancellationRequested || !window.IsLoaded) return;
                    recentClans[account] = (clan.Tag, clan.Color, avatar);
                    RenderRecent();
                }
                catch (OperationCanceledException) when (request.IsCancellationRequested) { }
                finally { if (clanRequest == request) clanRequest = null; }
            }
            periods.SelectionChanged += (_, _) =>
            {
                onlineOverride = null;
                if (periods.SelectedItem != customPeriod)
                {
                    selectedSnapshot = null;
                    customPeriod.Visibility = Visibility.Collapsed;
                }
                RenderRecent();
            };

            var overallBar = Toolbar(overallPanel);
            overallBar.Margin = recentBar.Margin;
            var realms = Choice(overallBar, "PersonalServer", 112, english: true);
            realms.ItemsSource = new[] { Server.ASIA, Server.EU, Server.NA };
            var query = new Button { Content = R("PersonalQuery"), VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0) };
            overallBar.Children.Add(query);
            var link = new Button { Content = "WoWS Numbers", VerticalAlignment = VerticalAlignment.Center, IsEnabled = false };
            overallBar.Children.Add(link);
            var overallReport = Report(overallPanel);

            CancellationTokenSource? pending = null;
            bool choosingServer = false;
            bool attempted = false;
            void ResetOverall()
            {
                pending?.Cancel();
                attempted = false;
                profileId = null;
                link.IsEnabled = false;
                query.IsEnabled = ReportAccount() is { Name: not null } && realms.SelectedItem is Server;
                Status(ReportAccount() is not { Name: not null } ? "PersonalNoAccount" :
                    realms.SelectedItem == null ? "PersonalSelectServer" : "PersonalQueryHint");
            }
            void Status(string key)
            {
                overallReport.Children.Clear();
                ReportText(overallReport, R(key), 16);
            }
            async void QueryOverall()
            {
                if (!query.IsEnabled || ReportAccount() is not { Name: string name } ||
                    realms.SelectedItem is not Server server)
                    return;

                ResetOverall();
                using var request = new CancellationTokenSource();
                pending = request;
                attempted = true;
                query.IsEnabled = false;
                ResetOnlineRecent();
                onlineTotals = null;
                UpdateFavorite();
                onlineStatus = "PersonalLoading";
                RenderRecent();
                Status("PersonalLoading");
                try
                {
                    var expectedTask = PersonalRating.Expected();
                    var account = await replayLookupClient.QueryAccountTotals(server, name, request.Token);
                    if (request.IsCancellationRequested || !window.IsLoaded) return;
                    var observed = DateTimeOffset.Now;
                    profileId = account?.Id;
                    onlineTotals = account;
                    onlineObservedAt = observed;
                    onlineStatus = account?.Hidden == true ? "PersonalHidden" : "PersonalNotFound";
                    UpdateFavorite();
                    link.IsEnabled = profileId != null;
                    if (account == null || account.Hidden) { Status(onlineStatus); RenderRecent(); return; }
                    if (other != null)
                    {
                        try { await Task.Run(() => PlayerReports.Capture(server, account, observed), request.Token); }
                        catch (Exception ex) when (IsStoreError(ex))
                        {
                            LogUtils.WriteError("Save recent player snapshot", ex);
                            playerNote.Text = R("PersonalStorageFailed");
                        }
                        if (request.IsCancellationRequested || !window.IsLoaded) return;
                        RenderRecent();
                    }
                    RenderOverall(overallReport, name, server, account, expected, null);
                    var avatarTask = PlayerEmblem.Get(account.Emblem);
                    var reference = await expectedTask.WaitAsync(request.Token);
                    var avatar = await avatarTask.WaitAsync(request.Token);
                    if (!request.IsCancellationRequested && window.IsLoaded)
                    {
                        expected = reference ?? expected;
                        expectedLoaded = expected != null;
                        if (other != null)
                        {
                            recentClans[other] = (account.Clan, account.ClanColor, avatar);
                            RenderRecent();
                        }
                        RenderOverall(overallReport, name, server, account, expected, avatar);
                    }
                }
                catch (OperationCanceledException) when (request.IsCancellationRequested) { }
                catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or OperationCanceledException or
                    Newtonsoft.Json.JsonException or ArgumentException or InvalidCastException or OverflowException)
                {
                    LogUtils.WriteError("Personal battle statistics", ex);
                    if (!request.IsCancellationRequested)
                    {
                        onlineStatus = "PersonalQueryFailed";
                        Status(onlineStatus);
                        if (other != null)
                        {
                            try
                            {
                                var resolvedId = await replayLookupClient.LookupAccountId(server, name, request.Token);
                                if (request.IsCancellationRequested || !window.IsLoaded) return;
                                profileId = resolvedId;
                                onlineObservedAt = DateTimeOffset.Now;
                                link.IsEnabled = profileId != null;
                            }
                            catch (OperationCanceledException) when (request.IsCancellationRequested) { return; }
                            catch (Exception fallback) when (fallback is System.Net.Http.HttpRequestException or OperationCanceledException or
                                Newtonsoft.Json.JsonException or ArgumentException or InvalidCastException)
                            { LogUtils.WriteError("Resolve account for online recent history", fallback); }
                        }
                        RenderRecent();
                    }
                }
                finally
                {
                    if (pending == request)
                    {
                        pending = null;
                        query.IsEnabled = ReportAccount() is { Name: not null } && realms.SelectedItem is Server;
                    }
                }
            }
            void SwitchAccount()
            {
                choosingServer = true;
                if (ReportAccount() is { Name: not null } account)
                {
                    var server = AccountRealm(account);
                    realms.SelectedItem = WoWsNumbers.IsSupported(server) ? server : null;
                }
                else realms.SelectedIndex = -1;
                realms.IsEnabled = other == null;
                choosingServer = false;
                ResetOnlineRecent();
                onlineTotals = null;
                selectedSnapshot = null;
                if (periods.SelectedItem == customPeriod) periods.SelectedIndex = 6;
                customPeriod.Visibility = Visibility.Collapsed;
                onlineStatus = "PersonalQueryHint";
                UpdateFavorite();
                ResetOverall();
                RenderRecent();
                if (tabs.SelectedItem == overall || tabs.SelectedItem == recent && other != null) QueryOverall();
                if (tabs.SelectedItem == recent && other == null) LoadRecentClan();
            }
            accountChoice.SelectionChanged += (_, _) =>
            {
                if (other == null) SwitchAccount();
            };
            void SearchPlayer()
            {
                string name = playerName.Text.Trim();
                if (!WoWsNumbers.IsPlayer(name) || otherRealm.SelectedItem is not Server server)
                {
                    playerNote.Text = R("PersonalEnterPlayer");
                    return;
                }
                playerNote.Text = "";
                favorites.SelectedIndex = -1;
                other = new HistoryAccount(name, server, $"{name} · {server}");
                SwitchAccount();
            }
            findPlayer.Click += (_, _) => SearchPlayer();
            playerName.KeyDown += (_, args) =>
            {
                if (args.Key != System.Windows.Input.Key.Enter) return;
                args.Handled = true;
                SearchPlayer();
            };
            useLocal.Click += (_, _) =>
            {
                other = null;
                playerNote.Text = "";
                SwitchAccount();
            };
            favorites.SelectionChanged += (_, _) =>
            {
                if (updatingFavorites || favorites.SelectedItem is not PlayerReports.Favorite saved) return;
                playerName.Text = saved.Name;
                otherRealm.SelectedItem = saved.Region;
                SearchPlayer();
            };
            favoriteButton.Click += (_, _) =>
            {
                if (other is not { Name: string name }) return;
                try
                {
                    PlayerReports.SetFavorite(new PlayerReports.Favorite(name, other.Region), favoriteButton.Tag is not true);
                    playerNote.Text = "";
                    ReadFavorites();
                    UpdateFavorite();
                }
                catch (Exception ex) when (IsStoreError(ex))
                {
                    LogUtils.WriteError("Save favorite player", ex);
                    playerNote.Text = R("PersonalStorageFailed");
                }
            };
            realms.SelectionChanged += (_, _) =>
            {
                if (choosingServer) return;
                ResetOverall();
                if (tabs.SelectedItem == overall) QueryOverall();
            };
            tabs.SelectionChanged += (_, args) =>
            {
                if (args.Source != tabs) return;
                playerBar.Visibility = tabs.SelectedItem == recent || tabs.SelectedItem == overall ? Visibility.Visible : Visibility.Collapsed;
                if (tabs.SelectedItem == recent || tabs.SelectedItem == overall) tabs.Background = ReportCanvas;
                else tabs.SetResourceReference(Control.BackgroundProperty, "Panel");
                if (tabs.SelectedItem == overall && !attempted) QueryOverall();
                if (tabs.SelectedItem == recent)
                {
                    RenderRecent();
                    LoadRating();
                    if (other == null) LoadRecentClan();
                    else if (!attempted) QueryOverall();
                }
            };
            query.Click += (_, _) => QueryOverall();
            link.Click += async (_, _) =>
            {
                if (profileId != null && ReportAccount() is { Name: string name } && realms.SelectedItem is Server server)
                    await OpenWoWsNumbers(window, name, profileId, server);
            };
            webRecent.Click += (_, _) =>
            {
                if (canSwitchSource) onlineOverride = !showingOnline;
                else
                {
                    onlineOverride = true;
                    if (historyRequest == null) onlineHistory = null;
                    LoadOnlineRecent();
                }
                RenderRecent();
            };
            browseSnapshots.Click += async (_, _) =>
            {
                if (other is not { } player || onlineTotals is not { Hidden: false } account) return;
                var observed = onlineObservedAt;
                browseSnapshots.IsEnabled = false;
                try
                {
                    var saved = await Task.Run(() => PlayerReports.SavedSnapshots(player.Region, account.Id, observed));
                    if (!window.IsLoaded || other != player || onlineObservedAt != observed) return;
                    if (saved.Length == 0)
                    {
                        playerNote.Text = R("PersonalNoSavedSnapshots");
                        return;
                    }
                    if (SelectSnapshot(window, saved) is not { } baseline) return;
                    selectedSnapshot = baseline;
                    customPeriod.Visibility = Visibility.Visible;
                    periods.SelectedItem = customPeriod;
                    playerNote.Text = "";
                    RenderRecent();
                }
                catch (Exception ex) when (IsStoreError(ex))
                {
                    LogUtils.WriteError("List recent player snapshots", ex);
                    if (window.IsLoaded && other == player) playerNote.Text = R("PersonalStorageFailed");
                }
                finally { browseSnapshots.IsEnabled = true; }
            };
            importIsac.Click += async (_, _) =>
            {
                if (other is not { } player || onlineTotals is not { Hidden: false } account) return;
                var picker = new Microsoft.Win32.OpenFileDialog
                {
                    Title = R("PersonalImportIsac"), Filter = "ISAC snapshot (*.json)|*.json",
                    FileName = account.Id + ".json"
                };
                if (picker.ShowDialog(window) != true) return;
                importIsac.IsEnabled = false;
                try
                {
                    int count = await Task.Run(() =>
                        PlayerReports.ImportIsac(picker.FileName, player.Region, account, DateTimeOffset.Now));
                    if (!window.IsLoaded || other != player) return;
                    playerNote.Text = string.Format(R("PersonalImportCount"), count);
                    RenderRecent();
                }
                catch (Exception ex) when (IsStoreError(ex) || ex is System.IO.InvalidDataException or OverflowException)
                {
                    LogUtils.WriteError("Import ISAC snapshots", ex);
                    if (window.IsLoaded && other == player) playerNote.Text = R("PersonalImportFailed");
                }
                finally { importIsac.IsEnabled = true; }
            };
            findSharedReplay.Click += (_, _) =>
            {
                if (other?.Name is not string player) return;
                try
                {
                    using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                        $"https://proxy.replayswows.com/site/index/members/{Uri.EscapeDataString(player)}/") { UseShellExecute = true });
                }
                catch (System.ComponentModel.Win32Exception ex)
                {
                    LogUtils.WriteError("Open community replays", ex);
                    playerNote.Text = R("PersonalSharedReplayFailed");
                }
            };
            importSharedReplay.Click += async (_, _) =>
            {
                var chooser = new Microsoft.Win32.OpenFileDialog { Multiselect = true, Filter = "World of Warships (*.wowsreplay)|*.wowsreplay" };
                if (chooser.ShowDialog(window) != true) return;
                importSharedReplay.IsEnabled = false;
                try
                {
                    int imported = await Task.Run(() => SharedReplays.Import(chooser.FileNames, CancellationToken.None));
                    if (!window.IsLoaded) return;
                    playerNote.Text = string.Format(R("PersonalSharedReplayImported"), imported);
                    replayExperienceKey = null;
                    RenderRecent();
                }
                catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or ArgumentException)
                {
                    LogUtils.WriteError("Import community replays", ex);
                    if (window.IsLoaded) playerNote.Text = R("PersonalSharedReplayFailed");
                }
                finally { importSharedReplay.IsEnabled = true; }
            };
            window.Closed += (_, _) => { pending?.Cancel(); clanRequest?.Cancel(); ResetOnlineRecent(); };

            RenderRecent();
            ResetOverall();
            return (recent, overall, entries =>
            {
                matches = entries;
                RenderRecent();
            });
        }

        private sealed record RecentShip(string Tier, string Ship, int Battles, string Xp, string Rating, string WinRate,
            string Damage, string Frags, string Planes);
        private sealed record PersonalMode(string Mode, string Battles, string Xp, string Rating, string WinRate,
            string Damage, string Frags, string Planes, string ShipType = "")
        {
            public Brush ClassBrush => BrushFrom(ClassColor(ShipType));
        }

        private static string? ShipId(MatchEntry entry) =>
            WoWsNumbers.AccountId(entry.ShipId) ?? ShipInfoUtils.FindArchivedShipId(entry.RecordedShip);

        private static readonly string[] Tiers = ["—", "I", "II", "III", "IV", "V", "VI", "VII", "VIII", "IX", "X", "★"];
        private static string TierLabel(int tier) => tier >= 1 && tier < Tiers.Length ? Tiers[tier] : Tiers[0];
        private static string DivisionLabel(int? size) => R(size switch
        {
            1 => "LabelWeightedWinratePieChartSolo", 2 => "LabelWeightedWinratePieChartDiv2",
            3 => "LabelWeightedWinratePieChartDiv3", _ => "PersonalDivisionUnknown"
        });

        private static string ReportDates(DateOnly from, DateOnly to) =>
            $"{from.ToString(HistoryResults.DateFormat, CultureInfo.InvariantCulture)} – {to.ToString(HistoryResults.DateFormat, CultureInfo.InvariantCulture)}";

        private sealed record ReplayExperienceRow(string Ship, int Battles, string Experience);

        private void ShowSupplementalExperience(StackPanel report, PlayerReports.Recent? snapshots,
            ReplayPostBattle.ParticipantExperience[] samples, bool loading)
        {
            var total = snapshots?.Totals.Modes.First(mode => mode.Mode == "pvp");
            bool hasSnapshotXp = total is { Battles: > 0, Xp: not null };
            if (!hasSnapshotXp && samples.Length == 0 && !loading) return;
            ReportSection(report, R("PersonalVerifiedBaseXp"), compact: true);
            if (hasSnapshotXp && total != null && snapshots != null)
            {
                string startFormat = snapshots.HasTime ? HistoryResults.TimestampFormat : HistoryResults.DateFormat;
                ReportText(report, string.Format(R("PersonalSnapshotBxp"), Average(total.Xp, total.Battles, "0"), total.Battles,
                    snapshots.From.ToString(startFormat, CultureInfo.InvariantCulture),
                    snapshots.To.ToString(HistoryResults.TimestampFormat, CultureInfo.InvariantCulture)), 13, "Muted");
            }
            if (loading) ReportText(report, R("PersonalCheckingReplayBxp"), 13, "Muted");
            if (samples.Length == 0) return;
            ReportText(report, string.Format(R("PersonalReplayBxp"), samples.Average(sample => sample.Experience).ToString("0"),
                samples.Length), 13, "Muted");
            var divisions = StatsTable(("PersonalMode", nameof(ReplayExperienceRow.Ship), 2),
                ("ColBattles", nameof(ReplayExperienceRow.Battles), 1), ("PersonalBaseXp", nameof(ReplayExperienceRow.Experience), 1));
            divisions.ItemsSource = samples.GroupBy(sample => sample.Division).OrderBy(group => group.Key ?? int.MaxValue).Select(group =>
                new ReplayExperienceRow(DivisionLabel(group.Key), group.Count(), group.Average(sample => sample.Experience).ToString("0"))).ToArray();
            report.Children.Add(new Expander { Header = R("PersonalReplayBxpDivisions"), Content = ReportTable(divisions),
                Foreground = Brushes.White, Margin = new Thickness(0, 3, 0, 0) });
            var table = StatsTable(("ColShip", nameof(ReplayExperienceRow.Ship), 2), ("ColBattles", nameof(ReplayExperienceRow.Battles), 1),
                ("PersonalBaseXp", nameof(ReplayExperienceRow.Experience), 1));
            table.ItemsSource = samples.GroupBy(sample => sample.ShipId).Select(group =>
                new ReplayExperienceRow(ShipInfoUtils.GetShipNameByID(group.Key, Models.Language.EN_US),
                    group.Count(), group.Average(sample => sample.Experience).ToString("0")))
                .OrderByDescending(row => row.Battles).ThenBy(row => row.Ship).ToArray();
            table.RowHeight = table.ColumnHeaderHeight = 34;
            report.Children.Add(new Expander { Header = R("PersonalReplayBxpShips"), Content = ReportTable(table),
                Foreground = Brushes.White, Margin = new Thickness(0, 3, 0, 6) });
        }

        private PlayerReports.SavedSnapshot? SelectSnapshot(Window owner, PlayerReports.SavedSnapshot[] saved)
        {
            var popup = new Window
            {
                Owner = owner, Title = R("PersonalSavedSnapshots"), WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Width = 570, Height = 430, MinWidth = 405, MinHeight = 290,
                FontFamily = owner.FontFamily, Background = ReportCanvas, Foreground = Brushes.White
            };
            popup.SourceInitialized += (_, _) => App.ThemeCaption(popup);
            var panel = new DockPanel { Margin = new Thickness(16) };
            popup.Content = panel;
            var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 12, 0, 0) };
            DockPanel.SetDock(actions, Dock.Bottom);
            panel.Children.Add(actions);
            actions.Children.Add(new Button { Content = R("BtnCancel"), IsCancel = true, Margin = new Thickness(0, 0, 8, 0) });
            var use = new Button { Content = R("PersonalUseSnapshot"), IsDefault = true, IsEnabled = false };
            actions.Children.Add(use);
            var table = StatsTable(("DataGridHeaderTime", nameof(PlayerReports.SavedSnapshot.Label), 2),
                ("PersonalLifetimeBattles", nameof(PlayerReports.SavedSnapshot.Battles), 1));
            table.ItemsSource = saved;
            table.SelectionMode = DataGridSelectionMode.Single;
            table.SelectionChanged += (_, _) => use.IsEnabled = table.SelectedItem is PlayerReports.SavedSnapshot;
            use.Click += (_, _) => popup.DialogResult = true;
            panel.Children.Add(table);
            return popup.ShowDialog() == true ? table.SelectedItem as PlayerReports.SavedSnapshot : null;
        }

        internal static void RenderOnlineRecent(StackPanel report, OnlineRecent.Summary recent, JObject? expected, int requestedDays,
            ReplayPostBattle.ParticipantExperience[] replays, int additionalReplays = 0)
        {
            var experience = OnlineRecent.ReplayExperience(recent, replays);
            var rows = recent.Modes.Where(mode => mode.Battles > 0).ToArray();
            long battles = rows.Sum(mode => mode.Battles);
            long? wins = rows.All(mode => mode.Wins >= 0) ? rows.Sum(mode => mode.Wins) : null;
            long? damage = rows.All(mode => mode.Damage.HasValue) ? rows.Sum(mode => mode.Damage!.Value) : null;
            PersonalRating.Rating? Rating(IEnumerable<ReplayStatsClient.ShipMode> ships, long count) =>
                PersonalRating.Calculate(ships.Select(ship => new PersonalRating.ShipResult(ship.ShipId,
                    ship.Stats.Battles, ship.Stats.Wins, ship.Stats.Damage, ship.Stats.Frags)), expected, count);
            string Frags(IEnumerable<ReplayStatsClient.ShipMode> ships, long count)
            {
                var known = ships.Where(ship => ship.Stats.Frags.HasValue).ToArray();
                long covered = known.Sum(ship => ship.Stats.Battles);
                if (covered == 0) return "—";
                string value = Average(known.Sum(ship => ship.Stats.Frags!.Value), covered, "0.##");
                return covered == count ? value : $"{value} ({covered}/{count})";
            }
            RatingStrip(report, Rating(recent.Ships, battles));
            string battleCount = additionalReplays == 0 ? battles.ToString() :
                $"{battles + additionalReplays} ({battles} online + {additionalReplays} replay)";
            ReportMetrics(report, battleCount, Average(wins, battles, "0.##%"),
                Average(damage, battles, "0"), Frags(recent.Ships, battles), "—");
            if (additionalReplays > 0)
                ReportText(report, string.Format(R("PersonalReplayAdditional"), additionalReplays), 13, "Muted");
            if (rows.Length > 0)
            {
                ReportSection(report, R("PersonalByDivision"), compact: true);
                var divisions = ModeTable();
                divisions.ItemsSource = rows.Select(mode =>
                {
                    var ships = recent.Ships.Where(ship => ship.Stats.Mode == mode.Mode).ToArray();
                    return new PersonalMode(
                        DivisionLabel(mode.Mode switch { "pvp_solo" => 1, "pvp_div2" => 2, "pvp_div3" => 3, _ => null }),
                        mode.Battles.ToString(), experience.ByMode.GetValueOrDefault(mode.Mode, "—"), Rating(ships, mode.Battles)?.Label ?? "—",
                        Average(mode.Wins < 0 ? null : mode.Wins, mode.Battles, "0.##%"),
                        Average(mode.Damage, mode.Battles, "0"), Frags(ships, mode.Battles), "—");
                }).ToArray();
                report.Children.Add(ReportTable(divisions));
            }
            if (recent.Ships.Length > 0)
            {
                ReportSection(report, R("PersonalByShip"), compact: true);
                var table = StatsTable(("PersonalTier", nameof(RecentShip.Tier), .65), ("ColShip", nameof(RecentShip.Ship), 2.1),
                    ("ColBattles", nameof(RecentShip.Battles), 1), ("PersonalBaseXp", nameof(RecentShip.Xp), 1),
                    ("PersonalRating", nameof(RecentShip.Rating), 1), ("ColWR", nameof(RecentShip.WinRate), 1),
                    ("ColDmg", nameof(RecentShip.Damage), 1), ("PersonalFrags", nameof(RecentShip.Frags), 1),
                    ("PersonalPlanes", nameof(RecentShip.Planes), 1));
                table.ItemsSource = recent.Ships.GroupBy(ship => ship.ShipId).Select(ship =>
                {
                    long count = ship.Sum(row => row.Stats.Battles);
                    return new RecentShip(TierLabel(ShipInfoUtils.GetShipTierByID(ship.Key)),
                        ShipInfoUtils.GetShipNameByID(ship.Key, Models.Language.EN_US), (int)count,
                        experience.ByShip.GetValueOrDefault(ship.Key, "—"),
                        Rating(ship, count)?.Label ?? "—",
                        Average(ship.All(row => row.Stats.Wins >= 0) ? ship.Sum(row => row.Stats.Wins) : null, count, "0.##%"),
                        Average(ship.All(row => row.Stats.Damage.HasValue) ? ship.Sum(row => row.Stats.Damage!.Value) : null, count, "0"),
                        Frags(ship, count), "—");
                }).OrderByDescending(ship => ship.Battles).ThenBy(ship => ship.Ship).ToArray();
                table.RowHeight = table.ColumnHeaderHeight = 34;
                report.Children.Add(ReportTable(table));
                long covered = recent.Ships.Sum(ship => ship.Stats.Battles);
                if (covered < battles) ReportText(report, string.Format(R("PersonalOnlineShipCoverage"), covered, battles), 12, "Muted");
            }
            ReportText(report, recent.Partial && requestedDays > 0
                ? string.Format(R("PersonalOnlineDayCoverage"), recent.CompleteDays, requestedDays) :
                R(recent.Partial ? "PersonalOnlinePartial" : "PersonalOnlineCoverage"), 12, "Muted");
            if (experience.ByMode.Count + experience.ByShip.Count > 0)
                ReportText(report, R("PersonalTableBxpCoverage"), 12, "Muted");
            ReportText(report, R("PersonalOnlineMissingFields"), 12, "Muted");
        }

        private void RenderPlayerRecent(StackPanel report, PlayerReports.Recent recent, JObject? expected,
            ReplayPostBattle.ParticipantExperience[] replays)
        {
            var account = recent.Totals;
            var total = account.Modes.First(mode => mode.Mode == "pvp");
            string coverage = R(recent.PartialWindow ? "PersonalSnapshotPartialWindow" : "PersonalSnapshotCoverage");
            if (total.Battles == 0)
            {
                ReportText(report, R("PersonalSnapshotZeroBattles"), 15);
                ReportText(report, coverage, 12, "Muted");
                return;
            }
            var ships = account.Ships.Where(ship => ship.Stats.Mode == "pvp").ToArray();
            var byMode = replays.ToLookup(replay => replay.Mode);
            var byShip = replays.ToLookup(replay => replay.ShipId);
            bool hasReplayXp = false;
            string Experience(ReplayStatsClient.AccountMode row, IEnumerable<ReplayPostBattle.ParticipantExperience> samples)
            {
                if (row.Xp.HasValue) return Average(row.Xp, row.Battles, "0");
                string value = ReplayPostBattle.SampleLabel(samples.ToArray(), row.Battles);
                hasReplayXp |= value != "—";
                return value;
            }
            PersonalRating.Rating? Rating(IEnumerable<ReplayStatsClient.ShipMode> rows, long battles) =>
                PersonalRating.Calculate(rows.Select(ship => new PersonalRating.ShipResult(ship.ShipId, ship.Stats.Battles,
                    ship.Stats.Wins, ship.Stats.Damage, ship.Stats.Frags)), expected, battles);
            RatingStrip(report, Rating(ships, total.Battles));
            ReportMetrics(report, total.Battles.ToString(), Average(total.Wins, total.Battles, "0.##%"),
                Average(total.Damage, total.Battles, "0"), Average(total.Frags, total.Battles, "0.##"),
                Average(total.Planes, total.Battles, "0.##"));
            if (total.Xp.HasValue)
                ReportText(report, string.Format(R("PersonalAverageBxp"), Average(total.Xp, total.Battles, "0")), 14);
            ReportSection(report, R("PersonalByDivision"), compact: true);
            var divisions = ModeTable();
            var divisionRows = account.Modes.Where(mode => mode.Mode != "pvp" && mode.Battles > 0).Select(mode =>
                new PersonalMode(DivisionLabel(mode.Mode switch { "pvp_solo" => 1, "pvp_div2" => 2, "pvp_div3" => 3, _ => null }),
                    mode.Battles.ToString(), Experience(mode, byMode[mode.Mode]),
                    Rating(account.Ships.Where(ship => ship.Stats.Mode == mode.Mode), mode.Battles)?.Label ?? "—",
                    Average(mode.Wins, mode.Battles, "0.##%"), Average(mode.Damage, mode.Battles, "0"),
                    Average(mode.Frags, mode.Battles, "0.##"), Average(mode.Planes, mode.Battles, "0.##"))).ToArray();
            divisions.ItemsSource = divisionRows;
            if (divisionRows.Length > 0) report.Children.Add(ReportTable(divisions));
            else ReportText(report, R("PersonalSnapshotUnavailable"), 13);
            long coveredByDivision = account.Modes.Where(mode => mode.Mode != "pvp").Sum(mode => mode.Battles);
            if (coveredByDivision > 0 && coveredByDivision < total.Battles)
                ReportText(report, string.Format(R("PersonalSnapshotDivisionCoverage"), coveredByDivision, total.Battles), 12, "Muted");
            ReportSection(report, R("PersonalByShip"), compact: true);
            if (ships.Length == 0) ReportText(report, R("PersonalSnapshotUnavailable"), 13);
            else
            {
                var table = StatsTable(("PersonalTier", nameof(RecentShip.Tier), .65), ("ColShip", nameof(RecentShip.Ship), 2.1),
                    ("ColBattles", nameof(RecentShip.Battles), 1), ("PersonalBaseXp", nameof(RecentShip.Xp), 1),
                    ("PersonalRating", nameof(RecentShip.Rating), 1), ("ColWR", nameof(RecentShip.WinRate), 1),
                    ("ColDmg", nameof(RecentShip.Damage), 1), ("PersonalFrags", nameof(RecentShip.Frags), 1),
                    ("PersonalPlanes", nameof(RecentShip.Planes), 1));
                table.ItemsSource = ships.OrderByDescending(ship => ship.Stats.Battles).Select(ship =>
                    new RecentShip(TierLabel(ShipInfoUtils.GetShipTierByID(ship.ShipId)),
                        ShipInfoUtils.GetShipNameByID(ship.ShipId, Models.Language.EN_US), (int)ship.Stats.Battles,
                        Experience(ship.Stats, byShip[ship.ShipId]), Rating([ship], ship.Stats.Battles)?.Label ?? "—",
                        Average(ship.Stats.Wins, ship.Stats.Battles, "0.##%"), Average(ship.Stats.Damage, ship.Stats.Battles, "0"),
                        Average(ship.Stats.Frags, ship.Stats.Battles, "0.##"), Average(ship.Stats.Planes, ship.Stats.Battles, "0.##"))).ToArray();
                table.RowHeight = table.ColumnHeaderHeight = 34;
                report.Children.Add(ReportTable(table));
                long covered = ships.Sum(ship => ship.Stats.Battles);
                if (covered < total.Battles)
                    ReportText(report, string.Format(R("PersonalOnlineShipCoverage"), covered, total.Battles), 12, "Muted");
            }
            ReportText(report, coverage, 12, "Muted");
            if (hasReplayXp) ReportText(report, R("PersonalTableBxpCoverage"), 12, "Muted");
        }

        private void RenderOverall(StackPanel report, string name, Server server, ReplayStatsClient.AccountTotals account,
            JObject? expected, ImageSource? avatar)
        {
            report.Children.Clear();
            ReportIdentity(report, name, server, account.Clan, account.ClanColor, account.Karma, avatar);
            ReportText(report, R("PersonalOverall"), 34);
            var all = account.Modes.First(mode => mode.Mode == "pvp");
            var randomShips = account.Ships.Where(ship => ship.Stats.Mode == "pvp").ToArray();
            PersonalRating.Rating? Rating(IEnumerable<ReplayStatsClient.ShipMode> ships, long battles) =>
                PersonalRating.Calculate(ships.Select(ship => new PersonalRating.ShipResult(ship.ShipId, ship.Stats.Battles,
                    ship.Stats.Wins, ship.Stats.Damage, ship.Stats.Frags)), expected, battles);
            RatingStrip(report, ReplayStatsClient.CalculateCareerRating(randomShips, expected, all.Battles));
            ReportMetrics(report, all.Battles.ToString(), Average(all.Wins, all.Battles, "0.##%"),
                Average(all.Damage, all.Battles, "0"), Average(all.Frags, all.Battles, "0.##"),
                Average(all.Planes, all.Battles, "0.##"));

            PersonalMode Row(string label, ReplayStatsClient.AccountMode mode, string rating) =>
                new(label, mode.Battles.ToString(), Average(mode.Xp, mode.Battles, "0"), rating,
                    Average(mode.Wins, mode.Battles, "0.##%"), Average(mode.Damage, mode.Battles, "0"),
                    Average(mode.Frags, mode.Battles, "0.##"), Average(mode.Planes, mode.Battles, "0.##"));
            ReportSection(report, R("PersonalByDivision"));
            var divisions = ModeTable();
            divisions.ItemsSource = account.Modes.Where(mode => mode.Mode != "pvp" && mode.Battles > 0).Select(mode =>
                Row(R(mode.Mode switch
                {
                    "pvp_solo" => "LabelWeightedWinratePieChartSolo",
                    "pvp_div2" => "LabelWeightedWinratePieChartDiv2",
                    _ => "LabelWeightedWinratePieChartDiv3"
                }), mode, Rating(account.Ships.Where(ship => ship.Stats.Mode == mode.Mode), mode.Battles)?.Label ?? "—")).ToArray();
            report.Children.Add(ReportTable(divisions));

            ReportSection(report, R("PersonalByClass"));
            if (randomShips.Length == 0)
            {
                ReportText(report, R("PersonalNoShipStats"), 13, "Muted");
            }
            else
            {
                string[] order = ["Destroyer", "Cruiser", "Battleship", "AirCarrier", "Submarine"];
                var byType = randomShips.ToLookup(ship => ShipInfoUtils.GetShipTypeByID(ship.ShipId));
                var classes = order.Concat(byType.Select(group => group.Key).Where(type => !order.Contains(type))).ToArray();
                var groups = new Grid();
                groups.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                groups.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2.12, GridUnitType.Star) });
                var ring = new PieChart { Height = 225, MaxWidth = 225, Margin = new Thickness(10, 0, 16, 0),
                    Background = ReportCanvas, InitialRotation = -90, Series = classes.Where(type => byType.Contains(type)).Select(type => (ISeries)new PieSeries<double>
                    {
                        Name = ClassLabel(type),
                        Values = [byType[type].Sum(ship => (double)ship.Stats.Battles)],
                        InnerRadius = 47,
                        Stroke = new SolidColorPaint(SKColor.Parse("#323232"), 1.5f),
                        Fill = new SolidColorPaint(SKColor.Parse(ClassColor(type)))
                    }).ToArray() };
                groups.Children.Add(ring);
                var byClass = StatsTable((DataTemplate)FindResource("ReportShipClass"),
                    ("PersonalShipClass", nameof(PersonalMode.Mode), .85),
                    ("ColBattles", nameof(PersonalMode.Battles), 1), ("PersonalBaseXp", nameof(PersonalMode.Xp), 1),
                    ("ColWR", nameof(PersonalMode.WinRate), 1), ("ColDmg", nameof(PersonalMode.Damage), 1),
                    ("PersonalFrags", nameof(PersonalMode.Frags), 1));
                byClass.ItemsSource = classes.Select(type =>
                {
                    var stats = byType[type].Select(ship => ship.Stats).ToArray();
                    long? Total(Func<ReplayStatsClient.AccountMode, long?> metric) =>
                        stats.All(mode => metric(mode).HasValue) ? stats.Sum(mode => metric(mode)!.Value) : null;
                    return Row(ClassLabel(type), new ReplayStatsClient.AccountMode("pvp", stats.Sum(row => row.Battles),
                        stats.Sum(row => row.Wins), Total(row => row.Damage), Total(row => row.Frags), Total(row => row.Xp),
                        Total(row => row.Planes)), "—") with { ShipType = type };
                }).ToArray();
                var table = ReportTable(byClass);
                Grid.SetColumn(table, 1);
                groups.Children.Add(table);
                report.Children.Add(groups);

                ReportDivider(report);
                var tierCounts = randomShips.GroupBy(ship => ShipInfoUtils.GetShipTierByID(ship.ShipId))
                    .ToDictionary(group => group.Key, group => group.Sum(ship => ship.Stats.Battles));
                var tiers = Enumerable.Range(1, 11).ToList();
                if (tierCounts.ContainsKey(0)) tiers.Add(0);
                var bars = new CartesianChart
                {
                    Height = 190, Background = ReportCanvas,
                    Series = [new ColumnSeries<double> { Values = tiers.Select(tier => (double)tierCounts.GetValueOrDefault(tier)).ToArray(),
                        MaxBarWidth = 48, Fill = new SolidColorPaint(SKColor.Parse("#909090")) }],
                    XAxes = [new Axis { Labels = tiers.Select(TierLabel).ToArray(), LabelsPaint = new SolidColorPaint(SKColors.White),
                        TextSize = 14, SeparatorsPaint = new SolidColorPaint(SKColor.Parse("#292929")) }],
                    YAxes = [new Axis { MinLimit = 0, MinStep = 1, Labeler = value => value.ToString("N0"),
                        LabelsPaint = new SolidColorPaint(SKColors.White), TextSize = 14,
                        SeparatorsPaint = new SolidColorPaint(SKColor.Parse("#292929")) }]
                };
                System.Windows.Automation.AutomationProperties.SetName(bars, R("PersonalByTier"));
                report.Children.Add(bars);
            }
            ReportText(report, R("PersonalOverallSource"), 12, "Muted");
        }

        private string ClassLabel(string type) => R(ClassLabelKey(type));

        private static string ClassLabelKey(string type) => type switch
        {
            "Destroyer" => "PersonalDestroyer", "Cruiser" => "PersonalCruiser", "Battleship" => "PersonalBattleship",
            "AirCarrier" => "PersonalCarrier", "Submarine" => "PersonalSubmarine", _ => "HistoryUnknown"
        };

        private static string ClassColor(string type) => type switch
        {
            "Destroyer" => "#079FF6", "Cruiser" => "#20CBA4", "Battleship" => "#FF3D67",
            "AirCarrier" => "#FFBE35", "Submarine" => "#858585", _ => "#B9B9B9"
        };

        private static DataGrid ModeTable() => StatsTable(("PersonalMode", nameof(PersonalMode.Mode), 1.15),
            ("ColBattles", nameof(PersonalMode.Battles), 1), ("PersonalBaseXp", nameof(PersonalMode.Xp), 1),
            ("PersonalRating", nameof(PersonalMode.Rating), 1), ("ColWR", nameof(PersonalMode.WinRate), 1),
            ("ColDmg", nameof(PersonalMode.Damage), 1), ("PersonalFrags", nameof(PersonalMode.Frags), 1),
            ("PersonalPlanes", nameof(PersonalMode.Planes), 1));

        private static readonly Brush ReportCanvas = BrushFrom("#323232");
        private static readonly Brush ReportCard = BrushFrom("#393939");
        private static readonly Brush ReportStripe = BrushFrom("#404040");
        private static readonly Brush ReportMuted = BrushFrom("#BDBDBD");
        private static readonly Brush ReportRule = BrushFrom("#787878");
        private static readonly Brush[] ReportBands =
        [
            BrushFrom("#FE0E00"), BrushFrom("#FE7903"), BrushFrom("#FFC71F"), BrushFrom("#44B300"),
            BrushFrom("#318000"), BrushFrom("#02C9B3"), BrushFrom("#D042F3"), BrushFrom("#9D42F3")
        ];

        private static Brush BrushFrom(string hex)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            brush.Freeze();
            return brush;
        }

        private static StackPanel Report(DockPanel panel, double minimumHeightScale = .52)
        {
            const double reportWidth = 774;
            var report = new StackPanel { Width = reportWidth, Margin = new Thickness(13, 0, 13, 16),
                VerticalAlignment = VerticalAlignment.Top, UseLayoutRounding = true, Background = ReportCanvas };
            TextBlock.SetFontFamily(report, new FontFamily("Roboto, Segoe UI, Microsoft JhengHei UI"));
            TextBlock.SetForeground(report, Brushes.White);
            var scale = new ScaleTransform(1, 1);
            report.LayoutTransform = scale;
            var viewer = new ScrollViewer { Content = report, Background = ReportCanvas,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            void Fit()
            {
                if (viewer.ActualWidth <= 0 || viewer.ActualHeight <= 0 || report.ActualHeight <= 0) return;
                double widthRatio = Math.Max(.1, (viewer.ActualWidth - 28) / reportWidth);
                double heightRatio = Math.Max(minimumHeightScale, (viewer.ActualHeight - 20) / report.ActualHeight);
                double factor = Math.Min(1, Math.Min(widthRatio, heightRatio));
                if (Math.Abs(scale.ScaleX - factor) < .003) return;
                scale.ScaleX = scale.ScaleY = factor;
            }
            viewer.SizeChanged += (_, _) => Fit();
            report.SizeChanged += (_, _) => Fit();
            panel.Children.Add(viewer);
            return report;
        }

        private static void ReportIdentity(StackPanel report, string name, Server server, string? clan, string? color,
            long? karma, ImageSource? avatar, bool compact = false)
        {
            var identity = new TextBlock { FontSize = 34, FontWeight = FontWeights.Bold, MinHeight = compact ? 64 : 100,
                TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap,
                Padding = compact ? new Thickness(0, 9, 0, 6) : new Thickness(0, 24, 0, 18),
                Margin = new Thickness(0, 6, 0, 8) };
            if (avatar != null)
            {
                var emblem = new Image { Width = 44, Height = 44, Margin = new Thickness(0, 0, 12, 0), Source = avatar };
                System.Windows.Automation.AutomationProperties.SetName(emblem, "Player emblem");
                identity.Inlines.Add(new System.Windows.Documents.InlineUIContainer(emblem) { BaselineAlignment = BaselineAlignment.Center });
            }
            if (!string.IsNullOrEmpty(clan))
            {
                var tag = new System.Windows.Documents.Run($"[{clan}] ");
                if (!string.IsNullOrEmpty(color) && Appearance.TryColor(color, out var brushColor))
                    tag.Foreground = new SolidColorBrush(brushColor);
                else tag.Foreground = ReportMuted;
                identity.Inlines.Add(tag);
            }
            identity.Inlines.Add(name);
            if (karma != null)
            {
                var value = new System.Windows.Documents.Run($"  {karma.Value}") { FontSize = 18,
                    Foreground = ReportMuted, BaselineAlignment = BaselineAlignment.Superscript };
                identity.Inlines.Add(value);
            }
            if (server != Server.AUTO)
            {
                var badge = new Border { Child = new TextBlock { Text = server.ToString(), FontSize = 15 },
                    Padding = new Thickness(5, 3, 5, 3), Margin = new Thickness(8, 0, 0, 0),
                    Background = ReportStripe, CornerRadius = new CornerRadius(7) };
                identity.Inlines.Add(new System.Windows.Documents.InlineUIContainer(badge) { BaselineAlignment = BaselineAlignment.Center });
            }
            report.Children.Add(identity);
        }

        private static void RatingStrip(StackPanel report, PersonalRating.Rating? rating)
        {
            var label = new TextBlock { FontSize = 29, Foreground = Brushes.White, TextAlignment = TextAlignment.Center };
            label.Inlines.Add($"PR {rating?.Value.ToString("0") ?? "—"}");
            if (rating is { } measured && measured.Battles != measured.Total)
                label.Inlines.Add(new System.Windows.Documents.Run($"  ({measured.Battles}/{measured.Total})") { FontSize = 14 });
            var color = rating == null ? ReportCard : ReportValueBrush("PersonalRating", rating.Label);
            var strip = new Border { Child = label, Background = color,
                Margin = new Thickness(0, 0, 0, 10), Padding = new Thickness(8, 9, 8, 10),
                ToolTip = R("PersonalRatingHelp") };
            report.Children.Add(strip);
        }

        private static void ReportMetrics(StackPanel report, string battles, string winRate, string damage, string frags, string planes)
        {
            var cards = new UniformGrid { Columns = 5, Margin = new Thickness(-4, 0, -4, 0) };
            foreach (var (key, value) in new[]
            {
                ("ColBattles", battles), ("ColWR", winRate), ("ColDmg", damage),
                ("PersonalFrags", frags), ("PersonalPlanes", planes)
            })
            {
                var content = new StackPanel();
                content.Children.Add(new TextBlock { Text = (string?)EnglishReportText.Value[$"ReportSummary{key}"] ?? R(key), TextAlignment = TextAlignment.Center,
                    TextWrapping = TextWrapping.Wrap, FontSize = 20 });
                var pieces = value.Split(' ', 2);
                var metric = new TextBlock { Text = pieces[0], TextAlignment = TextAlignment.Center, FontSize = 28,
                    FontWeight = FontWeights.Bold, Margin = new Thickness(0, 3, 0, 0),
                    Foreground = ReportValueBrush(key, value) };
                content.Children.Add(metric);
                if (pieces.Length == 2)
                    content.Children.Add(new TextBlock { Text = pieces[1], Foreground = ReportMuted, FontSize = 12,
                        TextAlignment = TextAlignment.Center });
                var frame = new Border { CornerRadius = new CornerRadius(8), Margin = new Thickness(4, 0, 4, 0),
                    Background = ReportCard, Padding = new Thickness(4, 9, 4, 9), MinHeight = 85, Child = content };
                cards.Children.Add(frame);
            }
            report.Children.Add(cards);
        }

        private static void ReportText(StackPanel report, string text, double size, string color = "Ink")
        {
            var label = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = size,
                FontWeight = size >= 16 ? FontWeights.Bold : FontWeights.Normal, TextAlignment = TextAlignment.Center,
                Margin = new Thickness(0, 4, 0, 9), Foreground = color == "Muted" ? ReportMuted : Brushes.White };
            report.Children.Add(label);
        }

        private static void ReportDivider(StackPanel report, bool compact = false) => report.Children.Add(new Border
        {
            Background = ReportRule, Height = 1, Margin = compact ? new Thickness(0, 8, 0, 4) : new Thickness(0, 17, 0, 12)
        });

        private static void ReportSection(StackPanel report, string title, bool compact = false)
        {
            ReportDivider(report, compact);
            ReportText(report, title, 26);
        }

        private static Border ReportTable(DataGrid grid)
        {
            const double radius = 8;
            var frame = new Border { Child = grid, CornerRadius = new CornerRadius(radius), Background = ReportCard };
            frame.SizeChanged += (_, _) =>
                frame.Clip = new RectangleGeometry(new Rect(0, 0, frame.ActualWidth, frame.ActualHeight), radius, radius);
            return frame;
        }

        private static string Average(long? total, long battles, string format) =>
            total.HasValue && battles > 0 ? ((double)total.Value / battles).ToString(format) : "—";

        private static string RecordedAverage(IEnumerable<double?> values, int battles, string format)
        {
            var recorded = values.OfType<double>().ToArray();
            if (recorded.Length == 0) return "—";
            string average = recorded.Average().ToString(format);
            return recorded.Length == battles ? average : $"{average} ({recorded.Length}/{battles})";
        }

        private static WrapPanel Toolbar(DockPanel panel)
        {
            var bar = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
            DockPanel.SetDock(bar, Dock.Top);
            panel.Children.Add(bar);
            return bar;
        }

        private ComboBox Choice(WrapPanel bar, string label, double width, bool english = false)
        {
            string title = english ? R(label) : T(label);
            bar.Children.Add(new Label { Content = title, VerticalAlignment = VerticalAlignment.Center });
            var choice = new ComboBox { Width = width, Margin = new Thickness(0, 0, 12, 0),
                VerticalAlignment = VerticalAlignment.Center };
            System.Windows.Automation.AutomationProperties.SetName(choice, title);
            bar.Children.Add(choice);
            return choice;
        }

        private static DataGrid StatsTable(params (string Label, string Property, double Width)[] columns) =>
            StatsTable(null, columns);

        private static DataGrid StatsTable(DataTemplate? shipClassTemplate, params (string Label, string Property, double Width)[] columns)
        {
            var grid = new DataGrid { AutoGenerateColumns = false, IsReadOnly = true, HeadersVisibility = DataGridHeadersVisibility.Column,
                CanUserAddRows = false, CanUserDeleteRows = false, CanUserReorderColumns = false, CanUserResizeColumns = false,
                RowHeight = 39, ColumnHeaderHeight = 40, GridLinesVisibility = DataGridGridLinesVisibility.None,
                BorderThickness = new Thickness(0), Background = ReportCard, RowBackground = ReportCard,
                AlternatingRowBackground = ReportStripe, Foreground = Brushes.White };
            var headerStyle = new Style(typeof(DataGridColumnHeader));
            headerStyle.Setters.Add(new Setter(Control.BackgroundProperty, ReportStripe));
            headerStyle.Setters.Add(new Setter(Control.ForegroundProperty, Brushes.White));
            headerStyle.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Center));
            headerStyle.Setters.Add(new Setter(Control.VerticalContentAlignmentProperty, VerticalAlignment.Center));
            headerStyle.Setters.Add(new Setter(Control.FontSizeProperty, 17d));
            headerStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(2, 0, 2, 0)));
            headerStyle.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0)));
            grid.ColumnHeaderStyle = headerStyle;
            foreach (var column in columns)
            {
                object header = EnglishReportText.Value[$"ReportHeader{column.Label}"] ?? R(column.Label);
                if (column.Label == "PersonalShipClass")
                {
                    grid.Columns.Add(new DataGridTemplateColumn { Header = header,
                        CellTemplate = shipClassTemplate,
                        Width = new DataGridLength(column.Width, DataGridLengthUnitType.Star), MinWidth = 56 });
                    continue;
                }
                var style = new Style(typeof(TextBlock));
                style.Setters.Add(new Setter(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center));
                style.Setters.Add(new Setter(TextBlock.MarginProperty, new Thickness(3, 0, 3, 0)));
                style.Setters.Add(new Setter(TextBlock.TextAlignmentProperty, TextAlignment.Center));
                style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
                style.Setters.Add(new Setter(TextBlock.FontSizeProperty, column.Label == "PersonalMode" ? 16d : 18d));
                style.Setters.Add(new Setter(TextBlock.FontWeightProperty,
                    column.Label == "PersonalMode" ? FontWeights.Normal : FontWeights.Bold));
                var fullText = new Binding(column.Property);
                style.Setters.Add(new Setter(FrameworkElement.ToolTipProperty, fullText));
                if (column.Label is "PersonalBaseXp" or "PersonalRating" or "ColWR" or "ColDmg" or "PersonalFrags" or "PersonalPlanes")
                    style.Setters.Add(new Setter(TextBlock.ForegroundProperty, new Binding(column.Property)
                    {
                        Converter = new ReportValueConverter(column.Label, columns[0].Label == "PersonalTier")
                    }));
                else style.Setters.Add(new Setter(TextBlock.ForegroundProperty, Brushes.White));
                var display = new Binding(column.Property);
                if (column.Label is "PersonalRating" or "ColDmg" or "PersonalFrags" or "PersonalPlanes")
                    display.Converter = new ReportValueConverter(null, false);
                grid.Columns.Add(new DataGridTextColumn { Header = header, Binding = display, ElementStyle = style,
                    Width = new DataGridLength(column.Width, DataGridLengthUnitType.Star),
                    MinWidth = column.Label is "ColShip" or "PersonalBaseXp" ? 105 : column.Label == "PersonalMode" ? 94 : 40 });
            }
            return grid;
        }

        private static readonly double[] WinRateBands = [47, 49, 52, 54, 56, 60, 65];
        private static readonly double[] ExperienceBands = [600, 800, 950, 1050, 1200, 1350, 1500];
        private static readonly double[] FragsBands = [.55, .7, .9, 1.1, 1.15, 1.4];
        private static readonly double[] PlanesBands = [.25, .75, 2, 2.5, 3.5, 6];
        private static readonly double[] AccountDamageBands = [10000, 20000, 30000, 38000, 44000, 55000];
        private static readonly double[] ShipDamageBands = [15000, 30000, 45000, 63000, 80000, 100000];

        private static Brush ReportValueBrush(string metric, string? text, bool byShip = false)
        {
            if (string.IsNullOrWhiteSpace(text) || text == "—") return ReportMuted;
            if (!double.TryParse(text.Split(' ', 2)[0].TrimEnd('%'), NumberStyles.Number,
                CultureInfo.CurrentCulture, out double score)) return Brushes.White;
            var thresholds = metric switch
            {
                "ColWR" => WinRateBands, "PersonalBaseXp" => ExperienceBands, "PersonalFrags" => FragsBands,
                "PersonalPlanes" => PlanesBands, "ColDmg" => byShip ? ShipDamageBands : AccountDamageBands, _ => null
            };
            if (thresholds != null) return ReportBands[thresholds.Count(limit => score >= limit)];
            if (metric == "PersonalRating")
            {
                return ReportBands[new PersonalRating.Rating(score, 0, 0).Color switch
                {
                    "Orange" => 1, "Gold" => 2, "Green" => 3, "DeepGreen" => 4,
                    "Cyan" => 5, "Purple" => 6, "Violet" => 7, _ => 0
                }];
            }
            return Brushes.White;
        }

        private sealed class ReportValueConverter(string? metric, bool byShip) : IValueConverter
        {
            public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
                metric != null ? ReportValueBrush(metric, value as string, byShip) :
                value is string text && text.IndexOf(" (", StringComparison.Ordinal) is int split && split > 0
                    ? text[..split] : value;

            public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
                throw new NotSupportedException();
        }
    }
}
