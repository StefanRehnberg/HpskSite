using System;
using System.IO;
using System.Linq;
using HpskSite.Models;
using HpskSite.Services.StartLists;
using Newtonsoft.Json.Linq;
using Xunit;

namespace HpskSite.Tests
{
    /// <summary>
    /// Klassbyte på en anmälan (Redigera anmälan) ska flytta skyttens resultat och startplatser (Hallandsserien, december 2026: poängen låg
    /// kvar under L vet Y efter att skytten flyttats till L vet Ä). Den rena logiken — vad som är ett BYTE, och hur startlistans JSON skrivs
    /// om — prövas här; flytten av resultatraderna sker mot databasen och verifieras i appen.
    /// </summary>
    public class RegistrationClassChangeTests
    {
        // ── vad som är ett byte ───────────────────────────────────────────────────
        [Fact]
        public void En_klass_bort_och_en_till_ar_ett_byte()
        {
            var plan = ClassRenamePairing.Pair(new[] { "L_Vet_Y" }, new[] { "L_Vet_A" });
            var rename = Assert.Single(plan.Renames);
            Assert.Equal("L_Vet_Y", rename.From);
            Assert.Equal("L_Vet_A", rename.To);
            Assert.Empty(plan.Removed);
            Assert.Empty(plan.Added);
        }

        [Fact]
        public void Byte_mellan_vapengrupper_ar_ocksa_ett_byte_nar_det_ar_enda_andringen()
        {
            var plan = ClassRenamePairing.Pair(new[] { "C1" }, new[] { "A1" });
            Assert.Equal(new ClassRename("C1", "A1"), Assert.Single(plan.Renames));
        }

        [Fact]
        public void Id_och_visningsnamn_ar_samma_klass_och_ger_inget_byte()
        {
            // "L_Vet_Y" (id) och "L Vet Y" (namn) är SAMMA klass. En rak strängjämförelse ser rätt ut för C1/C2 och delar varje klass
            // med ändelse (klassbyte-nav) — då hade en oförändrad anmälan sett ut som ett byte och flyttat poäng i onödan.
            var plan = ClassRenamePairing.Pair(new[] { "L_Vet_Y" }, new[] { "L Vet Y" });
            Assert.Empty(plan.Renames);
            Assert.Empty(plan.Removed);
            Assert.Empty(plan.Added);
        }

        [Fact]
        public void Att_lagga_till_en_klass_ar_inget_byte()
        {
            var plan = ClassRenamePairing.Pair(new[] { "C1" }, new[] { "C1", "A1" });
            Assert.Empty(plan.Renames);
            Assert.Equal(new[] { "A1" }, plan.Added);
        }

        [Fact]
        public void Att_ta_bort_en_klass_ar_inget_byte_och_namnges_som_borttagen()
        {
            var plan = ClassRenamePairing.Pair(new[] { "C1", "A1" }, new[] { "C1" });
            Assert.Empty(plan.Renames);
            Assert.Equal(new[] { "A1" }, plan.Removed);
        }

        [Fact]
        public void Tva_byten_i_samma_vapengrupp_ar_tvetydiga_och_flyttar_ingenting()
        {
            // C1+C_Vet_Y → C2+C_Vet_A: vilket byte hör ihop med vilket? Ett felaktigt par flyttar poäng till fel klass — gissa inte.
            var plan = ClassRenamePairing.Pair(new[] { "C1", "C_Vet_Y" }, new[] { "C2", "C_Vet_A" });
            Assert.Empty(plan.Renames);
            Assert.Equal(2, plan.Removed.Count);
            Assert.Equal(2, plan.Added.Count);
        }

        [Fact]
        public void Ett_byte_i_varje_vapengrupp_paras_per_grupp()
        {
            var plan = ClassRenamePairing.Pair(new[] { "L_Vet_Y", "C1" }, new[] { "L_Vet_A", "C2" });
            Assert.Equal(2, plan.Renames.Count);
            Assert.Contains(new ClassRename("L_Vet_Y", "L_Vet_A"), plan.Renames);
            Assert.Contains(new ClassRename("C1", "C2"), plan.Renames);
        }

