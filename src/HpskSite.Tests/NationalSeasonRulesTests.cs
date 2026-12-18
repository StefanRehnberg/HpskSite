using HpskSite.Services.Competitions;
using Xunit;

namespace HpskSite.Tests
{
    /// <summary>Sajtadmins årsinställningar för Hemortens Banor (wireframens tavla 10): datumregler, lägesbyten, kopiering från förra året, och SQL mot riktig databas.</summary>
    [Collection(SiteSqlCollection.Name)]
    public class NationalSeasonRulesTests
    {
        private static NationalCompetitionInfo Season(string status = "Draft", bool full = true) => new()
        {
            Id = 1, SeasonYear = 2027, RulesYear = 2027, Status = status,
            PeriodStart = full ? new DateTime(2027, 4, 24) : null, PeriodEnd = full ? new DateTime(2027, 6, 6) : null,
            RegistrationClosesAt = full ? new DateTime(2027, 4, 15, 23, 59, 59) : null,
            LastEntryAt = full ? new DateTime(2027, 6, 20, 23, 59, 59) : null,
            PublishAt = full ? new DateTime(2027, 6, 7) : null,
        };

        [Fact]
        public void Wireframens_datum_ar_giltiga_och_tomma_falt_far_vara_tomma()
        {
            Assert.Null(NationalSeasonRules.Validate(new NationalSeasonInput
            {
                PeriodStart = new DateTime(2027, 4, 24), PeriodEnd = new DateTime(2027, 6, 6),
                RegistrationClosesOn = new DateTime(2027, 4, 15), LastEntryOn = new DateTime(2027, 6, 20), PublishOn = new DateTime(2027, 6, 7)
            }));
            Assert.Null(NationalSeasonRules.Validate(new NationalSeasonInput()));
        }

        [Fact]
        public void Orimliga_datum_vagras_med_ett_besked()
        {
            Assert.NotNull(NationalSeasonRules.Validate(new NationalSeasonInput { PeriodStart = new DateTime(2027, 6, 6), PeriodEnd = new DateTime(2027, 4, 24) }));
            Assert.NotNull(NationalSeasonRules.Validate(new NationalSeasonInput { PeriodEnd = new DateTime(2027, 6, 6), RegistrationClosesOn = new DateTime(2027, 7, 1) }));
            Assert.NotNull(NationalSeasonRules.Validate(new NationalSeasonInput { PeriodStart = new DateTime(2027, 4, 24), LastEntryOn = new DateTime(2027, 4, 1) }));
            Assert.NotNull(NationalSeasonRules.Validate(new NationalSeasonInput { PeriodStart = new DateTime(2027, 4, 24), PublishOn = new DateTime(2027, 4, 24) }));
        }

        [Fact]
        public void Anmalan_kan_inte_oppnas_forran_alla_datum_ar_satta()
        {
            var why = NationalSeasonRules.CanChangeStatus(Season(full: false), "Open", false, DateTime.Now);
            Assert.NotNull(why);
            Assert.Contains("period", why);
            Assert.Null(NationalSeasonRules.CanChangeStatus(Season(), "Open", false, DateTime.Now));
        }

        [Fact]
        public void Anmalan_kan_inte_oppnas_for_ett_ar_utan_regler_i_koden()
        {
            var s = Season(); s.SeasonYear = 2099; s.RulesYear = 2099;       // alla datum satta, men NationalRules.For(2099) finns inte
            var why = NationalSeasonRules.CanChangeStatus(s, "Open", false, DateTime.Now);
            Assert.NotNull(why);
            Assert.Contains("Reglerna för 2099", why);
            Assert.Null(NationalSeasonRules.CanChangeStatus(Season(), "Open", false, DateTime.Now));   // 2027 har regler
        }

