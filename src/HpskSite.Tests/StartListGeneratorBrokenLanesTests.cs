using System;
using System.Collections.Generic;
using System.Linq;
using HpskSite.CompetitionTypes.Precision.Controllers;
using HpskSite.CompetitionTypes.Precision.Models;
using HpskSite.Models.ViewModels.Competition;
using Xunit;

namespace HpskSite.Tests
{
    /// <summary>
    /// Generatorn och trasiga banor (backlog P1.4, körprovet som saknades): ingen skytt får hamna på en
    /// trasig bana, ingen på en bana utöver antalet banor, ingen på två skyttar på samma bana, och
    /// alla skyttar måste fortfarande få en plats. Körs över alla lagformat.
    /// </summary>
    public class StartListGeneratorBrokenLanesTests
    {
        private static StartListGenerator Generator() => new(null!, null!);

        private static List<CompetitionRegistration> Regs(int count)
        {
            var classes = new[] { "A1", "B1", "C1", "A2", "R1" };
            var list = new List<CompetitionRegistration>();
            for (var i = 1; i <= count; i++)
                list.Add(new CompetitionRegistration
                {
                    Id = i, MemberId = i, MemberName = $"Skytt {i:D3}", MemberClub = "Klubb",
                    MemberClass = classes[i % classes.Length]
                });
            return list;
        }

        private static StartListGenerationRequest Request(string format, int lanes) => new()
        {
            TeamFormat = format, MaxShootersPerTeam = lanes, FirstStartTime = "09:00", StartInterval = 60,
            MemberSortOrder = "FirstName", ClassStartOrder = "A,B,C,R"
        };

        public static IEnumerable<object[]> Formats() => new[]
        {
            new object[] { "Mixade Skjutlag" },
            new object[] { "En vapengrupp per Skjutlag" },
            new object[] { "A och B i samma skjutlag" },
            new object[] { "B och C i samma skjutlag" },
        };

        [Theory]
        [MemberData(nameof(Formats))]
        public void Ingen_skytt_hamnar_pa_trasig_bana_eller_utanfor_banorna(string format)
        {
            var broken = new HashSet<int> { 1, 2, 3, 7, 10 };
            var regs = Regs(47);

            var (cfg, error) = Generator().GenerateAvoidingBrokenLanes(regs, Request(format, 12), broken);

            Assert.Null(error);
            Assert.NotNull(cfg);
            foreach (var team in cfg!.Teams!)
            {
                var positions = team.Shooters!.Select(s => s.Position).ToList();
                Assert.DoesNotContain(positions, p => broken.Contains(p));
                Assert.All(positions, p => Assert.InRange(p, 1, 12));
                Assert.Equal(positions.Count, positions.Distinct().Count());
            }
            Assert.Equal(12, cfg.Settings!.MaxShootersPerTeam);
        }

        [Theory]
        [MemberData(nameof(Formats))]
        public void Alla_skyttar_far_en_plats_nar_banor_ar_trasiga(string format)
        {
            var regs = Regs(47);
            var (cfg, _) = Generator().GenerateAvoidingBrokenLanes(regs, Request(format, 12), new HashSet<int> { 4, 5 });
            var (plain, _) = Generator().GenerateAvoidingBrokenLanes(regs, Request(format, 12), null);

            Assert.Equal(plain!.Teams!.Sum(t => t.Shooters!.Count), cfg!.Teams!.Sum(t => t.Shooters!.Count));
            // A+B- och B+C-formaten placerar bara sina egna klasser; de andra formaten placerar alla.
            if (format is "Mixade Skjutlag" or "En vapengrupp per Skjutlag")
                Assert.Equal(47, cfg.Teams!.Sum(t => t.Shooters!.Count));
        }

        [Fact]
        public void Forsta_bana_31_till_60_gar_att_uttrycka_med_trasiga_1_till_30()
        {
            // Det arrangörer gör idag: max 60 skyttar och bana 1–30 ur funktion.
            var broken = Enumerable.Range(1, 30).ToHashSet();
            var (cfg, error) = Generator().GenerateAvoidingBrokenLanes(Regs(45), Request("Mixade Skjutlag", 60), broken);

            Assert.Null(error);
            var positions = cfg!.Teams!.SelectMany(t => t.Shooters!.Select(s => s.Position)).ToList();
            Assert.All(positions, p => Assert.InRange(p, 31, 60));
            // 30 användbara banor per skjutlag: 45 skyttar blir två lag.
            Assert.Equal(2, cfg.Teams!.Count);
        }

        [Fact]
        public void Alla_banor_trasiga_ger_fel_och_ingen_lista()
        {
            var (cfg, error) = Generator().GenerateAvoidingBrokenLanes(
                Regs(5), Request("Mixade Skjutlag", 3), new HashSet<int> { 1, 2, 3 });

            Assert.Null(cfg);
            Assert.Contains("Alla 3 banor", error);
        }

        [Fact]
        public void Begaran_lamnas_oforandrad()
        {
            var req = Request("Mixade Skjutlag", 12);
            Generator().GenerateAvoidingBrokenLanes(Regs(10), req, new HashSet<int> { 2 });
            Assert.Equal(12, req.MaxShootersPerTeam);
        }

        [Fact]
        public void Trasiga_banor_utanfor_skjutlaget_paverkar_inte_kapaciteten()
        {
            var (cfg, _) = Generator().GenerateAvoidingBrokenLanes(
                Regs(20), Request("Mixade Skjutlag", 10), new HashSet<int> { 15, 99 });

            Assert.Equal(2, cfg!.Teams!.Count);
            Assert.All(cfg.Teams!, t => Assert.Equal(10, t.Shooters!.Count));
        }
    }
}
