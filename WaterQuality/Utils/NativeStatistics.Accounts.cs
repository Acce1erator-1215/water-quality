using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Serialization;
using System.Threading;
using Newtonsoft.Json.Linq;

namespace WaterQuality.Utils;

internal static partial class NativeStatistics
{
    private static bool accountTotalsUnavailable;
    private static bool rosterCountersUnavailable;
    private static bool accountSearchUnavailable;
    private static bool wideAccountSearchUnavailable;

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(SearchPath)]
    private static extern int water_account_totals_v1(byte[] input, nuint length, [Out] byte[] output, nuint capacity);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(SearchPath)]
    private static extern int water_roster_counters_v1(byte[] input, nuint length, [Out] byte[] output, nuint capacity);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(SearchPath)]
    private static extern int water_account_search_v1(byte[] input, nuint length, [Out] byte[] output, nuint capacity);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(SearchPath)]
    private static extern int water_account_search_v2(byte[] input, nuint length, [Out] byte[] output, nuint capacity);

    private sealed record SearchHit([property: JsonRequired] ulong Id,
        [property: JsonRequired] double? Battles, [property: JsonRequired] double? Wins);
    private sealed record SearchReply([property: JsonRequired] SearchHit? Hit);

    internal static bool TryAccountSearch(JArray rows, string name, out JObject? match)
    {
        match = null;
        if (rows.Count > 256 || name.Any(c => c > 127)) return false;
        // Extract only the search fields, without holding unrelated response data in the request.
        var selected = new JArray();
        bool wide = false;
        foreach (var row in rows.OfType<JObject>())
        {
            if (row["name"] is { Type: not (JTokenType.String or JTokenType.Null) } ||
                row["spa_id"] is { Type: not (JTokenType.String or JTokenType.Integer or JTokenType.Null) }) return false;
            wide |= ulong.TryParse(row["spa_id"]?.ToString(), System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out ulong possibleId) && possibleId > uint.MaxValue;
            var stats = (row["statistics"] as JObject)?["pvp"] as JObject;
            selected.Add(new JObject
            {
                ["name"] = row["name"],
                ["spa_id"] = row["spa_id"],
                ["hidden"] = row["hidden"],
                ["statistics"] = stats == null ? null : new JObject
                {
                    ["pvp"] = new JObject { ["battles_count"] = stats["battles_count"], ["wins"] = stats["wins"] }
                }
            });
        }
        var input = new JObject { ["Name"] = name, ["Rows"] = selected };
        if (wide ? Volatile.Read(ref wideAccountSearchUnavailable) : Volatile.Read(ref accountSearchUnavailable)) return false;
        var reply = wide
            ? Invoke<SearchReply>(water_account_search_v2, Encode(input), 1024, ref wideAccountSearchUnavailable)
            : Invoke<SearchReply>(water_account_search_v1, Encode(input), 1024, ref accountSearchUnavailable);
        if (reply == null) return false;
        if (reply.Hit is not { } hit) return true;
        if (hit.Id is 0 or > WoWsNumbers.MaxAccountId || hit.Battles.HasValue != hit.Wins.HasValue ||
            (hit.Battles is double battles && (!double.IsFinite(battles) || battles <= 0 || hit.Wins < 0 || hit.Wins > battles)))
            return false;
        match = new JObject { ["id"] = hit.Id.ToString(System.Globalization.CultureInfo.InvariantCulture) };
        if (hit.Battles.HasValue)
        {
            match["battles"] = hit.Battles.Value;
            match["wins"] = hit.Wins!.Value;
        }
        return true;
    }

    internal sealed record AccountSummary([property: JsonRequired] bool Hidden,
        [property: JsonRequired] ReplayStatsClient.AccountMode[] Modes, [property: JsonRequired] long? Karma);

    internal sealed record RosterMode(double Battles, double Wins, double Damage, double Xp, double WinRate,
        double MeanDamage, double MeanXp);
    internal sealed record RosterCounters(double Karma, [property: JsonRequired] RosterMode Overall,
        [property: JsonRequired] RosterMode Ship, [property: JsonRequired] RosterMode Solo,
        [property: JsonRequired] RosterMode Duo, [property: JsonRequired] RosterMode Trio);

    internal static AccountSummary? AccountTotals(JObject account)
    {
        if (Volatile.Read(ref accountTotalsUnavailable)) return null;
        // Only numeric counters cross the boundary. Identity, clan and emblem stay in .NET.
        var request = new JObject
        {
            ["hidden_profile"] = account["hidden_profile"],
            ["statistics"] = SelectModes(account["statistics"] as JObject)
        };
        var reply = Invoke<AccountSummary>(water_account_totals_v1, Encode(request), 4096, ref accountTotalsUnavailable);
        return reply is { Modes.Length: <= 4 } && reply.Modes.All(mode => mode != null &&
            mode.Mode is "pvp" or "pvp_solo" or "pvp_div2" or "pvp_div3") &&
            (reply.Hidden ? reply.Modes.Length == 0 : reply.Modes.Any(mode => mode.Mode == "pvp")) ? reply : null;
    }

    internal static RosterCounters? AccountRoster(JObject? stats, JObject? ship)
    {
        if (Volatile.Read(ref rosterCountersUnavailable)) return null;
        var request = new JObject { ["Statistics"] = SelectModes(stats), ["Ship"] = SelectCounters(ship) };
        var reply = Invoke<RosterCounters>(water_roster_counters_v1, Encode(request), 4096, ref rosterCountersUnavailable);
        return reply is { Overall: not null, Ship: not null, Solo: not null, Duo: not null, Trio: not null } ? reply : null;
    }

    private static JObject? SelectModes(JObject? stats) => stats == null ? null : new JObject
    {
        ["basic"] = stats["basic"] is JObject basic ? new JObject { ["karma"] = basic["karma"] } : null,
        ["pvp"] = SelectCounters(stats["pvp"] as JObject),
        ["pvp_solo"] = SelectCounters(stats["pvp_solo"] as JObject),
        ["pvp_div2"] = SelectCounters(stats["pvp_div2"] as JObject),
        ["pvp_div3"] = SelectCounters(stats["pvp_div3"] as JObject)
    };

    private static readonly string[] CounterFields =
        ["battles_count", "wins", "damage_dealt", "frags", "original_exp", "planes_killed"];

    private static JObject? SelectCounters(JObject? row)
    {
        if (row == null) return null;
        var projected = new JObject();
        foreach (string name in CounterFields)
            if (row.TryGetValue(name, out var value)) projected[name] = value;
        // The upstream empty object denotes zero battles. A non-empty row with
        // no recognized counters must still be treated as missing data.
        if (projected.Count == 0 && row.Count != 0) projected["battles_count"] = JValue.CreateNull();
        return projected;
    }

    private static byte[] Encode(JObject request) => Encoding.UTF8.GetBytes(request.ToString(Newtonsoft.Json.Formatting.None));
}
