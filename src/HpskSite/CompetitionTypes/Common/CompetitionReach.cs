namespace HpskSite.CompetitionTypes.Common
{
    /// <summary>
    /// Var en tävling VISAS (kalendrar, "Det här händer"), avgjort av TÄVLINGSNIVÅN och inget annat (Stefan 2026-12-21).
    /// Arrangörsklubb och krets säger vem som arrangerar (skjutledare, Swish, kassa), inte hur långt tävlingen når:
    /// <list type="bullet">
    /// <item>Föreningstävling och kretstävling: värdens krets.</item>
    /// <item>Landsdelstävling: alla kretsar i värdens landsdel.</item>
    /// <item>Nationell tävling och rikstävling: hela landet, även när en enda klubb är arrangör.</item>
    /// </list>
    /// ⚠️ Ingen bekräftad nivå (tom) räknas som nivån <see cref="CompetitionLevel.Suggest"/> föreslår — så ett SM utan sparad nivå
    /// når också hela landet. ENDA stället som avgör; varje yta som filtrerar tävlingar på krets frågar här.
    /// </summary>
    public static class CompetitionReach
    {
        /// <summary>Värdet i <c>Reach</c>-listor: hela landet.</summary>
        public const string Nationwide = "*";

        /// <summary>Tävlingens nivå: den bekräftade, annars förslaget.</summary>
        public static string LevelOf(string? level, string? scope, bool isClubOnly, bool hasClub, bool hasRegion)
        {
            var confirmed = CompetitionLevel.Normalize(level);
            return confirmed != "" ? confirmed : CompetitionLevel.Suggest(scope, isClubOnly, hasClub, hasRegion);
        }

        /// <summary>Nationell tävling eller rikstävling: visas i hela landet.</summary>
        public static bool IsNationwide(string effectiveLevel)
            => effectiveLevel is CompetitionLevel.Nationell or CompetitionLevel.Riks;

        /// <summary>
        /// Kretskoderna tävlingen visas i, kommaseparerade: <see cref="Nationwide"/> = hela landet; annars värdkretsen
        /// (för en landsdelstävling alla kretsar i värdens landsdel). Tom = tävlingen har ingen krets att visas i.
        /// <paramref name="regions"/> = alla kretsar med sin landsdel.
        /// </summary>
        public static string ReachOf(string effectiveLevel, string? hostRegion, IEnumerable<(string Code, string? Area)> regions)
        {
            if (IsNationwide(effectiveLevel)) return Nationwide;
            var host = (hostRegion ?? "").Trim();
            if (host == "") return "";
            if (effectiveLevel == CompetitionLevel.Landsdel)
            {
                var list = regions.ToList();
                var area = list.FirstOrDefault(r => string.Equals(r.Code, host, StringComparison.OrdinalIgnoreCase)).Area;
                if (!string.IsNullOrWhiteSpace(area))
                {
                    var codes = list.Where(r => string.Equals(r.Area, area, StringComparison.OrdinalIgnoreCase)).Select(r => r.Code)
                        .Append(host).Distinct(StringComparer.OrdinalIgnoreCase);
                    return string.Join(",", codes);
                }
            }
            return host;
        }

        /// <summary>Når en tävling med den här <paramref name="reach"/> (se <see cref="ReachOf"/>) kretsen <paramref name="viewerRegion"/>?</summary>
        public static bool Reaches(string? reach, string? viewerRegion)
        {
            if (string.IsNullOrEmpty(reach)) return false;
            if (reach == Nationwide) return true;
            var v = (viewerRegion ?? "").Trim();
            if (v == "") return false;
            return reach.Split(',').Any(c => string.Equals(c, v, StringComparison.OrdinalIgnoreCase));
        }
    }
}
