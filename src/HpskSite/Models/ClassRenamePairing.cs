namespace HpskSite.Models
{
    /// <summary>En klass som byts mot en annan på samma anmälan ("L Vet Y" → "L Vet Ä").</summary>
    public sealed record ClassRename(string From, string To);

    /// <summary>Vad ett nytt klassval gör med en anmälans klasser.</summary>
    public sealed class ClassRenamePlan
    {
        /// <summary>Klasser som byttes 1:1 — deras resultat och startplatser ska följa med.</summary>
        public List<ClassRename> Renames { get; init; } = new();

        /// <summary>Klasser som tas bort utan att ersättas av en klass i samma vapengrupp. Deras resultat flyttas INTE.</summary>
        public List<string> Removed { get; init; } = new();

        /// <summary>Klasser som läggs till utan att ersätta någon.</summary>
        public List<string> Added { get; init; } = new();
    }

    /// <summary>
    /// Avgör vilka klassändringar på en anmälan som är ett BYTE (skytten flyttas från en klass till en annan) och vilka som bara lägger
    /// till eller tar bort en klass.
    ///
    /// <para>Redigera anmälan skickar en hel klasslista, inte "från → till", så bytet måste härledas. Regeln är medvetet snäv, eftersom
    /// ett felaktigt par flyttar en skyttes poäng till fel klass: (1) exakt EN klass försvann och exakt EN tillkom → ett byte, även över
    /// vapengrupper; annars (2) i varje vapengrupp där exakt en klass försvann och exakt en tillkom → ett byte inom gruppen. Allt annat
    /// (två klasser byts på en gång inom samma grupp, eller något läggs till) lämnas som borttaget/tillagt och flyttar ingenting.</para>
    ///
    /// <para>Jämförelsen sker på <see cref="ShootingClasses.NormalizeKey"/>, aldrig på råtexten: en klass har ett id ("L_Vet_Y") och ett
    /// visningsnamn ("L Vet Y") som är olika för varje klass med ändelse, så en rak jämförelse ser rätt ut i all testning och delar
    /// exakt de klasserna (<c>klassbyte-nav</c>).</para>
    /// </summary>
    public static class ClassRenamePairing
    {
        public static ClassRenamePlan Pair(IEnumerable<string?> before, IEnumerable<string?> after)
        {
            var b = Distinct(before);
            var a = Distinct(after);
            var afterKeys = a.Select(x => ShootingClasses.NormalizeKey(x)).ToHashSet();
            var beforeKeys = b.Select(x => ShootingClasses.NormalizeKey(x)).ToHashSet();

            var removed = b.Where(x => !afterKeys.Contains(ShootingClasses.NormalizeKey(x))).ToList();
            var added = a.Where(x => !beforeKeys.Contains(ShootingClasses.NormalizeKey(x))).ToList();

            var plan = new ClassRenamePlan();
            if (removed.Count == 1 && added.Count == 1)
            {
                plan.Renames.Add(new ClassRename(removed[0], added[0]));
                return plan;
            }

            var pairedRemoved = new HashSet<string>();
            var pairedAdded = new HashSet<string>();
            foreach (var group in removed.GroupBy(x => ShootingClasses.GetWeaponClassCode(x)))
            {
                if (string.IsNullOrEmpty(group.Key)) continue; // okänd klass: gissa aldrig
                var gr = group.ToList();
                var ga = added.Where(x => ShootingClasses.GetWeaponClassCode(x) == group.Key).ToList();
                if (gr.Count == 1 && ga.Count == 1)
                {
                    plan.Renames.Add(new ClassRename(gr[0], ga[0]));
                    pairedRemoved.Add(gr[0]);
                    pairedAdded.Add(ga[0]);
                }
            }

            plan.Removed.AddRange(removed.Where(x => !pairedRemoved.Contains(x)));
            plan.Added.AddRange(added.Where(x => !pairedAdded.Contains(x)));
            return plan;
        }

        /// <summary>
        /// <paramref name="newClass"/> i SAMMA form (id eller visningsnamn) som <paramref name="storedOldClass"/> var lagrad i. En lagrad rad
        /// ska inte byta form av att klassen byts — resultat- och startlistrader finns i båda formerna i prod, och
        /// <see cref="ShootingClasses.NormalizeKey"/> grupperar dem ändå. Okänd klass lämnas orörd.
        /// </summary>
        public static string SameForm(string? storedOldClass, string newClass)
        {
            var target = ShootingClasses.GetById(newClass) ?? ShootingClasses.GetByName(newClass);
            if (target == null) return newClass.Trim();
            var old = (storedOldClass ?? "").Trim();
            var oldClass = ShootingClasses.GetById(old) ?? ShootingClasses.GetByName(old);
            var storedAsId = oldClass != null
                && old.Equals(oldClass.Id, StringComparison.OrdinalIgnoreCase)
                && !old.Equals(oldClass.Name, StringComparison.OrdinalIgnoreCase);
            return storedAsId ? target.Id : target.Name;
        }

        private static List<string> Distinct(IEnumerable<string?> classes) =>
            classes
                .Where(c => !string.IsNullOrWhiteSpace(c))
                .Select(c => c!.Trim())
                .GroupBy(c => ShootingClasses.NormalizeKey(c))
                .Select(g => g.First())
                .ToList();
    }
}
