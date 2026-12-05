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
using ApeRadar.Utils;
using Microsoft.Data.Sqlite;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ApeRadar
{
    partial class MainWindow
    {
        private static HistoryEncounters.Result ReadEncounters(IEnumerable<MatchEntry> entries,
            IReadOnlyDictionary<string, ReplayStatsSnapshot> snapshots, CancellationToken token)
        {
            var battles = new List<HistoryEncounters.Battle>();
            void Add(MatchEntry entry, HistoryEncounters.Opponent[]? opponents)
            {
                if (opponents != null)
                    battles.Add(new(HistoryResults.Timestamp(entry.Stamp), WoWsNumbers.ReadServer(entry.Region), opponents));
            }

            foreach (var entry in entries.Where(entry => entry.ReplayOnly))
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    var snapshot = snapshots.GetValueOrDefault(entry.File);
                    var opponents = HistoryEncounters.ReplayOpponents(FileUtils.ReadReplayArenaInfo(entry.File), snapshot?.Rows[1]);
                    Add(entry, opponents);
                }
                catch (Exception ex) when (ex is IOException or FileFormatException or UnauthorizedAccessException)
                { LogUtils.WriteError("Read encounter replay", ex); }
            }
            foreach (var source in entries.Where(entry => !entry.ReplayOnly).GroupBy(entry => entry.File))
            {
                var byId = source.ToDictionary(entry => entry.Id);
                try
                {
                    using var db = OpenDb(source.Key, true);
                    using var query = db.CreateCommand();
                    bool imported = source.First().Imported;
                    query.CommandText = imported ? "SELECT Id,Json,ArenaInfo FROM matches" : "SELECT rowid,data FROM battles";
                    using var reader = query.ExecuteReader();
                    while (reader.Read())
                    {
                        token.ThrowIfCancellationRequested();
                        if (!byId.TryGetValue(reader.GetInt64(0), out var match)) continue;
                        try
                        {
                            if (!imported)
                            {
                                Add(match, HistoryStore.Decode(reader.GetString(1))[1].Select(HistoryEncounters.StoredOpponent).ToArray());
                                continue;
                            }
                            var opponents = reader.IsDBNull(1) ? null :
                                HistoryEncounters.ImportedOpponents(JObject.Parse(reader.GetString(1)), match.PlayerName);
                            if (opponents == null && !reader.IsDBNull(2) &&
                                reader.GetString(2) is { Length: > 0 and <= FileUtils.MaxArenaBytes } arena)
                                opponents = HistoryEncounters.ReplayOpponents(JObject.Parse(arena));
                            Add(match, opponents);
                        }
                        catch (Exception ex) when (ex is JsonException or InvalidDataException or InvalidOperationException)
                        { LogUtils.WriteError("Read encounter roster", ex); }
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException)
                { LogUtils.WriteError("Read encounter history", ex); }
            }
            token.ThrowIfCancellationRequested();
            return HistoryEncounters.Count(battles);
        }

        private sealed class EncounterRow(HistoryEncounters.Summary summary, Func<DateTime?, string> relativeTime)
            : INotifyPropertyChanged
        {
            public event PropertyChangedEventHandler? PropertyChanged;
            public string Name => summary.Name;
            public int Count => summary.Count;
            public DateTime? LastSeen => summary.LastSeen;
            public string LastSeenText => summary.LastSeen?.ToString(HistoryResults.TimestampFormat, CultureInfo.InvariantCulture) ?? "—";
            public string Elapsed => relativeTime(summary.LastSeen);
            public void RefreshElapsed() => PropertyChanged?.Invoke(this, new(nameof(Elapsed)));
        }

        private TabItem CreateEncounterHistory(Window window, TabControl tabs, ComboBox accountChoice,
            Func<List<MatchEntry>> matches)
        {
            var body = new DockPanel { Margin = new Thickness(12) };
            var tab = new TabItem { Header = T("HistoryEncounters"), Content = body,
                HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
            var toolbar = Toolbar(body);
            var kind = Choice(toolbar, "EncounterCategory", 138);
            kind.ItemsSource = new[] { T("EncounterPlayers"), T("EncounterClans") };
            kind.SelectedIndex = 0;
            string searchLabel = T("EncounterSearch");
            toolbar.Children.Add(new Label { Content = searchLabel, VerticalAlignment = VerticalAlignment.Center });
            var search = new TextBox { Width = 210, VerticalAlignment = VerticalAlignment.Center };
            System.Windows.Automation.AutomationProperties.SetName(search, searchLabel);
            toolbar.Children.Add(search);
            var description = new TextBlock { Text = T("EncounterExplanation"), TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(5, 0, 5, 10) };
            description.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            DockPanel.SetDock(description, Dock.Top);
            body.Children.Add(description);

            var content = new Grid();
            body.Children.Add(content);
            var grid = new DataGrid { AutoGenerateColumns = false, IsReadOnly = true, RowHeight = 35, ColumnHeaderHeight = 34,
                CanUserAddRows = false, CanUserDeleteRows = false, CanUserSortColumns = true, HeadersVisibility = DataGridHeadersVisibility.Column };
            var status = new TextBlock { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(18), TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
            status.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            content.Children.Add(grid);
            content.Children.Add(status);
            DataGridTextColumn Column(string resource, string property, string sort, int minimum, double width)
            {
                var style = new Style(typeof(TextBlock));
                style.Setters.Add(new Setter(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center));
                style.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(8, 0, 8, 0)));
                style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
                var column = new DataGridTextColumn { Header = T(resource), Binding = new Binding(property), SortMemberPath = sort,
                    MinWidth = minimum, Width = new DataGridLength(width, DataGridLengthUnitType.Star), ElementStyle = style };
                grid.Columns.Add(column);
                return column;
            }
            var nameColumn = Column("DataGridHeaderPlayer", nameof(EncounterRow.Name), nameof(EncounterRow.Name), 142, 2);
            Column("EncounterCount", nameof(EncounterRow.Count), nameof(EncounterRow.Count), 85, 1);
            Column("EncounterElapsed", nameof(EncounterRow.Elapsed), nameof(EncounterRow.LastSeen), 125, 1.3);
            Column("EncounterLastSeen", nameof(EncounterRow.LastSeenText), nameof(EncounterRow.LastSeen), 164, 1.4);

            string RelativeTime(DateTime? stamp)
            {
                if (stamp == null) return "—";
                var age = DateTime.Now - stamp.Value;
                if (age.TotalDays >= 1) return string.Format(T("EncounterDaysAgo"), age.Days, age.Hours);
                if (age.TotalHours >= 1) return string.Format(T("EncounterHoursAgo"), age.Hours, age.Minutes);
                return age.TotalMinutes >= 1 ? string.Format(T("EncounterMinutesAgo"), age.Minutes) : T("EncounterJustNow");
            }

            var cache = new Dictionary<HistoryAccount, HistoryEncounters.Result>();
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
                view.Filter = item => item is EncounterRow row && row.Name.Contains(phrase, StringComparison.CurrentCultureIgnoreCase);
                Status(view.IsEmpty ? phrase.Length == 0 ? "EncounterEmpty" : "EncounterNoResults" : null);
            }
            void Render()
            {
                if (result == null) return;
                bool clans = kind.SelectedIndex == 1;
                nameColumn.Header = T(clans ? "EncounterClan" : "DataGridHeaderPlayer");
                grid.ItemsSource = (clans ? result.Clans : result.Players).Select(row => new EncounterRow(row, RelativeTime)).ToArray();
                foreach (var column in grid.Columns) column.SortDirection = null;
                grid.Columns[1].SortDirection = ListSortDirection.Descending;
                Search();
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
                    Status("EncounterSelectAccount");
                    return;
                }
                bool keepRows = background && shownAccount == account && result != null;
                if (!keepRows)
                {
                    result = null;
                    grid.ItemsSource = null;
                }
                if (!cache.TryGetValue(account, out var cached))
                {
                    if (!keepRows) Status("EncounterLoading");
                    using var request = new CancellationTokenSource();
                    loading = request;
                    try
                    {
                        var entries = matches().Where(account.Matches).ToArray();
                        var snapshots = new Dictionary<string, ReplayStatsSnapshot>(replayStats, StringComparer.OrdinalIgnoreCase);
                        var computed = await Task.Run(() => ReadEncounters(entries, snapshots, request.Token), request.Token);
                        if (request.IsCancellationRequested) return;
                        result = cache[account] = computed;
                    }
                    catch (OperationCanceledException) when (request.IsCancellationRequested) { return; }
                    catch (Exception ex) when (ex is IOException or SqliteException or UnauthorizedAccessException or JsonException or InvalidOperationException)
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

            kind.SelectionChanged += (_, _) => Render();
            search.TextChanged += (_, _) => Search();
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
