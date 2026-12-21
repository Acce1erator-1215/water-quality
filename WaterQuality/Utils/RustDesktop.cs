using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Newtonsoft.Json.Linq;
using WaterQuality.Models;
using Settings = WaterQuality.Properties.Settings;

namespace WaterQuality.Utils;

// Connects the original application services to the native window without loading any WPF views.
internal sealed partial class RustDesktop : IDisposable
{
    private sealed record Labels(string Title, string[] Pages, string Refresh, string Report, string OpenReplay, string Track, string Save,
        string Loading, string Empty, string More, string Export, string ExportFailed, string Chart, string Play, string Locate,
        string Chat, string Details, string CheckUpdate, string Install, string Later, string Cancel, string Teams,
        string Matches, string Recent, string Overall, string LookUp, string? StartupNotice, string? InitialReplay, bool Dark, bool Test);
    private sealed record Request(int Page, string History, string Replay, string Track, string Setting, string Value, bool Automatic, string Command);
    private sealed record Row(string Key, string[] Cells,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string[]? Export = null);
    private sealed record Table(string[] Columns, Row[] Rows, string? Title = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string[]? ExportColumns = null);
    private sealed record Chart(string Title, string[] Labels, Series[] Series, bool Line = false);
    private sealed record Series(string Name, double[] Values, uint Color);
    private sealed record Backdrop(int Width, int Height, uint[] Pixels);
    private sealed record Choice(string Label, string Command);
    private sealed record View(Table Primary, Table? Secondary = null, string? Status = null, bool Unchanged = false,
        Chart? Chart = null, string? Update = null, bool AutoInstall = false, bool Close = false, bool? Dark = null,
        uint? Background = null, string? Font = null, double? FontSize = null, Backdrop? Backdrop = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Choice[]? Choices = null,
        bool? AutomaticUpdates = null, string? Screen = null);
    private sealed record Owner(string Name, Server Server);
    private sealed record TrackedPlayer(Server Server, string Name, string? Id);

    private readonly CancellationTokenSource stop = new();
    private readonly Dictionary<string, string> labels;
    private readonly ReplayStatsClient queries = new();
    private readonly ArenaWatcher arenaWatcher = new();
    private readonly RosterHistory rosterHistory = new();
    private readonly bool test;
    private (Func<CancellationToken, Task<ApplicationUpdate.Release?>> Latest,
        Func<ApplicationUpdate.Release, IProgress<UpdateProgress>, CancellationToken, Task> Prepare)? updateProbe;
    private List<MainWindow.MatchEntry> history = [];
    private TrackedPlayer[] selectablePlayers = [];
    private Battlefield? liveBattle;
    private View? rosterView;
    private ApplicationUpdate.Release? availableRelease;
    private string? initialReplay;
    private string? initialArena;
    private bool detailedReport;
    private bool chatVisible;
    private Owner? historyOwner;
    private Owner? trackerOwner;
    private string? historyMode;
    private string? historyOutcome;
    private int trackerDays;
    private string trackerScope = "players";
    private bool trackedOnly;
    private Owner[] owners = [];
    private (string Path, DateTime Revision, double Opacity, uint Color, bool Glass)? backdropKey;
    private Backdrop? backdrop;
    private const string StartWithGame = "AutoStartWithGame";

    private static readonly string[] PageKeys = ["Roster", "History", "BattleReport", "PlayerTracker", "BtnConfig"];
    private static readonly (string Property, string Label)[] Editable =
    [
        (nameof(Settings.GamePath), "LabelGamePath"), (nameof(Settings.Server), "LabelServer"),
        (nameof(Settings.SecondaryServerEnabled), "ChkBoxSecondaryServerEnabled"), (nameof(Settings.SecondaryServer), "LabelServer"),
        (nameof(Settings.APITypeSelection), "LabelAPIType"),
        (nameof(Settings.Language), "LabelInterfaceLanguage"), (nameof(Settings.ShipNameLanguage), "LabelShipNameLanguage"),
        (nameof(Settings.DarkMode), "DarkMode"), (nameof(Settings.ShortShipNames), "ShortShipNamesLabel"),
        (nameof(Settings.ShowClanBattleStar), "ShowClanBattleStar"), (nameof(Settings.ShowDevastatingStrikes), "ShowDevastatingStrikes"),
        (nameof(Settings.RecordEncounters), "AutoRecordEncounters"), (nameof(Settings.DeveloperMode), "DeveloperMode"),
        (StartWithGame, "AutoStartWithGame"), (nameof(Settings.AutomaticUpdates), "AutomaticUpdates"),
        (nameof(Settings.ColorStyle), "LabelColorStyle"), (nameof(Settings.PlayerColumnFontSize), "LabelFontSizePlayerColumn"),
        (nameof(Settings.StatisticsColumnFontSize), "LabelFontSizeStatisticsColumn"),
        (nameof(Settings.UseCustomFont), "UseCustomFont"), (nameof(Settings.CustomFont), "FeaturedFonts"),
        (nameof(Settings.UseBackgroundColor), "BackgroundColorLabel"), (nameof(Settings.BackgroundColor), "BackgroundColorLabel"),
        (nameof(Settings.UseBackgroundImage), "BackgroundImageLabel"), (nameof(Settings.BackgroundImagePath), "BackgroundImageLabel"),
        (nameof(Settings.BackgroundImageOpacity), "ImageOpacity"), (nameof(Settings.UseGlass), "UseGlass"),
        (nameof(Settings.GlassTransparency), "GlassTransparency"), (nameof(Settings.WinrateChartType), "LabelChartType")
    ];

    private RustDesktop(Dictionary<string, string> labels, bool test = false) { this.labels = labels; this.test = test; }
    private string Text(string key) => labels.GetValueOrDefault(key, key);
    private string[] Columns(params string[] keys) => keys.Select(Text).ToArray();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int QueryCallback(IntPtr state, IntPtr input, nuint length, out IntPtr output, out nuint written);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void LifetimeCallback(IntPtr handle);

