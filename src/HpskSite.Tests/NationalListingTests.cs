using HpskSite.Services.Competitions;
using Xunit;

namespace HpskSite.Tests
{
    /// <summary>Rikstävlingen som EN rad i hubben och sökningen (steg 4, skiva 6): adressen är sidans, utkast och arkiverade visas aldrig.</summary>
    [Collection(SiteSqlCollection.Name)]
    public class NationalListingTests
    {
        private static NationalCompetitionInfo Info(string status, DateTime? closes = null) => new()
        {
            Id = 1, SeasonYear = 2027, Name = "Rikstävlingen Precision 2027", Status = status,
            PeriodStart = new DateTime(2027, 3, 1), PeriodEnd = new DateTime(2027, 4, 30), RegistrationClosesAt = closes
        };

        [Fact]
        public void Raden_leder_till_sidan_och_sager_vad_skytten_kan_gora()
        {
            var open = NationalHostRows.ListingLine(Info("Open"), new DateTime(2027, 2, 1));
            Assert.Equal("/hemortens/2027/precision/", open.Url);   // grenens sida (landningssidan /hemortens/2027/ gäller alla grenar)
            Assert.Contains("Anmälan är öppen", open.Meta);
            Assert.Contains("2027", open.Meta);
            Assert.Contains("Anmälan är stängd", NationalHostRows.ListingLine(Info("Open", new DateTime(2027, 1, 1)), new DateTime(2027, 2, 1)).Meta);
            Assert.Contains("Resultaten är publicerade", NationalHostRows.ListingLine(Info("Open", new DateTime(2027, 4, 1)), new DateTime(2027, 5, 1)).Meta);   // dagen efter periodens sista dag
            Assert.DoesNotContain("Resultaten är publicerade", NationalHostRows.ListingLine(Info("Open", new DateTime(2027, 4, 1)), new DateTime(2027, 4, 30)).Meta);
        }

        [SqlFact]
        public void Utkast_och_arkiverade_visas_aldrig_och_slutade_visas_bara_inom_fonstret()
        {
            using var f = new SiteSqlFixture();
            string Ins(string status, int archived, string end, int season) =>
                $"INSERT INTO dbo.NationalCompetition (Discipline, SeasonYear, RulesYear, Name, Status, PeriodStart, PeriodEnd, IsArchived) VALUES (N'ZZListing', {season}, {season}, N'ZZ {season}', N'{status}', '2020-01-01', '{end}', {archived})";
            f.Db.Execute(Ins("Draft", 0, "2099-01-01", 2091));
            f.Db.Execute(Ins("Open", 1, "2099-01-01", 2092));
            f.Db.Execute(Ins("Open", 0, "2099-01-01", 2093));
            f.Db.Execute(Ins("Published", 0, "2000-01-01", 2094));   // slutade för länge sedan
            var names = NationalHostRows.Listed(f.Db, new DateTime(2026, 1, 1)).Where(n => n.Discipline == "ZZListing").Select(n => n.SeasonYear).ToList();
            Assert.Equal(new[] { 2093 }, names);
            // DateTime.MinValue får inte ge SqlDateTime-fel (sökningen gav 500 i webbläsarprovet).
            Assert.Contains(2094, NationalHostRows.Listed(f.Db, DateTime.MinValue).Where(n => n.Discipline == "ZZListing").Select(n => n.SeasonYear));
        }
    }
}
