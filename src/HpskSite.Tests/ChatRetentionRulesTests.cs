using HpskSite.Services.Chat;
using Xunit;

namespace HpskSite.Tests
{
    /// <summary>
    /// Gallringens regler (klubbchatten 1b-2) som rena funktioner. Gallringen raderar på riktigt och kan inte ångras, så varje gräns provas på båda sidor.
    /// Stefans beslut 2026-12-02: klubbens val 3/6/12 månader (förval 12) gäller ALLA kanaler; en förkortning träder i kraft först efter 3 dagars karens;
    /// en anmälans text/bild släpps 90 dagar efter att den hanterats och raden efter 12 månader; en anmälan som aldrig hanterats ger larm efter 90 dagar.
    /// </summary>
    public class ChatRetentionRulesTests
    {
        private static readonly DateTime Now = new(2026, 12, 3, 12, 0, 0);

        [Theory]
        [InlineData(3, true)]
        [InlineData(6, true)]
        [InlineData(12, true)]
        [InlineData(0, false)]
        [InlineData(1, false)]
        [InlineData(4, false)]
        [InlineData(24, false)]
        [InlineData(-3, false)]
        public void Bara_3_6_och_12_manader_ar_giltiga(int months, bool valid)
        {
            Assert.Equal(valid, ChatRetentionRules.IsValidMonths(months));
        }

        [Theory]
        [InlineData(null, 12)]
        [InlineData(3, 3)]
        [InlineData(6, 6)]
        [InlineData(12, 12)]
        [InlineData(0, 12)]
        [InlineData(7, 12)]
        public void Okant_eller_saknat_varde_ger_forvalet_12(int? stored, int expected)
        {
            Assert.Equal(expected, ChatRetentionRules.Effective(stored));
        }

        [Fact]
        public void Gransen_ar_nu_minus_manader_och_ett_meddelande_pa_gransen_gallras_inte()
        {
            var cutoff = ChatRetentionRules.Cutoff(Now, 3);
            Assert.Equal(new DateTime(2026, 9, 3, 12, 0, 0), cutoff);
            Assert.True(ChatRetentionRules.IsExpired(cutoff.AddSeconds(-1), Now, 3));
            Assert.False(ChatRetentionRules.IsExpired(cutoff, Now, 3));
            Assert.False(ChatRetentionRules.IsExpired(cutoff.AddSeconds(1), Now, 3));
        }

        [Fact]
        public void Tolv_manader_tar_hansyn_till_skottar()
        {
            // 31 mars minus en månad är 28 februari: gränsen får aldrig hamna på ett datum som inte finns.
            Assert.Equal(new DateTime(2027, 2, 28), ChatRetentionRules.Cutoff(new DateTime(2027, 3, 31), 1));
            Assert.Equal(new DateTime(2025, 12, 3, 12, 0, 0), ChatRetentionRules.Cutoff(Now, 12));
        }

        [Fact]
        public void Forlangning_galler_direkt_ingenting_forsvinner()
        {
            Assert.Equal(ChatRetentionChange.Lengthen, ChatRetentionRules.Classify(3, 12));
            Assert.Equal(ChatRetentionChange.Lengthen, ChatRetentionRules.Classify(3, 6));
            Assert.Equal(ChatRetentionChange.Lengthen, ChatRetentionRules.Classify(6, 12));
            Assert.Equal(Now, ChatRetentionRules.EffectiveFrom(ChatRetentionChange.Lengthen, Now));
        }

        [Fact]
        public void Forkortning_har_tre_dagars_karens()
        {
            Assert.Equal(ChatRetentionChange.Shorten, ChatRetentionRules.Classify(12, 3));
            Assert.Equal(ChatRetentionChange.Shorten, ChatRetentionRules.Classify(12, 6));
            Assert.Equal(ChatRetentionChange.Shorten, ChatRetentionRules.Classify(6, 3));
            Assert.Equal(Now.AddDays(3), ChatRetentionRules.EffectiveFrom(ChatRetentionChange.Shorten, Now));
            Assert.Equal(3, ChatRetentionRules.ShorteningGraceDays);
        }

        [Fact]
        public void Samma_varde_ar_ingen_andring()
        {
            foreach (var m in new[] { 3, 6, 12 })
            {
                Assert.Equal(ChatRetentionChange.None, ChatRetentionRules.Classify(m, m));
                Assert.Equal(Now, ChatRetentionRules.EffectiveFrom(ChatRetentionChange.None, Now));
            }
        }

        [Fact]
        public void Vantande_andring_traffar_forst_nar_karensen_gatt_ut()
        {
            var from = Now.AddDays(3);
            Assert.False(ChatRetentionRules.PendingDue(null, Now));
            Assert.False(ChatRetentionRules.PendingDue(from, Now));
            Assert.False(ChatRetentionRules.PendingDue(from, from.AddSeconds(-1)));
            Assert.True(ChatRetentionRules.PendingDue(from, from));
            Assert.True(ChatRetentionRules.PendingDue(from, from.AddDays(1)));
        }