    [DllImport("water_replay.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.ApplicationDirectory)]
    private static extern int water_desktop_run_v1(byte[] input, nuint length, QueryCallback query,
        LifetimeCallback release, LifetimeCallback cancel, IntPtr state);

    private static readonly LifetimeCallback Free = Marshal.FreeHGlobal;
    private static readonly LifetimeCallback Cancel = state =>
    {
        try
        {
            var desktop = (RustDesktop)GCHandle.FromIntPtr(state).Target!;
            desktop.stop.Cancel();
            desktop.rosterHistory.Cancel();
        }
        catch (AggregateException error) { LogUtils.WriteError("Cancel Rust desktop requests", error); }
    };

    private static readonly QueryCallback Query = (IntPtr state, IntPtr input, nuint length, out IntPtr output, out nuint written) =>
    {
        output = IntPtr.Zero;
        written = 0;
        try
        {
            if (length is 0 or > 131072) return 1;
            var host = (RustDesktop)GCHandle.FromIntPtr(state).Target!;
            var bytes = new byte[(int)length];
            Marshal.Copy(input, bytes, 0, bytes.Length);
            var request = JsonSerializer.Deserialize<Request>(bytes);
            if (request == null) return 1;
            var data = JsonSerializer.SerializeToUtf8Bytes(host.Load(request));
            output = Marshal.AllocHGlobal(data.Length);
            Marshal.Copy(data, 0, output, data.Length);
            written = (nuint)data.Length;
            return 0;
        }
        catch (Exception error)
        {
            LogUtils.WriteError("Rust desktop view", error);
            if (output != IntPtr.Zero) Marshal.FreeHGlobal(output);
            output = IntPtr.Zero;
            return 1;
        }
    };

    internal static int Run(string? file = null)
    {
        var labels = LoadLabels(LanguageExt.GetLanguageByName(Settings.Default.Language));
        ShipInfoUtils.ReadShipInfoFile(Path.Combine(AppContext.BaseDirectory, "Resources", "Json", "ships.json"));
        NetworkUtils.InitializeHttpClient();
        using var desktop = new RustDesktop(labels);
        if (file != null && Path.GetExtension(file).Equals(".json", StringComparison.OrdinalIgnoreCase))
            desktop.initialArena = file;
        else
            desktop.initialReplay = file;
        Task snapshots = PlayerReports.RunFavoriteSnapshots(new ReplayStatsClient(), desktop.stop.Token);
        Task usage = desktop.ReportUsage();
        try { return desktop.RunWindow(); }
        finally
        {
            desktop.stop.Cancel();
            try { Task.WhenAll(snapshots, usage).GetAwaiter().GetResult(); }
            catch (OperationCanceledException) when (desktop.stop.IsCancellationRequested) { }
        }
    }

    private async Task ReportUsage()
    {
        if (UsageReporting.Service is not Uri address) return;
        await Task.Delay(TimeSpan.FromSeconds(1), stop.Token);
        await UsageReporting.RunAsync(address, stop.Token);
    }

    internal static int Verify()
    {
        var labels = LoadLabels(Language.ZH_TW);
        if (!PageKeys.All(labels.ContainsKey)) throw new InvalidDataException("Native desktop localization is incomplete.");
        using var desktop = new RustDesktop(labels, test: true);
        return desktop.RunWindow();
    }

    internal static int VerifyUpdateWindow(Func<CancellationToken, Task<ApplicationUpdate.Release?>> latest,
        Func<ApplicationUpdate.Release, IProgress<UpdateProgress>, CancellationToken, Task> prepare)
    {
        using var desktop = new RustDesktop(LoadLabels(Language.EN_US)) { updateProbe = (latest, prepare) };
        return desktop.RunWindow();
    }

    private static Dictionary<string, string> LoadLabels(Language language)
    {
        // Use the literal strings without starting the WPF dispatcher or loading controls.
        var labels = new Dictionary<string, string>(StringComparer.Ordinal);
        Load("en-us");
        string locale = LanguageExt.GetNameByLanguage(LanguageExt.Resolve(language)).ToLowerInvariant().Replace('_', '-');
        if (locale != "en-us") Load(locale);
        return labels;

        void Load(string locale)
        {
            using var stream = typeof(RustDesktop).Assembly.GetManifestResourceStream($"desktop.locale.{locale}.xaml") ??
                throw new InvalidDataException("Missing desktop localization resource.");
            XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
            var document = XDocument.Load(stream, LoadOptions.PreserveWhitespace);
            foreach (var element in document.Root!.Elements())
                if (element.Name.LocalName == "String" && element.Attribute(xaml + "Key")?.Value is { } key)
                    labels[key] = element.Value;
        }
    }

    private int RunWindow()
    {
        var args = Environment.GetCommandLineArgs();
        string? startupNotice = args.Contains(ApplicationUpdate.InstalledArgument, StringComparer.Ordinal)
            ? string.Format(Text("UpdateInstalled"), ApplicationUpdate.Current)
            : args.Contains(ApplicationUpdate.FailedArgument, StringComparer.Ordinal) ? Text("UpdateInstallFailed") : null;
        var config = JsonSerializer.SerializeToUtf8Bytes(new Labels(Text("WindowTitleWaterQuality"), Columns(PageKeys),
            Text("BtnRefresh"), Text("BattleReport"), Text("NavOpen"), Text("PlayerTracker"), Text("BtnSave"), Text("BattleReportLoading"), Text("NoMatches"),
            Text("BattleReportActions"), Text("Export"), Text("HistoryExportFailed"), Text("LabelChartType"), Text("BattleReportPlay"), Text("BattleReportLocate"),
            Text("BattleChat"), Text("BattleReportMoreStats"), Text("CheckForUpdates"), Text("UpdateNow"), Text("UpdateLater"),
            Text("BtnCancel"), Text("Roster"), Text("History"), Text("PersonalRecent"), Text("PersonalOverall"), Text("PersonalFindPlayer"),
            startupNotice, initialReplay, Settings.Default.DarkMode, test));
        var handle = GCHandle.Alloc(this);
        try { return water_desktop_run_v1(config, (nuint)config.Length, Query, Free, Cancel, GCHandle.ToIntPtr(handle)); }
        finally { handle.Free(); }
    }

    private View Load(Request request)
    {
        if (test) return new(new(Columns(PageKeys[request.Page]), [new("fixture", ["艦艇", "12"])]),
            Chart: new("Fixture chart", ["艦艇"], [new("Fixture series", [12], 0x00b571)]));
        try
        {
            stop.Token.ThrowIfCancellationRequested();
            if (request.Command is "CheckUpdate" or "Install") return Update(request.Command == "Install", request.Automatic);
            if (updateProbe != null) return new(new(["Fixture"], [new("", ["Isolated update"])]));
            var view = request.Page switch
            {
                0 => Roster(request.Automatic),
                1 => History(request),
                2 => BattleReport(request.History, request.Replay, request.Command),
                3 => Encounters(request.Track, request.Command),
                4 => Configure(request),
                _ => new(new([], [])),
            };
            var settings = Settings.Default;
            uint? background = settings.UseBackgroundColor && Appearance.TryColor(settings.BackgroundColor, out var color)
                ? (uint)(color.R | color.G << 8 | color.B << 16) : null;
            return view with { Dark = settings.DarkMode, Background = background, AutomaticUpdates = settings.AutomaticUpdates,
                Font = settings.UseCustomFont ? settings.CustomFont : null, FontSize = settings.StatisticsColumnFontSize,
                Backdrop = view.Unchanged ? null : CurrentBackdrop(settings, background ?? (settings.DarkMode ? 0x242424u : 0xf5f5f5u)) };
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or
            System.Net.Http.HttpRequestException or OperationCanceledException or Newtonsoft.Json.JsonException or
            System.Configuration.ConfigurationErrorsException or System.ComponentModel.Win32Exception)
        {
            LogUtils.WriteError("Rust desktop data source", error);
            return new(new([], []), Status: error is ArgumentException ? error.Message : Text("ReplayStatsFailed"));
        }
    }

    private Backdrop? CurrentBackdrop(Settings settings, uint color)
    {
        if (!settings.UseBackgroundImage || !File.Exists(settings.BackgroundImagePath)) return null;
        var key = (settings.BackgroundImagePath, File.GetLastWriteTimeUtc(settings.BackgroundImagePath),
            settings.BackgroundImageOpacity - (settings.UseGlass ? settings.GlassTransparency * .5 : 0), color, settings.UseGlass);
        if (backdropKey == key) return backdrop;
        backdropKey = key;
        backdrop = null;
        if (Appearance.ReadImage(settings.BackgroundImagePath) is not { } image) return null;
        double scale = Math.Min(1, 900d / Math.Max(image.PixelWidth, image.PixelHeight));
        BitmapSource scaled = scale < 1 ? new TransformedBitmap(image, new ScaleTransform(scale, scale)) : image;
        var converted = new FormatConvertedBitmap(scaled, PixelFormats.Bgra32, null, 0);
        var bytes = new byte[converted.PixelWidth * converted.PixelHeight * 4];
        converted.CopyPixels(bytes, converted.PixelWidth * 4, 0);
        var pixels = new uint[bytes.Length / 4];
        double opacity = Math.Clamp(key.Item3 / 100, .05, 1);
        for (int i = 0; i < pixels.Length; i++)
        {
            double alpha = opacity * bytes[4 * i + 3] / 255;
            uint Mix(int offset, int shift) => (uint)Math.Round(bytes[4 * i + offset] * alpha + ((color >> shift) & 255) * (1 - alpha));
            pixels[i] = Mix(0, 16) | Mix(1, 8) << 8 | Mix(2, 0) << 16;
        }
        return backdrop = new(converted.PixelWidth, converted.PixelHeight, pixels);
    }

    private View Update(bool install, bool automatic)
    {
        try
        {
            if (!install || availableRelease == null)
                availableRelease = (updateProbe is { } probe ? probe.Latest(stop.Token) : ApplicationUpdate.Latest(stop.Token))
                    .GetAwaiter().GetResult();
            if (availableRelease == null)
                return new(new([], []), Status: automatic ? null : string.Format(Text("UpdateCurrent"), ApplicationUpdate.Current));
            if (install)
            {
                var progress = new Progress<UpdateProgress>();
                (updateProbe is { } scenario ? scenario.Prepare(availableRelease, progress, stop.Token) :
                    ApplicationUpdate.Prepare(availableRelease, progress, stop.Token)).GetAwaiter().GetResult();
                return new(new([], []), Close: true);
            }
            bool previousFailed = Environment.GetCommandLineArgs().Contains(ApplicationUpdate.FailedArgument, StringComparer.Ordinal);
            return new(new([], []), Update: string.Format(Text("UpdateAvailable"), availableRelease.Version),
                AutoInstall: updateProbe == null && Settings.Default.AutomaticUpdates && !previousFailed);
        }
        catch (Exception error) when (ApplicationUpdate.Recoverable(error))
        {
            LogUtils.WriteError("Check or download Rust desktop update", error);
            return new(new([], []), Status: automatic ? null : Text(error switch
            {
                UnauthorizedAccessException => "UpdateInstallFailed",
                InvalidDataException => "UpdatePackageFailed",
                HttpRequestException { StatusCode: HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests } => "UpdateServerBusy",
                _ => "UpdateFailed",
            }));
        }
    }

    private string Ship(string id, string? fallback = null) => ShipInfoUtils.GetShipNameByID(id,
        LanguageExt.GetLanguageByName(Settings.Default.ShipNameLanguage), fallback ?? "");

    private static string Number(double number, string format = "N0") => number >= 0 && double.IsFinite(number) ? number.ToString(format) : "—";
    private static string Optional(long? number) => number?.ToString("N0") ?? "—";
    private string Outcome(string outcome) => Text(outcome switch { "win" => "HistoryWin", "loss" => "HistoryLoss",
        "draw" => "HistoryDraw", _ => "HistoryNoResult" });

    private View Roster(bool automatic)
    {
        arenaWatcher.SetGamePath(Settings.Default.GamePath);
        string? path = initialArena ?? arenaWatcher.FindLatest(onlyNew: automatic);
        initialArena = null;
        string[] columns = Columns("DataGridHeaderPlayer", "ColShip", "ColBattles", "ColWR", "ColDmg", "ColSB", "ColSW", "ColSD", "KarmaLabel");
        bool strikes = Settings.Default.ShowDevastatingStrikes;
        if (strikes) columns = [..columns, Text("DevastatingStrikesTotal")];
        if (path == null)
        {
            if (rosterView != null) return automatic ? new(new([], []), Unchanged: true) : rosterView;
            return new(new(columns, [], Text("LabelAllies")), new(columns, [], Text("LabelEnemies")), Text("NoMatches"));
        }
        var arena = FileUtils.ReadTempArenaInfoFile(path);
        if (!DateTimeOffset.TryParseExact((string?)arena["dateTime"], "dd.MM.yyyy HH:mm:ss",
            CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var start))
            return new(new(columns, [], Text("LabelAllies")), new(columns, [], Text("LabelEnemies")), Text("NotificationMessageFileError"));
        var server = WoWsNumbers.ReadServer(Settings.Default.Server);
        if (server == Server.AUTO) server = ServerExt.AutoDetectServer(Path.Combine(Settings.Default.GamePath, "profile", "clientrunner.log"));
        var configured = Settings.Default.SecondaryServerEnabled ? WoWsNumbers.ReadServer(Settings.Default.SecondaryServer) : Server.AUTO;
        string matchGroup = ReplayCatalog.MatchGroup(arena);
        var secondary = ReplayCatalog.RosterSecondaryServer(matchGroup, server, configured);
        var vehicles = (JArray)arena["vehicles"]!;
        var api = APITypeExt.GetAPITypeByName(Settings.Default.APITypeSelection);
        ReplayStatsClient.RosterResult? result = null;
        bool proxy = api == APIType.WG_PUBLIC_WITH_YUYUKO_PROXY;
        bool direct = api == APIType.WG_PUBLIC && !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("WATER_QUALITY_WG_APP_ID"));
        if ((proxy || direct) && server is not (Server.RU or Server.CN) && secondary is not (Server.RU or Server.CN))
        {
            var primary = ApiUtils.WgPublicApiGetPlayersStatistics(vehicles.Count, secondary.HasValue ? 1 : 0, arena, server, proxy, stop.Token);
            var sides = secondary is Server other ? System.Threading.Tasks.Task.WhenAll(primary,
                ApiUtils.WgPublicApiGetPlayersStatistics(vehicles.Count, 2, arena, other, proxy, stop.Token)).GetAwaiter().GetResult() :
                [primary.GetAwaiter().GetResult()];
            if (sides.All(side => side != null))
            {
                var players = sides.SelectMany(side => side!).ToList();
                result = new(players, players.All(player => !WoWsNumbers.IsPlayer(player.Name) || player.IsHidden ||
                    player.HasAccountStatistics && player.ShipBattles >= 0));
            }
        }
        result ??= queries.QueryRoster(vehicles, server, secondary, true, stop.Token).GetAwaiter().GetResult();
        stop.Token.ThrowIfCancellationRequested();
        if (Settings.Default.RecordEncounters) _ = rosterHistory.Record(result.Players, start);
        if (Settings.Default.ShowClanBattleStar) ClanBattles.Load(result.Players, stop.Token).GetAwaiter().GetResult();
        if (strikes) System.Threading.Tasks.Task.WhenAll(result.Players.Where(ClanBattles.Eligible).Select(async player =>
            player.DevastatingStrikeCount = await queries.QueryDevastatingStrikes(player, player.Server, stop.Token).ConfigureAwait(false)))
            .GetAwaiter().GetResult();
        var exportColumns = Columns("Roster", "DataGridHeaderPlayer", "ColShip", "ColBattles", "ColWR", "ColDmg", "ColSB",
            "ColSW", "ColSD", "KarmaLabel", "CurrentKarmaLabel", "DevastatingStrikesTotal");
        Table Team(IEnumerable<Player> team, string heading) => new(columns, team.Select(player =>
        {
            string name = (player.ClanTag + " " + player.Name).Trim();
            string[] cells = [player.PlayedClanBattles == true ? "★ " + name : name, Ship(player.ShipID), Number(player.Battles),
                Number(player.AccountWinrate, "0.0%"), Number(player.AccountAvgDamage), Number(player.ShipBattles),
                Number(player.ShipWinrate, "0.0%"), Number(player.ShipAvgDmgPerBattle), Number(player.Karma)];
            var original = HistoryRow.FromPlayer(player);
            return new Row("", strikes ? [..cells, Optional(player.DevastatingStrikeCount)] : cells,
                [Text(heading), .. original.Cells().Take(9), original.CurrentKarma, original.DevastatingStrikes]);
        }).ToArray(), Text(heading), exportColumns);
        var battle = new Battlefield(matchGroup, start, result.Players);
        liveBattle = battle;
        try { HistoryStore.Save(MainWindow.CreateHistoryRecord(battle, (string?)arena["mapDisplayName"] ?? "")); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            LogUtils.WriteError("Save Rust desktop match", error);
        }
        var allies = battle.Allies.ToArray();
        var enemies = battle.Enemies.ToArray();
        int order = Settings.Default.WinrateChartType;
        Player[] Ordered(Player[] team) => (order switch
        {
            0 => team.OrderBy(player => player.AccountWinrate),
            2 => team.OrderBy(player => player.ShipType).ThenByDescending(player => player.AccountWinrate),
            3 => team.OrderByDescending(player => player.ShipTier).ThenByDescending(player => player.AccountWinrate),
            4 => team.OrderBy(player => player.ShipType).ThenByDescending(player => player.ShipTier).ThenByDescending(player => player.AccountWinrate),
            5 => team.OrderByDescending(player => player.ShipTier).ThenBy(player => player.ShipType).ThenByDescending(player => player.AccountWinrate),
            _ => team.OrderByDescending(player => player.AccountWinrate)
        }).ToArray();
        var chartLeft = Ordered(allies);
        var chartRight = Ordered(enemies);
        double[] Rates(Player[] team) => team.Select(player => Math.Max(0, player.AccountWinrate * 100)).ToArray();
        var rosterChart = new Chart(Text("ColWR"), Enumerable.Range(1, Math.Max(allies.Length, enemies.Length)).Select(n => n.ToString()).ToArray(),
            [new(Text("LabelAllies"), Rates(chartLeft), 0x77a430), new(Text("LabelEnemies"), Rates(chartRight), 0x6060df)], Line: order < 2);
        return rosterView = new(Team(allies, "LabelAllies"), Team(enemies, "LabelEnemies"),
            result.Complete ? null : Text("ReplayStatsPartial"), Chart: rosterChart);
    }

    private void ReadHistory()
    {
        TestShips.RefreshAsync(Settings.Default.GamePath).WaitAsync(stop.Token).GetAwaiter().GetResult();
        history = PrepareHistory(MainWindow.ReadMatchCatalog(), Settings.Default.GamePath, HistoryStore.LocalDb);
        IndexOwners();
    }

    private void IndexOwners() => owners = history.Where(row => WoWsNumbers.IsPlayer(row.PlayerName))
        .Select(row => new Owner(row.PlayerName, WoWsNumbers.ReadServer(row.Region)))
        .DistinctBy(owner => (owner.Name.ToUpperInvariant(), owner.Server)).ToArray();

    private static bool BelongsTo(MainWindow.MatchEntry row, Owner? owner) => owner == null ||
        string.Equals(row.PlayerName, owner.Name, StringComparison.OrdinalIgnoreCase) &&
        WoWsNumbers.ReadServer(row.Region) == owner.Server;

    private Owner? SelectOwner(string suffix) =>
        int.TryParse(suffix, CultureInfo.InvariantCulture, out int index) && (uint)index < owners.Length ? owners[index] : null;

    private IEnumerable<Choice> OwnerChoices(string command, Owner? selected) => owners.Select((owner, index) =>
        new Choice((owner == selected ? "✓ " : "") + $"{Text("DataGridHeaderPlayer")} · {owner.Name} ({owner.Server})",
            command + index.ToString(CultureInfo.InvariantCulture)));

    private IEnumerable<Choice> FilterChoices(string group, string prefix, string? current, params (string Value, string Label)[] options) =>
        options.Select(option => new Choice(((current ?? "") == option.Value ? "✓ " : "") + $"{Text(group)} · {Text(option.Label)}",
            prefix + option.Value));

    private static List<MainWindow.MatchEntry> PrepareHistory(List<MainWindow.MatchEntry> rows, string gamePath, string? cacheDb)
    {
        var merged = MainWindow.ConsolidateHistory(MainWindow.AddMissingReplays(rows, gamePath, cacheDb: cacheDb));
        if (cacheDb != null) MainWindow.ApplySavedBattleReports(merged);
        return merged;
    }

    internal static int VerifyHistoryData(string copies)
    {
        using var desktop = new RustDesktop(new());
        desktop.history = PrepareHistory(MainWindow.Matches(Path.Combine(copies, "imported.db"), true), "", null);
        desktop.IndexOwners();
        var view = desktop.HistoryTable();
        var rows = view.Primary.Rows;
        var tracker = desktop.Encounters("", "");
        var settings = desktop.Configuration();
        desktop.historyOutcome = "win";
        var wins = desktop.HistoryTable().Primary.Rows;
        int expectedWins = desktop.history.Count(row => row.Outcome == "win");
        desktop.trackerDays = 7;
        var recent = desktop.Encounters("", "");
        var clans = desktop.Encounters("", "TrackScope:clans");
        var owner = desktop.owners.First();
        desktop.liveBattle = new Battlefield("pvp", DateTimeOffset.Now,
            [new Player(owner.Name, owner.Server, "0", "0"), new Player("OtherPlayer", owner.Server, "2", "0")], archived: true);
        var current = desktop.Encounters("", "TrackScope:current");
        var archived = desktop.ArchiveTeams(desktop.history.First(), false);
        var localRows = MainWindow.Matches(Path.Combine(copies, "matches.db"), false);
        var localTeam = localRows.Count == 0 ? null : desktop.ArchiveTeams(localRows[0], false);
        desktop.recentDays = 0;
        var recentStats = desktop.LocalRecent(owner);
        return rows.All(row => row.Cells.Length == 9) && rows.Any(row => row.Cells[5] != "—") &&
            wins.Length == expectedWins && wins.All(row => rows[int.Parse(row.Key, CultureInfo.InvariantCulture)].Cells.SequenceEqual(row.Cells)) &&
            view.Chart is { Labels.Length: > 0, Series.Length: 2 } && tracker.Primary.Rows.Length > 0 &&
            clans.Primary.Rows.All(row => row.Key == "") && current.Primary.Rows is [{ Cells.Length: 9 }] &&
            archived is { Primary.Rows.Length: > 0, Secondary.Rows.Length: > 0 } &&
            localTeam is { Primary.Rows.Length: > 0, Secondary.Rows.Length: > 0 } &&
            recentStats is { Primary.Rows.Length: > 0, Secondary.Rows.Length: > 0 } &&
            recent.Choices!.Any(choice => choice.Command == "TrackDays:7" && choice.Label.StartsWith("✓", StringComparison.Ordinal)) &&
            settings.Primary.Rows.Length == Editable.Length ? rows.Length : 0;
    }

    internal static bool VerifySettingsCommit()
    {
        using var desktop = new RustDesktop(LoadLabels(Language.EN_US));
        var settings = new Settings { AutomaticUpdates = false, StatisticsColumnFontSize = 12, GamePath = "" };
        int writes = 0;
        var draft = new Dictionary<string, string>
        {
            [nameof(Settings.AutomaticUpdates)] = "true",
            [nameof(Settings.StatisticsColumnFontSize)] = "16",
        };
        // Cancel hands no draft to the writer. The next Save commits both fields once.
        desktop.ApplySettings([], settings, false, () => writes++, (_, _) => throw new NotSupportedException());
        if (writes != 0 || settings.AutomaticUpdates || settings.StatisticsColumnFontSize != 12) return false;
        desktop.ApplySettings(draft, settings, false, () => writes++, (_, _) => throw new NotSupportedException());
        if (writes != 1 || !settings.AutomaticUpdates || settings.StatisticsColumnFontSize != 16) return false;
        draft[nameof(Settings.StatisticsColumnFontSize)] = "500";
        draft[nameof(Settings.AutomaticUpdates)] = "false";
        try { desktop.ApplySettings(draft, settings, false, () => writes++, (_, _) => throw new NotSupportedException()); }
        catch (ArgumentException)
        {
            return writes == 1 && settings.AutomaticUpdates && settings.StatisticsColumnFontSize == 16;
        }
        return false;
    }

    internal static int VerifyReportData(string replayDirectory)
    {
        using var desktop = new RustDesktop(LoadLabels(Language.ZH_TW));
        foreach (var file in new DirectoryInfo(replayDirectory).EnumerateFiles("*.wowsreplay")
            .OrderByDescending(item => item.LastWriteTimeUtc).Take(32))
        {
            var board = ReplayPostBattle.ReadScoreboard(file.FullName);
            if (board == null) continue;
            var transcript = ReplayChat.Read(file.FullName, CancellationToken.None);
            int messages = transcript.Messages.Count();
            if (messages == 0) continue;
            var basic = desktop.BattleReport("", file.FullName, "");
            var details = desktop.BattleReport("", file.FullName, "Details");
            var chat = desktop.BattleReport("", file.FullName, "Chat");
            int players = (details.Secondary?.Rows.Length ?? 0) + details.Primary.Rows.Length;
            return players == board.Players.Length && basic.Primary.Columns.Length == 7 && details.Primary.Columns.Length == 10 &&
                details.Chart is { Series.Length: 2 } && chat.Primary.Rows.Length == messages ? players : 0;
        }
        return 0;
    }

    private View History(Request request)
    {
        string command = request.Command;
        if (command == "HistoryMatches") { historyScreen = "matches"; archive = null; }
        if (command == "HistoryRecent") historyScreen = "recent";
        if (command == "HistoryOverall") historyScreen = "overall";
        if (command == "HistoryTeams" && int.TryParse(request.History, CultureInfo.InvariantCulture, out int index) &&
            (uint)index < history.Count)
        {
            historyScreen = "teams";
            archive = history[index];
        }
        if (command.StartsWith("HistoryOwner:", StringComparison.Ordinal)) historyOwner = SelectOwner(command["HistoryOwner:".Length..]);
        if (command.StartsWith("HistoryMode:", StringComparison.Ordinal)) historyMode = command["HistoryMode:".Length..] is { Length: > 0 } mode ? mode : null;
        if (command.StartsWith("HistoryOutcome:", StringComparison.Ordinal)) historyOutcome = command["HistoryOutcome:".Length..] is { Length: > 0 } outcome ? outcome : null;
        if ((command.Length == 0 && historyScreen == "matches") || history.Count == 0) ReadHistory();
        return historyScreen switch
        {
            "teams" when archive != null => ArchiveTeams(archive, command == "RefreshTeams"),
            "recent" or "overall" => PersonalReport(request),
            _ => HistoryTable() with { Screen = "matches" }
        };
    }

    private View HistoryTable()
    {
        var filtered = history.Select((row, index) => (Row: row, Index: index))
            .Where(item => BelongsTo(item.Row, historyOwner) &&
                HistoryResults.MatchesFilters(item.Row.MatchGroup, item.Row.Outcome, historyMode, historyOutcome)).ToArray();
        var days = NativeStatistics.ProjectHistoryDays(filtered.Select(item =>
            new NativeStatistics.HistoryListRow(item.Row.Day, item.Row.MatchGroup, item.Row.Outcome)).ToArray()) ?? [];
        var dates = days.Where(day => day.Day.HasValue).OrderBy(day => day.Day).TakeLast(30).ToArray();
        var chart = new Chart(Text("HistoryRandomRate"), dates.Select(day => day.Day!.Value.ToString("MM/dd")).ToArray(),
            [new(Text("HistoryWin"), dates.Select(day => (double)day.Results.Wins).ToArray(), 0x77a430),
             new(Text("HistoryLoss"), dates.Select(day => (double)day.Results.Losses).ToArray(), 0x6060df)]);
        string Value(IFormattable? number) => number?.ToString(null, CultureInfo.InvariantCulture) ?? "";
        var catalog = TestShips.Current;
        bool showTestShips = Settings.Default.DeveloperMode;
        var rows = filtered.Select(item =>
        {
            var row = item.Row;
            var ship = Ship(row.ShipId, row.RecordedShip);
            var outcome = Outcome(row.Outcome);
            var masked = catalog.Mask(MainWindow.ShipId(row), showTestShips);
            string mode = HistoryResults.ModeBucket(row.MatchGroup) switch
            {
                "pvp" => Text("HistoryModeRandom"),
                "unknown" => Text("HistoryUnknown"),
                _ => row.MatchGroup,
            };
            return new Row(item.Index.ToString(CultureInfo.InvariantCulture), [row.DisplayStamp, row.PlayerName, ship, row.Map, outcome,
                masked ? "NDA" : row.Damage is double damage ? Number(damage) : "—", Optional(row.Experience), Optional(row.Frags),
                masked ? "NDA" : Optional(row.Planes)],
                [row.DisplayStamp, row.PlayerName, row.Region, ship, row.Map, mode, outcome, masked ? "NDA" : Value(row.Damage),
                 Value(row.Experience), Value(row.Frags), masked ? "NDA" : Value(row.Planes)]);
        }).ToArray();
        return new(new(Columns("EncounterDates", "DataGridHeaderPlayer", "ColShip", "HistoryMap", "HistoryOutcomeFilter", "BattleReportDamage",
            "PersonalBaseXp", "HistoryBattleFrags", "HistoryBattlePlanes"), rows, ExportColumns:
            Columns("DataGridHeaderTime", "PersonalAccount", "PersonalServer", "ColShip", "HistoryMap",
                "HistoryModeFilter", "HistoryOutcomeFilter", "HistoryBattleDamage", "PersonalBaseXp", "HistoryBattleFrags", "HistoryBattlePlanes")),
            Chart: chart, Choices:
            [.. FilterChoices("HistoryModeFilter", "HistoryMode:", historyMode, ("", "HistoryFilterAll"), ("pvp", "HistoryModeRandom"),
                   ("other", "HistoryModeOther"), ("unknown", "HistoryUnknown")),
             .. FilterChoices("HistoryOutcomeFilter", "HistoryOutcome:", historyOutcome, ("", "HistoryFilterAll"), ("win", "HistoryWin"),
                   ("loss", "HistoryLoss"), ("draw", "HistoryDraw"), ("unknown", "HistoryUnconfirmed")),
             .. FilterChoices("DataGridHeaderPlayer", "HistoryOwner:", historyOwner == null ? "" : "selected", ("", "HistoryFilterAll")),
             .. OwnerChoices("HistoryOwner:", historyOwner)]);
    }

    private View BattleReport(string key, string replay, string command)
    {
        if (history.Count == 0 && string.IsNullOrEmpty(replay)) ReadHistory();
        MainWindow.MatchEntry? selected = int.TryParse(key, CultureInfo.InvariantCulture, out int index) && (uint)index < history.Count
            ? history[index] : history.FirstOrDefault(row => row.LookupPath != null);
        string[] columns = Columns("DataGridHeaderPlayer", "ColShip", "BattleReportDamage", "BattleReportPR", "BattleReportContribution",
            "PersonalBaseXp", "HistoryBattleFrags", "BattleReportSpotting", "BattleReportPotential", "HistoryBattlePlanes");
        string? path = selected == null ? null : ReplayCatalog.ResolveCurrent(Settings.Default.GamePath,
            selected.LookupPath, HistoryResults.Timestamp(selected.Stamp), selected.PlayerName, selected.ShipId);
        string? mode = selected?.MatchGroup;
        if (!string.IsNullOrEmpty(replay) && Path.IsPathFullyQualified(replay) &&
            Path.GetExtension(replay).Equals(".wowsreplay", StringComparison.OrdinalIgnoreCase))
        {
            path = replay;
            mode = ReplayCatalog.MatchGroup(FileUtils.ReadReplayArenaInfo(path));
            selected = null;
        }
        if (path == null) return new(new(columns, []), Status: Text("BattleReportNoLinkedReplay"));
        if (command == "Locate")
        {
            bool failed = false;
            MainWindow.RevealReplay(path, () => failed = true);
            return new(new([], []), Status: Text(failed ? "BattleReportPlayFailed" : "BattleReportLocate"));
        }
        if (command == "Play")
        {
            var arena = FileUtils.ReadReplayArenaInfo(path);
            string? build = ((string?)arena["clientVersionFromExe"])?.Split(',').LastOrDefault();
            return new(new([], []), Status: MainWindow.StartBoundReplay(path, Settings.Default.GamePath, build) ? Text("BattleReportPlay") :
                string.Format(Text("BattleReportReplayVersionMissing"), build));
        }
        if (command == "Chat") chatVisible = !chatVisible;
        else if (command == "Details") { detailedReport = !detailedReport; chatVisible = false; }
        if (chatVisible)
        {
            var transcript = ReplayChat.Read(path, stop.Token);
            return new(new(Columns("EncounterDates", "DataGridHeaderPlayer", "BattleChat"), transcript.Messages.Select(message =>
                new Row("", [TimeSpan.FromSeconds(message.Seconds).ToString(@"mm\:ss"), message.Sender ?? "—", message.Text])).ToArray(),
                Text("BattleChat")), Status: Path.GetFileName(path));
        }
        var settings = Settings.Default;
        var catalog = TestShips.RefreshAsync(settings.GamePath);
        var board = ReplayPostBattle.ReadScoreboard(path, stop.Token);
        catalog.WaitAsync(stop.Token).GetAwaiter().GetResult();
        string Detail(MainWindow.ReplayHeadline header) => string.Join(" · ",
            [Outcome(header.Outcome), header.Name, Ship(header.Ship), $"{Text("ReportCredits")} {Optional(header.Credits)}",
             $"{Text("BattleReportDamage")} {(header.Masked ? "NDA" : header.Damage is double damage ? Number(damage) : "—")}",
             $"{Text("PersonalBaseXp")} {Optional(header.Xp)}", $"{Text("HistoryBattleFrags")} {Optional(header.Frags)}",
             $"PR {(header.Pr is double rating ? Number(rating) : "—")}", $"MC* {(header.Mc is double contribution ? Number(contribution) : "—")}"]);
        if (board == null)
        {
            var partial = MainWindow.PartialHeadline(path, settings.GamePath, selected, settings.DeveloperMode);
            return new(new(columns, [], partial == null ? null : Detail(partial)),
                Status: Text(partial == null ? "BattleReportNoScoreboard" : "ReportPartial"));
        }
        var scores = BattlePerformance.Build(board, mode ?? "", PersonalRating.LocalExpected(), settings.DeveloperMode);
        int visibleColumns = detailedReport ? columns.Length : columns.Length - 3;
        Table Side(BattlePerformance.Team team, string heading) => new(columns.Take(visibleColumns).ToArray(), team.Players.Select(row => new Row("", new[] {
            string.IsNullOrWhiteSpace(row.Score.Clan) ? row.Score.Name : $"[{row.Score.Clan.Trim('[', ']')}] {row.Score.Name}",
            Ship(row.Score.Ship), Metric(row.Masked, row.Score.Damage), row.Rating?.Label ?? "—",
            row.Contribution is double contribution ? Number(contribution) : "—", Optional(row.Score.Experience),
            Optional(row.Score.Frags), Metric(row.Masked, row.Score.Spotting), Metric(row.Masked, row.Score.Potential),
            Metric(row.Masked, row.Score.Planes)
        }.Take(visibleColumns).ToArray())).ToArray(), $"{Text(heading)} · {string.Format(Text("BattleReportTeamCompact"),
            team.Rating.Label, team.Experience.Label, Optional(team.TotalDamage))}");
        string Metric(bool masked, long? amount) => masked ? "NDA" : Optional(amount);
        var chart = new Chart(Text("BattleReportDamage"), Enumerable.Range(1, Math.Max(scores.Allies.Players.Length, scores.Enemies.Players.Length)).Select(n => n.ToString()).ToArray(),
            [new(Text("LabelAllies"), scores.Allies.Players.Select(row => (double)(row.Score.Damage ?? -1)).ToArray(), 0x77a430),
             new(Text("LabelEnemies"), scores.Enemies.Players.Select(row => (double)(row.Score.Damage ?? -1)).ToArray(), 0x6060df)]);
        var summary = MainWindow.Headline(board, scores);
        var time = selected?.DisplayStamp ?? Path.GetFileName(path);
        return new(Side(scores.Allies, "LabelAllies"), Side(scores.Enemies, "LabelEnemies"),
            summary == null ? time : $"{Detail(summary)} · {time}", Chart: chart);
    }

