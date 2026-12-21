using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using WaterQuality.Models;
using Settings = WaterQuality.Properties.Settings;

namespace WaterQuality.Utils;

internal sealed partial class RustDesktop
{
    private string historyScreen = "matches";
    private MainWindow.MatchEntry? archive;
    private (MainWindow.MatchEntry Match, string[][][] Rows, DateTimeOffset Observed, bool Complete)? refreshedArchive;
    private Owner? reportOwner;
    private Owner? otherPlayer;
    private Server lookupRegion = Server.ASIA;
    private int recentDays = 7;
    private PlayerReports.Favorite[] reportFavorites = [];
    private (Owner Owner, ReplayStatsClient.AccountTotals Totals, DateTimeOffset Observed)? reportAccount;
    private (Owner Owner, int Days, View Report)? recentReport;

    private View ArchiveTeams(MainWindow.MatchEntry entry, bool refresh)
    {
        var settings = Settings.Default;
        var rows = MainWindow.LoadRows(entry);
        string status = $"{entry.DisplayStamp} · {entry.PlayerName} · {entry.Map} · {Outcome(entry.Outcome)}";
        if (refresh)
        {
            string? path = ReplayCatalog.ResolveCurrent(settings.GamePath, entry.LookupPath,
                HistoryResults.Timestamp(entry.Stamp), entry.PlayerName, entry.ShipId);
            if (path == null) status += " · " + Text("BattleReportNoLinkedReplay");
            else
            {
                var arena = FileUtils.ReadReplayArenaInfo(path);
                var primary = MainWindow.ResolveArchiveServer(entry);
                if (primary == Server.AUTO) status += " · " + Text("NotificationMessageServerAutoDetectionFailed");
                else if (arena["vehicles"] is JArray vehicles)
                {
                    var configured = settings.SecondaryServerEnabled ? WoWsNumbers.ReadServer(settings.SecondaryServer) : Server.AUTO;
                    var secondary = ReplayCatalog.RosterSecondaryServer(ReplayCatalog.MatchGroup(arena, entry.MatchGroup), primary, configured);
                    var result = queries.QueryRoster(vehicles, primary, secondary, entry.ReplayOnly, stop.Token, background: true)
                        .GetAwaiter().GetResult();
                    foreach (var player in result.Players) player.ShipName = Ship(player.ShipID);
                    refreshedArchive = (entry,
                        [result.Players.Where(player => player.Relation is "0" or "1").Select(player => HistoryRow.FromPlayer(player).Cells()).ToArray(),
                         result.Players.Where(player => player.Relation is not ("0" or "1")).Select(player => HistoryRow.FromPlayer(player).Cells()).ToArray()],
                         DateTimeOffset.Now, result.Complete);
                }
            }
        }
        if (refreshedArchive is { } current && current.Match == entry)
        {
            rows = entry.ReplayOnly ? current.Rows : MainWindow.MergeArchivedRows(rows, current.Rows);
            status += " · " + Text("CurrentReplayStats") + " " + current.Observed.ToString(HistoryResults.TimestampFormat);
            if (!current.Complete) status += " · " + Text("ReplayStatsPartial");
        }
        string[] columns = Columns("DataGridHeaderPlayer", "ColShip", "ColBattles", "ColWR", "ColDmg", "ColSB", "ColSW", "ColSD",
            "KarmaLabel", "CurrentKarmaLabel", "DevastatingStrikesTotal");
        string[] exportColumns = [Text("Roster"), ..columns];
        Table Team(int side, string name) => new(columns, rows.ElementAtOrDefault(side)?.Select(raw =>
        {
            var row = HistoryRow.FromCells(raw);
            string[] cells = [..row.Cells().Take(9), row.CurrentKarma, row.DevastatingStrikes];
            if (entry.ReplayOnly && refreshedArchive is { } snapshot && snapshot.Match == entry)
            {
                cells[9] = cells[8];
                cells[8] = "—";
            }
            return new Row("", cells, [Text(name), ..cells]);
        }).ToArray() ?? [], Text(name), exportColumns);
        return new(Team(0, "LabelAllies"), Team(1, "LabelEnemies"), Status: status, Screen: "teams",
            Choices: [new(Text("BtnRefresh"), "RefreshTeams")]);
    }

