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
using WaterQuality.Models;
using WaterQuality.Utils;
using LiveChartsCore;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using LiveChartsCore.SkiaSharpView.WPF;
using Newtonsoft.Json.Linq;
using SkiaSharp;

namespace WaterQuality
{
    partial class MainWindow
    {
        private static ResourceDictionary ReportStrings => Application.Current.Resources.MergedDictionaries[0];
        private static string R(string key) => (string)ReportStrings[key];

        private static bool IsStoreError(Exception ex) => ex is Microsoft.Data.Sqlite.SqliteException or System.IO.IOException or
            UnauthorizedAccessException or Newtonsoft.Json.JsonException;

        private async void StartFavoriteSnapshots()
        {
            using var stop = new CancellationTokenSource();
            void Stop(object? sender, EventArgs args) => stop.Cancel();
            Closed += Stop;
            using var timer = new PeriodicTimer(TimeSpan.FromHours(1));
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(20), stop.Token);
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

        private sealed class HistoryDay(string date, HistoryResults results, bool expanded)
        {
            public string Date => date;
            public HistoryResults Results => results;
            public bool IsExpanded { get; set; } = expanded;
            public bool IsHeader => true;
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
            YuyukoHistory.Period[] publicPeriods = [];
            OnlineRecent.MonthlyShip[] monthlyShips = [];
            CancellationTokenSource? sharedRequest = null;
            SharedHistory.Result? sharedHistory = null;
            int? sharedDays = null;
            CancellationTokenSource? historyRequest = null;
            CancellationTokenSource? replayExperienceRequest = null;
            (string Account, int Days, int Matches)? replayExperienceKey = null;
            ReplayPostBattle.ParticipantExperience[] replayExperience = [];
            bool updatingFavorites = false;
            HistoryAccount? ReportAccount() => other ?? accountChoice.SelectedItem as HistoryAccount;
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
            var periods = Choice(recentBar, "PersonalPeriod", 190, english: true);
            periods.ItemsSource = Enumerable.Range(1, 30).Select(days =>
                new ComboBoxItem { Content = string.Format(R("PersonalDays"), days), Tag = days })
                .Append(new ComboBoxItem { Content = R("PersonalAllRecorded"), Tag = 0 }).ToArray();
            periods.MaxDropDownHeight = 360;
            periods.SelectedIndex = 6;
            var dateRange = new TextBlock { Foreground = ReportMuted, VerticalAlignment = VerticalAlignment.Center };
            recentBar.Children.Add(dateRange);
            var recentReport = Report(recentPanel, minimumHeightScale: .82);
            JObject? expected = PersonalRating.LocalExpected();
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
                if (other is { Name: string otherName } && periods.SelectedItem is ComboBoxItem { Tag: int otherDays })
                {
                    if (onlineTotals?.Hidden == true || profileId == null)
                    {
                        ReportText(recentReport, R(onlineStatus), 16);
                        return;
                    }
                    var avatar = recentClans.GetValueOrDefault(other).Avatar;
                    ReportIdentity(recentReport, otherName, other.Region, onlineTotals?.Clan, onlineTotals?.ClanColor, null, avatar, compact: true);
                    ReportText(recentReport, otherDays == 0 ? R("PersonalAllRecordedTitle") :
                        string.Format(R("PersonalRecentTitle"), otherDays), 34);
                    PlayerReports.Recent? report = null;
                    try
                    {
                        if (onlineTotals is { } current)
                        {
                            LoadSharedRecent(other.Region, current, otherDays);
                            report = PlayerReports.Compare(other.Region, current, onlineObservedAt, otherDays);
                        }
                    }
                    catch (Exception ex) when (IsStoreError(ex))
                    {
                        LogUtils.WriteError("Read recent player snapshots", ex);
                        playerNote.Text = R("PersonalStorageFailed");
                    }
                    if (sharedHistory?.Report is { } cloud && (report == null ||
                        (cloud.From < report.From && cloud.Totals.Modes.First(m => m.Mode == "pvp").Battles >=
                            report.Totals.Modes.First(m => m.Mode == "pvp").Battles)))
                        report = cloud;
                    if (otherDays == 0 || report is null or { PartialWindow: true }) LoadOnlineRecent();
                    LoadReplayExperience(other, profileId, otherDays);
                    var todayLocal = DateOnly.FromDateTime(onlineObservedAt.LocalDateTime);
                    var remote = onlineHistory == null ? null : OnlineRecent.Select(onlineHistory, todayLocal, otherDays);
                    var firstDay = otherDays > 0 ? todayLocal.AddDays(1 - otherDays) : DateOnly.MinValue;
                    var localSamples = replayExperience.Where(sample => sample.PlayedAt is DateTimeOffset time &&
                        DateOnly.FromDateTime(time.LocalDateTime) >= firstDay).ToArray();
                    var snapshotCount = report?.Totals.Modes.First(mode => mode.Mode == "pvp").Battles ?? 0;
                    var priorToSnapshot = remote == null ? null :
                        OnlineRecent.BeforeSnapshot(onlineHistory!, remote, todayLocal, otherDays, report);
                    var tail = priorToSnapshot != null ? report : null;
                    var supplement = YuyukoHistory.Select(publicPeriods, firstDay, onlineObservedAt, onlineTotals, report);
                    OnlineRecent.Summary? earlier = null;
                    if (supplement != null && onlineHistory != null)
                    {
                        earlier = OnlineRecent.EarlierHistory(onlineHistory, todayLocal, otherDays, supplement.Start);
                        long combined = (earlier?.Modes.Sum(row => row.Battles) ?? 0) + supplement.Ships.Sum(row => row.Stats.Battles);
                        long existing = ((priorToSnapshot ?? remote)?.Modes.Sum(row => row.Battles) ?? 0) + (tail == null ? 0 : snapshotCount);
                        var byMode = supplement.Ships.ToLookup(ship => ship.Stats.Mode);
                        var losesMode = remote?.Modes.Any(mode => mode.Battles >
                            (earlier?.Modes.FirstOrDefault(row => row.Mode == mode.Mode)?.Battles ?? 0) +
                            byMode[mode.Mode].Sum(ship => ship.Stats.Battles)) == true;
                        if (losesMode || combined < existing || combined <= snapshotCount || combined < localSamples.Length ||
                            localSamples.Where(row => row.PlayedAt >= supplement.Start).GroupBy(row => (row.ShipId, row.Mode))
                                .Any(group => !byMode[group.Key.Mode!].Any(ship => ship.ShipId == group.Key.ShipId &&
                                    ship.Stats.Battles >= group.LongCount())))
                            supplement = null;
                    }
                    if (priorToSnapshot != null) remote = priorToSnapshot;
                    if (supplement != null)
                    {
                        var prior = localSamples.Where(row => row.PlayedAt < supplement.Start).ToArray();
                        var extra = earlier == null ? prior.DistinctBy(row => row.ArenaId).ToArray() : OnlineRecent.Outside(earlier, prior);
                        var from = earlier?.From ?? DateOnly.FromDateTime(supplement.Start.LocalDateTime);
                        foreach (var row in extra)
                        {
                            var day = DateOnly.FromDateTime(row.PlayedAt!.Value.LocalDateTime);
                            if (day < from) from = day;
                        }
                        dateRange.Text = ReportDates(from, todayLocal);
                        var verified = OnlineRecent.FillSnapshot(OnlineRecent.FillMonthFrags(earlier, monthlyShips),
                            report, profileId, onlineObservedAt, supplement);
                        RenderOnlineRecent(recentReport, verified, expected, otherDays, replayExperience, extra,
                            onlineTotals, supplement: supplement);
                    }
                    else if (remote != null && remote.Modes.Any(mode => mode.Battles > 0) &&
                        (tail != null || OnlineRecent.PreferOnline(report, remote) ||
                         otherDays == 0 && remote.Modes.Sum(row => row.Battles) > snapshotCount))
                    {
                        var extra = OnlineRecent.Outside(remote, localSamples)
                            .Where(row => tail == null || row.PlayedAt <= tail.From).ToArray();
                        var from = remote.From;
                        var to = tail == null ? remote.To : todayLocal;
                        foreach (var sample in extra)
                        {
                            var day = DateOnly.FromDateTime(sample.PlayedAt!.Value.LocalDateTime);
                            if (day < from) from = day;
                            if (day > to) to = day;
                        }
                        dateRange.Text = string.Format(R("PersonalOnlineAvailable"), ReportDates(from, to));
                        var verified = OnlineRecent.FillSnapshot(OnlineRecent.FillMonthFrags(remote, monthlyShips),
                            tail == null ? report : null, profileId, onlineObservedAt);
                        RenderOnlineRecent(recentReport, verified, expected, otherDays, replayExperience, extra, onlineTotals, tail);
                    }
                    else if (report != null && snapshotCount > 0 && snapshotCount >= localSamples.Length)
                    {
                        string fromFormat = report.HasTime ? HistoryResults.TimestampFormat : HistoryResults.DateFormat;
                        dateRange.Text = $"{report.From.ToString(fromFormat, CultureInfo.InvariantCulture)} – " +
                            report.To.ToString(HistoryResults.TimestampFormat, CultureInfo.InvariantCulture);
                        var samples = report.HasTime ? replayExperience.Where(sample =>
                            sample.PlayedAt > report.From && sample.PlayedAt <= report.To).ToArray() : [];
                        RenderPlayerRecent(recentReport, report, expected, samples);
                    }
                    else if (localSamples.Length > 0)
                    {
                        var dates = localSamples.Select(sample => DateOnly.FromDateTime(sample.PlayedAt!.Value.LocalDateTime));
                        dateRange.Text = string.Format(R("PersonalOnlineAvailable"), ReportDates(dates.Min(), dates.Max()));
                        RenderOnlineRecent(recentReport, null, expected, otherDays, localSamples);
                    }
                    else if (historyRequest == null && replayExperienceRequest == null && sharedRequest == null)
                        ReportText(recentReport, R(snapshotCount == 0 && report is { PartialWindow: false }
                            ? "PersonalSnapshotZeroBattles" : "PersonalNoPlayerSnapshot"), 15);

                    if (historyRequest != null || replayExperienceRequest != null || sharedRequest != null)
                        ReportText(recentReport, R("PersonalLoadingOnlineHistory"), 13, "Muted");
                    if (sharedHistory != null)
                        ReportText(recentReport, string.Format(R("PersonalSharedSince"),
                            sharedHistory.Baseline.ToString(HistoryResults.TimestampFormat, CultureInfo.InvariantCulture)), 12, "Muted");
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
                bool developerMode = Properties.Settings.Default.DeveloperMode;
                var catalog = TestShips.Current;
                var period = matches.Where(entry => entry.IsRandom && account.Matches(entry) &&
                    (days == 0 || entry.Day is DateOnly day && day >= since && day <= today) &&
                    !catalog.Mask(ShipId(entry), developerMode)).ToArray();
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
                        string label = ShipInfoUtils.GetShipNameByID(ShipId(sample) ?? "-1", LanguageExt.GetLanguageByName(Properties.Settings.Default.ShipNameLanguage), sample.RecordedShip);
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
                    (counts.Unknown > 0 ? $" / {string.Format(T("HistoryUnknownCount"), counts.Unknown)}" : ""), 12, "Muted");
                ReportText(recentReport, R("PersonalCoverage"), 12, "Muted");
            }

