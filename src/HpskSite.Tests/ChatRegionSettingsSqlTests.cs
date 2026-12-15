using HpskSite.Services.Chat;
using Microsoft.Data.SqlClient;
using Xunit;

namespace HpskSite.Tests
{
    /// <summary>Kretsens chattinställningar (K1a) mot den riktiga databasen (HPSK_TEST_SQL), i en påhittad krets. Rör bara sin egen rad.</summary>
    [Collection(SiteSqlCollection.Name)]
    public class ChatRegionSettingsSqlTests
    {
        private const int Region = 2147483100;
        private static string Conn => Environment.GetEnvironmentVariable("HPSK_TEST_SQL")!;
        private static ChatStore Store() => new(() => new NPoco.Database(Conn, NPoco.DatabaseType.SqlServer2012, SqlClientFactory.Instance));

        private static void Clean()
        {
            using var c = new SqlConnection(Conn); c.Open();
            using var cmd = new SqlCommand("DELETE FROM ClubChatOwnerSetting WHERE OwnerType = N'Region' AND OwnerId = @r", c);
            cmd.Parameters.AddWithValue("@r", Region);
            cmd.ExecuteNonQuery();
        }

        [SqlFact]
        public void Saknad_rad_ger_forvalen_och_skrivning_skapar_raden()
        {
            Clean();
            try
            {
                var s = Store(); var owner = ChatOwner.Region(Region);
                var d = s.GetRegionSettings(owner);
                Assert.Equal("Board", d.WhoCanCreate); Assert.Equal(12, d.RetentionMonths);
                Assert.Null(s.GetRegionImageQuotaMb(owner));

                s.SetRegionWhoCanCreate(owner, ChatWhoCanCreate.Members);
                s.SetRegionImageQuota(owner, 40);
                s.SetRegionWhoCanCreate(owner, ChatWhoCanCreate.Members);   // andra gången: UPDATE, inte en dubblettrad
                Assert.Equal("Members", s.GetRegionSettings(owner).WhoCanCreate);
                Assert.Equal(40, s.GetRegionImageQuotaMb(owner));
            }
            finally { Clean(); }
        }

        [Fact]
        public void En_klubb_far_inte_inställningar_i_kretstabellen()
        {
            var s = new ChatStore(() => throw new InvalidOperationException("ska inte nå databasen"));
            Assert.Throws<ArgumentException>(() => s.GetRegionSettings(ChatOwner.Club(5)));
            Assert.Throws<ArgumentException>(() => s.SetRegionImageQuota(ChatOwner.Region(0), 1));
        }
    }
}