    private View PersonalReport(Request request)
    {
        string command = request.Command;
        var options = new List<Choice>();
        var stored = reportAccount;
        if (command.StartsWith("ReportOwner:", StringComparison.Ordinal))
        {
            reportOwner = SelectOwner(command["ReportOwner:".Length..]);
            otherPlayer = null;
        }
        if (command.StartsWith("ReportRegion:", StringComparison.Ordinal) &&
            Enum.TryParse<Server>(command["ReportRegion:".Length..], out var region) && WoWsNumbers.IsSupported(region))
            lookupRegion = region;
        if (command.StartsWith("ReportDays:", StringComparison.Ordinal) &&
            int.TryParse(command["ReportDays:".Length..], CultureInfo.InvariantCulture, out int days) && days is >= 0 and <= 30)
            recentDays = days;
        if (command == "SearchPlayer")
        {
            var name = request.Value.Trim();
            if (!WoWsNumbers.IsPlayer(name) || name.Length > 32)
                return new(new([], []), Status: Text("PersonalEnterPlayer"));
            otherPlayer = new(name, lookupRegion);
            reportAccount = null;
            recentReport = null;
        }
        if (command == "LocalPlayer") otherPlayer = null;
        if (command.StartsWith("ReportFavorite:", StringComparison.Ordinal) &&
            int.TryParse(command["ReportFavorite:".Length..], out int i) && (uint)i < reportFavorites.Length)
        {
            var favorite = reportFavorites[i];
            lookupRegion = favorite.Region;
            otherPlayer = new(favorite.Name, favorite.Region);
        }
        if (command == "ToggleFavorite" && otherPlayer is { } favored)
        {
            var key = new PlayerReports.Favorite(favored.Name, favored.Server);
            PlayerReports.SetFavorite(key, !PlayerReports.Favorites().Any(item => item.Region == key.Region &&
                string.Equals(item.Name, key.Name, StringComparison.OrdinalIgnoreCase)));
        }
        var owner = otherPlayer ?? reportOwner ?? owners.FirstOrDefault();
        reportFavorites = PlayerReports.Favorites();
        options.AddRange(OwnerChoices("ReportOwner:", otherPlayer == null ? owner : null));
        options.AddRange(FilterChoices("PersonalServer", "ReportRegion:", lookupRegion.ToString(), ("ASIA", "ASIA"), ("EU", "EU"), ("NA", "NA")));
        options.AddRange(reportFavorites.Select((favorite, index) => new Choice(favorite.Label, "ReportFavorite:" + index)));
        if (otherPlayer != null)
        {
            options.Add(new(Text("PersonalUseLocal"), "LocalPlayer"));
            if (reportAccount is { } saved && saved.Owner == otherPlayer && !saved.Totals.Hidden)
                options.Add(new(Text(reportFavorites.Any(item => item.Region == otherPlayer.Server &&
                    string.Equals(item.Name, otherPlayer.Name, StringComparison.OrdinalIgnoreCase)) ? "PersonalRemoveFavorite" : "PersonalSaveFavorite"), "ToggleFavorite"));
        }
        if (historyScreen == "recent")
        {
            options.AddRange(Enumerable.Range(1, 30).Select(day => new Choice((day == recentDays ? "✓ " : "") +
                string.Format(Text("PersonalDays"), day), "ReportDays:" + day)));
            options.Add(new((recentDays == 0 ? "✓ " : "") + Text("PersonalAllRecorded"), "ReportDays:0"));
        }
        if (owner == null) return Empty("PersonalNoAccount");
        if (historyScreen == "recent" && otherPlayer == null)
            return LocalRecent(owner) with { Choices = options.ToArray() };

        var realm = owner.Server == Server.AUTO ? MainWindow.ResolveConfiguredArchiveServer() : owner.Server;
        if (!WoWsNumbers.IsSupported(realm)) return Empty("PersonalQueryHint");
        owner = owner with { Server = realm };
        bool refresh = command is "RefreshPersonal" or "SearchPlayer";
        if (stored == null || stored.Value.Owner != owner || refresh)
        {
            var expected = PersonalRating.Expected();
            ReplayStatsClient.AccountTotals? account;
            try { account = queries.QueryAccountTotals(owner.Server, owner.Name, stop.Token).GetAwaiter().GetResult(); }
            catch (Exception error) when (historyScreen == "recent" && error is System.Net.Http.HttpRequestException or Newtonsoft.Json.JsonException)
            {
                LogUtils.WriteError("Read account for Rust recent history", error);
                account = null;
            }
            _ = expected; // The existing library caches the benchmarks when the fetch completes.
            if (account == null && historyScreen == "recent")
            {
                string? id = queries.LookupAccountId(owner.Server, owner.Name, stop.Token).GetAwaiter().GetResult();
                if (id != null) account = new(id, false, [], [], null, null, null);
            }
            if (account == null) return Empty("PersonalNotFound");
            var observed = DateTimeOffset.Now;
            stored = reportAccount = (owner, account, observed);
            recentReport = null;
            if (otherPlayer != null && !account.Hidden && account.Modes.Length != 0)
            {
                try { PlayerReports.Capture(owner.Server, account, observed); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                { LogUtils.WriteError("Save Rust player snapshot", error); }
            }
        }
        var current = stored.Value;
        if (current.Totals.Hidden) return Empty("PersonalHidden");
        var profile = WoWsNumbers.Profile(owner.Server, owner.Name, current.Totals.Id);
        if (profile != null) options.Add(new("WoWS Numbers", "ReportProfile"));
        if (otherPlayer != null && !options.Any(item => item.Command == "ToggleFavorite"))
            options.Add(new(Text("PersonalSaveFavorite"), "ToggleFavorite"));
        if (command == "ReportProfile" && profile != null)
        {
            using var process = Process.Start(new ProcessStartInfo(profile.ToString()) { UseShellExecute = true });
        }
        if (historyScreen == "overall")
            return Career(owner, current.Totals, PersonalRating.LocalExpected()) with { Choices = options.ToArray() };

        if (recentReport is not { } cached || cached.Owner != owner || cached.Days != recentDays)
        {
            var view = OnlineReport(owner, current.Totals, current.Observed).GetAwaiter().GetResult();
            recentReport = (owner, recentDays, view);
        }
        return recentReport.Value.Report with { Choices = options.ToArray() };

        View Empty(string key) => new(new([], [], Text(historyScreen == "recent" ? "PersonalRecent" : "PersonalOverall")),
            Status: Text(key), Screen: historyScreen, Choices: options.ToArray());
    }

    private string Division(string mode) => Text(mode switch
    {
        "pvp_solo" => "LabelWeightedWinratePieChartSolo", "pvp_div2" => "LabelWeightedWinratePieChartDiv2",
        "pvp_div3" => "LabelWeightedWinratePieChartDiv3", _ => "PersonalDivisionUnknown",
    });

    private static string Mode(int? size) => size switch { 1 => "pvp_solo", 2 => "pvp_div2", 3 => "pvp_div3", _ => "" };

    private string[] ReportColumns(string group) => Columns(group, "ColBattles", "PersonalBaseXp", "PersonalRating",
        "ColWR", "ColDmg", "PersonalFrags", "PersonalPlanes");

    private string Dates(DateOnly from, DateOnly to) => $"{from:yyyy.MM.dd} – {to:yyyy.MM.dd}";

    private View LocalRecent(Owner owner)
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        DateOnly? since = recentDays == 0 ? null : today.AddDays(1 - recentDays);
        var owned = history.Where(entry => BelongsTo(entry, owner)).ToArray();
        var mask = TestShips.Current;
        bool developer = Settings.Default.DeveloperMode;
        var input = owned.Select(entry =>
        {
            string? ship = MainWindow.ShipId(entry);
            return new NativeStatistics.RecordedBattle(entry.Day, entry.MatchGroup, entry.Outcome,
                RosterOrdering.ShipKey(ship, entry.RecordedShip) ?? "", ship, entry.Division, entry.Damage,
                entry.Frags, entry.Planes, entry.Experience, mask.Mask(ship, developer));
        }).ToArray();
        var result = NativeStatistics.ProjectRecordedHistory(input, since, today, PersonalRating.LocalExpected());
        if (result == null || result.Overall.Results.Total == 0)
            return new(new([], [], Text("PersonalRecent")), Status: Text("PersonalNoRecent"), Screen: "recent");

        Row Format(string label, NativeStatistics.RecordedMetrics stats)
        {
            int count = stats.Results.Total;
            return new("", [label, Number(count), stats.Xp.Format(count, "0"), stats.Rating?.Label ?? "—",
                stats.Results.Rate("0.##%"), stats.Damage.Format(count, "0"), stats.Frags.Format(count, "0.##"), stats.Planes.Format(count, "0.##")]);
        }
        var from = since ?? result.From ?? today;
        var to = since == null ? result.To ?? today : today;
        var dates = NativeStatistics.ProjectHistoryDays(input.Where(row => row.Day >= from && row.Day <= to && HistoryResults.IsRandom(row.Mode)).Select(row =>
            new NativeStatistics.HistoryListRow(row.Day, row.Mode, row.Outcome)).ToArray()) ?? [];
        var chart = new Chart(Text("PersonalRecent"), dates.Select(row => row.Day?.ToString("MM/dd") ?? "").ToArray(),
            [new(Text("HistoryWin"), dates.Select(row => (double)row.Results.Wins).ToArray(), 0x77a430),
             new(Text("HistoryLoss"), dates.Select(row => (double)row.Results.Losses).ToArray(), 0x6060df)]);
        return PersonalTables(owner, Dates(from, to), Format(Text("PersonalRecent"), result.Overall),
            result.Divisions.Select(row => Format(Division(Mode(row.Size)), row.Metrics)).ToArray(),
            result.Ships.OrderByDescending(row => row.Metrics.Results.Total).Select(row =>
                Format(Ship(input[row.Index].ShipId ?? "-1", owned[row.Index].RecordedShip), row.Metrics)).ToArray(),
            chart, "recent", source: Text("PersonalCoverage"));
    }

