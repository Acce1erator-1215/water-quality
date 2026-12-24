using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using WaterQuality.Models;
using WaterQuality.Utils;

namespace WaterQuality;

partial class MainWindow
{
    internal sealed record EncounterShip(string Name, string Class);
    private sealed record ShipUsageRow(string Name, string Class, string ShipType, int Appearances, int Battles, double Rate);
    private readonly MatchStatistics historyMatchStatistics = new();
    private readonly SemaphoreSlim historyBadgeWorkers = new(2);

    private void HistoryRankBadgeLoaded(object sender, RoutedEventArgs args) => ReadHistoryRankBadge((TextBlock)sender);
    private void HistoryRankBadgeChanged(object sender, DependencyPropertyChangedEventArgs args)
    {
        if (sender is TextBlock { IsLoaded: true } badge) ReadHistoryRankBadge(badge);
    }
    private void HistoryRankBadgeUnloaded(object sender, RoutedEventArgs args)
    {
        if (sender is TextBlock badge)
        {
            (badge.Tag as CancellationTokenSource)?.Cancel();
            badge.Tag = null;
        }
    }

    private async void ReadHistoryRankBadge(TextBlock badge)
    {
        (badge.Tag as CancellationTokenSource)?.Cancel();
        badge.Tag = null;
        badge.Text = "—";
        badge.ToolTip = T("HistoryRankUnavailable");
        if (badge.DataContext is not MatchEntry entry) return;
        using var request = new CancellationTokenSource();
        badge.Tag = request;
        badge.ToolTip = T("HistoryRankLoading");
        try
        {
            await historyBadgeWorkers.WaitAsync(request.Token);
            NativeStatistics.BattleRank? rank;
            try { rank = await Task.Run(() => historyMatchStatistics.Rank(entry, request.Token), request.Token); }
            finally { historyBadgeWorkers.Release(); }
            if (request.IsCancellationRequested) return;
            badge.ToolTip = rank == null ? T("HistoryRankUnavailable") :
                string.Format(T(rank.Tied ? "HistoryRankTied" : "HistoryMatchRank"), rank.Place, rank.TeamSize);
            if (rank != null)
                badge.Text = string.Format(T(rank.Tied ? "HistoryRankCardTied" : "HistoryRankCard"), rank.Place);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        finally { if (ReferenceEquals(badge.Tag, request)) badge.Tag = null; }
    }

    internal sealed class MatchStatistics
    {
        private readonly record struct RankKey(string Stamp, string Owner, string Region, string Ship);
        private sealed record Verified(string Revision, NativeStatistics.BattleRank Rank);
        private readonly string database;
        private readonly Lazy<ConcurrentDictionary<RankKey, Verified>> verified;
        private readonly ConcurrentDictionary<RankKey, Verified> dirty = new();
        private readonly ConcurrentDictionary<RankKey, string> noResult = new();
        private readonly object saveGate = new();
        private readonly object[] scanGates = Enumerable.Range(0, 16).Select(_ => new object()).ToArray();
        private readonly ConcurrentDictionary<(string Path, string Revision), string[]> replayShips = new();

        internal MatchStatistics(string? database = null)
        {
            this.database = database ?? HistoryStore.LocalDb;
            verified = new(ReadVerified);
        }

        private ConcurrentDictionary<RankKey, Verified> ReadVerified()
        {
            var rows = new ConcurrentDictionary<RankKey, Verified>();
            if (!File.Exists(database)) return rows;
            try
            {
                foreach (var row in LocalStorage.Read(database, LocalStorage.Query.TeamRanks))
                {
                    if (!row[5].TryGetInt32(out int place) || !row[6].TryGetInt32(out int team) ||
                        place < 1 || place > team || team is < 2 or > 128) continue;
                    var key = new RankKey(row[0].GetString()!, row[1].GetString()!, row[2].GetString()!, row[3].GetString()!);
                    rows[key] = new(row[4].GetString()!, new(place, team, row[7].GetInt32() == 1));
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
            { LogUtils.WriteError("Read team ranks", error); }
            return rows;
        }

        internal void Flush()
        {
            if (dirty.IsEmpty) return;
            lock (saveGate)
            {
                var batch = dirty.ToArray();
                if (batch.Length == 0) return;
                try
                {
                    LocalStorage.WriteBatch(database, LocalStorage.Mutation.TeamRank, batch.Select(pair => new object?[]
                    {
                        pair.Key.Stamp, pair.Key.Owner, pair.Key.Region, pair.Key.Ship, pair.Value.Revision,
                        pair.Value.Rank.Place, pair.Value.Rank.TeamSize, pair.Value.Rank.Tied ? 1 : 0
                    }).ToArray());
                    foreach (var item in batch) dirty.TryRemove(item);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                { LogUtils.WriteError("Save verified team ranks", error); }
            }
        }

        private static RankKey Key(MatchEntry entry)
        {
            var key = ReportKey(entry);
            return new(key.Stamp, key.Owner, key.Region, entry.ArenaShip ?? ShipId(entry) ?? "");
        }

        public NativeStatistics.BattleRank? Rank(MatchEntry entry, CancellationToken token, bool deferWrite = false, bool backup = false)
        {
            token.ThrowIfCancellationRequested();
            var key = Key(entry);
            verified.Value.TryGetValue(key, out var saved);
            if (entry.LookupPath is not string path || !File.Exists(path)) return saved?.Rank;
            try
            {
                string revision = ReplayCatalog.Revision(new FileInfo(path));
                if (entry.ReplayRevision != revision)
                {
                    var header = ReplayCatalog.FromKnownFiles([path]).SingleOrDefault();
                    if (header == null || header.Revision != revision ||
                        HistoryResults.MatchKey(header.Stamp, header.Player) != HistoryResults.MatchKey(entry.Stamp, entry.PlayerName) ||
                        header.Ship != key.Ship) return null;
                }
                lock (scanGates[(key.GetHashCode() & int.MaxValue) % scanGates.Length])
                {
                    token.ThrowIfCancellationRequested();
                    if (verified.Value.TryGetValue(key, out saved) && (saved.Revision == revision || saved.Revision.StartsWith("backup:", StringComparison.Ordinal))) return saved.Rank;
                    if (noResult.TryGetValue(key, out var absent) && absent == revision) return null;
                    var board = ReplayPostBattle.ReadScoreboard(path, token);
                    if (board == null || !board.Players.Any(player => player.Account == board.OwnerAccount &&
                        player.Team == board.OwnerTeam && (key.Ship.Length == 0 || key.Ship == player.Ship) &&
                        string.Equals(player.Name, entry.PlayerName, StringComparison.OrdinalIgnoreCase)))
                    {
                        if (ReplayPostBattle.ScannedWithoutResult(path, revision, entry.PlayerName, key.Ship))
                            noResult[key] = revision;
                        return null;
                    }
                    var rank = NativeStatistics.CalculateBattleRank(board);
                    if (rank == null || revision != ReplayCatalog.Revision(new FileInfo(path))) return null;
                    var snapshot = new Verified(backup ? "backup:" + revision : revision, rank);
                    verified.Value[key] = snapshot;
                    dirty[key] = snapshot;
                    if (!deferWrite) Flush();
                    return rank;
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
            { return null; }
        }

        internal int Recover(MatchEntry[] entries, IEnumerable<string> files, CancellationToken token)
        {
            var wanted = entries.GroupBy(entry => HistoryResults.MatchKey(entry.Stamp, entry.PlayerName))
                .Where(group => group.Count() == 1).ToDictionary(group => group.Key, group => group.Single());
            int recovered = 0;
            try
            {
                foreach (var path in files)
                {
                    token.ThrowIfCancellationRequested();
                    if (ReplayCatalog.FromKnownFiles([path]) is not [var replay] ||
                        !wanted.TryGetValue(HistoryResults.MatchKey(replay.Stamp, replay.Player), out var entry) ||
                        Key(entry).Ship != replay.Ship || !BattlePerformance.SupportsRating(entry.MatchGroup) ||
                        !BattlePerformance.SupportsRating(replay.MatchGroup) ||
                        entry.IsRandom != HistoryResults.IsRandom(replay.MatchGroup)) continue;
                    var key = Key(entry);
                    if (verified.Value.ContainsKey(key)) continue;
                    var candidate = entry with { ReplayOnly = false, ReplayPath = replay.Path, ReplayRevision = replay.Revision };
                    if (Rank(candidate, token, deferWrite: true, backup: true) != null) recovered++;
                }
            }
            finally { Flush(); }
            return recovered;
        }

        private string[]? Roster(MatchEntry entry, Dictionary<string, EncounterShip> ships)
        {
            if (entry.EncounteredShips is { Length: > 0 } ids)
                return ids.Select(id => id.ToString(CultureInfo.InvariantCulture)).ToArray();
            var cacheKey = (entry.File, entry.ReplayRevision ?? "");
            if (entry.ReplayOnly && replayShips.TryGetValue(cacheKey, out var cached)) return cached;
            var teams = LoadRows(entry);
            if (teams.Length != 2 || teams.Any(side => side.Length == 0)) return null;
            var keys = new List<string>(teams[0].Length + teams[1].Length);
            bool removedOwner = false;
            for (int side = 0; side < teams.Length; side++)
            {
                foreach (var row in teams[side])
                {
                    if (side == 0 && !removedOwner && string.Equals(ArchivedShips.PlayerName(row[0]),
                        entry.PlayerName, StringComparison.OrdinalIgnoreCase))
                    {
                        removedOwner = true;
                        continue;
                    }
                    string name = row[1];
                    string? id = WoWsNumbers.UInt32Id(row.ElementAtOrDefault(11)) ?? ShipInfoUtils.FindArchivedShipId(name);
                    if (RosterOrdering.ShipKey(id, name) is not string key) continue;
                    if (id == null) ships.TryAdd(key, new(name, row.ElementAtOrDefault(13) ?? ""));
                    keys.Add(key);
                }
            }
            if (!removedOwner || keys.Count == 0) return null;
            var result = keys.ToArray();
            if (entry.ReplayOnly && result.All(key => WoWsNumbers.UInt32Id(key) != null)) replayShips[cacheKey] = result;
            return result;
        }

        public (NativeStatistics.HistoryStatistics? Stats, Dictionary<string, EncounterShip> Ships) Read(
            MatchEntry[] entries, IProgress<int> progress, CancellationToken token,
            Action<NativeStatistics.HistoryStatistics, Dictionary<string, EncounterShip>>? onRosters = null)
        {
            var rows = new NativeStatistics.StatisticsMatch[entries.Length];
            var ships = new Dictionary<string, EncounterShip>(StringComparer.Ordinal);
            var pending = new List<int>();
            for (int index = 0; index < entries.Length; index++)
            {
                token.ThrowIfCancellationRequested();
                var entry = entries[index];
                string[]? roster = null;
                try { roster = Roster(entry, ships); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or
                    Newtonsoft.Json.JsonException or FileFormatException or InvalidOperationException or InvalidCastException or ArgumentException)
                { LogUtils.WriteError("Read encounter ships from history", error); }
                var file = entry.LookupPath is string path ? new FileInfo(path) : null;
                bool linked = file?.Exists == true;
                int? place = null;
                if (BattlePerformance.SupportsRating(entry.MatchGroup))
                {
                    var key = Key(entry);
                    if (verified.Value.TryGetValue(key, out var saved) && (!linked || saved.Revision == ReplayCatalog.Revision(file!) ||
                        saved.Revision.StartsWith("backup:", StringComparison.Ordinal)))
                        place = saved.Rank.Place;
                    else if (linked) pending.Add(index);
                }
                rows[index] = new(entry.MatchGroup, roster, place, linked);
            }
            var language = LanguageExt.GetLanguageByName(Properties.Settings.Default.ShipNameLanguage);
            foreach (var id in rows.SelectMany(row => row.Ships ?? []).Distinct())
                if (!ships.ContainsKey(id)) ships[id] = new(ShipInfoUtils.GetShipNameByID(id, language), ShipInfoUtils.GetShipTypeByID(id));

            if (pending.Count == 0) return (NativeStatistics.ProjectHistoryStatistics(rows), ships);
            if (pending.Count > 8 && onRosters != null && NativeStatistics.ProjectHistoryStatistics(rows) is { } preliminary)
                onRosters(preliminary, ships);
            int done = entries.Length - pending.Count;
            progress.Report(done);
            try
            {
                Parallel.ForEach(pending, new ParallelOptions { CancellationToken = token, MaxDegreeOfParallelism = 2 }, index =>
                {
                    var verifiedRank = Rank(entries[index], token, deferWrite: true);
                    rows[index] = rows[index] with { Rank = verifiedRank?.Place };
                    int finished = Interlocked.Increment(ref done);
                    if (finished % 32 == 0)
                    {
                        progress.Report(finished);
                        Flush();
                    }
                });
            }
            finally { Flush(); }
            token.ThrowIfCancellationRequested();
            return (NativeStatistics.ProjectHistoryStatistics(rows), ships);
        }
    }

    private sealed class HistoryMetric
    {
        private readonly TextBlock title = new() { FontSize = 13, FontWeight = FontWeights.SemiBold };
        private readonly TextBlock value = new() { FontSize = 24, FontWeight = FontWeights.SemiBold };
        private readonly TextBlock note = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(14, 0, 0, 0) };

        public HistoryMetric(Panel panel, string caption, string color)
        {
            title.Text = caption;
            title.SetResourceReference(TextBlock.ForegroundProperty, "Ink");
            value.SetResourceReference(TextBlock.ForegroundProperty, color);
            note.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            var content = new StackPanel { Margin = new Thickness(14, 9, 12, 9) };
            content.Children.Add(title);
            var numbers = new DockPanel { Margin = new Thickness(0, 3, 0, 0) };
            DockPanel.SetDock(value, Dock.Left);
            numbers.Children.Add(value);
            numbers.Children.Add(note);
            content.Children.Add(numbers);
            var frame = new Border { Child = content, BorderThickness = new Thickness(3, 0, 0, 0),
                Margin = new Thickness(0, 0, 9, 0), CornerRadius = new CornerRadius(4) };
            frame.SetResourceReference(Border.BackgroundProperty, "Surface");
            frame.SetResourceReference(Border.BorderBrushProperty, color);
            panel.Children.Add(frame);
        }

        public void Show(string number, string description, string? caption = null)
        {
            if (caption != null) title.Text = caption;
            value.Text = number;
            note.Text = description;
        }
    }

    private static UniformGrid SummaryStrip(DockPanel panel)
    {
        var strip = new UniformGrid { Columns = 3, Margin = new Thickness(0, 0, -9, 12) };
        DockPanel.SetDock(strip, Dock.Top);
        panel.Children.Add(strip);
        return strip;
    }

    private TabItem CreateMatchStatisticsTab(Window window, TabControl tabs, ComboBox accountChoice,
        Func<List<MatchEntry>> getEntries, MatchStatistics reader, CancellationToken windowToken)
    {
        var panel = new DockPanel { Margin = new Thickness(12) };
        var tab = new TabItem { Header = T("HistoryStatistics"), Content = panel,
            HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
        var toolbar = Toolbar(panel);
        var period = Choice(toolbar, "EncounterPeriod", 150);
        var shipClass = Choice(toolbar, "PersonalShipClass", 150);
        period.ItemsSource = new[] { T("EncounterLast7"), T("EncounterLast30"), T("EncounterLast90"), T("EncounterAllTime") };
        period.SelectedIndex = 1;
        string[] classes = ["", "Destroyer", "Cruiser", "Battleship", "AirCarrier", "Submarine", "?"];
        shipClass.ItemsSource = classes.Select(type => type == "" ? T("HistoryFilterAll") : T(ClassLabelKey(type))).ToArray();
        shipClass.SelectedIndex = 0;

        var periodLabel = new TextBlock { VerticalAlignment = VerticalAlignment.Center, FontSize = 12 };
        periodLabel.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        toolbar.Children.Add(periodLabel);
        var recover = new Button { Content = T("HistoryRankRecover"), Margin = new Thickness(12, 0, 0, 0),
            ToolTip = T("HistoryRankRecoveryHint"), VerticalAlignment = VerticalAlignment.Center };
        toolbar.Children.Add(recover);
        var ranks = SummaryStrip(panel);
        var total = new HistoryMetric(ranks, T("HistoryAllModes"), "Muted");
        var random = new HistoryMetric(ranks, T("HistoryModeRandom") + " · " + T("HistoryAverageRank"), "AnalysisAllyInk");
        var ranked = new HistoryMetric(ranks, T("HistoryModeRanked") + " · " + T("HistoryAverageRank"), "TrackerInk");
        void ShowRank(HistoryMetric card, NativeStatistics.RankAverage? rank)
        {
            string number = rank is { Ranked: > 0 } ? ((double)rank.Sum / rank.Ranked).ToString("0.00", CultureInfo.CurrentCulture) : "—";
            string coverage = rank == null ? "" : $"{T("HistoryRankSamples")} {rank.Ranked:N0} / {rank.Matches:N0}";
            if (rank is { MissingFile: > 0 }) coverage += "  ·  " + string.Format(T("HistoryRankMissingFile"), rank.MissingFile);
            if (rank != null && rank.Matches > rank.Ranked + rank.MissingFile)
                coverage += "  ·  " + string.Format(T("HistoryRankNoBoard"), rank.Matches - rank.Ranked - rank.MissingFile);
            card.Show(number, coverage);
        }

        var status = new TextBlock { Margin = new Thickness(0, 6, 0, 7), FontSize = 11, TextWrapping = TextWrapping.Wrap };
        status.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        DockPanel.SetDock(status, Dock.Bottom);
        panel.Children.Add(status);

        var shipsGrid = new DataGrid { Style = (Style)FindResource("HistoryStatsGrid") };
        var numeric = (Style)FindResource("HistoryNumericHeader");
        void AddColumn(string title, string property, double width, int minimum, bool right, string? template = null)
        {
            DataGridColumn column;
            if (template != null)
                column = new DataGridTemplateColumn { CellTemplate = (DataTemplate)FindResource(template) };
            else
            {
                var style = new Style(typeof(TextBlock));
                style.Setters.Add(new Setter(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center));
                style.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(12, 0, 12, 0)));
                style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
                style.Setters.Add(new Setter(TextBlock.TextAlignmentProperty, right ? TextAlignment.Right : TextAlignment.Left));
                if (!right) style.Setters.Add(new Setter(TextBlock.FontWeightProperty, FontWeights.SemiBold));
                style.Setters.Add(new Setter(FrameworkElement.ToolTipProperty, new Binding(property)));
                column = new DataGridTextColumn { ElementStyle = style, Binding = new Binding(property) };
            }
            column.Header = T(title);
            column.SortMemberPath = property;
            if (right) column.HeaderStyle = numeric;
            column.Width = new DataGridLength(width, DataGridLengthUnitType.Star);
            column.MinWidth = minimum;
            shipsGrid.Columns.Add(column);
        }
        AddColumn("ColShip", nameof(ShipUsageRow.Name), 1.8, 128, false);
        AddColumn("PersonalShipClass", nameof(ShipUsageRow.Class), 1, 112, false, "HistoryShipClass");
        AddColumn("HistoryShipAppearances", nameof(ShipUsageRow.Appearances), .85, 104, true);
        AddColumn("HistoryShipBattles", nameof(ShipUsageRow.Battles), .8, 94, true);
        AddColumn("HistoryShipRate", nameof(ShipUsageRow.Rate), 1.6, 136, true, "HistoryShipRateCell");
        panel.Children.Add(shipsGrid);

        (NativeStatistics.HistoryStatistics? Stats, Dictionary<string, EncounterShip> Ships) result = (null, []);
        CancellationTokenSource? active = null;

        void RenderShips()
        {
            if (result.Stats is not { } stats) { shipsGrid.ItemsSource = null; return; }
            int index = Math.Max(0, shipClass.SelectedIndex);
            bool KnownClass(string value) => classes.Contains(value) && value is not ("" or "?");
            shipsGrid.ItemsSource = stats.Ships.Select(item => (Ship: result.Ships[item.Key], Count: item.Value))
                .Where(item => index == 0 || (classes[index] == "?" ? !KnownClass(item.Ship.Class) : item.Ship.Class == classes[index]))
                .OrderByDescending(item => item.Count.Battles).ThenByDescending(item => item.Count.Appearances)
                .ThenBy(item => item.Ship.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(item => new ShipUsageRow(item.Ship.Name, T(ClassLabelKey(item.Ship.Class)), item.Ship.Class, item.Count.Appearances,
                    item.Count.Battles, stats.Rosters == 0 ? 0 : (double)item.Count.Battles / stats.Rosters)).ToArray();
        }

        async void Refresh(string[]? backups = null)
        {
            active?.Cancel();
            if (!ReferenceEquals(tabs.SelectedItem, tab)) return;
            using var request = CancellationTokenSource.CreateLinkedTokenSource(windowToken);
            active = request;
            result = (null, []);
            RenderShips();
            total.Show("—", "");
            ShowRank(random, null);
            ShowRank(ranked, null);
            try
            {
                if (accountChoice.SelectedItem is not HistoryAccount { Name: not null } account)
                {
                    status.Text = T("PersonalNoAccount");
                    return;
                }
                int days = period.SelectedIndex switch { 0 => 7, 1 => 30, 2 => 90, _ => 0 };
                var start = days == 0 ? (DateOnly?)null : DateOnly.FromDateTime(DateTime.Today.AddDays(1 - days));
                var today = DateOnly.FromDateTime(DateTime.Today);
                var entries = getEntries().Where(entry => account.Matches(entry) && (start == null ||
                    entry.Day >= start && entry.Day <= today)).ToArray();
                var since = start ?? entries.Min(entry => entry.Day);
                periodLabel.Text = since == null ? "" : ReportDates(since.Value, today);
                total.Show(entries.Length.ToString("N0"), "");
                void ShowProgress(int finished)
                {
                    if (ReferenceEquals(active, request) && !request.IsCancellationRequested)
                        status.Text = string.Format(T("HistoryStatisticsLoading"), finished, entries.Length);
                }
                ShowProgress(0);
                var progress = new Progress<int>(ShowProgress);
                int recovered = 0;
                if (backups != null)
                {
                    recovered = await Task.Run(() => reader.Recover(entries, backups, request.Token), request.Token);
                    if (request.IsCancellationRequested) return;
                }
                bool previewShown = false;
                void Preview(NativeStatistics.HistoryStatistics stats, Dictionary<string, EncounterShip> ships)
                {
                    window.Dispatcher.InvokeAsync(() =>
                    {
                        if (!ReferenceEquals(active, request) || request.IsCancellationRequested) return;
                        result = (stats, ships);
                        previewShown = true;
                        total.Show(stats.Matches.ToString("N0"), $"{T("HistoryModeOther")}  {stats.Matches - stats.Random.Matches - stats.Ranked.Matches:N0}");
                        RenderShips();
                    });
                }
                var computed = await Task.Run(() => reader.Read(entries, progress, request.Token, Preview), request.Token);
                if (request.IsCancellationRequested || !window.IsLoaded) return;
                result = computed;
                if (result.Stats is not { } stats) { status.Text = T("HistoryStatisticsUnavailable"); return; }
                total.Show(stats.Matches.ToString("N0"), $"{T("HistoryModeOther")}  {stats.Matches - stats.Random.Matches - stats.Ranked.Matches:N0}");
                ShowRank(random, stats.Random);
                ShowRank(ranked, stats.Ranked);
                if (!previewShown) RenderShips();
                status.Text = string.Format(T("HistoryStatisticsCoverage"), stats.Rosters, stats.Matches);
                if (backups != null) status.Text = string.Format(T("HistoryRanksRecovered"), recovered) + "  ·  " + status.Text;
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested) { }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or Newtonsoft.Json.JsonException)
            {
                LogUtils.WriteError("Read historical ship and rank statistics", error);
                status.Text = T("HistoryStatisticsUnavailable");
            }
            finally
            {
                if (ReferenceEquals(active, request)) active = null;
            }
        }

        recover.Click += (_, _) =>
        {
            var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "World of Warships (*.wowsreplay)|*.wowsreplay", Multiselect = true };
            if (dialog.ShowDialog(window) == true) Refresh(dialog.FileNames);
        };
        tabs.SelectionChanged += (_, args) => { if (args.Source == tabs) Refresh(); };
        accountChoice.SelectionChanged += (_, _) => { if (ReferenceEquals(tabs.SelectedItem, tab)) Refresh(); };
        period.SelectionChanged += (_, _) => Refresh();
        shipClass.SelectionChanged += (_, _) => RenderShips();
        return tab;
    }
}
