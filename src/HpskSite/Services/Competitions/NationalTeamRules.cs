using System.Globalization;

namespace HpskSite.Services.Competitions
{
    /// <summary>En lagtävling i Hemortens: nyckeln lagras (<c>NationalTeam.TeamKind</c>) och byts aldrig.</summary>
    /// <param name="Slot">Startplatsen en lagskytt måste ha. Utelämnad = vapengruppen (Precision, där startplatsen ÄR vapengruppen); Magnum: klassen (M1..M9).</param>
    public sealed record NationalTeamKind(string Key, string Label, string WeaponGroup, int CoreMembers, int MaxSpares, bool Named, string? Slot = null)
    {
        /// <summary>Startplatsen (<c>NationalStart.StartSlot</c>) skytten måste ha för att stå i laget, och som en skytt bara kan ha ETT lag per.</summary>
        public string StartSlot => Slot ?? WeaponGroup;

        /// <summary>Alla som får plats i laget (ordinarie + reserver). 0 för damlaget, som inte namnges.</summary>
        public int MaxTotal => CoreMembers + MaxSpares;
    }

    /// <summary>
    /// Hemortens lag (steg 5, tavla 11). Reglerna i förbundets inbjudan 2026 (antas gälla 2027 tills inbjudan finns, se
    /// notes/hemortens-lag-och-skjutkort-underlag-2026-12-18.md): en förening får anmäla högst ett lag i var och en av lagtävlingarna;
    /// Lag A, B och C föranmäls och namnges (tre skyttar i samma vapengrupp + två reserver); Lag C – Dam anmäls men namnges inte;
    /// Lägre klasser tas ut automatiskt. Vi rapporterar, vi bedömer ingenting (förbundet gör det). Rena funktioner, ingen databas.
    /// </summary>
    public static class NationalTeamRules
    {
        public const string KeyA = "A", KeyB = "B", KeyC = "C", KeyDam = "CDam", KeyR = "R", KeyJunior = "CJun", KeyVeteran = "CVet";

        /// <summary>De fyra lagtävlingar en förening kan anmäla, i den ordning de visas. Lägre klasser anmäls inte och finns därför inte här.</summary>
        public static readonly IReadOnlyList<NationalTeamKind> Kinds = new[]
        {
            new NationalTeamKind(KeyA,   "Lag A",        "A", 3, 2, true),
            new NationalTeamKind(KeyB,   "Lag B",        "B", 3, 2, true),
            new NationalTeamKind(KeyC,   "Lag C",        "C", 3, 2, true),
            new NationalTeamKind(KeyDam, "Lag C – Dam",  "C", 0, 0, false),
        };

        /// <summary>
        /// Magnumprecision: en lagtävling per M-klass, "M1" … "M9" (förbundets text: högst ett lag i var och en, 3 skyttar + 2 reserver, föranmälda och namngivna).
        /// Namnen är samma som startplatsen, så ett lags skyttar måste ha en start i just den M-klassen. Inga automatiska lag.
        /// </summary>
        public static readonly IReadOnlyList<NationalTeamKind> MagnumKinds =
            HpskSite.Models.ShootingClasses.All.Where(c => c.Weapon == HpskSite.Models.WeaponClass.M)
                .Select(c => new NationalTeamKind(c.Id, "Lag " + c.Id, "M", 3, 2, true, c.Id)).ToList();

        /// <summary>
        /// Militär snabbmatch (inbjudan 2026): tremannalag A, B, C och R (3 + 2 reserver), tvåmannalag Junior C, Veteran C och Dam C (2 + 1). Alla föranmäls och
        /// namnges, även damlaget. C-lagen har startplatsen C: en skytt kan bara ingå i ETT av dem, och får komma från en annan C-klass (förbundet prövar det).
        /// </summary>
        public static readonly IReadOnlyList<NationalTeamKind> MilsnabbKinds = new[]
        {
            new NationalTeamKind(KeyA,       "Lag A",         "A", 3, 2, true),
            new NationalTeamKind(KeyB,       "Lag B",         "B", 3, 2, true),
            new NationalTeamKind(KeyC,       "Lag C",         "C", 3, 2, true),
            new NationalTeamKind(KeyR,       "Lag R",         "R", 3, 2, true),
            new NationalTeamKind(KeyJunior,  "Lag Junior C",  "C", 2, 1, true),
            new NationalTeamKind(KeyVeteran, "Lag Veteran C", "C", 2, 1, true),
            new NationalTeamKind(KeyDam,     "Lag Dam C",     "C", 2, 1, true),
        };

