using HpskSite.Services.Chat;
using Xunit;

namespace HpskSite.Tests
{
    public class ChatOwnerTests
    {
        [Fact]
        public void Klubb_och_krets_med_samma_id_ar_olika_agare()
        {
            Assert.NotEqual(ChatOwner.Club(1234), ChatOwner.Region(1234));
        }

        [Theory]
        [InlineData("Club", 5, ChatOwnerType.Club)]
        [InlineData("Region", 5, ChatOwnerType.Region)]
        [InlineData("Planning", 5, ChatOwnerType.Unknown)]
        [InlineData("club", 5, ChatOwnerType.Unknown)]
        [InlineData(null, 5, ChatOwnerType.Unknown)]
        [InlineData("Club", 0, ChatOwnerType.Unknown)]
        [InlineData("Region", -1, ChatOwnerType.Unknown)]
        public void Parse_faller_stangt(string? type, int id, ChatOwnerType expected)
        {
            var o = ChatOwner.Parse(type, id);
            Assert.Equal(expected, o.Type);
            Assert.Equal(expected != ChatOwnerType.Unknown, o.IsKnown);
        }

        [Fact]
        public void DbType_roundtrip_och_okand_kan_aldrig_lagras()
        {
            Assert.Equal("Club", ChatOwner.Club(1).DbType);
            Assert.Equal("Region", ChatOwner.Region(1).DbType);
            Assert.Throws<InvalidOperationException>(() => ChatOwner.Parse("x", 1).DbType);
        }
    }
}
