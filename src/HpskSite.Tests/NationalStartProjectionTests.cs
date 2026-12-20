using HpskSite.Services.Registrations;
using Xunit;

namespace HpskSite.Tests
{
    public class NationalStartProjectionTests
    {
        [Fact]
        public void One_row_per_weapon_group_first_class_wins()
        {
            var p = NationalStartProjection.Project(new[] { "RT_C_2", "RT_C_Dam_2", "RT_B_3" });
            Assert.Equal(new[] { ("C", "RT_C_2"), ("B", "RT_B_3") }, p);
        }

        [Fact]
        public void Ordinary_classes_and_empty_input_project_to_nothing()
        {
            Assert.Empty(NationalStartProjection.Project(new[] { "C", "", "B1" }));
            Assert.Empty(NationalStartProjection.Project(new string[0]));
        }
    }
}
