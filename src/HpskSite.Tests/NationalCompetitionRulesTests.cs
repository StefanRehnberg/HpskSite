using System;
using HpskSite.Models.Competitions;
using HpskSite.Services.Competitions;
using Xunit;

namespace HpskSite.Tests
{
    /// <summary>Rikstävlingen: normalisering vid skrivning (K4 lager 1).</summary>
    public class NationalCompetitionRulesTests
    {
        private static CompetitionInfo Dirty(int season, int occasion = 1) => new()
        {
            NationalSeasonId = season,
            NationalOccasionNo = occasion,
            ClubId = 7,
            RegistrationFee = "100",
            JuniorRegistrationFee = "50",
            TeamRegistrationFee = "300",
            StafettRegistrationFee = "200",
            SubCompetitionFee = "20",
            SubCompetitionFeeMode = "x",
            SwishNumber = "123",
            IsAwardingStandardMedals = true,
            CompetitionScope = "Kretsmästerskap",
            MedalGroupingMode = "class",
            MedalPlaces = 3,
            MedalTieRule = "shared",
            MergeConfig = "{}",
            AllowSelfReporting = false,
            RangeId = 9,
            CompetitionDate = new DateTime(2027, 1, 1, 10, 0, 0),
            CompetitionEndDate = new DateTime(2027, 12, 31),
        };

        [Fact]
        public void Nationell_tvingas_till_tillatna_varden()
        {
            var c = Dirty(1);
            NationalCompetitionRules.Normalize(c, new DateTime(2027, 3, 1), new DateTime(2027, 5, 31));

            Assert.Equal("100", c.RegistrationFee);   // avgiften (förbundets + klubbens påslag) och Swish är klubbens betalfält, rörs inte
            Assert.Null(c.JuniorRegistrationFee);
            Assert.Null(c.TeamRegistrationFee);
            Assert.Null(c.StafettRegistrationFee);
            Assert.Null(c.SubCompetitionFee);
            Assert.Null(c.SubCompetitionFeeMode);
            Assert.Equal("123", c.SwishNumber);
            Assert.False(c.IsAwardingStandardMedals);
            Assert.Null(c.CompetitionScope);
            Assert.Null(c.MedalGroupingMode);
            Assert.Equal(0, c.MedalPlaces);
            Assert.Null(c.MedalTieRule);
            Assert.Null(c.MergeConfig);
            Assert.True(c.AllowSelfReporting);
            Assert.Equal(9, c.RangeId);   // banan ar klubbens (Stefan 2026-12-19)
            Assert.Equal(new DateTime(2027, 3, 1, 10, 0, 0), c.CompetitionDate);
            Assert.Equal(new DateTime(2027, 5, 31), c.CompetitionEndDate);
        }

        [Fact]
        public void Vanlig_tavling_rors_aldrig()
        {
            var c = Dirty(0, 0);
            NationalCompetitionRules.Normalize(c, new DateTime(2027, 3, 1), new DateTime(2027, 5, 31));

            Assert.Equal("100", c.RegistrationFee);
            Assert.True(c.IsAwardingStandardMedals);
            Assert.Equal("Kretsmästerskap", c.CompetitionScope);
            Assert.Equal(9, c.RangeId);
            Assert.False(c.AllowSelfReporting);
            Assert.Equal(new DateTime(2027, 12, 31), c.CompetitionEndDate);
        }

        [Fact]
        public void Uppdatering_spar_identiteten()
        {
            var c = Dirty(0, 0);
            c.NationalSeasonId = 5; c.NationalOccasionNo = 3; c.ClubId = 99; // försök att göra en vanlig tävling nationell
            NationalCompetitionRules.ApplyUpdate(c, 0, 0, 7);
            Assert.Equal(0, c.NationalSeasonId);
            Assert.Equal(0, c.NationalOccasionNo);
            Assert.Equal(99, c.ClubId); // en vanlig tävling får byta värd som förut
            Assert.Equal("100", c.RegistrationFee);

            var n = Dirty(2, 4);
            n.NationalSeasonId = 0; n.NationalOccasionNo = 9; n.ClubId = 99;
            NationalCompetitionRules.ApplyUpdate(n, 2, 4, 7);
            Assert.Equal(2, n.NationalSeasonId);
            Assert.Equal(4, n.NationalOccasionNo);
            Assert.Equal(7, n.ClubId);
            Assert.Equal("100", n.RegistrationFee);
            Assert.Null(n.TeamRegistrationFee);
            Assert.True(n.AllowSelfReporting);
        }

        [Fact]
        public void Tillfalle_blir_minst_ett_for_nationell()
        {
            var c = Dirty(1, 0);
            NationalCompetitionRules.Normalize(c);
            Assert.Equal(1, c.NationalOccasionNo);
        }

        [Fact]
        public void Formularet_far_bara_andra_klubbens_egna_falt_pa_en_vardtavling()
        {
            var fields = new Dictionary<string, object>
            {
                ["competitionName"] = "Namn", ["description"] = "Text", ["venue"] = "Banan", ["competitionDate"] = "2027-05-01",
                ["competitionEndDate"] = "2027-05-02", ["competitionDirector"] = "A", ["contactEmail"] = "a@b.se", ["contactPhone"] = "1",
                ["competitionManagers"] = new[] { 1 }, ["confirmDateChange"] = true,
                ["registrationCloseDate"] = "2027-04-12",   // klubbens egen sista anmälningsdag (2026-12-18): får ändras, prövas mot förbundets dag
                // Det här får aldrig gå igenom:
                ["registrationFee"] = "100", ["maxParticipants"] = 5, ["shootingClassIds"] = "A", ["isAwardingStandardMedals"] = true,
                ["competitionLevel"] = "Riks", ["clubId"] = 999, ["registrationOpenDate"] = "2027-01-01", ["isClubOnly"] = true,
                ["allowTeams"] = true, ["mergeConfig"] = "x", ["swishNumber"] = "0701234567", ["competitionType"] = "Fält",
            };
            var removed = NationalCompetitionRules.RestrictFormFields(fields);
            Assert.Equal(13, fields.Count);   // de elva forra + klubbens Swish + klubbens oppningsdatum
            Assert.True(fields.ContainsKey("swishNumber"));
            Assert.DoesNotContain("registrationOpenDate", removed);   // klubbens anmalan oppnar nar klubben valjer (2026-12-19)
            Assert.All(fields.Keys, k => Assert.Contains(k, NationalCompetitionRules.HostFormFields));
            Assert.Contains("registrationFee", removed);
            Assert.Contains("shootingClassIds", removed);
            Assert.Contains("clubId", removed);
            Assert.Contains("allowTeams", removed);
        }
    }
}
