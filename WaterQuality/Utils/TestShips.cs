using System.Collections.Frozen;

namespace WaterQuality.Utils
{
    internal static class TestShips
    {
        // 15.11 ship groups demoWithoutStats and demoWithoutStatsPrem, cross-checked
        // against https://shiptool.st/ (15.11). Replace the whole set on a game update:
        // ships can leave testing without changing ID. Never infer from names or missing PR.
        private static readonly FrozenSet<string> Ids = new string[]
        {
            "3352246256", // PASB899
            "3331274736", // PASB919
            "3330226160", // PASB920
            "3256825840", // PASB990
            "3249485808", // PASB997
            "3248437232", // PASB998
            "3521034224", // PASC738
            "3352180720", // PASD899
            "3340154864", // PASS910
            "3445569488", // PBSB810
            "3330193360", // PBSC920
            "3341760336", // PFSB909
            "3435018064", // PFSD820
            "4178556720", // PGSA111
            "3760174896", // PGSA510
            "3256858416", // PGSA990
            "3426694960", // PGSB828
            "3332323120", // PGSB918
            "3257874224", // PGSB989
            "3256760112", // PGSD990
            "4284430096", // PHSB010
            "4278138640", // PHSB016
            "4277090064", // PHSB017
            "4276041488", // PHSB018
            "4274992912", // PHSB019
            "3529422608", // PHSC730
            "3258890000", // PHSC988
            "3256792848", // PHSC990
            "3248404240", // PHSC998
            "3256825584", // PISB990
            "3342776048", // PISC908
            "3256792816", // PISC990
            "3550394064", // PJSC710
            "3256858064", // PRSA990
            "3530503632", // PRSB729
            "3437180368", // PRSB818
            "3720263120", // PRSC548
            "3267278288", // PRSC980
            "3256792528", // PRSC990
            "3550361040", // PRSD710
            "3550426544", // PSSB710
            "3540923824", // PSSD719
            "3249452400", // PUSC997
            "3542037840", // PVSB718
            "3539940688", // PVSB720
            "3256825168", // PVSB990
            "3530437936", // PWSD729
            "3256759600", // PWSD990
            "3550426320", // PZSB710
        }.ToFrozenSet();

        internal static bool Mask(string? shipId, bool developerMode) =>
            !developerMode && shipId != null && Ids.Contains(shipId);
    }
}