            async void LoadSharedRecent(Server region, ReplayStatsClient.AccountTotals account, int days)
            {
                if (sharedDays == days) return;
                sharedRequest?.Cancel();
                using var request = new CancellationTokenSource();
                sharedDays = days;
                sharedHistory = null;
                sharedRequest = request;
                var observed = onlineObservedAt;
                await Task.Yield();
                var result = await SharedHistory.Load(region, account, observed, days, request.Token);
                if (sharedRequest != request) return;
                sharedRequest = null;
                sharedHistory = result;
                if (window.IsLoaded) RenderRecent();
            }

            async void LoadOnlineRecent()
            {
                if (tabs.SelectedItem != recent || other == null || onlineTotals?.Hidden == true || profileId is not string accountId ||
                    historyRequest != null || onlineHistory != null) return;
                using var request = new CancellationTokenSource();
                historyRequest = request;
                var today = DateOnly.FromDateTime(onlineObservedAt.LocalDateTime);
                var region = other.Region;
                try
                {
                    await Task.Yield();
                    var publicTask = YuyukoHistory.Load(region, accountId, request.Token);
                    var reports = await OnlineRecent.Load(accountId, today, request.Token, includeShips: false);
                    if (request.IsCancellationRequested || !window.IsLoaded) return;
                    onlineHistory = reports;
                    RenderRecent();
                    var monthTask = OnlineRecent.LoadMonths(accountId, reports, request.Token);
                    var shipTask = OnlineRecent.LoadShips(accountId, reports, today, request.Token);
                    var first = await Task.WhenAny(publicTask, shipTask);
                    if (request.IsCancellationRequested || !window.IsLoaded) return;
                    if (first == publicTask) publicPeriods = await publicTask;
                    else onlineHistory = await shipTask;
                    RenderRecent();
                    await Task.WhenAll(publicTask, shipTask);
                    if (request.IsCancellationRequested || !window.IsLoaded) return;
                    publicPeriods = await publicTask;
                    onlineHistory = await shipTask;
                    if (!monthTask.IsCompleted) RenderRecent();
                    var cards = await monthTask;
                    if (!request.IsCancellationRequested && window.IsLoaded) monthlyShips = cards;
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
                    await catalogUpdate;
                    var catalog = TestShips.Current;
                    if (!request.IsCancellationRequested && window.IsLoaded)
                        replayExperience = Properties.Settings.Default.DeveloperMode ? scores :
                            scores.Where(row => !catalog.Mask(row.ShipId, false)).ToArray();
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
                sharedRequest?.Cancel();
                sharedRequest = null;
                sharedDays = null;
                sharedHistory = null;
                historyRequest?.Cancel();
                historyRequest = null;
                onlineHistory = null;
                publicPeriods = [];
                monthlyShips = [];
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
            periods.SelectionChanged += (_, _) => RenderRecent();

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
                if (tabs.SelectedItem is TabItem { Header: string heading })
                {
                    if (tabs.SelectedItem == recent || tabs.SelectedItem == overall) heading = T("NavPlayerStats");
                    window.Title = heading + " · " + T("WindowTitleWaterQuality");
                }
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

        internal static void RenderOnlineRecent(StackPanel report, OnlineRecent.Summary? recent, JObject? expected, int requestedDays,
            ReplayPostBattle.ParticipantExperience[] replays, ReplayPostBattle.ParticipantExperience[]? outside = null,
            ReplayStatsClient.AccountTotals? account = null, PlayerReports.Recent? tail = null,
            YuyukoHistory.Period? supplement = null)
        {
            var experience = recent == null ? null : OnlineRecent.ReplayExperience(recent, replays);
            var extra = outside ?? (recent == null ? replays.DistinctBy(row => row.ArenaId).ToArray() :
                OnlineRecent.Outside(recent, replays));
            var online = recent?.Modes.Where(mode => mode.Battles > 0).ToArray() ?? [];
            long onlineCount = online.Sum(mode => mode.Battles);
            var ships = recent?.Ships ?? [];
            var lifetime = account?.Ships.ToDictionary(ship => (ship.Stats.Mode, ship.ShipId));
            var matched = experience?.Matched ?? [];
            var samples = matched.ToLookup(row => (row.Mode, row.ShipId));
            var details = new List<ReplayStatsClient.ShipMode>();
            foreach (var ship in ships)
            {
                var stats = ship.Stats;
                var key = (stats.Mode, ship.ShipId);
                // A lifetime counter belongs to this period only if every battle for this ship and mode is present.
                if (supplement?.Ships.Any(item => item.ShipId == ship.ShipId && item.Stats.Mode == stats.Mode) != true &&
                    lifetime?.GetValueOrDefault(key)?.Stats is { } all && all.Battles == stats.Battles &&
                    all.Wins == stats.Wins && all.Damage is long damage && stats.Damage is long recorded &&
                    Math.Abs(damage - recorded) <= stats.Battles && (stats.Frags == null || all.Frags == stats.Frags))
                    stats = all;
                // Zero across the entire career proves zero in a subset, including genuine no-plane games.
                else if (stats.Planes == null && lifetime?.GetValueOrDefault(key)?.Stats is { Planes: 0 } career &&
                    career.Battles >= stats.Battles)
                    stats = stats with { Planes = 0 };
                details.Add(ship with { Stats = stats });
            }

            static ReplayStatsClient.ShipMode ReplayRow(ReplayPostBattle.ParticipantExperience row) =>
                new(row.ShipId, new(row.Mode ?? "unknown", 1, row.Won == null ? -1 : row.Won.Value ? 1 : 0,
                    row.Damage, row.Frags, row.Experience, row.Planes));

            var laterShips = tail?.Totals.Ships.Where(ship => ship.Stats.Mode != "pvp").ToArray() ?? [];
            var added = extra.Select(ReplayRow).Concat(laterShips).Concat(supplement?.Ships ?? []).ToArray();
            var totals = online.Concat(added.Select(ship => ship.Stats)).ToArray();
            var allShips = details.Concat(added).ToArray();
            var rated = new List<ReplayStatsClient.ShipMode>(added);
            var air = new List<ReplayStatsClient.ShipMode>(added);
            var xp = new List<ReplayStatsClient.ShipMode>(added);
            var estimates = new List<ReplayStatsClient.ShipMode>();
            if (supplement != null)
            {
                var newer = replays.Where(row => row.PlayedAt >= supplement.Start).DistinctBy(row => row.ArenaId)
                    .ToLookup(row => (row.ShipId, row.Mode));
                foreach (var ship in supplement.Ships.Where(row => !row.Stats.Xp.HasValue))
                {
                    var scores = newer[(ship.ShipId, ship.Stats.Mode)].ToArray();
                    bool SameShip(ReplayStatsClient.ShipMode row) =>
                        row.ShipId == ship.ShipId && row.Stats.Mode == ship.Stats.Mode;
                    var saved = supplement.VerifiedScores?.Where(SameShip).ToArray() ?? [];
                    // Replays can overlap the snapshot. Trust the larger verified sample and
                    // exclude inferred games when a replay could already account for them.
                    if (scores.Length > ship.Stats.Battles || saved.Sum(s => s.Stats.Battles) >= scores.Length)
                        xp.AddRange(saved);
                    else xp.AddRange(scores.Select(ReplayRow));
                    if (scores.Length == 0 && supplement.InferredScores != null)
                        estimates.AddRange(supplement.InferredScores.Where(SameShip));
                }
            }
            foreach (var ship in details)
            {
                var row = ship.Stats;
                var recorded = samples[(row.Mode, ship.ShipId)].Select(ReplayRow).ToArray();
                if (recorded.LongLength > row.Battles) recorded = [];
                if (row.Frags.HasValue) rated.Add(ship); else rated.AddRange(recorded);
                if (row.Planes.HasValue) air.Add(ship); else air.AddRange(recorded);
                if (row.Xp.HasValue) xp.Add(ship); else xp.AddRange(recorded);
            }
            // Division totals can arrive before the per-ship charts.
            var listed = details.Select(ship => (ship.Stats.Mode, ship.ShipId)).ToHashSet();
            foreach (var sample in matched.Where(row => !listed.Contains((row.Mode!, row.ShipId))))
            {
                var row = ReplayRow(sample);
                rated.Add(row);
                air.Add(row);
                xp.Add(row);
            }

            static string Metric(IEnumerable<ReplayStatsClient.AccountMode> rows, long count,
                Func<ReplayStatsClient.AccountMode, long?> select, string format)
            {
                var known = rows.Where(row => select(row).HasValue).ToArray();
                long covered = known.Sum(row => row.Battles);
                if (covered == 0 || covered > count) return "—";
                string value = Average(known.Sum(row => select(row)!.Value), covered, format);
                return covered == count ? value : $"{value} ({covered}/{count})";
            }
            (PersonalRating.Rating? Rating, string Wins, string Damage, string Frags, string Planes, string Xp)
                Metrics(ReplayStatsClient.AccountMode[] rows, Func<ReplayStatsClient.ShipMode, bool> include)
            {
                long count = rows.Sum(row => row.Battles);
                var kills = rated.Where(include).Select(ship => ship.Stats).ToArray();
                var projected = estimates.Where(include).ToArray();
                var bxp = Metric(xp.Where(include).Concat(projected).Select(s => s.Stats), count, row => row.Xp, "0");
                var rating = PersonalRating.Calculate(rated.Where(include).Select(ship => new PersonalRating.ShipResult(
                    ship.ShipId, ship.Stats.Battles, ship.Stats.Wins, ship.Stats.Damage, ship.Stats.Frags)), expected, count);
                return (rating, Metric(rows, count, row => row.Wins < 0 ? null : row.Wins, "0.##%"),
                    Metric(rows, count, row => row.Damage, "0"), Metric(kills, count, row => row.Frags, "0.##"),
                    Metric(air.Where(include).Select(s => s.Stats), count, row => row.Planes, "0.##"),
                    projected.Length > 0 && bxp != "—" ? "≈" + bxp : bxp);
            }

            var overall = Metrics(totals, _ => true);
            long battles = totals.Sum(row => row.Battles);
            RatingStrip(report, overall.Rating);
            string battleCount = recent == null || extra.Length == 0 || tail != null || supplement != null ? battles.ToString() :
                $"{battles} ({onlineCount} online + {extra.Length} replay)";
            ReportMetrics(report, battleCount, overall.Wins, overall.Damage, overall.Frags, overall.Planes);
            if (overall.Xp != "—") ReportText(report, string.Format(R("PersonalAverageBxp"), overall.Xp), 18);
            if (estimates.Count > 0)
            {
                var measured = xp.Where(s => s.Stats.Xp.HasValue).Select(s => s.Stats).ToArray();
                ReportText(report, string.Format(R("PersonalInferredBxp"), measured.Sum(s => s.Battles),
                    estimates.Count, Metric(measured, battles, s => s.Xp, "0")), 13, "Muted");
            }
            if (supplement != null)
                ReportText(report, string.Format(R("PersonalPublicBattles"),
                    supplement.Ships.Sum(ship => ship.Stats.Battles), supplement.Start.LocalDateTime.ToString(HistoryResults.DateFormat),
                    battles - supplement.Ships.Sum(ship => ship.Stats.Battles)), 13, "Muted");
            else if (recent == null)
                ReportText(report, R("PersonalReplayOnly"), 13, "Muted");
            else if (overall.Xp == "—" && overall.Planes == "—")
                ReportText(report, R("PersonalNoVerifiedCounters"), 13, "Muted");
            ReportSection(report, R("PersonalByDivision"), compact: true);
            var divisions = ModeTable();
            divisions.ItemsSource = totals.GroupBy(row => row.Mode).Select(group =>
            {
                var values = Metrics(group.ToArray(), ship => ship.Stats.Mode == group.Key);
                var label = DivisionLabel(group.Key switch { "pvp_solo" => 1, "pvp_div2" => 2, "pvp_div3" => 3, _ => null });
                return new PersonalMode(label, group.Sum(row => row.Battles).ToString(), values.Xp,
                    values.Rating?.Label ?? "—", values.Wins, values.Damage, values.Frags, values.Planes);
            }).ToArray();
            report.Children.Add(ReportTable(divisions));
            if (allShips.Length > 0)
            {
                ReportSection(report, R("PersonalByShip"), compact: true);
                var table = StatsTable(("PersonalTier", nameof(RecentShip.Tier), .65), ("ColShip", nameof(RecentShip.Ship), 2.1),
                    ("ColBattles", nameof(RecentShip.Battles), 1), ("PersonalBaseXp", nameof(RecentShip.Xp), 1),
                    ("PersonalRating", nameof(RecentShip.Rating), 1), ("ColWR", nameof(RecentShip.WinRate), 1),
                    ("ColDmg", nameof(RecentShip.Damage), 1), ("PersonalFrags", nameof(RecentShip.Frags), 1),
                    ("PersonalPlanes", nameof(RecentShip.Planes), 1));
                table.ItemsSource = allShips.GroupBy(ship => ship.ShipId).Select(group =>
                {
                    var rows = group.Select(ship => ship.Stats).ToArray();
                    var values = Metrics(rows, ship => ship.ShipId == group.Key);
                    return new RecentShip(TierLabel(ShipInfoUtils.GetShipTierByID(group.Key)),
                        ShipInfoUtils.GetShipNameByID(group.Key, LanguageExt.GetLanguageByName(Properties.Settings.Default.ShipNameLanguage)), (int)rows.Sum(row => row.Battles),
                        values.Xp, values.Rating?.Label ?? "—", values.Wins, values.Damage, values.Frags, values.Planes);
                }).OrderByDescending(ship => ship.Battles).ThenBy(ship => ship.Ship).ToArray();
                table.RowHeight = table.ColumnHeaderHeight = 34;
                report.Children.Add(ReportTable(table));
                long covered = allShips.Sum(ship => ship.Stats.Battles);
                if (covered < battles) ReportText(report, string.Format(R("PersonalOnlineShipCoverage"), covered, battles), 12, "Muted");
            }
            if (supplement != null) ReportText(report, R("PersonalOnlineMissingFields"), 12, "Muted");
            else if (recent != null)
            {
                ReportText(report, recent.Partial && requestedDays > 0
                    ? string.Format(R("PersonalOnlineDayCoverage"), recent.CompleteDays, requestedDays) :
                    R(recent.Partial ? "PersonalOnlinePartial" : "PersonalOnlineCoverage"), 12, "Muted");
                if (tail != null)
                    ReportText(report, string.Format(R("PersonalLaterBattles"), laterShips.Sum(ship => ship.Stats.Battles)), 12, "Muted");
                ReportText(report, R("PersonalOnlineMissingFields"), 12, "Muted");
            }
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
                        ShipInfoUtils.GetShipNameByID(ship.ShipId, LanguageExt.GetLanguageByName(Properties.Settings.Default.ShipNameLanguage)), (int)ship.Stats.Battles,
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
            report.SetResourceReference(TextBlock.FontFamilyProperty, "InterfaceFont");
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
                content.Children.Add(new TextBlock { Text = (string?)ReportStrings[$"ReportSummary{key}"] ?? R(key), TextAlignment = TextAlignment.Center,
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
            if (Application.Current?.TryFindResource("ReportColumnCaption") is DataTemplate caption)
                headerStyle.Setters.Add(new Setter(ContentControl.ContentTemplateProperty, caption));
            grid.ColumnHeaderStyle = headerStyle;
            foreach (var column in columns)
            {
                object header = ReportStrings[$"ReportHeader{column.Label}"] ?? R(column.Label);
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
                if (column.Label is "PersonalBaseXp" or "PersonalRating" or "ColDmg" or "PersonalFrags" or "PersonalPlanes")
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
            if (!double.TryParse(text.Split(' ', 2)[0].TrimStart('≈').TrimEnd('%'), NumberStyles.Number,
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
