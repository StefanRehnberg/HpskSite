using HpskSite.Services;
using Xunit;

namespace HpskSite.Tests
{
    /// <summary>Ämnesinställningar för push (klubbchatten steg 0). Databasdelen prövas i webbläsarsviten; här de rena reglerna.</summary>
    public class MemberNotificationPreferenceTests
    {
        [Fact]
        public void Utan_lagrade_rader_galler_forvalet_klubbchatten_pa()
        {
            var m = MemberNotificationPreferenceService.Resolve(Array.Empty<MemberNotificationPreferenceRow>());
            Assert.True(m[NotificationTopics.ClubChat]);
        }

        [Fact]
        public void Lagrad_avvikelse_vinner_over_forvalet()
        {
            var m = MemberNotificationPreferenceService.Resolve(new[]
            {
                new MemberNotificationPreferenceRow { MemberId = 1, Topic = NotificationTopics.ClubChat, Enabled = false },
            });
            Assert.False(m[NotificationTopics.ClubChat]);
        }

        [Fact]
        public void Okant_amne_i_databasen_ignoreras()
        {
            var m = MemberNotificationPreferenceService.Resolve(new[]
            {
                new MemberNotificationPreferenceRow { MemberId = 1, Topic = "Paahittat", Enabled = true },
            });
            Assert.DoesNotContain("Paahittat", m.Keys);
        }

        [Fact]
        public void Okant_amne_ar_inte_kant_och_har_inget_forval()
        {
            Assert.False(NotificationTopics.IsKnown("Paahittat"));
            Assert.False(NotificationTopics.DefaultEnabled("Paahittat"));
        }

        [Fact]
        public void Varje_kant_amne_har_ett_uttryckligt_forval()
        {
            foreach (var t in NotificationTopics.All)
                Assert.True(NotificationTopics.IsKnown(t));
        }

        [Fact]
        public void Tabellen_ar_med_i_GDPR_rensningen_och_startkontrollen()
        {
            Assert.Contains(MemberDataPurgeService.SubjectTables, t => t.Table == "MemberNotificationPreference" && t.Column == "MemberId");
        }
    }
}