    private View Career(Owner owner, ReplayStatsClient.AccountTotals account, JObject? expected)
    {
        var career = NativeStatistics.ProjectCareer(account, expected);
        if (career == null) return new(new([], [], Text("PersonalOverall")), Status: Text("PersonalSnapshotUnavailable"), Screen: "overall");
        static string Avg(long? sum, long count, string format) =>
            sum == null || count == 0 ? "—" : ((double)sum.Value / count).ToString(format);
        Row Format(string label, ReplayStatsClient.AccountMode stats, PersonalRating.Rating? rating) =>
            new("", [label, Number(stats.Battles), Avg(stats.Xp, stats.Battles, "0"), rating?.Label ?? "—",
                Avg(stats.Wins, stats.Battles, "0.##%"), Avg(stats.Damage, stats.Battles, "0"),
                Avg(stats.Frags, stats.Battles, "0.##"), Avg(stats.Planes, stats.Battles, "0.##")]);
        var chart = new Chart(Text("ColBattles"), career.Tiers.Select(row => row.Tier == 11 ? "★" : row.Tier.ToString()).ToArray(),
            [new(Text("ColBattles"), career.Tiers.Select(row => (double)row.Battles).ToArray(), 0x77a430)]);
        string title = account.Clan is { Length: > 0 } clan ? $"[{clan}] {owner.Name}" : owner.Name;
        return PersonalTables(owner with { Name = title }, "", Format(Text("PersonalOverall"), career.Overall.Stats, career.Overall.Rating),
            career.Divisions.Select(row => Format(Division(row.Stats.Mode), row.Stats, row.Rating)).ToArray(),
            career.Classes.Select(row => Format(Text(MainWindow.ClassLabelKey(row.Name)), row.Stats, null)).ToArray(),
            chart, "overall", source: Text("PersonalOverallSource"));
    }