    private View Encounters(string track, string command)
    {
        if (history.Count == 0) ReadHistory();
        if (command.StartsWith("TrackOwner:", StringComparison.Ordinal)) trackerOwner = SelectOwner(command["TrackOwner:".Length..]);
        if (command.StartsWith("TrackDays:", StringComparison.Ordinal) &&
            int.TryParse(command["TrackDays:".Length..], CultureInfo.InvariantCulture, out int days) && days is 0 or 7 or 30 or 90)
            trackerDays = days;
        if (command.StartsWith("TrackScope:", StringComparison.Ordinal))
        {
            var scope = command["TrackScope:".Length..];
            if (scope is "players" or "clans" or "current") trackerScope = scope;
        }
        if (command == "TrackOnly") trackedOnly = !trackedOnly;
        var owner = trackerOwner ?? owners.FirstOrDefault();
        string[] headers = Columns("DataGridHeaderPlayer", "EncounterClan", "LabelServer", "EncounterCount", "EncounterRangeCount", "EncounterLastSeen");
        var settings = Settings.Default;
        TrackedPlayer[] watched = Newtonsoft.Json.JsonConvert.DeserializeObject<TrackedPlayer[]>(settings.TrackedPlayers) ?? [];
        static bool Same(TrackedPlayer item, TrackedPlayer row) => item.Server == row.Server &&
            (item.Id != null && row.Id != null ? item.Id == row.Id : string.Equals(item.Name, row.Name, StringComparison.OrdinalIgnoreCase));
        if (int.TryParse(track, CultureInfo.InvariantCulture, out int index) && (uint)index < selectablePlayers.Length)
        {
            var player = selectablePlayers[index];
            watched = watched.Any(item => Same(item, player)) ? watched.Where(item => !Same(item, player)).ToArray() :
                [..watched, player];
            settings.TrackedPlayers = Newtonsoft.Json.JsonConvert.SerializeObject(watched);
            try { settings.Save(); }
            catch { settings.Reload(); throw; }
        }
        var result = MainWindow.ReadEncounters(owner == null ? [] : history.Where(row => BelongsTo(row, owner)), stop.Token);
        DateTime? cutoff = trackerDays == 0 ? null : DateTime.Today.AddDays(1 - trackerDays);
        Choice[] choices =
            [.. FilterChoices("EncounterCategory", "TrackScope:", trackerScope, ("players", "EncounterPlayers"),
                ("clans", "EncounterClans"), ("current", "EncounterCurrent")),
             .. FilterChoices("EncounterPeriod", "TrackDays:", trackerDays.ToString(CultureInfo.InvariantCulture),
                ("0", "EncounterAllTime"), ("7", "EncounterLast7"), ("30", "EncounterLast30"), ("90", "EncounterLast90")),
             new((trackedOnly ? "✓ " : "") + Text("EncounterTrackedOnly"), "TrackOnly"), .. OwnerChoices("TrackOwner:", owner)];
        bool Watched(TrackedPlayer row) => watched.Any(item => Same(item, row));
        string LastSeen(HistoryEncounters.Summary? row) =>
            row?.LastSeen?.ToString(HistoryResults.TimestampFormat, CultureInfo.InvariantCulture) ?? "—";
        if (trackerScope == "current")
        {
            var current = liveBattle?.Allies.Concat(liveBattle.Enemies).Where(row =>
                row.Relation != "0" && WoWsNumbers.IsPlayer(row.Name)).ToArray() ?? [];
            selectablePlayers = current.Select(row => new TrackedPlayer(row.Server, row.Name, WoWsNumbers.AccountId(row.ID))).ToArray();
            var own = liveBattle?.Allies.FirstOrDefault(row => row.Relation == "0");
            bool sameOwner = owner != null && own != null &&
                string.Equals(owner.Name, own.Name, StringComparison.OrdinalIgnoreCase) &&
                (owner.Server == Server.AUTO || owner.Server == own.Server);
            var activity = sameOwner ? NativeStatistics.ProjectEncounterTracking(result.Players,
                selectablePlayers.Select(row => new NativeStatistics.TrackingIdentity(row.Name, (int)row.Server, row.Id)).ToArray(), cutoff) : null;
            var currentRows = current.Select((row, i) => (Player: row, Index: i, Watched: Watched(selectablePlayers[i])))
              .Where(item => !trackedOnly || item.Watched).Select(item =>
            {
                var row = item.Player;
                int? match = activity?.Matched[item.Index];
                var found = match is int foundIndex ? result.Players[foundIndex] : null;
                var count = match is int selected ? Number(activity!.Counts[selected]) : sameOwner ? "0" : "—";
                return new Row(item.Index.ToString(CultureInfo.InvariantCulture),
                    [item.Watched ? "★ " + row.Name : row.Name, row.ClanTag ?? "", row.Server.ToString(), found == null ? "—" : Number(found.Count),
                    count, LastSeen(found), Text(row.Relation == "2" ? "LabelEnemies" : "LabelAllies"), Ship(row.ShipID), Number(row.AccountAvgDamage)]);
            }).ToArray();
            return new(new([..headers, ..Columns("EncounterSide", "ColShip", "ColDmg")], currentRows, Text("EncounterCurrent")),
                Status: current.Length == 0 ? Text("EncounterNoCurrent") : owner?.Name, Choices: choices);
        }
        bool players = trackerScope == "players";
        var summaries = players ? result.Players : result.Clans;
        var projected = NativeStatistics.ProjectEncounterTracking(summaries, [], cutoff);
        var identities = summaries.Select(row => new TrackedPlayer(row.Server, row.Name, row.Id)).ToArray();
        selectablePlayers = !players ? [] : !trackedOnly ? identities :
            [..identities, ..watched.Where(row => !identities.Any(item => Same(item, row)))];
        int rows = players ? selectablePlayers.Length : identities.Length;
        var entries = Enumerable.Range(0, rows).Select(i =>
        {
            var identity = i < identities.Length ? identities[i] : selectablePlayers[i];
            var summary = i < summaries.Length ? summaries[i] : null;
            int count = summary == null ? 0 : projected?.Counts[i] ?? summary.CountSince(cutoff);
            return (Index: i, Identity: identity, Summary: summary, Count: count, Watched: players && Watched(identity));
        }).Where(item => !players || !trackedOnly || item.Watched)
          .OrderByDescending(item => item.Watched).ThenByDescending(item => item.Count).ThenByDescending(item => item.Summary?.LastSeen)
          .Select(item => new Row(players ? item.Index.ToString(CultureInfo.InvariantCulture) : "",
            [item.Watched ? "★ " + item.Identity.Name : item.Identity.Name, item.Summary?.ClanTag ?? "", item.Identity.Server.ToString(),
             Number(item.Summary?.Count ?? 0), Number(item.Count), LastSeen(item.Summary)])).ToArray();
        if (!players) headers[0] = Text("EncounterClan");
        return new(new(headers, entries, Text(players ? "PlayerTracker" : "EncounterClans")),
            Status: owner?.Name ?? Text("EncounterEmpty"), Choices: choices);
    }

