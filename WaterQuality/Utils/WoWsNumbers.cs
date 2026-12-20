using System;
using System.Globalization;
using WaterQuality.Models;

namespace WaterQuality.Utils
{
    internal static class WoWsNumbers
    {
        public static bool IsSupported(Server server) => server is Server.ASIA or Server.EU or Server.NA;

        public static bool IsPlayer(string name) => !string.IsNullOrWhiteSpace(name) && !name.StartsWith(':');

        // Vortex CN uses IDs beyond 32 bits. Keep JSON integer identity exact.
        internal const ulong MaxAccountId = 9_007_199_254_740_991;

        public static string? AccountId(string? value) =>
            ulong.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out ulong id) && id is > 0 and <= MaxAccountId
                ? id.ToString(CultureInfo.InvariantCulture)
                : null;

        internal static string? UInt32Id(string? value) =>
            uint.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out uint id) && id != 0
                ? id.ToString(CultureInfo.InvariantCulture)
                : null;

        public static Server ReadServer(string? value) =>
            Enum.TryParse(value, true, out Server parsed) && Enum.IsDefined(parsed) ? parsed : Server.AUTO;

        public static (Server Server, string? Id) ReadRecordedProfile(string? value)
        {
            if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
                uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort || uri.UserInfo.Length != 0)
                return (Server.AUTO, null);

            var server = uri.Host switch
            {
                "asia.wows-numbers.com" => Server.ASIA,
                "na.wows-numbers.com" => Server.NA,
                "wows-numbers.com" => Server.EU,
                _ => Server.AUTO
            };
            var parts = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (server == Server.AUTO || parts.Length != 2 || parts[0] != "player")
                return (Server.AUTO, null);

            string player = Uri.UnescapeDataString(parts[1]);
            int comma = player.IndexOf(',');
            var id = AccountId(comma >= 0 ? player[..comma] : player);
            return id != null ? (server, id) : (Server.AUTO, null);
        }

        public static Uri? Profile(Server server, string name, string? accountId)
        {
            if (!IsSupported(server) || !IsPlayer(name) || AccountId(accountId) is not string id)
                return null;
            return new Uri($"{ServerExt.GetWoWSNumbersUrlStringByServer(server)}/player/{id}%2C{Uri.EscapeDataString(name)}/");
        }
    }
}
