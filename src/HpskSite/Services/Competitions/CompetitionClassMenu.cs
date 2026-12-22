using HpskSite.Models;
using HpskSite.Models.Competitions;

namespace HpskSite.Services.Competitions
{
    /// <summary>
    /// Vilka klasser en tävling erbjuder, för både ordinarie tävlingar och klubbens Hemortens-tävling (rikstävlingen på hemortens banor).
    /// Hemortens klasser (<see cref="NationalClasses"/>, ids "RT_…") ligger MEDVETET utanför <see cref="ShootingClasses.All"/> (Stefan 2026-12-16) och
    /// ska aldrig nå en vanlig tävlings väljare. Menyn är EN plats som sidorna och servern frågar:
    /// <list type="bullet">
    /// <item>Ordinarie tävling: klasserna ur <c>ShootingClassIds</c> via registret, precis som förut. Ett RT-id på en ordinarie tävling är alltid fel.</item>
    /// <item>Hemortens-värdtävling: klasserna i de vapengrupper klubben valt för just det här tillfället (lagras som RT-id i <c>ShootingClassIds</c>).
    /// Klubben kan dela upp Hemortens i flera tävlingar, till exempel en per skjutbana eller vapengrupp. Saknas listan (en äldre rad) erbjuds alla sju.</item>
    /// </list>
    /// En start är en klass i en vapengrupp, och en skytt kan bara ha EN klass per vapengrupp (inbjudan 2026: "totalt 7 starter, en i varje vapengrupp").
    /// </summary>
    public static class CompetitionClassMenu
    {
        private static readonly IReadOnlyDictionary<string, ShootingClass> NationalAsShooting =
            NationalClasses.Precision.ToDictionary(c => c.Id, c => new ShootingClass(c.Id, c.Label, Describe(c), c.Weapon, ClassCategory.Open, null),
                StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Kort förklaring bredvid klassnamnet i dialogen (ren fakta ur inbjudan/SHB; sajten bedömer ingen skytt). Åldersgränserna är årets regler.
        /// </summary>
        private static string Describe(NationalClass c)
        {
            // Bara det namnet inte redan säger: "Klass 1 Bronsmärke" behöver ingen förklaring, "Klass 2" är guldmärkesskytt, osv.
            var kind = c.Kind switch
            {
                NationalClassKind.Class2 => "guldmärkesskytt",
                NationalClassKind.Class3 => "riksmästarklassen",
                NationalClassKind.VeteranYounger => "fyller 60 år eller mer under året",
                NationalClassKind.VeteranOlder => "fyller 70 år eller mer under året",
                _ => ""
            };
            var who = c.Category switch { NationalCategory.Dam => "damer", NationalCategory.Junior => "fyller högst 20 år under året", _ => "" };
            var text = string.Join(", ", new[] { who, kind }.Where(x => x.Length > 0));
            return text.Length == 0 ? "" : char.ToUpper(text[0]) + text[1..];
        }

        // Militär snabbmatch: registrets klasser, i visningsform med Category Open så att alla C-klasser hamnar i EN radiogrupp (en start per vapengrupp).
        private static readonly IReadOnlyDictionary<string, ShootingClass> MilsnabbAsShooting =
            NationalStartClasses.Milsnabb.ToDictionary(c => c.Id, c => new ShootingClass(c.Id, c.Name, c.Description, c.Weapon, ClassCategory.Open, c.Level),
                StringComparer.OrdinalIgnoreCase);

        /// <summary>Klass-id:na en värdtävling i grenen erbjuder. Precision: vapengrupperna klubben valt; Magnum och Militär snabbmatch: alla.</summary>
        public static IReadOnlyList<string> HostClassIds(NationalDiscipline discipline, string? shootingClassIds) =>
            discipline == NationalDisciplines.Magnum ? MagnumIds
            : discipline == NationalDisciplines.Milsnabb ? NationalStartClasses.Milsnabb.Select(c => c.Id).ToList()
            : OfferedNational(shootingClassIds).Select(c => c.Id).ToList();

        /// <summary>Grenens klasser gruppvis för listor och väljare: (gruppens namn, klasserna). Magnum är EN grupp.</summary>
        public static IReadOnlyList<(string Group, IReadOnlyList<(string Id, string Name)> Classes)> Groups(NationalDiscipline discipline)
        {
            (string, IReadOnlyList<(string, string)>) Of(string group, IEnumerable<(string, string)> classes) => (group, classes.ToList());

            if (discipline == NationalDisciplines.Magnum)
                return new[] { Of("Magnum", MagnumIds.Select(id => (id, id))) };
            if (discipline == NationalDisciplines.Milsnabb)
                return NationalStartClasses.MilsnabbGroups.Select(w => Of(ShootingClasses.WeaponGroupLabel(w),
                    NationalStartClasses.Milsnabb.Where(c => c.Weapon == w).Select(c => (c.Id, c.Name)))).ToList();
            return NationalClasses.PrecisionWeaponGroups.Select(w => Of(ShootingClasses.WeaponGroupLabel(w),
                NationalClasses.ForWeapon(w).Select(c => (c.Id, c.Name)))).ToList();
        }

        /// <summary>
        /// Klassen som sidans anmälningsdialog visar. En ordinarie klass är registrets egen; en Hemortens-klass är en visningsform (Name = etikett,
        /// Category alltid Open så att alla C-klasser hamnar i EN radiogrupp = en klass per vapengrupp, Level null).
        /// ⚠️ Bara för att visa. Aldrig för att avgöra regler: vapengrupp och kind hämtas ur <see cref="NationalClasses"/>.
        /// </summary>
        /// <param name="host">
        /// Grenen en Hemortens-värdtävling hör till, annars null. "C2" är för Precision Hemortens "C Klass 2", för Militär snabbmatch registrets C2 i
        /// visningsform; utan värd slås id:t upp i registret som förut.
        /// </param>
        public static ShootingClass? Find(string? id, NationalDiscipline? host = null)
        {
            if (string.IsNullOrWhiteSpace(id)) return null;
            if (host == NationalDisciplines.Precision && NationalAsShooting.TryGetValue(id.Trim(), out var n)) return n;
            if (host == NationalDisciplines.Milsnabb && MilsnabbAsShooting.TryGetValue(id.Trim(), out var s)) return s;
            return ShootingClasses.GetById(id) ?? (NationalAsShooting.TryGetValue(id.Trim(), out var m) ? m : null);
        }

        /// <summary>M1–M9 i registrets ordning: klasserna en Hemortens Magnumprecision-värd erbjuder (alla nio, en start var).</summary>
        public static IReadOnlyList<string> MagnumIds =>
            ShootingClasses.All.Where(c => c.Weapon == WeaponClass.M).Select(c => c.Id).ToList();

        /// <summary>De sju vapengrupperna i förbundets ordning.</summary>
        public static IReadOnlyList<WeaponClass> NationalGroups => NationalClasses.PrecisionWeaponGroups;

        /// <summary>Alla RT-id i de givna vapengrupperna, i registrets ordning.</summary>
        public static IReadOnlyList<string> NationalIdsFor(IEnumerable<WeaponClass> groups)
        {
            var set = groups.ToHashSet();
            return NationalClasses.Precision.Where(c => set.Contains(c.Weapon)).Select(c => c.Id).ToList();
        }

        /// <summary>Lagringsformen för <c>ShootingClassIds</c> när klubben valt vapengrupper. Null om inga grupper är valda.</summary>
        public static string? StoreForGroups(IEnumerable<WeaponClass> groups)
        {
            var ids = NationalIdsFor(groups);
            return ids.Count == 0 ? null : ShootingClassIdsValue.Normalize(ids.ToArray());
        }

        /// <summary>Hemortens-klasserna en värdtävling erbjuder. Tom/okänd lista = alla (äldre rader).</summary>
        public static IReadOnlyList<NationalClass> OfferedNational(string? shootingClassIds)
        {
            var wanted = ShootingClassIdsValue.ReadIds(shootingClassIds)
                .Select(NationalClasses.FindByIdOrLabel).Where(c => c != null).Select(c => c!.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            return wanted.Count == 0 ? NationalClasses.Precision : NationalClasses.Precision.Where(c => wanted.Contains(c.Id)).ToList();
        }

        /// <summary>Vapengrupperna värdtävlingen erbjuder, i förbundets ordning.</summary>
        public static IReadOnlyList<WeaponClass> OfferedGroups(string? shootingClassIds)
        {
            var weapons = OfferedNational(shootingClassIds).Select(c => c.Weapon).ToHashSet();
            return NationalClasses.PrecisionWeaponGroups.Where(weapons.Contains).ToList();
        }

        /// <summary>
        /// Servern: null när klasserna är tillåtna på tävlingen, annars ett svenskt meddelande. Ordinarie tävling: inga Hemortens-klasser. Värdtävling:
        /// bara Hemortens-klasser, bara i de vapengrupper tillfället erbjuder, och högst EN klass per vapengrupp.
        /// </summary>
        public static string? Refusal(CompetitionInfo competition, IEnumerable<string?> classes)
        {
            var list = classes.Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => c!.Trim()).ToList();
            var national = list.Select(c => (Raw: c, Cls: NationalClasses.FindByIdOrLabel(c))).ToList();

            if (competition.NationalSeasonId <= 0)
                return national.Any(x => x.Cls is { IsRiksOnly: true })
                    ? "Klassen hör till Hemortens Banor och kan inte väljas på den här tävlingen."
                    : null;

            // Magnumprecision: klasserna är registrets egna M1–M9 (vapengrupper, inga märkesklasser), och en skytt kan stå i alla nio, en start var.
            if (NationalDisciplines.IsMagnumHost(competition.NationalSeasonId, competition.CompetitionType))
            {
                var notM = list.FirstOrDefault(c => ShootingClasses.GetById(c) is not { Weapon: WeaponClass.M });
                if (notM != null)
                    return $"Klassen \"{ShootingClasses.DisplayName(notM)}\" finns inte i Hemortens Magnumprecision. Välj bland M1–M9.";
                var twice = list.GroupBy(c => ShootingClasses.GetById(c)!.Id, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1);
                return twice == null ? null : $"Skytten står redan i klass {ShootingClasses.DisplayName(twice.First())}. Samma klass kan bara förekomma en gång.";
            }

            // Militär snabbmatch: registrets egna klasser i A, A Opt, B, C och R, en klass per vapengrupp.
            if (NationalDisciplines.OfHost(competition.NationalSeasonId, competition.CompetitionType) == NationalDisciplines.Milsnabb)
            {
                var starts = list.Select(c => (Raw: c, Start: NationalStartClasses.Resolve(NationalDisciplines.Milsnabb.Key, c))).ToList();
                var missing = starts.FirstOrDefault(x => x.Start == null);
                if (missing.Raw != null)
                    return $"Klassen \"{ShootingClasses.DisplayName(missing.Raw)}\" finns inte i Hemortens Militär snabbmatch.";
                var again = starts.GroupBy(x => x.Start!.Id, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1);
                if (again != null)
                    return $"Skytten står redan i klass {ShootingClasses.DisplayName(again.Key)}. Samma klass kan bara förekomma en gång.";
                var both = starts.GroupBy(x => x.Start!.StartSlot).FirstOrDefault(g => g.Count() > 1);
                if (both == null) return null;
                var groupLabel = ShootingClasses.WeaponGroupLabel(Enum.Parse<WeaponClass>(both.Key));
                return $"En start är en klass i en vapengrupp. Välj bara en klass i {groupLabel} "
                     + $"({string.Join(" och ", both.Select(x => ShootingClasses.DisplayName(x.Start!.Id)))} är båda {groupLabel}).";
            }

            var unknown = national.FirstOrDefault(x => x.Cls == null);
            if (unknown.Raw != null)
                return $"Klassen \"{ShootingClasses.DisplayName(unknown.Raw)}\" finns inte i Hemortens Banor.";

            var offered = OfferedNational(competition.ShootingClassIds).Select(c => c.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var notOffered = national.FirstOrDefault(x => !offered.Contains(x.Cls!.Id));
            if (notOffered.Cls != null)
                return $"Den här tävlingen har inte vapengruppen {ShootingClasses.WeaponGroupLabel(notOffered.Cls.Weapon)}. Välj en annan klubbtävling eller kontakta klubben.";

            var dup = national.Select(x => x.Cls!).GroupBy(c => c.Id, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1);
            if (dup != null)
                return $"Skytten står redan i klass {dup.First().Label}. Samma klass kan bara förekomma en gång.";

            var twoInGroup = national.Select(x => x.Cls!).GroupBy(c => c.Weapon).FirstOrDefault(g => g.Count() > 1);
            if (twoInGroup != null)
                return $"En start är en klass i en vapengrupp. Välj bara en klass i {ShootingClasses.WeaponGroupLabel(twoInGroup.Key)} "
                     + $"({string.Join(" och ", twoInGroup.Select(c => c.Label))} är båda {ShootingClasses.WeaponGroupLabel(twoInGroup.Key)}).";

            return null;
        }
    }
}