    private View Configure(Request request)
    {
        if (request.Command == "SaveSettings")
        {
            try
            {
                var edits = JsonSerializer.Deserialize<Dictionary<string, string>>(request.Value) ?? [];
                ApplySettings(edits);
            }
            catch (JsonException)
            {
                return Configuration() with { Status = Text("ReplayStatsFailed"), Screen = "settings-error" };
            }
            catch (Exception error) when (error is ArgumentException or System.Configuration.ConfigurationErrorsException ||
                GameStartup.IsConfigurationError(error))
            {
                LogUtils.WriteError("Save Rust desktop configuration", error);
                return Configuration() with { Status = error is ArgumentException ? error.Message : Text("AutoStartSaveFailed"),
                    Screen = "settings-error" };
            }
        }
        string? target = request.Command switch
        {
            "Guide" => ConfigWindow.UserGuideUrl(LanguageExt.GetLanguageByName(Settings.Default.Language)).AbsoluteUri,
            "Issue" => ConfigWindow.IssueReportUrl(Text("ReportIssueTemplate"), ApplicationUpdate.Current).AbsoluteUri,
            "IssueLog" => LogUtils.CurrentLogFile,
            _ => null
        };
        if (target != null)
        {
            if (request.Command == "IssueLog" && !File.Exists(target))
                return new(new([], []), Status: Text("ReportIssueLogMissing"));
            var start = request.Command == "IssueLog"
                ? new ProcessStartInfo("explorer.exe") { ArgumentList = { $"/select,{target}" } }
                : new ProcessStartInfo(target) { UseShellExecute = true };
            using var process = Process.Start(start);
            return new(new([], []), Unchanged: true);
        }
        if (request.Command == "IssueLog") return new(new([], []), Status: Text("ReportIssueLogMissing"));
        return Configuration();
    }

