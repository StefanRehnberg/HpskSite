using HpskSite.Services;
using Newtonsoft.Json;
using Xunit;

namespace HpskSite.Tests.Services
{
    /// <summary>Hedersprisfördelningen vid ett bord (?grupp=) får inte röra de andra bordens antal.</summary>
    public class HonoraryConfigChangeTests
    {
        private static readonly Dictionary<string, int> Current = new() { ["A"] = 3, ["B"] = 2, ["C Dam"] = 4 };

        private static Dictionary<string, int> Parse(string json) => JsonConvert.DeserializeObject<Dictionary<string, int>>(json)!;

        [Fact]
        public void One_group_saved_keeps_the_other_groups()
        {
            var json = PrizeGivingService.ApplyHonoraryChange(Current, new Dictionary<string, int> { ["C Dam"] = 6 }, reset: false, onlyShown: true);
            Assert.Equal(new Dictionary<string, int> { ["A"] = 3, ["B"] = 2, ["C Dam"] = 6 }, Parse(json));
        }

        [Fact]
        public void One_group_reset_keeps_the_other_groups()
        {
            var json = PrizeGivingService.ApplyHonoraryChange(Current, new Dictionary<string, int> { ["C Dam"] = 4 }, reset: true, onlyShown: true);
            Assert.Equal(new Dictionary<string, int> { ["A"] = 3, ["B"] = 2 }, Parse(json));
        }

        [Fact]
        public void Reset_of_the_last_customised_group_gives_an_empty_config()
        {
            var one = new Dictionary<string, int> { ["A"] = 3 };
            Assert.Equal("", PrizeGivingService.ApplyHonoraryChange(one, one, reset: true, onlyShown: true));
        }

        [Fact]
        public void The_whole_page_replaces_and_resets_everything()
        {
            var counts = new Dictionary<string, int> { ["A"] = -1 };
            Assert.Equal(new Dictionary<string, int> { ["A"] = 0 }, Parse(PrizeGivingService.ApplyHonoraryChange(Current, counts, reset: false, onlyShown: false)));
            Assert.Equal("", PrizeGivingService.ApplyHonoraryChange(Current, counts, reset: true, onlyShown: false));
        }
    }
}