        [Fact]
        public void Tomma_och_dubbla_klasser_tas_inte_med()
        {
            var plan = ClassRenamePairing.Pair(new[] { "C1", " ", null, "C1" }, new[] { "C1" });
            Assert.Empty(plan.Renames);
            Assert.Empty(plan.Removed);
            Assert.Empty(plan.Added);
        }

        // ── samma form som raden redan hade ───────────────────────────────────────
        [Theory]
        [InlineData("L_Vet_Y", "L_Vet_A", "L_Vet_A")]   // lagrad som id → skrivs som id
        [InlineData("L Vet Y", "L_Vet_A", "L Vet Ä")]   // lagrad som namn → skrivs som namn
        [InlineData("L_Vet_Y", "L Vet Ä", "L_Vet_A")]   // nya klassen given som namn, raden var id
        [InlineData("C1", "C2", "C2")]                  // id = namn: samma sak
        [InlineData("C2+Dam", "C1", "C1")]              // okänd gammal klass → visningsnamn (kanonisk form)
        [InlineData("C1", "Okänd", "Okänd")]            // okänd ny klass lämnas orörd
        public void Ny_klass_skrivs_i_samma_form_som_den_gamla_raden(string stored, string newClass, string expected) =>
            Assert.Equal(expected, ClassRenamePairing.SameForm(stored, newClass));

        // ── startlistans JSON ─────────────────────────────────────────────────────
        private const string TwoTeams = @"{
          ""Settings"":{""Format"":""Skjutlag"",""MaxShootersPerTeam"":30},
          ""Teams"":[
            {""TeamNumber"":1,""WeaponClasses"":[""L_Vet_Y"",""C1""],""ShooterCount"":3,""Shooters"":[
               {""Position"":1,""Name"":""Anna"",""Club"":""K1"",""WeaponClass"":""L_Vet_Y"",""MemberId"":10},
               {""Position"":2,""Name"":""Bo"",""Club"":""K1"",""WeaponClass"":""L_Vet_Y"",""MemberId"":11},
               {""Position"":4,""Name"":""Cia"",""Club"":""K2"",""WeaponClass"":""C1"",""MemberId"":12}]},
            {""TeamNumber"":2,""WeaponClasses"":[""L_Vet_Y""],""ShooterCount"":1,""Shooters"":[
               {""Position"":1,""Name"":""Anna"",""Club"":""K1"",""WeaponClass"":""C1"",""MemberId"":10}]}
          ]}";

        [Fact]
        public void Bara_den_valda_skyttens_rad_i_den_gamla_klassen_byter_klass()
        {
            var json = StartListShooterClassPatch.Rewrite(TwoTeams, 10, "L_Vet_Y", "L_Vet_A", out var rows);
            Assert.NotNull(json);
            Assert.Equal(1, rows);

            var teams = JObject.Parse(json!)["Teams"]!;
            // Lag 1: Anna (10) bytte, Bo (11) i samma klass och Cia (12) rörs inte.
            Assert.Equal("L_Vet_A", (string)teams[0]!["Shooters"]!.Single(s => (int)s["MemberId"]! == 10)["WeaponClass"]!);
            Assert.Equal("L_Vet_Y", (string)teams[0]!["Shooters"]!.Single(s => (int)s["MemberId"]! == 11)["WeaponClass"]!);
            Assert.Equal("C1", (string)teams[0]!["Shooters"]!.Single(s => (int)s["MemberId"]! == 12)["WeaponClass"]!);
            // Lag 2: samma skytt i en ANNAN klass (C1) står kvar.
            Assert.Equal("C1", (string)teams[1]!["Shooters"]!.Single(s => (int)s["MemberId"]! == 10)["WeaponClass"]!);
        }