    private IEnumerable<Choice> SettingChoices(string property, string label, IEnumerable<(string Value, string Label)> values)
    {
        foreach (var option in values)
            yield return new($"{Text(label)} · {Text(option.Label)}", $"Set:{property}:{option.Value}");
    }

    private void ApplySettings(Dictionary<string, string> edits) => ApplySettings(edits, Settings.Default,
        GameStartup.IsEnabled, Settings.Default.Save, GameStartup.Configure);

    private void ApplySettings(Dictionary<string, string> edits, Settings settings, bool started,
        Action persist, Action<bool, string> startup)
    {
        if (edits.Count == 0) return;

        var changed = new Dictionary<string, object>(StringComparer.Ordinal);
        foreach (var (key, value) in edits)
        {
            if (!Editable.Any(row => row.Property == key))
                throw new ArgumentException(Text("HistoryNoResult"));
            object current = key == StartWithGame ? started : settings[key];
            var trimmed = value.Trim();
            object converted = current switch
            {
                bool when bool.TryParse(trimmed, out bool state) => state,
                int when int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out int number) => number,
                double when double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) &&
                    double.IsFinite(number) => number,
                string when key is nameof(Settings.GamePath) or nameof(Settings.BackgroundImagePath) => trimmed.Trim('"').Trim(),
                string => trimmed,
                _ => throw new ArgumentException(Text("HistoryNoResult")),
            };
            if (key is nameof(Settings.Language) or nameof(Settings.ShipNameLanguage)) LanguageExt.GetLanguageByName((string)converted);
            if ((key is nameof(Settings.Server) or nameof(Settings.SecondaryServer)) &&
                (!Enum.TryParse<Server>((string)converted, false, out var server) || !Enum.IsDefined(server)))
                throw new ArgumentException(Text("LabelServer"));
            if (key == nameof(Settings.APITypeSelection)) APITypeExt.GetAPITypeByName((string)converted);
            if ((key is nameof(Settings.PlayerColumnFontSize) or nameof(Settings.StatisticsColumnFontSize)) && (double)converted is < 10 or > 22 ||
                key == nameof(Settings.BackgroundImageOpacity) && (double)converted is < 10 or > 100 ||
                key == nameof(Settings.GlassTransparency) && (double)converted is < 15 or > 60 ||
                key == nameof(Settings.WinrateChartType) && (int)converted is < 0 or > 5 ||
                key == nameof(Settings.ColorStyle) && (int)converted is < 0 or > 3)
                throw new ArgumentException(Text(Editable.First(row => row.Property == key).Label));
            if (!Equals(current, converted)) changed.Add(key, converted);
        }
        if (changed.Count == 0) return;

        T Proposed<T>(string key) => (T)changed.GetValueOrDefault(key, key == StartWithGame ? started : settings[key]);
        bool startWithGame = Proposed<bool>(StartWithGame);
        string gamePath = Proposed<string>(nameof(Settings.GamePath));
        bool pathChanged = changed.ContainsKey(nameof(Settings.GamePath));
        if ((pathChanged && gamePath.Length > 0 || startWithGame) && !GameStartup.IsGameFolder(gamePath))
            throw new ArgumentException(Text("AutoStartGameFolderRequired"));
        if (Proposed<bool>(nameof(Settings.UseBackgroundColor)) && !Appearance.TryColor(Proposed<string>(nameof(Settings.BackgroundColor)), out _) ||
            changed.ContainsKey(nameof(Settings.BackgroundColor)) && !Appearance.TryColor(Proposed<string>(nameof(Settings.BackgroundColor)), out _))
            throw new ArgumentException(Text("InvalidBackgroundColor"));
        if (Proposed<bool>(nameof(Settings.UseBackgroundImage)) &&
            Appearance.ReadImage(Proposed<string>(nameof(Settings.BackgroundImagePath))) == null)
            throw new ArgumentException(Text("InvalidBackgroundImage"));

        var previous = changed.Keys.Where(key => key != StartWithGame).ToDictionary(key => key, key => settings[key]);
        bool saved = false;
        try
        {
            foreach (var key in previous.Keys) settings[key] = changed[key];
            if (previous.Count > 0) { persist(); saved = true; }
            if (changed.ContainsKey(StartWithGame) || pathChanged && startWithGame) startup(startWithGame, gamePath);
        }
        catch
        {
            foreach (var (key, value) in previous) settings[key] = value;
            if (saved) persist();
            throw;
        }
        var locale = nameof(Settings.Language);
        if (changed.ContainsKey(locale))
        {
            var translated = LoadLabels(LanguageExt.GetLanguageByName(settings.Language));
            labels.Clear();
            foreach (var (key, value) in translated) labels[key] = value;
        }
        rosterView = null;
        if (!settings.RecordEncounters) rosterHistory.Cancel();
        if (pathChanged) { history.Clear(); liveBattle = null; }
        if (pathChanged || changed.Keys.Any(key => key is nameof(Settings.Server) or nameof(Settings.SecondaryServer)
            or nameof(Settings.SecondaryServerEnabled) or nameof(Settings.APITypeSelection))) queries.ClearCache();
    }

    private View Configuration()
    {
        var settings = Settings.Default;
        var language = Enum.GetValues<Language>().Select(item => (item.ToString(),
            item == Language.AUTO ? "ComboBoxItemLanguageAuto" : CultureInfo.GetCultureInfo(item.ToString().Replace('_', '-')).NativeName));
        return new(new(Columns("BtnConfig", "TabHeaderGeneral"), Editable.Select(row => new Row(row.Property, [Text(row.Label),
            Convert.ToString(row.Property == StartWithGame ? GameStartup.IsEnabled : settings[row.Property], CultureInfo.InvariantCulture) ?? ""])).ToArray()),
            Status: $"v{ApplicationUpdate.Current}", Screen: "settings", Choices:
            [new($"{Text("LabelGamePath")} · {Text("BtnBrowse")}", "BrowseGame"),
             new($"{Text("BackgroundImageLabel")} · {Text("BtnBrowse")}", "BrowseBackground"),
             new(Text("UserGuide"), "Guide"), new(Text("ReportIssue"), "Issue"), new(Text("OpenIssueLog"), "IssueLog"),
             .. SettingChoices(nameof(Settings.Language), "LabelInterfaceLanguage", language),
             .. SettingChoices(nameof(Settings.ShipNameLanguage), "LabelShipNameLanguage", language),
             .. SettingChoices(nameof(Settings.Server), "LabelServer", Enum.GetNames<Server>().Select(item => (item, "ComboBoxItemServer" +
                    (item == "AUTO" ? "Auto" : item)))),
             .. SettingChoices(nameof(Settings.APITypeSelection), "LabelAPIType",
                [("VORTEX", "ComboBoxItemAPITypeVortex"), ("WG_PUBLIC", "ComboBoxItemAPITypeWGPublic"),
                 ("WG_PUBLIC_WITH_YUYUKO_PROXY", "ComboBoxItemAPITypeWGPublicWithYuyukoProxy")]),
             .. SettingChoices(nameof(Settings.ColorStyle), "LabelColorStyle",
                [("0", "ComboBoxItemNoColor"), ("1", "ComboBoxItem4Colors"), ("2", "ComboBoxItem8Colors"), ("3", "ComboBoxItemRainbow")])]);
    }

    public void Dispose() { arenaWatcher.Dispose(); stop.Dispose(); }
}
