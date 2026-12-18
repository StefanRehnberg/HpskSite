using HpskSite.Models;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace HpskSite.Services.StartLists
{
    /// <summary>
    /// Byter en skyttes klass på en precisionsstartlista genom att skriva om den lagrade JSON:en på plats.
    ///
    /// <para><b>Skriver om, bygger aldrig om.</b> En ny generering ändrar skjutlag, platser och starttider; en skyttes klass är det som
    /// måste gå att rätta mitt i en tävling. Därför ändras bara <c>WeaponClass</c> på skyttens rad (och lagets lista över klasser) —
    /// skjutlag och plats står kvar. Samma tillvägagångssätt som <c>RegistrationClubPropagationService</c>.</para>
    ///
    /// <para><b>Läses löst med flit.</b> <c>precisionStartList</c> bär flera JSON-former (precisionens <c>Teams</c>, springskyttets
    /// <c>Starters</c>, stafettens lag). Bara <c>Teams[].Shooters[]</c> rörs här; en lista i någon annan form eller en stafettlista
    /// lämnas orörd.</para>
    ///
    /// <para><b>Klassen jämförs som <see cref="ShootingClasses.NormalizeKey"/></b> — id ("L_Vet_Y") och namn ("L Vet Y") är samma klass —
    /// och skrivs i SAMMA form raden redan hade (<see cref="ClassRenamePairing.SameForm"/>).</para>
    /// </summary>
    public static class StartListShooterClassPatch
    {
        /// <summary>Antalet rader i listan där skytten står i klassen. 0 = skytten är inte på listan i den klassen.</summary>
        public static int Count(string? configurationJson, int memberId, string classIdOrName)
        {
            var root = Parse(configurationJson);
            if (root == null) return 0;
            var key = ShootingClasses.NormalizeKey(classIdOrName);
            return Shooters(root).Count(s => IsShooter(s, memberId, key));
        }

        /// <summary>
        /// Listan med skyttens klass bytt från <paramref name="from"/> till <paramref name="to"/>. Returnerar null när inget ändrades
        /// (listan har inte skytten i den klassen, eller har en form som inte rörs) — anroparen ska då inte spara om listan.
        /// </summary>
        public static string? Rewrite(string? configurationJson, int memberId, string from, string to, out int rowsChanged)
        {
            rowsChanged = 0;
            var root = Parse(configurationJson);
            if (root == null) return null;
            var key = ShootingClasses.NormalizeKey(from);

            foreach (var team in Teams(root))
            {
                var shooters = (team["Shooters"] ?? team["shooters"]) as JArray;
                if (shooters == null) continue;

                var teamChanged = false;
                foreach (var shooter in shooters.OfType<JObject>().Where(s => IsShooter(s, memberId, key)))
                {
                    var prop = shooter.Property("WeaponClass") ?? shooter.Property("weaponClass");
                    var stored = shooter.Value<string>(prop?.Name ?? "WeaponClass");
                    var written = ClassRenamePairing.SameForm(stored, to);
                    if (prop != null) prop.Value = written; else shooter["WeaponClass"] = written;
                    rowsChanged++;
                    teamChanged = true;
                }

                // Lagets klasslista följer med — samma regel som startlistredigeraren (distinkta klasser, i radordning).
                if (teamChanged)
                {
                    var classes = (team.Property("WeaponClasses") ?? team.Property("weaponClasses"));
                    if (classes != null)
                    {
                        var distinct = shooters.OfType<JObject>()
                            .Select(s => s.Value<string>("WeaponClass") ?? s.Value<string>("weaponClass") ?? "")
                            .Distinct()
                            .ToList();
                        classes.Value = new JArray(distinct);
                    }
                }
            }

            return rowsChanged == 0 ? null : root.ToString(Formatting.None);
        }

        private static JObject? Parse(string? json)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            JObject root;
            try { root = JObject.Parse(json); }
            catch (JsonException) { return null; }

            // Stafett: lagets klubb och skyttar är lagets, inte en individs anmälan. Lämnas helt orörd.
            var teamFormat = root.Value<string>("TeamFormat") ?? root.Value<string>("teamFormat");
            if (string.Equals(teamFormat, "SpringskytteStafett", StringComparison.OrdinalIgnoreCase)) return null;
            // Springskyttens form har Starters[] och ingen Teams[].
            return Teams(root).Any() ? root : null;
        }

        private static IEnumerable<JObject> Teams(JObject root) =>
            ((root["Teams"] ?? root["teams"]) as JArray)?.OfType<JObject>() ?? Enumerable.Empty<JObject>();

        private static IEnumerable<JObject> Shooters(JObject root) =>
            Teams(root).SelectMany(t => ((t["Shooters"] ?? t["shooters"]) as JArray)?.OfType<JObject>() ?? Enumerable.Empty<JObject>());

        private static bool IsShooter(JObject shooter, int memberId, string normalizedClassKey)
        {
            var id = shooter.Value<int?>("MemberId") ?? shooter.Value<int?>("memberId");
            if (id != memberId) return false;
            var cls = shooter.Value<string>("WeaponClass") ?? shooter.Value<string>("weaponClass");
            return ShootingClasses.NormalizeKey(cls) == normalizedClassKey;
        }
    }
}
