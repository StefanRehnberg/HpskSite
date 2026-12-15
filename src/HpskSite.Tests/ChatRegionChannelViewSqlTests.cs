using HpskSite.Services.Chat;
using Xunit;

namespace HpskSite.Tests
{
    /// <summary>Kretsens kanalfråga härleds ur klubbens med textersättning. Testet fäller bygget om klubbfrågan ändras så att ersättningen tyst slutar träffa.</summary>
    public class ChatRegionChannelViewSqlTests
    {
        [Fact]
        public void Kretsfragan_ager_bara_kretskanaler_och_raknar_medlemmar_over_kretsens_klubbar()
        {
            var sql = ChatStore.RegionChannelViewSql;
            Assert.Contains("c.OwnerType = N'Region' AND c.OwnerId = @0", sql);
            Assert.DoesNotContain("c.OwnerType = N'Club'", sql);
            Assert.DoesNotContain("cm.ClubId = c.OwnerId", sql);   // klubbens koppling får aldrig finnas kvar: ett kretsid är inget klubbid
            Assert.Contains("COUNT(DISTINCT x.MemberId)", sql);
            Assert.Contains("hub.parentID = c.OwnerId", sql);
        }

        [Fact]
        public void Klubbfragan_ar_oforandrad_i_det_som_kretsfragan_ersatter()
        {
            Assert.Contains("c.OwnerType = N'Club' AND c.OwnerId = @0", ChatStore.ChannelViewSql);
            Assert.Contains("cm.ClubId = c.OwnerId", ChatStore.ChannelViewSql);
            Assert.NotEqual(ChatStore.ChannelViewSql, ChatStore.RegionChannelViewSql);
        }
    }
}