    internal static async Task<int> VerifyCareerData(Server server, string name)
    {
        using var desktop = new RustDesktop(LoadLabels(Language.EN_US));
        NetworkUtils.InitializeHttpClient();
        ShipInfoUtils.ReadShipInfoFile(Path.Combine(AppContext.BaseDirectory, "Resources", "Json", "ships.json"));
        using var timeout = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(30));
        var account = await desktop.queries.QueryAccountTotals(server, name, timeout.Token);
        if (account == null || account.Hidden) return 0;
        var view = desktop.Career(new Owner(name, server), account, PersonalRating.LocalExpected());
        return view.Primary.Rows.Length > 1 && view.Chart is { Labels.Length: > 0 } ? view.Secondary?.Rows.Length ?? 0 : 0;
    }

    private View PersonalTables(Owner owner, string time, Row total, Row[] divisions, Row[] breakdown,
        Chart? chart, string screen, string source)
    {
        string header = $"{owner.Name} · {owner.Server}";
        if (time.Length > 0) header += " · " + time;
        bool career = screen == "overall";
        return new(new(ReportColumns("PersonalMode"), [total, ..divisions], header),
            new(ReportColumns(career ? "PersonalShipClass" : "ColShip"), breakdown,
                Text(career ? "PersonalByClass" : "PersonalByShip")), Status: source, Chart: chart, Screen: screen);
    }

    private async Task<View> OnlineReport(Owner owner, ReplayStatsClient.AccountTotals account, DateTimeOffset observed)
    {
        var token = stop.Token;
        var today = DateOnly.FromDateTime(observed.LocalDateTime);
        var firstDay = recentDays > 0 ? today.AddDays(1 - recentDays) : DateOnly.MinValue;
        var expected = PersonalRating.LocalExpected();
        var local = account.Modes.Length > 0 ? PlayerReports.Compare(owner.Server, account, observed, recentDays) : null;
        var cloud = account.Modes.Length > 0 ? SharedHistory.Load(owner.Server, account, observed, recentDays, token) : Task.FromResult<SharedHistory.Result?>(null);
        var samplesTask = Task.Run(() =>
        {
            var game = Settings.Default.GamePath;
            var earliest = firstDay.ToDateTime(TimeOnly.MinValue);
            bool InRange(string stamp) => HistoryResults.Timestamp(stamp) is DateTime when && when >= earliest && when <= observed.LocalDateTime;
            var paths = history.Where(row => InRange(row.Stamp) &&
                (WoWsNumbers.ReadServer(row.Region) is Server.AUTO || WoWsNumbers.ReadServer(row.Region) == owner.Server))
                .Select(row => row.LookupPath).OfType<string>();
            var current = ReplayCatalog.Scan(game).Where(row => InRange(row.Stamp)).Select(row => row.Path);
            var shared = ReplayCatalog.FromKnownFiles(SharedReplays.Paths()).Where(row => InRange(row.Stamp)).Select(row => row.Path);
            return ReplayPostBattle.ReadRecentExperience(paths.Concat(current).Concat(shared)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray(), account.Id, owner.Name, token)
                .Where(row => Settings.Default.DeveloperMode || !TestShips.Current.Mask(row.ShipId, false)).ToArray();
        }, token);
        var remote = Array.Empty<OnlineRecent.Mode>();
        var periods = Array.Empty<YuyukoHistory.Period>();
        var months = Array.Empty<OnlineRecent.MonthlyShip>();
        var sharedHistory = await cloud;
        if (sharedHistory?.Report is { } sharedReport && SharedHistory.PreferCloud(sharedReport, local))
            local = sharedReport;
        if (recentDays == 0 || local is null or { PartialWindow: true })
        {
            var publicTask = YuyukoHistory.Load(owner.Server, account.Id, token);
            var history = await OnlineRecent.Load(account.Id, today, token, includeShips: false);
            var shipTask = OnlineRecent.LoadShips(account.Id, history, today, token);
            var monthTask = OnlineRecent.LoadMonths(account.Id, history, token);
            await Task.WhenAll(publicTask, shipTask, monthTask);
            remote = await shipTask;
            periods = await publicTask;
            months = await monthTask;
        }
        var samples = await samplesTask;
        var online = OnlineRecent.Select(remote, today, recentDays);
        long snapshotCount = local?.Totals.Modes.FirstOrDefault(row => row.Mode == "pvp")?.Battles ?? 0;
        var prior = online == null ? null : OnlineRecent.BeforeSnapshot(remote, online, today, recentDays, local);
        var tail = prior == null ? null : local;
        var supplement = YuyukoHistory.Select(periods, firstDay, observed, account, local);
        var earlier = supplement == null ? null : OnlineRecent.EarlierHistory(remote, today, recentDays, supplement.Start);
        if (supplement != null && !MainWindow.AcceptRecentSupplement(online, earlier, prior ?? online, tail != null, snapshotCount, supplement, samples))
            supplement = null;
        online = prior ?? online;

        View Render(NativeStatistics.RecentReportMetrics total, NativeStatistics.RecentReportRow[] modes,
            NativeStatistics.RecentReportRow[] ships, string range, string source)
        {
            string Metric(NativeStatistics.RecentMetric? metric, long battles, string format)
            {
                if (metric is not { Covered: > 0 }) return "—";
                string value = ((double)metric.Sum / metric.Covered).ToString(format);
                return metric.Covered == battles ? value : $"{value} ({metric.Covered}/{battles})";
            }
            Row Format(string label, NativeStatistics.RecentReportMetrics row)
            {
                long count = row.Battles;
                string xp = Metric(row.Xp, count, "0");
                return new("", [label, Number(count), row.Estimated && xp != "—" ? "≈" + xp : xp,
                    row.Rating?.Label ?? "—", Metric(row.Wins, count, "0.##%"), Metric(row.Damage, count, "0"),
                    Metric(row.Frags, count, "0.##"), Metric(row.Planes, count, "0.##")]);
            }
            if (sharedHistory != null)
                source += " · " + string.Format(Text("PersonalSharedSince"), sharedHistory.Baseline.ToString(HistoryResults.TimestampFormat));
            return PersonalTables(owner, range, Format(Text("PersonalRecent"), total),
                modes.Select(row => Format(Division(row.Name), row.Stats)).ToArray(),
                ships.OrderByDescending(row => row.Stats.Battles).Select(row => Format(Ship(row.Name), row.Stats)).ToArray(),
                null, "recent", source);
        }

        NativeStatistics.RecentReport? result = null;
        var from = firstDay == DateOnly.MinValue ? today : firstDay;
        var to = today;
        string source = Text("PersonalOnlineCoverage");
        if (supplement != null)
        {
            var priorSamples = samples.Where(row => row.PlayedAt < supplement.Start).ToArray();
            var extra = earlier == null ? priorSamples.DistinctBy(row => row.ArenaId).ToArray() : OnlineRecent.Outside(earlier, priorSamples);
            from = earlier?.From ?? DateOnly.FromDateTime(supplement.Start.LocalDateTime);
            var verified = OnlineRecent.FillSnapshot(OnlineRecent.FillMonthFrags(earlier, months), local, account.Id, observed, supplement);
            result = NativeStatistics.ProjectRecentReport(verified, expected, samples, extra, account, null, supplement);
            source = Text("PersonalOnlineMissingFields");
        }
        else if (online != null && online.Modes.Any(row => row.Battles > 0) &&
            (tail != null || OnlineRecent.PreferOnline(local, online) || recentDays == 0 && online.Modes.Sum(row => row.Battles) > snapshotCount))
        {
            var extra = OnlineRecent.Outside(online, samples).Where(row => tail == null || row.PlayedAt <= tail.From).ToArray();
            from = online.From;
            to = tail == null ? online.To : today;
            foreach (var row in extra)
                if (row.PlayedAt is DateTimeOffset played)
                {
                    var day = DateOnly.FromDateTime(played.LocalDateTime);
                    if (day < from) from = day;
                    if (day > to) to = day;
                }
            var verified = OnlineRecent.FillSnapshot(OnlineRecent.FillMonthFrags(online, months), tail == null ? local : null, account.Id, observed);
            result = NativeStatistics.ProjectRecentReport(verified, expected, samples, extra, account, tail, null);
            if (online.Partial) source = Text("PersonalOnlinePartial");
        }
        else if (local != null && snapshotCount > 0 && snapshotCount >= samples.Length)
        {
            var inside = local.HasTime ? samples.Where(row => row.PlayedAt > local.From && row.PlayedAt <= local.To).ToArray() : [];
            if (NativeStatistics.ProjectRecentSnapshot(local.Totals, expected, inside) is { } metrics)
            {
                static NativeStatistics.RecentReportRow Row(NativeStatistics.RecentSnapshotRow row) => new(row.Name,
                    row.SampledXp == null ? row.Metrics : row.Metrics with { Xp = row.SampledXp });
                string range = $"{local.From:yyyy.MM.dd HH:mm:ss} – {local.To:yyyy.MM.dd HH:mm:ss}";
                return Render(metrics.Overall, metrics.Modes.Select(Row).ToArray(), metrics.Ships.Select(Row).ToArray(), range,
                    Text(local.PartialWindow ? "PersonalSnapshotPartialWindow" : "PersonalSnapshotCoverage"));
            }
        }
        else if (samples.Length > 0)
        {
            var days = samples.Where(row => row.PlayedAt.HasValue).Select(row => DateOnly.FromDateTime(row.PlayedAt!.Value.LocalDateTime)).ToArray();
            if (days.Length > 0) { from = days.Min(); to = days.Max(); }
            result = NativeStatistics.ProjectRecentReport(null, expected, samples, null, null, null, null);
            source = Text("PersonalReplayOnly");
        }
        return result == null
            ? new(new([], [], Text("PersonalRecent")), Status: Text(local is { PartialWindow: false } && snapshotCount == 0 ?
                "PersonalSnapshotZeroBattles" : "PersonalNoPlayerSnapshot"), Screen: "recent")
            : Render(result.Overall, result.Modes, result.Ships, Dates(from, to), source);
    }
}
