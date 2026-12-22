using HpskSite.Models;
using HpskSite.Models.Competitions;
using HpskSite.Services.Competitions;
using Xunit;

namespace HpskSite.Tests
{
    /// <summary>
    /// Klassmenyn (Hemortens, Stefan 2026-12-19): en start är en klass i en vapengrupp, en klass per vapengrupp, klubben väljer vilka vapengrupper varje
    /// tillfälle erbjuder, och rikstävlingens klasser når aldrig en ordinarie tävling. Lagringsformen för en riksklass är id:t, visningen etiketten.
    /// </summary>
    public class CompetitionClassMenuTests
    {
        private static CompetitionInfo Host(string? classIds = null) => new() { NationalSeasonId = 1, NationalOccasionNo = 1, ShootingClassIds = classIds };
        private static CompetitionInfo Ordinary() => new() { ShootingClassIds = "[\"A1\",\"C1\"]" };

        [Fact]
        public void Lagringsformen_ar_registrets_namn_och_ids_och_namn_hittar_samma_klass()
        {
            foreach (var c in NationalClasses.Precision)
            {
                var reg = ShootingClasses.GetById(c.Id)!;
                Assert.Equal(reg.Name, ShootingClasses.ToCanonicalName(c.Id));
                Assert.Equal(reg.Name, ShootingClasses.ToCanonicalName(reg.Name));
                Assert.Equal(reg.Name, ShootingClasses.DisplayName(c.Id));
                Assert.Equal(reg.Name.ToLowerInvariant(), ShootingClasses.NormalizeKey(c.Id));
                Assert.Same(c, NationalClasses.GetById(reg.Name));
                Assert.Same(c, NationalClasses.FindByIdOrLabel(c.Id));
                Assert.Same(c, NationalClasses.FindByIdOrLabel(c.Label));
                // Etiketten ("C Klass 2") hittar klassen men blir aldrig lagrad: svaret är registrets namn.
                Assert.Equal(reg.Name, ShootingClasses.ToCanonicalName(c.Label));
            }
        }

        [Fact]
        public void Etiketten_ar_unik_men_namnet_ar_det_inte()
        {
            Assert.Equal(NationalClasses.Precision.Count, NationalClasses.Precision.Select(c => c.Label).Distinct(StringComparer.OrdinalIgnoreCase).Count());
            Assert.True(NationalClasses.Precision.Select(c => c.Name).Distinct().Count() < NationalClasses.Precision.Count);   // "Klass 2" finns i sju grupper
            Assert.Null(NationalClasses.FindByIdOrLabel("Klass 2"));   // ett kort namn slås aldrig upp
        }

        [Fact]
        public void Ordinarie_klasser_ar_oforandrade()
        {
            foreach (var c in ShootingClasses.All)
            {
                Assert.Equal(c.Name, ShootingClasses.ToCanonicalName(c.Id));
                Assert.Equal(c.Name, ShootingClasses.DisplayName(c.Id));
            }
            Assert.DoesNotContain(ShootingClasses.All, c => c.Id.StartsWith("RT_", StringComparison.Ordinal));
            Assert.Null(ShootingClasses.GetById("RT_C_2"));   // aliaset finns bara i NationalClasses, aldrig som registerrad
        }

        [Fact]
        public void Sidans_visningsklass_hittar_bade_ordinarie_och_riksklass()
        {
            Assert.Equal("A1", CompetitionClassMenu.Find("A1")!.Name);
            // Utan värdtävling är "C2_Dam" den ordinarie klassen; på en Hemortens-värd är det Hemortens "C Dam Klass 2".
            Assert.Equal("C2 Dam", CompetitionClassMenu.Find("C2_Dam")!.Name);
            var rt = CompetitionClassMenu.Find("C2_Dam", host: NationalDisciplines.Precision)!;
            Assert.Equal("C Dam Klass 2", rt.Name);
            Assert.Equal(WeaponClass.C, rt.Weapon);
            Assert.Equal(ClassCategory.Open, rt.Category);   // alla C-klasser i EN radiogrupp = en klass per vapengrupp
            Assert.Null(rt.Level);
            Assert.Null(CompetitionClassMenu.Find("RT_X"));
        }

        [Fact]
        public void Utan_lista_erbjuder_vardtavlingen_alla_61_i_sju_grupper()
        {
            Assert.Equal(61, CompetitionClassMenu.OfferedNational(null).Count);
            Assert.Equal(7, CompetitionClassMenu.OfferedGroups(null).Count);
            Assert.Equal(NationalClasses.PrecisionWeaponGroups, CompetitionClassMenu.OfferedGroups(null));   // förbundets ordning
        }