        [Fact]
        public void Skjutlag_och_plats_star_kvar_och_lagets_klasslista_foljer_med()
        {
            var json = StartListShooterClassPatch.Rewrite(TwoTeams, 10, "L_Vet_Y", "L_Vet_A", out _)!;
            var team1 = JObject.Parse(json)["Teams"]![0]!;
            var anna = team1["Shooters"]!.Single(s => (int)s["MemberId"]! == 10);
            Assert.Equal(1, (int)anna["Position"]!);                 // platsen orörd — numrera aldrig om
            Assert.Equal(1, (int)team1["TeamNumber"]!);
            // Lag 1 har kvar Bo i L_Vet_Y, så båda klasserna finns: L_Vet_A (Anna), L_Vet_Y (Bo), C1 (Cia).
            var classes = team1["WeaponClasses"]!.Select(c => (string)c!).OrderBy(c => c).ToList();
            Assert.Equal(new[] { "C1", "L_Vet_A", "L_Vet_Y" }, classes);
        }

        [Fact]
        public void En_rad_lagrad_med_visningsnamn_skrivs_med_visningsnamn()
        {
            var json = TwoTeams.Replace("\"WeaponClass\":\"L_Vet_Y\",\"MemberId\":10", "\"WeaponClass\":\"L Vet Y\",\"MemberId\":10");
            var rewritten = StartListShooterClassPatch.Rewrite(json, 10, "L_Vet_Y", "L_Vet_A", out var rows);
            Assert.Equal(1, rows);   // id och namn är SAMMA klass (NormalizeKey) — raden hittas ändå
            var anna = JObject.Parse(rewritten!)["Teams"]![0]!["Shooters"]!.Single(s => (int)s["MemberId"]! == 10);
            Assert.Equal("L Vet Ä", (string)anna["WeaponClass"]!);
        }

        [Fact]
        public void Ingen_andring_ger_null_sa_att_listan_inte_sparas_om()
        {
            Assert.Null(StartListShooterClassPatch.Rewrite(TwoTeams, 999, "L_Vet_Y", "L_Vet_A", out var rows));
            Assert.Equal(0, rows);
            Assert.Null(StartListShooterClassPatch.Rewrite(TwoTeams, 11, "C1", "C2", out _)); // rätt skytt, fel klass
        }

        [Fact]
        public void Springskyttens_och_stafettens_former_lamnas_ororda()
        {
            var springskytte = @"{""Starters"":[{""MemberId"":10,""Class"":""L_Vet_Y""}]}";
            Assert.Null(StartListShooterClassPatch.Rewrite(springskytte, 10, "L_Vet_Y", "L_Vet_A", out _));

            var stafett = @"{""TeamFormat"":""SpringskytteStafett"",""Teams"":[{""Shooters"":[{""MemberId"":10,""WeaponClass"":""L_Vet_Y""}]}]}";
            Assert.Null(StartListShooterClassPatch.Rewrite(stafett, 10, "L_Vet_Y", "L_Vet_A", out _));
            Assert.Equal(0, StartListShooterClassPatch.Count(stafett, 10, "L_Vet_Y"));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("inte json")]
        public void Tom_eller_trasig_konfiguration_ar_ingen_traff(string? json)
        {
            Assert.Null(StartListShooterClassPatch.Rewrite(json, 10, "L_Vet_Y", "L_Vet_A", out _));
            Assert.Equal(0, StartListShooterClassPatch.Count(json, 10, "L_Vet_Y"));
        }

        [Fact]
        public void Count_raknar_skyttens_rader_i_klassen()
        {
            Assert.Equal(1, StartListShooterClassPatch.Count(TwoTeams, 10, "L Vet Y"));  // namnformen hittar idformen
            Assert.Equal(1, StartListShooterClassPatch.Count(TwoTeams, 10, "C1"));
            Assert.Equal(0, StartListShooterClassPatch.Count(TwoTeams, 12, "L_Vet_Y"));
        }