        [Fact]
        public void Lagesbyten_foljer_kedjan_och_tillbaka_till_utkast_kraver_noll_anmalda()
        {
            var now = new DateTime(2027, 7, 1);
            Assert.NotNull(NationalSeasonRules.CanChangeStatus(Season("Draft"), "Closed", false, now));      // öppna först
            Assert.Null(NationalSeasonRules.CanChangeStatus(Season("Open"), "Closed", false, now));
            Assert.NotNull(NationalSeasonRules.CanChangeStatus(Season("Open"), "Published", false, now));    // stäng först
            Assert.Null(NationalSeasonRules.CanChangeStatus(Season("Closed"), "Published", false, now));
            Assert.NotNull(NationalSeasonRules.CanChangeStatus(Season("Closed"), "Published", false, new DateTime(2027, 6, 1)));  // dagen inte kommen
            Assert.NotNull(NationalSeasonRules.CanChangeStatus(Season("Published"), "Open", false, now));
            Assert.Null(NationalSeasonRules.CanChangeStatus(Season("Published"), "Closed", false, now));
            Assert.Null(NationalSeasonRules.CanChangeStatus(Season("Open"), "Draft", false, now));
            Assert.NotNull(NationalSeasonRules.CanChangeStatus(Season("Open"), "Draft", true, now));         // anmälda finns
            Assert.NotNull(NationalSeasonRules.CanChangeStatus(Season("Open"), "Open", false, now));         // samma läge
            var archived = Season("Open"); archived.IsArchived = true;
            Assert.NotNull(NationalSeasonRules.CanChangeStatus(archived, "Closed", false, now));
        }

        [Fact]
        public void Kopian_flyttar_forra_arets_datum_ett_ar_fram_och_utan_forlaga_blir_den_tom()
        {
            var c = NationalSeasonRules.CopyDates(Season(), 2028);
            Assert.Equal(new DateTime(2028, 4, 24), c.PeriodStart);
            Assert.Equal(new DateTime(2028, 6, 6), c.PeriodEnd);
            Assert.Equal(new DateTime(2028, 4, 15), c.RegistrationClosesOn);   // klockslaget tas bort: dagar
            Assert.Equal(new DateTime(2028, 6, 20), c.LastEntryOn);
            Assert.Equal(new DateTime(2028, 6, 7), c.PublishOn);
            Assert.Null(NationalSeasonRules.CopyDates(null, 2028).PeriodStart);
        }

        [Fact]
        public void Namnet_sager_Hemortens_Banor_aldrig_Rikstavlingen()
        {
            Assert.Equal("Hemortens Banor 2028", NationalSeasonRules.DefaultName(2028));
            Assert.DoesNotContain("Rikst", NationalSeasonRules.DefaultName(2028));
        }

        [Fact]
        public void Avgiften_prövas_och_visas_som_en_rad()
        {
            Assert.Null(NationalSeasonRules.Validate(new NationalSeasonInput { FeePerStart = 100, FeePerTeam = 70 }));
            Assert.Null(NationalSeasonRules.Validate(new NationalSeasonInput { FeePerStart = 0, FeePerTeam = 0 }));
            Assert.Null(NationalSeasonRules.Validate(new NationalSeasonInput { FeePerTeam = 70 }));   // lagavgiften står för sig själv
            Assert.NotNull(NationalSeasonRules.Validate(new NationalSeasonInput { FeePerStart = -1 }));
            Assert.NotNull(NationalSeasonRules.Validate(new NationalSeasonInput { FeePerStart = NationalSeasonRules.MaxFee + 1 }));
            Assert.NotNull(NationalSeasonRules.Validate(new NationalSeasonInput { FeePerTeam = -1 }));
            Assert.NotNull(NationalSeasonRules.Validate(new NationalSeasonInput { FeePerTeam = NationalSeasonRules.MaxFee + 1 }));
            Assert.Equal("Individuell start: 100 kr", NationalSeasonRules.FeeLine(100));
            Assert.Equal("Ingen avgift", NationalSeasonRules.FeeLine(0));
            Assert.Null(NationalSeasonRules.FeeLine(null));
            Assert.Equal("Lagstart: 70 kr", NationalSeasonRules.TeamFeeLine(70));
            Assert.Equal("Lagstart: ingen avgift", NationalSeasonRules.TeamFeeLine(0));
            Assert.Null(NationalSeasonRules.TeamFeeLine(null));
        }

        [Fact]
        public void Kopian_tar_med_avgiften_utan_att_flytta_den()
        {
            var from = Season(); from.FeePerStart = 100; from.FeePerTeam = 70;
            var c = NationalSeasonRules.CopyDates(from, 2028);
            Assert.Equal(100, c.FeePerStart);
            Assert.Equal(70, c.FeePerTeam);
        }

        // ── SQL ──

        private const string Disc = "ZZProv";

