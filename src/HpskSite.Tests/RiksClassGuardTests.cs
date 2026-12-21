using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using HpskSite.Models;
using Xunit;

namespace HpskSite.Tests
{
    /// <summary>
    /// Hemortens-klasserna (IsRiksClass) får aldrig nå en väljare, regel eller gruppering för en ordinarie tävling (Stefan 2026-12-16, S-safe 2026-12-20).
    /// P1 listorna, P2 källskanning av AllIncludingRiks, P3 skannern kan själv fälla, P4 klientens väljarlista, P5 alla publika uppräknare.
    /// </summary>
    public class RiksClassGuardTests
    {
        private static string SrcRoot([CallerFilePath] string p = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(p)!, "..", "HpskSite"));

        // Platser utanför registerfilen som med skäl får läsa den kompletta listan. Tom: allt går genom Resolve/GetById/ToCanonicalName.
        // NationalClasses.cs är registrets andra halva: det är där klasserna definieras och RiksOnly byggs.
        private static readonly string[] RegistryFiles = { "Models/ShootingClass.cs", "Models/NationalClasses.cs" };

        [Fact]
        public void P1_All_has_no_riks_class_and_AllIncludingRiks_is_All_plus_exactly_the_flagged()
        {
            Assert.DoesNotContain(ShootingClasses.All, c => c.IsRiksClass);
            Assert.Equal(ShootingClasses.All.Count + ShootingClasses.RiksOnly.Count, ShootingClasses.AllIncludingRiks.Count);
            Assert.Equal(
                ShootingClasses.AllIncludingRiks.Where(c => c.IsRiksClass).Select(c => c.Id).OrderBy(x => x),
                ShootingClasses.RiksOnly.Select(c => c.Id).OrderBy(x => x));
            Assert.All(ShootingClasses.RiksOnly, c => Assert.True(c.IsRiksClass));
        }

        private static bool Offends(string line) =>
            Regex.IsMatch(line, @"\b(AllIncludingRiks|RiksOnly)\b") && !line.Contains("riks-ok:");

        [Fact]
        public void P2_Nothing_outside_the_registry_enumerates_the_complete_list_without_a_stated_reason()
        {
            var offenders = new List<string>();
            foreach (var file in Directory.EnumerateFiles(SrcRoot(), "*.*", SearchOption.AllDirectories)
                         .Where(f => f.EndsWith(".cs") || f.EndsWith(".cshtml") || f.EndsWith(".js"))
                         .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar) && !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar)))
            {
                var rel = Path.GetRelativePath(SrcRoot(), file).Replace('\\', '/');
                if (RegistryFiles.Contains(rel)) continue;
                var lines = File.ReadAllLines(file);
                for (var i = 0; i < lines.Length; i++)
                    if (Offends(lines[i])) offenders.Add($"{rel}:{i + 1}: {lines[i].Trim()}");
            }
            Assert.True(offenders.Count == 0,
                "AllIncludingRiks/RiksOnly läses bara i registret. Slå upp en klass med ShootingClasses.Resolve/GetById/ToCanonicalName, eller märk raden 'riks-ok: <skäl>':\n"
                + string.Join("\n", offenders));
        }

        [Fact]
        public void P3_The_scanner_catches_the_shapes_it_claims_to()
        {
            Assert.True(Offends("var x = ShootingClasses.AllIncludingRiks.Where(c => true);"));
            Assert.True(Offends("foreach (var c in ShootingClasses.RiksOnly) { }"));
            Assert.False(Offends("var x = ShootingClasses.AllIncludingRiks; // riks-ok: bara registret"));
            Assert.False(Offends("var x = ShootingClasses.All;"));
        }

        [Fact]
        public void P4_The_client_picker_list_is_built_from_the_ordinary_registry_only()
        {
            var text = File.ReadAllText(Path.Combine(SrcRoot(), "Views", "Partials", "_ShootingClassesBootstrap.cshtml"));
            Assert.DoesNotContain("AllIncludingRiks", text);
            Assert.DoesNotContain("RiksOnly", text);
            Assert.Contains("ShootingClasses.All", text);
        }

        [Fact]
        public void P5_Every_public_enumerator_on_ShootingClasses_is_ordinary_unless_it_is_one_of_the_two_complete_lists()
        {
            var complete = new HashSet<string> { nameof(ShootingClasses.RiksOnly), nameof(ShootingClasses.AllIncludingRiks) };
            var checkedNames = new List<string>();

            foreach (var f in typeof(ShootingClasses).GetFields(BindingFlags.Public | BindingFlags.Static))
            {
                if (!typeof(IEnumerable<ShootingClass>).IsAssignableFrom(f.FieldType) || complete.Contains(f.Name)) continue;
                checkedNames.Add(f.Name);
                Assert.DoesNotContain(((IEnumerable<ShootingClass>)f.GetValue(null)!), c => c.IsRiksClass);
            }
            foreach (var m in typeof(ShootingClasses).GetMethods(BindingFlags.Public | BindingFlags.Static))
            {
                if (!typeof(IEnumerable<ShootingClass>).IsAssignableFrom(m.ReturnType)) continue;
                checkedNames.Add(m.Name);
                foreach (var weapon in Enum.GetValues<WeaponClass>())
                {
                    object?[]? args = m.GetParameters().Length switch
                    {
                        0 => Array.Empty<object?>(),
                        1 when m.GetParameters()[0].ParameterType == typeof(WeaponClass) => new object?[] { weapon },
                        2 when m.GetParameters()[1].ParameterType == typeof(ClassCategory[]) => new object?[] { weapon, Enum.GetValues<ClassCategory>() },
                        _ => null
                    };
                    Assert.True(args != null, $"ShootingClasses.{m.Name} har en signatur som P5 inte kan anropa: lägg den i provet.");
                    Assert.DoesNotContain(((IEnumerable<ShootingClass>)m.Invoke(null, args)!), c => c.IsRiksClass);
                }
            }
            // Provet får inte gå tomt: det ska ha sett de kända uppräknarna.
            Assert.Contains(nameof(ShootingClasses.All), checkedNames);
            Assert.Contains(nameof(ShootingClasses.ForWeapon), checkedNames);
            Assert.Contains(nameof(ShootingClasses.For), checkedNames);
            Assert.Contains(nameof(ShootingClasses.GetActive), checkedNames);
        }

        [Fact]
        public void Order_places_the_three_Klass_1_classes_after_the_ordinary_level_1_in_badge_order()
        {
            var order = ShootingClassOrder.ResultList;
            int K(string id) => ShootingClassOrder.Key(id, order);
            Assert.True(K("A1") < K("A_1u"));
            Assert.True(K("A_1u") < K("A_1b"));
            Assert.True(K("A_1b") < K("A_1s"));
            Assert.True(K("A_1s") < K("A2"));
            Assert.True(K("C_Dam_1u") < K("C_Dam_1s"));
            Assert.True(K("C3") < K("A_VetY") || K("C_Vet_Y") < K("A_VetY"));
            Assert.NotEqual(ShootingClassOrder.Unknown, K("C_Junior_2"));
        }
    }
}