        // ── textspärrar: att anropen står kvar, i rätt ordning ─────────────────────
        // Själva flytten körs mot databasen (verifieras i appen). Det här fäller bygget om någon tar bort bekräftelsen, flytten eller
        // flaggan som följer med skytten — de tre sakerna ett klassbyte ska göra, och som den gamla vägen inte gjorde.
        [Fact]
        public void Redigera_anmalan_bekraftar_fore_sparningen_och_flyttar_efter_den()
        {
            var src = ReadHpskSite("Controllers", "RegistrationAdminController.cs");
            var update = src.IndexOf("public async Task<IActionResult> UpdateCompetitionRegistration(", StringComparison.Ordinal);
            Assert.True(update > 0, "UpdateCompetitionRegistration hittades inte");

            var preview = IndexOfCode(src, "_classChange.Preview(", update);
            var confirm = IndexOfCode(src, "needsConfirm = true", update);
            var readFlag = IndexOfCode(src, "_outOfCompetition.Load(competition, outsideRule)", update);
            var save = IndexOfCode(src, "_registrations.Save(registration);", update);
            var stamp = IndexOfCode(src, "_registrations.StampOutOfCompetition(competitionId, registration.Id, movedTo, \"class-changed\")", update);
            var apply = IndexOfCode(src, "_classChange.ApplyAsync(", update);

            Assert.True(preview > update, "Klassbytet förhandsgranskas inte");
            Assert.True(confirm > preview, "Servern ber inte om bekräftelse när något ska flyttas");
            Assert.True(confirm < save, "Bekräftelsen måste komma FÖRE sparningen — annars sparas klassen redan vid första anropet");
            Assert.True(readFlag > update && readFlag < save, "Gästflaggan måste läsas FÖRE sparningen (lagringen raderar beslutet när klassraden byts ut)");
            Assert.True(stamp > save, "Gästflaggan måste stämplas på den nya klassen EFTER sparningen");
            Assert.True(apply > save, "Resultat och startplatser flyttas EFTER att anmälan sparats");
        }

        [Fact]
        public void Dialogen_visar_bekraftelsen_och_skickar_om_med_ja()
        {
            var view = ReadHpskSite("Views", "Partials", "CompetitionRegistrationManagement.cshtml");
            var save = view.IndexOf("function saveCompetitionRegistrationChanges()", StringComparison.Ordinal);
            Assert.True(save > 0, "saveCompetitionRegistrationChanges hittades inte");
            var needs = IndexOfCode(view, "result.needsConfirm", save);
            var confirm = IndexOfCode(view, "confirm(result.confirmMessage)", save);
            var resend = IndexOfCode(view, "data.confirmClassChange = true;", save);
            Assert.True(needs > save && confirm > needs && resend > confirm,
                "Dialogen måste visa serverns text och först efter ett ja skicka om med confirmClassChange");
        }

        private static int IndexOfCode(string src, string needle, int from)
        {
            var i = from;
            while ((i = src.IndexOf(needle, i, StringComparison.Ordinal)) >= 0)
            {
                var lineStart = src.LastIndexOf('\n', i) + 1;
                if (!src.Substring(lineStart, i - lineStart).Contains("//", StringComparison.Ordinal)) return i;
                i += needle.Length;
            }
            return -1;
        }

        private static string ReadHpskSite(params string[] path) => ReadHpskSite(path, ThisFile());

        private static string ThisFile([System.Runtime.CompilerServices.CallerFilePath] string f = "") => f;

        private static string ReadHpskSite(string[] path, string thisFile) =>
            File.ReadAllText(Path.Combine(new[] { Path.GetDirectoryName(thisFile)!, "..", "HpskSite" }.Concat(path).ToArray()));
    }
}