        [Fact]
        public void Skalet_hardraderas_forst_30_dagar_efter_att_innehallet_gallrats()
        {
            Assert.Equal(30, ChatRetentionRules.ShellDays);
            Assert.False(ChatRetentionRules.ShellPurgeable(null, Now, hasReport: false, hasImage: false));
            Assert.False(ChatRetentionRules.ShellPurgeable(Now.AddDays(-29), Now, false, false));
            Assert.True(ChatRetentionRules.ShellPurgeable(Now.AddDays(-30).AddSeconds(-1), Now, false, false));
            Assert.True(ChatRetentionRules.ShellPurgeable(Now.AddDays(-400), Now, false, false));
        }

        [Fact]
        public void Skalet_hardraderas_aldrig_medan_en_rapport_eller_en_bild_pekar_pa_det()
        {
            // FK:n mot rapporten är NO ACTION: en hanterad rapport fäller annars hela DELETE-satsen varje natt (Expertgruppen K2).
            var old = Now.AddDays(-400);
            Assert.False(ChatRetentionRules.ShellPurgeable(old, Now, hasReport: true, hasImage: false));
            Assert.False(ChatRetentionRules.ShellPurgeable(old, Now, hasReport: false, hasImage: true));
            Assert.False(ChatRetentionRules.ShellPurgeable(old, Now, hasReport: true, hasImage: true));
        }

        [Fact]
        public void Rapportens_text_och_bild_slapps_90_dagar_efter_hanterad()
        {
            Assert.Equal(90, ChatRetentionRules.ReportContentDays);
            Assert.False(ChatRetentionRules.ReportContentReleasable("Handled", Now.AddDays(-89), Now));
            Assert.True(ChatRetentionRules.ReportContentReleasable("Handled", Now.AddDays(-90).AddSeconds(-1), Now));
            Assert.False(ChatRetentionRules.ReportContentReleasable("Handled", null, Now));
        }

        [Theory]
        [InlineData("Open")]
        [InlineData("Escalated")]
        public void En_obehandlad_rapport_slapper_aldrig_sitt_innehall(string state)
        {
            Assert.False(ChatRetentionRules.ReportContentReleasable(state, Now.AddDays(-1000), Now));
            Assert.False(ChatRetentionRules.ReportRowDeletable(state, Now.AddDays(-1000), Now));
        }

        [Fact]
        public void Rapportens_rad_tas_bort_12_manader_efter_hanterad()
        {
            Assert.False(ChatRetentionRules.ReportRowDeletable("Handled", Now.AddMonths(-12).AddSeconds(1), Now));
            Assert.True(ChatRetentionRules.ReportRowDeletable("Handled", Now.AddMonths(-12).AddSeconds(-1), Now));
            Assert.False(ChatRetentionRules.ReportRowDeletable("Handled", null, Now));
        }

        [Fact]
        public void En_aldrig_hanterad_rapport_ger_larm_efter_90_dagar()
        {
            Assert.False(ChatRetentionRules.UnhandledReportAlarm("Open", Now.AddDays(-89), Now));
            Assert.True(ChatRetentionRules.UnhandledReportAlarm("Open", Now.AddDays(-91), Now));
            Assert.True(ChatRetentionRules.UnhandledReportAlarm("Escalated", Now.AddDays(-91), Now));
            Assert.False(ChatRetentionRules.UnhandledReportAlarm("Handled", Now.AddDays(-1000), Now));
        }

        [Fact]
        public void Korningen_larmar_vid_fel_eller_hangande_eller_for_gammal()
        {
            var good = new ChatRetentionRunFacts("Done", Now.AddHours(-5), Now.AddHours(-5).AddMinutes(4));
            Assert.Equal(ChatRetentionHealth.Ok, ChatRetentionRules.Health(good, Now));
            Assert.Equal(ChatRetentionHealth.NeverRan, ChatRetentionRules.Health(null, Now));
            Assert.Equal(ChatRetentionHealth.Error, ChatRetentionRules.Health(new ChatRetentionRunFacts("Error", Now.AddHours(-1), Now.AddHours(-1)), Now));
            Assert.Equal(ChatRetentionHealth.Stuck, ChatRetentionRules.Health(new ChatRetentionRunFacts("Running", Now.AddHours(-7), null), Now));
            Assert.Equal(ChatRetentionHealth.Ok, ChatRetentionRules.Health(new ChatRetentionRunFacts("Running", Now.AddHours(-1), null), Now));
            Assert.Equal(ChatRetentionHealth.Overdue, ChatRetentionRules.Health(new ChatRetentionRunFacts("Done", Now.AddHours(-37), Now.AddHours(-37)), Now));
            Assert.Equal(ChatRetentionHealth.Ok, ChatRetentionRules.Health(new ChatRetentionRunFacts("Budget", Now.AddHours(-30), Now.AddHours(-30)), Now));
        }
    }
}
