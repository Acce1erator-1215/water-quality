using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;
using WaterQuality.Models;
using WaterQuality.Utils;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace WaterQuality
{
    partial class MainWindow
    {
        internal static HistoryEncounters.Result ReadEncounters(IEnumerable<MatchEntry> entries,
            CancellationToken token)
        {
            var battles = new List<HistoryEncounters.Battle>();
            void Add(MatchEntry entry, HistoryEncounters.Participant[]? participants)
            {
                if (participants != null)
                    battles.Add(new(HistoryResults.Timestamp(entry.Stamp), WoWsNumbers.ReadServer(entry.Region), participants));
            }

            // Only replay-only matches need supplemental clan and account data.
            var wanted = entries.Where(entry => entry.ReplayOnly).Select(entry => entry.File)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var snapshots = new Dictionary<string, HistoryEncounters.Participant[][]>(StringComparer.OrdinalIgnoreCase);
            foreach (var (path, snapshot) in ReadReplaySnapshots(wanted, token))
                if (snapshot != null) snapshots[path] = HistoryEncounters.Identities(snapshot.Rows);
            foreach (var entry in entries.Where(entry => entry.ReplayOnly))
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    snapshots.Remove(entry.File, out var rows);
                    Add(entry, HistoryEncounters.WithIdentities(FileUtils.ReadReplayArenaInfo(entry.File), rows));
                }
                catch (Exception ex) when (ex is IOException or FileFormatException or UnauthorizedAccessException)
                { LogUtils.WriteError("Read encounter replay", ex); }
            }
            foreach (var source in entries.Where(entry => !entry.ReplayOnly).GroupBy(entry => entry.File))
            {
                var byId = source.ToDictionary(entry => entry.Id);
                try
                {
                    bool imported = source.First().Imported;
                    foreach (var row in LocalStorage.Read(source.Key,
                        imported ? LocalStorage.Query.ImportedRosters : LocalStorage.Query.LocalRosters))
                    {
                        token.ThrowIfCancellationRequested();
                        if (!byId.TryGetValue(row[0].GetInt64(), out var match)) continue;
                        try
                        {
                            if (!imported)
                            {
                                Add(match, HistoryEncounters.StoredParticipants(HistoryStore.Decode(row[1].GetString()!), match.PlayerName));
                                continue;
                            }
                            var participants = row[1].GetString() == null ? null :
                                HistoryEncounters.ImportedParticipants(row[1].GetString()!, match.PlayerName);
                            if (participants == null && row[2].GetString() is { Length: > 0 and <= FileUtils.MaxArenaBytes } arena)
                                participants = HistoryEncounters.ReplayParticipants(JObject.Parse(arena));
                            Add(match, participants);
                        }
                        catch (Exception ex) when (ex is JsonException or InvalidDataException or InvalidOperationException)
                        { LogUtils.WriteError("Read encounter roster", ex); }
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                { LogUtils.WriteError("Read encounter history", ex); }
            }
            token.ThrowIfCancellationRequested();
            return HistoryEncounters.Count(battles);
        }

        private sealed record TrackedPlayer(Server Server, string Name, string? Id);

        private sealed class EncounterRow(string name, string? clan, Server server, string? id, HistoryEncounters.Summary? summary,
            int? rangeCount, bool tracked, Func<DateTime?, string> relativeTime, string side = "", Player? player = null)
            : INotifyPropertyChanged
        {
            public event PropertyChangedEventHandler? PropertyChanged;
            public string Name => name;
            public string? Clan => clan;
            public Server Server => server;
            public string? Id => id;
            public bool Tracked => tracked;
            public string DisplayName => tracked ? $"★ {name}" : name;
            public int? Count => summary?.Count ?? (rangeCount.HasValue ? 0 : null);
            public int? RangeCount => rangeCount;
            public int Peak { get; set; } = 1;
            public DateTime? LastSeen => summary?.LastSeen;
            public string LastSeenText => LastSeen?.ToString(HistoryResults.TimestampFormat, CultureInfo.InvariantCulture) ?? "—";
            public string Elapsed => relativeTime(LastSeen);
            public string Side => side;
            public string? Ship => player?.ShipName;
            public double? AverageDamage => player is { Battles: > 0, AccountAvgDamage: >= 0 } ? player.AccountAvgDamage : null;
            public IEnumerable<DateTime?> Dates => summary?.Times ?? [];
            public void RefreshElapsed() => PropertyChanged?.Invoke(this, new(nameof(Elapsed)));
        }

        private TabItem CreateEncounterHistory(Window window, TabControl tabs, ComboBox accountChoice,
            Func<List<MatchEntry>> matches)
        {
            var body = new DockPanel { Margin = new Thickness(12) };
            var tab = new TabItem { Header = T("PlayerTracker"), Content = body,
                HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
            var toolbar = Toolbar(body);
            var kind = Choice(toolbar, "EncounterCategory", 146);
            kind.ItemsSource = new[] { T("EncounterPlayers"), T("EncounterClans"), T("EncounterCurrent") };
            kind.SelectedIndex = 0;
            var period = Choice(toolbar, "EncounterPeriod", 144);
            period.ItemsSource = new[] { T("EncounterAllTime"), T("EncounterLast7"), T("EncounterLast30"), T("EncounterLast90") };
            period.SelectedIndex = 0;
            string searchLabel = T("EncounterSearch");
            toolbar.Children.Add(new Label { Content = searchLabel, VerticalAlignment = VerticalAlignment.Center });
            var search = new TextBox { Width = 180, VerticalAlignment = VerticalAlignment.Center };
            System.Windows.Automation.AutomationProperties.SetName(search, searchLabel);
            toolbar.Children.Add(search);
            var watch = new Button { IsEnabled = false, Margin = new Thickness(9, 0, 4, 0), Content = T("EncounterTrack") };
            var watchedOnly = new CheckBox { Content = T("EncounterTrackedOnly"), VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(4, 0, 0, 0) };
            toolbar.Children.Add(watch);
            toolbar.Children.Add(watchedOnly);
            var summary = SummaryStrip(body);
            var people = new HistoryMetric(summary, T("EncounterPlayers"), "AnalysisAllyInk");
            var repeated = new HistoryMetric(summary, T("TrackerRepeat"), "TrackerInk");
            var most = new HistoryMetric(summary, T("TrackerMost"), "Muted");
            var description = new TextBlock { Text = T("EncounterExplanation"), TextWrapping = TextWrapping.Wrap,
                FontSize = 11, Margin = new Thickness(0, 8, 0, 0) };
            description.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            DockPanel.SetDock(description, Dock.Bottom);
            body.Children.Add(description);

            var recentDates = new ListBox { MaxHeight = 125 };
            var detail = new Expander { Header = T("EncounterDates"), Content = recentDates,
                Margin = new Thickness(2, 8, 2, 0), Visibility = Visibility.Collapsed };
            DockPanel.SetDock(detail, Dock.Bottom);
            body.Children.Add(detail);
            var content = new Grid();
            body.Children.Add(content);
            var grid = new DataGrid { Style = (Style)FindResource("HistoryStatsGrid") };
            var status = new TextBlock { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(18), TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
            status.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            content.Children.Add(grid);
            content.Children.Add(status);
            DataGridTextColumn Column(string resource, string property, string sort, int minimum, double width, string? tint = null)
            {
                var style = new Style(typeof(TextBlock));
                style.Setters.Add(new Setter(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center));
                style.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(12, 0, 12, 0)));
                bool numeric = property is nameof(EncounterRow.Count) or nameof(EncounterRow.AverageDamage);
                if (numeric) style.Setters.Add(new Setter(TextBlock.TextAlignmentProperty, TextAlignment.Right));
                style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
                if (tint != null)
                    style.Setters.Add(new Setter(TextBlock.ForegroundProperty, new DynamicResourceExtension(tint)));
                if (property == nameof(EncounterRow.DisplayName))
                {
                    style.Setters.Add(new Setter(TextBlock.FontWeightProperty, FontWeights.SemiBold));
                    var tracked = new DataTrigger { Binding = new Binding(nameof(EncounterRow.Tracked)), Value = true };
                    tracked.Setters.Add(new Setter(TextBlock.ForegroundProperty, new DynamicResourceExtension("TrackerInk")));
                    tracked.Setters.Add(new Setter(TextBlock.FontWeightProperty, FontWeights.Bold));
                    style.Triggers.Add(tracked);
                }
                style.Setters.Add(new Setter(FrameworkElement.ToolTipProperty, new Binding(property)));
                var column = new DataGridTextColumn { Header = T(resource),
                    Binding = new Binding(property) { TargetNullValue = "—", StringFormat = property == nameof(EncounterRow.AverageDamage) ? "{0:N0}" : null },
                    SortMemberPath = sort,
                    MinWidth = minimum, Width = new DataGridLength(width, DataGridLengthUnitType.Star), ElementStyle = style };
                if (numeric) column.HeaderStyle = (Style)FindResource("HistoryNumericHeader");
                grid.Columns.Add(column);
                return column;
            }
            var nameColumn = Column("DataGridHeaderPlayer", nameof(EncounterRow.DisplayName), nameof(EncounterRow.Name), 135, 2);
            var clanColumn = Column("EncounterClan", nameof(EncounterRow.Clan), nameof(EncounterRow.Clan), 75, .7, "Muted");
            var sideColumn = Column("EncounterSide", nameof(EncounterRow.Side), nameof(EncounterRow.Side), 64, .7);
            var rangeColumn = new DataGridTemplateColumn { Header = T("EncounterRangeCount"), MinWidth = 142,
                Width = new DataGridLength(1.55, DataGridLengthUnitType.Star), SortMemberPath = nameof(EncounterRow.RangeCount),
                HeaderStyle = (Style)FindResource("HistoryNumericHeader"), CellTemplate = (DataTemplate)FindResource("EncounterCountCell") };
            grid.Columns.Add(rangeColumn);
            var totalColumn = Column("EncounterCount", nameof(EncounterRow.Count), nameof(EncounterRow.Count), 108, .85);
            Column("EncounterElapsed", nameof(EncounterRow.Elapsed), nameof(EncounterRow.LastSeen), 150, 1.15);
            var dateColumn = Column("EncounterLastSeen", nameof(EncounterRow.LastSeenText), nameof(EncounterRow.LastSeen), 165, 1.4, "Muted");
            var shipColumn = Column("ColShip", nameof(EncounterRow.Ship), nameof(EncounterRow.Ship), 105, 1.35);
            var damageColumn = Column("ColDmg", nameof(EncounterRow.AverageDamage), nameof(EncounterRow.AverageDamage), 81, 1);

            string RelativeTime(DateTime? stamp)
            {
                if (stamp == null) return "—";
                var age = DateTime.Now - stamp.Value;
                if (age.TotalDays >= 1) return string.Format(T("EncounterDaysAgo"), age.Days, age.Hours);
                if (age.TotalHours >= 1) return string.Format(T("EncounterHoursAgo"), age.Hours, age.Minutes);
                return age.TotalMinutes >= 1 ? string.Format(T("EncounterMinutesAgo"), age.Minutes) : T("EncounterJustNow");
            }

            var cache = new Dictionary<HistoryAccount, HistoryEncounters.Result>();
            TrackedPlayer[] trackedPlayers;
            try { trackedPlayers = JsonConvert.DeserializeObject<TrackedPlayer[]>(Properties.Settings.Default.TrackedPlayers) ?? []; }
            catch (JsonException ex)
            {
                LogUtils.WriteError("Read tracked player list", ex);
                trackedPlayers = [];
            }
            static bool SamePlayer(TrackedPlayer target, Server server, string name, string? id) =>
                target.Server == server &&
                (target.Id != null && id != null ? target.Id == id : string.Equals(target.Name, name, StringComparison.OrdinalIgnoreCase));
            bool IsTracked(Server server, string name, string? id) => trackedPlayers.Any(item => SamePlayer(item, server, name, id));
            HistoryEncounters.Result? result = null;
            HistoryAccount? shownAccount = null;
            CancellationTokenSource? loading = null;
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
            timer.Tick += (_, _) =>
            {
                if (grid.ItemsSource is EncounterRow[] rows)
                    foreach (var row in rows) row.RefreshElapsed();
            };
            void Status(string? key)
            {
                status.Text = key == null ? "" : T(key);
                status.Visibility = key == null ? Visibility.Collapsed : Visibility.Visible;
            }
            void Search()
            {
                if (grid.ItemsSource == null) return;
                string phrase = search.Text.Trim();
                var view = CollectionViewSource.GetDefaultView(grid.ItemsSource);
                bool onlyTracked = kind.SelectedIndex != 1 && watchedOnly.IsChecked == true;
                view.Filter = item => item is EncounterRow row &&
                    (onlyTracked ? row.Tracked : kind.SelectedIndex == 2 || row.RangeCount > 0) &&
                    (row.Name.Contains(phrase, StringComparison.OrdinalIgnoreCase) ||
                        row.Clan?.Contains(phrase, StringComparison.OrdinalIgnoreCase) == true);
                int count = 0, repeatCount = 0;
                EncounterRow? top = null;
                foreach (EncounterRow row in view)
                {
                    count++;
                    if (row.RangeCount > 1) repeatCount++;
                    if (row.RangeCount > (top?.RangeCount ?? 0)) top = row;
                }
                people.Show(count.ToString("N0"), period.SelectedItem as string ?? "",
                    T(kind.SelectedIndex == 1 ? "TrackerClans" : "TrackerPlayers"));
                repeated.Show(repeatCount.ToString("N0"), count > 0 ? ((double)repeatCount / count).ToString("0.#%") : "—");
                most.Show(top?.RangeCount?.ToString("N0") ?? "—", top?.Name ?? "");
                summary.Visibility = Visibility.Visible;
                Status(view.IsEmpty ? kind.SelectedIndex == 2 && DataContext is not Battlefield ? "EncounterNoCurrent" :
                    phrase.Length == 0 && watchedOnly.IsChecked != true ? "EncounterEmpty" : "EncounterNoResults" : null);
            }
            void Render()
            {
                bool clans = kind.SelectedIndex == 1;
                bool current = kind.SelectedIndex == 2;
                totalColumn.Visibility = period.SelectedIndex == 0 ? Visibility.Collapsed : Visibility.Visible;
                rangeColumn.Header = T(period.SelectedIndex == 0 ? "EncounterCount" : "EncounterRangeCount");
                watchedOnly.Visibility = watch.Visibility = clans ? Visibility.Collapsed : Visibility.Visible;
                description.Text = T(current ? "EncounterCurrentHelp" : "EncounterExplanation");
                if (!current && (clans || watchedOnly.IsChecked != true) && result == null)
                {
                    grid.ItemsSource = null;
                    return;
                }
                var selected = grid.SelectedItem as EncounterRow;
                int days = period.SelectedIndex switch { 1 => 7, 2 => 30, 3 => 90, _ => 0 };
                DateTime? cutoff = days == 0 ? null : DateTime.Today.AddDays(1 - days);
                nameColumn.Header = T(clans ? "EncounterClan" : "DataGridHeaderPlayer");
                clanColumn.Visibility = clans ? Visibility.Collapsed : Visibility.Visible;
                sideColumn.Visibility = shipColumn.Visibility = damageColumn.Visibility = current ? Visibility.Visible : Visibility.Collapsed;
                dateColumn.Visibility = current ? Visibility.Collapsed : Visibility.Visible;
                EncounterRow[] rows;
                if (current)
                {
                    var battle = DataContext as Battlefield;
                    var own = battle?.Allies.FirstOrDefault(row => row.Relation == "0");
                    var lookup = shownAccount?.Name != null && own != null &&
                        string.Equals(shownAccount.Name, own.Name, StringComparison.OrdinalIgnoreCase) &&
                        (shownAccount.Region == Server.AUTO || shownAccount.Region == own.Server) ? result?.Players : null;
                    var players = battle?.Allies.Concat(battle.Enemies).Where(row => row.Relation != "0" && WoWsNumbers.IsPlayer(row.Name)).ToArray() ?? [];
                    var identities = players.Select(player => new NativeStatistics.TrackingIdentity(player.Name, (int)player.Server,
                        WoWsNumbers.AccountId(player.ID))).ToArray();
                    var activity = lookup == null ? null : NativeStatistics.ProjectEncounterTracking(lookup, identities, cutoff);
                    rows = players.Select((player, index) =>
                    {
                        string? id = identities[index].Id;
                        int? match = activity?.Matched[index];
                        var summary = match is int matchIndex ? lookup![matchIndex] : null;
                        if (activity == null && lookup != null)
                        {
                            var candidates = lookup.Where(row => row.Server == Server.AUTO || row.Server == player.Server)
                                .Where(row => id != null && row.Id != null ? id == row.Id :
                                    string.Equals(row.Name, player.Name, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
                            summary = candidates is [var unique] ? unique : null;
                        }
                        return new EncounterRow(player.Name, string.IsNullOrWhiteSpace(player.ClanTag) ? null : player.ClanTag.Trim('[', ']'),
                            player.Server, id, summary,
                            match is int found ? activity!.Counts[found] : summary?.CountSince(cutoff) ?? (lookup == null ? null : 0),
                            IsTracked(player.Server, player.Name, id), RelativeTime,
                            T(player.Relation == "2" ? "LabelEnemies" : "LabelAllies"), player);
                    }).ToArray();
                }
                else
                {
                    var summaries = (clans ? result?.Clans : result?.Players) ?? [];
                    var activity = NativeStatistics.ProjectEncounterTracking(summaries, [], cutoff);
                    rows = summaries.Select((row, index) => new EncounterRow(row.Name, row.ClanTag, row.Server, row.Id, row,
                        activity?.Counts[index] ?? row.CountSince(cutoff), !clans && IsTracked(row.Server, row.Name, row.Id), RelativeTime)).ToArray();
                    if (!clans && watchedOnly.IsChecked == true)
                        rows = rows.Concat(trackedPlayers.Where(item => !rows.Any(row => SamePlayer(item, row.Server, row.Name, row.Id)))
                            .Select(item => new EncounterRow(item.Name, null, item.Server, item.Id, null,
                                result == null ? null : 0, true, RelativeTime))).ToArray();
                }
                int peak = Math.Max(1, rows.Max(item => item.RangeCount) ?? 0);
                foreach (var item in rows) item.Peak = peak;
                grid.ItemsSource = rows
                    .OrderByDescending(row => row.Tracked).ThenByDescending(row => row.RangeCount).ThenByDescending(row => row.LastSeen).ToArray();
                foreach (var column in grid.Columns) column.SortDirection = null;
                rangeColumn.SortDirection = ListSortDirection.Descending;
                Search();
                if (selected != null)
                    grid.SelectedItem = grid.Items.OfType<EncounterRow>().FirstOrDefault(row => row.Name == selected.Name && row.Server == selected.Server);
            }

            async Task Refresh(bool background = false)
            {
                loading?.Cancel();
                loading = null;
                timer.Stop();
                if (tabs.SelectedItem != tab) return;
                if (accountChoice.SelectedItem is not HistoryAccount { Name: not null } account)
                {
                    result = null;
                    shownAccount = null;
                    grid.ItemsSource = null;
                    if (kind.SelectedIndex == 2 || watchedOnly.IsChecked == true) Render();
                    else Status("EncounterSelectAccount");
                    return;
                }
                bool keepRows = background && shownAccount == account && result != null;
                if (!keepRows)
                {
                    summary.Visibility = Visibility.Collapsed;
                    result = null;
                    grid.ItemsSource = null;
                    if (kind.SelectedIndex == 2) Render();
                }
                if (!cache.TryGetValue(account, out var cached))
                {
                    if (!keepRows) Status("EncounterLoading");
                    using var request = new CancellationTokenSource();
                    loading = request;
                    try
                    {
                        var entries = matches().Where(account.Matches).ToArray();
                        var computed = await Task.Run(() => ReadEncounters(entries, request.Token), request.Token);
                        if (request.IsCancellationRequested) return;
                        result = cache[account] = computed;
                    }
                    catch (OperationCanceledException) when (request.IsCancellationRequested) { return; }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
                    {
                        LogUtils.WriteError("Build encounter history", ex);
                        if (!keepRows) Status("EncounterFailed");
                        return;
                    }
                    finally { if (loading == request) loading = null; }
                }
                else result = cached;
                shownAccount = account;
                Render();
                timer.Start();
            }

            kind.SelectionChanged += (_, _) =>
            {
                Render();
                if (grid.ItemsSource == null) Status(loading == null ? "EncounterSelectAccount" : "EncounterLoading");
            };
            period.SelectionChanged += (_, _) => Render();
            search.TextChanged += (_, _) => Search();
            watchedOnly.Checked += (_, _) => Render();
            watchedOnly.Unchecked += (_, _) => Render();
            grid.SelectionChanged += (_, _) =>
            {
                var row = grid.SelectedItem as EncounterRow;
                watch.IsEnabled = kind.SelectedIndex != 1 && row != null;
                watch.Content = T(row?.Tracked == true ? "EncounterUntrack" : "EncounterTrack");
                var dates = row?.Dates.OfType<DateTime>().OrderDescending().Select(date =>
                    date.ToString(HistoryResults.TimestampFormat, CultureInfo.InvariantCulture)).ToArray() ?? [];
                recentDates.ItemsSource = dates;
                detail.Visibility = dates.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            };
            watch.Click += (_, _) =>
            {
                if (grid.SelectedItem is not EncounterRow row || kind.SelectedIndex == 1) return;
                var updated = row.Tracked
                    ? trackedPlayers.Where(item => !SamePlayer(item, row.Server, row.Name, row.Id)).ToArray()
                    : trackedPlayers.Append(new(row.Server, row.Name, row.Id)).ToArray();
                string before = Properties.Settings.Default.TrackedPlayers;
                try
                {
                    Properties.Settings.Default.TrackedPlayers = JsonConvert.SerializeObject(updated);
                    Properties.Settings.Default.Save();
                    trackedPlayers = updated;
                }
                catch (System.Configuration.ConfigurationErrorsException ex)
                {
                    Properties.Settings.Default.TrackedPlayers = before;
                    LogUtils.WriteError("Save tracked players", ex);
                    Status("EncounterTrackFailed");
                    return;
                }
                Render();
            };
            grid.MouseDoubleClick += async (_, e) =>
            {
                if (kind.SelectedIndex != 1 && e.ChangedButton == System.Windows.Input.MouseButton.Left &&
                    FindPlayerRow(e.OriginalSource as DependencyObject, grid)?.Item is EncounterRow row)
                    await OpenWoWsNumbers(window, row.Name, row.Id, row.Server);
            };
            tabs.SelectionChanged += async (_, e) => { if (e.Source == tabs) await Refresh(); };
            accountChoice.SelectionChanged += async (_, _) => await Refresh();
            var updateTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            updateTimer.Tick += async (_, _) =>
            {
                if (loading != null) return;
                updateTimer.Stop();
                cache.Clear();
                if (tabs.SelectedItem == tab) await Refresh(background: true);
            };
            void SnapshotReady(string path)
            {
                if (!updateTimer.IsEnabled && matches().Any(entry => entry.ReplayOnly &&
                    string.Equals(entry.File, path, StringComparison.OrdinalIgnoreCase)))
                    updateTimer.Start();
            }
            ReplayStatsReady += SnapshotReady;
            window.Closed += (_, _) =>
            {
                ReplayStatsReady -= SnapshotReady;
                loading?.Cancel();
                timer.Stop();
                updateTimer.Stop();
            };
            return tab;
        }
    }
}