        [SqlFact]
        public void Skapa_ar_ar_idempotent_och_dagar_lagras_som_hel_dag()
        {
            using var f = new SiteSqlFixture();
            var input = new NationalSeasonInput
            {
                PeriodStart = new DateTime(2099, 4, 24), PeriodEnd = new DateTime(2099, 6, 6),
                RegistrationClosesOn = new DateTime(2099, 4, 15), LastEntryOn = new DateTime(2099, 6, 20), PublishOn = new DateTime(2099, 6, 7)
            };
            var id = NationalSeasonRows.Create(f.Db, Disc, 2099, "Prov", input);
            Assert.True(id > 0);
            Assert.Equal(0, NationalSeasonRows.Create(f.Db, Disc, 2099, "Prov igen", input));   // finns redan

            var s = NationalSeasonRows.Summary(f.Db, Disc, 2099)!;
            Assert.Equal("Draft", s.Info.Status);
            Assert.Equal(2099, s.Info.RulesYear);
            Assert.Equal(new DateTime(2099, 4, 15, 23, 59, 59), s.Info.RegistrationClosesAt);   // hela dagen
            Assert.Equal(new DateTime(2099, 6, 7), s.Info.PublishAt);                              // från dagens början
            Assert.Equal(0, s.Entries);
        }

        [SqlFact]
        public void Avgifterna_sparas_och_tomt_blir_NULL()
        {
            using var f = new SiteSqlFixture();
            var id = NationalSeasonRows.Create(f.Db, Disc, 2096, "Prov", new NationalSeasonInput { FeePerStart = 100, FeePerTeam = 70 });
            var n = NationalSeasonRows.Summary(f.Db, Disc, 2096)!.Info;
            Assert.Equal(100, n.FeePerStart);
            Assert.Equal(70, n.FeePerTeam);

            Assert.True(NationalSeasonRows.Update(f.Db, id, "Prov", new NationalSeasonInput { FeePerStart = 0, FeePerTeam = 0 }));
            n = NationalSeasonRows.Summary(f.Db, Disc, 2096)!.Info;
            Assert.Equal(0, n.FeePerStart);                      // 0 kr = gratis, inte "ingen avgift angiven"
            Assert.Equal(0, n.FeePerTeam);

            Assert.True(NationalSeasonRows.Update(f.Db, id, "Prov", new NationalSeasonInput()));
            n = NationalSeasonRows.Summary(f.Db, Disc, 2096)!.Info;
            Assert.Null(n.FeePerStart);
            Assert.Null(n.FeePerTeam);
        }

        [SqlFact]
        public void Lagesbytet_ar_villkorat_pa_det_gamla_laget()
        {
            using var f = new SiteSqlFixture();
            var id = NationalSeasonRows.Create(f.Db, Disc, 2098, "Prov", new NationalSeasonInput());
            Assert.True(NationalSeasonRows.SetStatus(f.Db, id, "Draft", "Open"));
            Assert.False(NationalSeasonRows.SetStatus(f.Db, id, "Draft", "Closed"));   // någon annan hann före: raden är redan Open
            Assert.Equal("Open", NationalSeasonRows.Summary(f.Db, Disc, 2098)!.Info.Status);
            Assert.True(NationalSeasonRows.SetStatus(f.Db, id, "Open", "Published"));
            Assert.NotNull(NationalSeasonRows.Summary(f.Db, Disc, 2098)!.Info.PublishedAt);
            Assert.True(NationalSeasonRows.SetStatus(f.Db, id, "Published", "Closed"));
            Assert.Null(NationalSeasonRows.Summary(f.Db, Disc, 2098)!.Info.PublishedAt);   // lämnar Publicerad = ingen publiceringsstämpel
        }

        [SqlFact]
        public void Ett_tomt_falt_tommer_installningen_och_arkiverade_ar_andras_inte()
        {
            using var f = new SiteSqlFixture();
            var id = NationalSeasonRows.Create(f.Db, Disc, 2097, "Prov", new NationalSeasonInput { PeriodStart = new DateTime(2097, 4, 1), PeriodEnd = new DateTime(2097, 5, 1) });
            Assert.True(NationalSeasonRows.Update(f.Db, id, "Nytt namn", new NationalSeasonInput { PeriodEnd = new DateTime(2097, 5, 2) }));
            var n = NationalSeasonRows.Summary(f.Db, Disc, 2097)!.Info;
            Assert.Equal("Nytt namn", n.Name);
            Assert.Null(n.PeriodStart);
            Assert.Equal(new DateTime(2097, 5, 2), n.PeriodEnd);

            f.Db.Execute("UPDATE dbo.NationalCompetition SET IsArchived = 1 WHERE Id = @0", id);
            Assert.False(NationalSeasonRows.Update(f.Db, id, "Ska inte gå", new NationalSeasonInput()));
            Assert.DoesNotContain(2097, NationalSeasonRows.Years(f.Db, Disc));
        }
    }
}