        [Fact]
        public void Klubben_valjer_vapengrupper_per_tillfalle()
        {
            var stored = CompetitionClassMenu.StoreForGroups(new[] { WeaponClass.A, WeaponClass.C })!;
            var groups = CompetitionClassMenu.OfferedGroups(stored);
            Assert.Equal(new[] { WeaponClass.A, WeaponClass.C }, groups);
            Assert.Equal(NationalClasses.ForWeapon(WeaponClass.A).Count() + NationalClasses.ForWeapon(WeaponClass.C).Count(), CompetitionClassMenu.OfferedNational(stored).Count);
            Assert.Null(CompetitionClassMenu.StoreForGroups(Array.Empty<WeaponClass>()));
        }

        [Fact]
        public void En_klass_per_vapengrupp_och_C_med_Vet_Y_nekas()
        {
            Assert.Null(CompetitionClassMenu.Refusal(Host(), new[] { "C2", "A2", "A_m_3" }));   // tre starter i tre grupper
            var two = CompetitionClassMenu.Refusal(Host(), new[] { "C2", "C_Vet_Y" });          // Stefans första tolkning: avvisas
            Assert.NotNull(two);
            Assert.Contains("en klass i C", two!, StringComparison.OrdinalIgnoreCase);
            Assert.NotNull(CompetitionClassMenu.Refusal(Host(), new[] { "C2", "C2_Dam" }));    // öppen + dam i C = två klasser
            Assert.NotNull(CompetitionClassMenu.Refusal(Host(), new[] { "A2", "A2" }));        // samma klass två gånger
        }

        [Fact]
        public void Bara_erbjudna_vapengrupper_och_bara_riksklasser_pa_vardtavlingen()
        {
            var onlyA = Host(CompetitionClassMenu.StoreForGroups(new[] { WeaponClass.A }));
            Assert.Null(CompetitionClassMenu.Refusal(onlyA, new[] { "A2" }));
            Assert.NotNull(CompetitionClassMenu.Refusal(onlyA, new[] { "C2" }));   // tillfället har inte vapengrupp C
            Assert.NotNull(CompetitionClassMenu.Refusal(Host(), new[] { "A1" }));       // en ordinarie klass på en värd
            Assert.NotNull(CompetitionClassMenu.Refusal(Host(), new[] { "RT_nonsens" }));
        }

        [Fact]
        public void Riksklass_pa_ordinarie_tavling_nekas_men_ordinarie_klasser_ar_orort()
        {
            Assert.NotNull(CompetitionClassMenu.Refusal(Ordinary(), new[] { "C_Dam_1b" }));
            Assert.NotNull(CompetitionClassMenu.Refusal(Ordinary(), new[] { "C Dam Klass 1 Bronsmärke" }));   // även etiketten
            Assert.NotNull(CompetitionClassMenu.Refusal(Ordinary(), new[] { "A_VetY" }));                      // Veteran i A finns bara i Hemortens
            // Hemortens Klass 2/3, C Dam 2–3 och C Vet Y/Ä ÄR ordinarie klasser och får väljas på en ordinarie tävling.
            Assert.Null(CompetitionClassMenu.Refusal(Ordinary(), new[] { "C2", "A3", "C2_Dam", "C_Vet_A" }));
            Assert.Null(CompetitionClassMenu.Refusal(Ordinary(), new[] { "A1", "C1", "C_Vet_Y" }));   // dubbel-C och annat hanteras av ClassRegistrationRule, inte här
            Assert.Null(CompetitionClassMenu.Refusal(Ordinary(), new[] { "C-H 50" }));         // springskyttets sammansatta klasser rörs inte
        }

        [Fact]
        public void Vardtavlingens_namn_ar_kort_med_forkortad_klubb_och_tillfalle()
        {
            var n = new NationalCompetitionInfo { Discipline = "Precision", SeasonYear = 2027, Name = "Ett långt fritt namn som admin skrivit" };
            Assert.Equal("Hemortens Precision 2027", NationalHostService.BaseName(n));   // gren + år, aldrig årets fria namn
            Assert.Equal("Hemortens Precision 2027 – Halmstad Snöstorp PSF",
                NationalHostService.OccasionName(NationalHostService.BaseName(n), "Halmstad Snöstorp Pistolskytteförening", 1));
            Assert.Equal("Hemortens Precision 2027 – Halmstad Snöstorp PSF (2)",
                NationalHostService.OccasionName(NationalHostService.BaseName(n), "Halmstad Snöstorp Pistolskytteförening", 2));
            n.Discipline = "MilSnabb";
            Assert.Equal("Hemortens Militär snabbmatch 2027", NationalHostService.BaseName(n));
        }

        [Fact]
        public void Veteranklasser_utanfor_C_finns_bara_i_rikstavlingen()
        {
            Assert.NotNull(NationalClasses.GetById("A_VetY"));
            Assert.True(ShootingClasses.GetById("A_VetY")!.IsRiksClass);
            Assert.DoesNotContain(ShootingClasses.All, c => c.Id == "A_VetY");
            Assert.DoesNotContain(ShootingClasses.All, c => c.IsVeteran && c.Weapon is not (WeaponClass.C or WeaponClass.L));
        }
    }
}
