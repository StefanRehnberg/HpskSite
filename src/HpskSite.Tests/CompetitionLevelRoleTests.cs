using System.Runtime.CompilerServices;
using HpskSite.CompetitionTypes.Common;
using Xunit;

namespace HpskSite.Tests
{
    /// <summary>
    /// Rikstävling (Förbundets uppdrag, SHB C.3.1.2) kan bara sättas av en sajtadministratör (Stefan 2026-12-21).
    /// Regeln är en ren funktion, och båda sparvägarna (skapa och redigera) måste fråga den på servern.
    /// </summary>
    public class CompetitionLevelRoleTests
    {
        [Theory]
        [InlineData("Riks", "", false, true)]            // ny rikstävling av en klubbadmin: nekas
        [InlineData("Riks", "Krets", false, true)]       // byte till Riks: nekas
        [InlineData("riks", null, false, true)]          // skiftläge spelar ingen roll
        [InlineData("Riks", "Riks", false, false)]       // redan en rikstävling: får stå kvar vid redigering
        [InlineData("Riks", "", true, false)]            // sajtadmin får
        [InlineData("Riks", "Forening", true, false)]
        [InlineData("Krets", "", false, false)]          // andra nivåer rörs inte av den här regeln
        [InlineData("Nationell", "Riks", false, false)]  // bort från Riks är inte att sätta Riks
        [InlineData("", "", false, false)]
        [InlineData(null, null, false, false)]
        public void Bara_sajtadmin_kan_satta_Riks(string? requested, string? current, bool isSiteAdmin, bool refused) =>
            Assert.Equal(refused, CompetitionLevel.RoleRefusal(requested, current, isSiteAdmin) != null);

        [Fact]
        public void Meddelandet_sager_vem_som_kan()
        {
            var msg = CompetitionLevel.RoleRefusal("Riks", "", false)!;
            Assert.Contains("sajtadministratör", msg);
        }

        private static string Src(string rel, [CallerFilePath] string p = "") =>
            File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(p)!, "..", "HpskSite", rel)));

        [Theory]
        [InlineData("Controllers/CompetitionAdminController.cs")]   // skapa tävling (guiden)
        [InlineData("Controllers/CompetitionEditController.cs")]    // redigera tävling
        public void Varje_sparvag_for_nivan_fragar_rollregeln_med_sajtadminprovet(string file)
        {
            var text = Src(file);
            Assert.Contains("CompetitionLevel.RoleRefusal(", text);
            // Svaret på "är sajtadmin?" kommer från auktoriseringstjänsten, aldrig ett värde från klienten.
            Assert.Matches(@"RoleRefusal\([^;]*IsCurrentUserAdminAsync\(\)", text.Replace("\r", "").Replace("\n", " "));
        }
    }
}