        /// <summary>Lagtävlingarna för en gren (<c>NationalCompetition.Discipline</c>).</summary>
        public static IReadOnlyList<NationalTeamKind> KindsFor(string? disciplineKey) =>
            NationalDisciplines.Is(disciplineKey, NationalDisciplines.Magnum) ? MagnumKinds
            : NationalDisciplines.Is(disciplineKey, NationalDisciplines.Milsnabb) ? MilsnabbKinds
            : Kinds;

        /// <summary>Grenens lagtävling med nyckeln. ⚠️ Samma nyckel ("C", "CDam") betyder olika lag i olika grenar, så grenen måste vara med.</summary>
        public static NationalTeamKind? Kind(string? disciplineKey, string? key) =>
            KindsFor(disciplineKey).FirstOrDefault(k => k.Key.Equals(key?.Trim(), StringComparison.OrdinalIgnoreCase));

        /// <summary>Lagets namn härleds ur föreningen och lagtävlingen ("Haaplinge PK Lag A"); det finns inget lagnamnsfält. Damlaget heter "Haaplinge PK Lag C – Dam".</summary>
        public static string TeamName(string clubName, NationalTeamKind kind) => $"{(clubName ?? "").Trim()} {kind.Label}".Trim();

        public const int MaxNameLength = 60;

        /// <summary>Lagets namn som det visas: det egna namnet när ett är angivet, annars det härledda ("Haaplinge PK Lag A").</summary>
        public static string DisplayName(string clubName, NationalTeamKind kind, string? customName) =>
            NormalizeName(customName) ?? TeamName(clubName, kind);

        /// <summary>Trimmar och slår ihop blanksteg. Tomt blir null (= använd det härledda namnet).</summary>
        public static string? NormalizeName(string? name)
        {
            var t = string.Join(' ', (name ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            return t.Length == 0 ? null : t;
        }

        /// <summary>
        /// Prövar ett namn: högst <see cref="MaxNameLength"/> tecken, och inget annat lag i föreningen (i samma rikstävling) heter detsamma.
        /// Jämförelsen ser inte på stora och små bokstäver och gäller det namn lagen visas med, så ett eget namn kan inte heta som ett annat lags härledda namn.
        /// <paramref name="others"/> = föreningens övriga lag (utom det som ändras) med sitt visade namn. Svarar ett meddelande, eller null.
        /// </summary>
        public static string? NameError(string? customName, string shownName, IEnumerable<string> others)
        {
            var custom = NormalizeName(customName);
            if (custom != null && custom.Length > MaxNameLength) return $"Lagnamnet får vara högst {MaxNameLength} tecken.";
            if (others.Any(o => string.Equals(NormalizeName(o), shownName, StringComparison.CurrentCultureIgnoreCase)))
                return $"Föreningen har redan ett lag som heter \"{shownName}\". Välj ett annat namn.";
            return null;
        }

        /// <summary>
        /// Texten när lag inte längre får anmälas, annars null. Lagen anmäls till förbundet före förbundets sista anmälningsdag
        /// (<c>RegistrationClosesAt</c>, 2026: 15 april); dagen gäller hela dagen. Utan satt dag, eller medan året inte är öppet för anmälan, är den öppen
        /// bara när läget är Open. <paramref name="isSiteAdmin"/> stoppas inte (support).
        /// </summary>
        public static string? ClosedText(NationalCompetitionInfo n, DateTime now, bool isSiteAdmin = false)
        {
            if (isSiteAdmin) return null;
            if (n.Status != "Open")
                return n.Status == "Draft" ? "Anmälan har inte öppnat." : $"Anmälan av lag stängde{(n.RegistrationClosesAt is DateTime d0 ? " " + Day(d0) : "")}.";
            if (!NationalSeasonRules.HasPeriod(n)) return "Anmälan har inte öppnat. Datum meddelas.";
            if (n.RegistrationClosesAt is DateTime close && now.Date > close.Date) return $"Anmälan av lag stängde {Day(close)}.";
            return null;
        }

        private static string Day(DateTime d) => d.ToString("d MMM yyyy", new CultureInfo("sv-SE")).Replace(".", "");

        /// <summary>Texten om lagavgiften efter att ett lag skapats ("Lagavgiften är 70 kr …"), eller null när ingen avgift är angiven. Avgiften betalas inte via pistol.nu.</summary>
        public static string? FeeSentence(int? feePerTeam) =>
            feePerTeam is int fee && fee > 0 ? $"Lagavgiften är {fee} kr. Klubben betalar den till förbundet tillsammans med skyttarnas anmälningar (se Att betala till förbundet)." : null;

        /// <summary>Vad en skytt kan ha i vapengruppen: en vald skyttes start i lagets vapengrupp, kortets läge och eventuellt ett lag hen redan ingår i.</summary>
        public sealed record Candidate(int MemberId, bool EnteredForClub, bool HasStartInGroup, string? BlockedBy);

        /// <summary>
        /// Prövar ett lags uppställning. <paramref name="candidates"/> = uppgifter om varje vald skytt. Svarar ett felmeddelande som kan visas, eller null.
        /// Regler: ett namngivet lag har minst en ordinarie, högst <see cref="NationalTeamKind.CoreMembers"/> ordinarie och högst
        /// <see cref="NationalTeamKind.MaxSpares"/> reserver; samma skytt två gånger vägras; en skytt måste tävla för föreningen och ha en start i lagets vapengrupp;
        /// en skytt kan bara ingå i ett lag per vapengrupp. Ett lag med färre än tre ordinarie sparas ändå (visas som ofullständigt).
        /// Damlaget namnges inte: inga skyttar får skickas med.
        /// </summary>
        public static string? Validate(NationalTeamKind kind, IReadOnlyList<int> memberIds, IReadOnlyCollection<int> spareIds, IReadOnlyDictionary<int, Candidate> candidates)
        {
            if (!kind.Named)
                return memberIds.Count > 0 ? $"{kind.Label} namnges inte: skyttarna tas ut automatiskt ur resultaten." : null;

            if (memberIds.Count == 0) return "Välj minst en skytt till laget.";
            if (memberIds.Distinct().Count() != memberIds.Count) return "Samma skytt är vald två gånger.";
            if (spareIds.Any(s => !memberIds.Contains(s))) return "En reserv måste också vara vald till laget.";

            var spares = spareIds.Distinct().Count();
            var core = memberIds.Count - spares;
            if (core < 1) return "Laget behöver minst en ordinarie skytt.";
            if (core > kind.CoreMembers) return $"{kind.Label} har högst {kind.CoreMembers} ordinarie skyttar ({core} valda).";
            if (spares > kind.MaxSpares) return $"{kind.Label} har högst {kind.MaxSpares} reserver ({spares} valda).";

            foreach (var id in memberIds)
            {
                if (!candidates.TryGetValue(id, out var c) || !c.EnteredForClub) return "En vald skytt tävlar inte för den här föreningen i Hemortens.";
                if (!c.HasStartInGroup)
                    return kind.StartSlot == kind.WeaponGroup ? $"En vald skytt har ingen start i vapengrupp {kind.WeaponGroup}." : $"En vald skytt har ingen start i {kind.StartSlot}.";
                if (c.BlockedBy != null) return c.BlockedBy;
            }
            return null;
        }

        /// <summary>Hur många ordinarie skyttar som saknas (0 när laget är fullt). Damlaget saknar aldrig någon: det namnges inte.</summary>
        public static int Missing(NationalTeamKind kind, int ordinaryCount) => kind.Named ? Math.Max(0, kind.CoreMembers - ordinaryCount) : 0;

        /// <summary>
        /// Antal lagstarter klubben betalar förbundet för: varje anmält lag (A, B, C och damlaget). Lägre klasser tas ut automatiskt och kostar inget.
        /// Ett lag räknas även om det är ofullständigt: det är anmält.
        /// </summary>
        public static int FeeUnits(string? disciplineKey, IEnumerable<string> teamKinds) => teamKinds.Count(k => Kind(disciplineKey, k) != null);
    }
}
