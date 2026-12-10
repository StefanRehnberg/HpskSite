using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Xunit;

namespace HpskSite.Tests
{
    /// <summary>
    /// ⚠️⚠️ ANHÖRIG- OCH MÅLSMANSSPÄRREN (2026-12-10). Närmast anhörig och målsman är personuppgifter om en
    /// TREDJE person som inte har samtyckt. De får bara läsas av klubbens admin och styrelse (via
    /// <c>MemberNextOfKinService</c>) och av tävlingens funktionärer (knappen på skyttens kort) — aldrig i en
    /// lista som fler än så kan nå, och aldrig i en lista över huvud taget.
    ///
    /// <list type="bullet">
    /// <item>Spärren 1: varje källfil som nämner egenskaperna (<c>guardian1Name</c>, <c>emergencyContactPhone</c> …)
    ///   står i <see cref="Allowed"/> med sitt skäl. En ny fil som läser dem — en ny medlemslista, en export, ett
    ///   API — fäller bygget. Lägg den i listan bara när du har prövat vem som får anropa den.</item>
    /// <item>Spärren 2: klubbens allmänna medlemslista (<c>ClubController.GetClubMembers</c>, som alla inloggade
    ///   medlemmar kan läsa) och tävlingens medlemslistor nämner inte uppgifterna, vilken fil de än hamnar i.</item>
    /// </list>
    /// </summary>
    public class NextOfKinGuardTests
    {
        private static readonly Regex Fields = new(
            @"guardian[12](Name|Mobile|Email)|emergencyContact(Name|Phone)", RegexOptions.Compiled);

        /// <summary>Fil (relativt sajtens rot) → varför den får röra uppgifterna.</summary>
        private static readonly Dictionary<string, string> Allowed = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Controllers/MemberAdminController.cs"] = "GetMember/SaveMember: admin för medlemmens klubb (CanEditMemberAsync) sparar och läser",
            ["Controllers/MemberController.cs"] = "medlemmens egen sida: skriver och läser sina egna uppgifter",
            ["Controllers/TrainingCourseController.cs"] = "kursledaren ser sina deltagares uppgifter (bara kursens deltagare, bara den som leder kursen)",
            ["Services/MemberImportParser.cs"] = "import av klubbens medlemsregister (klubbadmin)",
            ["Services/MemberMergeService.cs"] = "sammanslagning av dubbletter (klubbadmin)",
            ["Services/MemberNextOfKinService.cs"] = "EN plats för behörighet och loggning av läsningar",
            ["Views/UserProfile.cshtml"] = "medlemmens egen sida: fyller i sina uppgifter",
            ["wwwroot/js/next-of-kin.js"] = "visning av svaret från MemberNextOfKinService (knappen och klubbens dialog)",
        };

        private static readonly string[] SkipDirectories =
            { "bin", "obj", "node_modules", "lib", "Migrations", "Documentation", "KnowledgeBase", "App_Data", "umbraco", "media", "App_Plugins" };

        [Fact]
        public void Bara_godkanda_filer_nämner_anhörig_och_målsman()
        {
            var root = SiteRoot();
            var offenders = new List<string>();
            foreach (var file in SourceFiles(root))
            {
                var rel = Path.GetRelativePath(root, file).Replace('\\', '/');
                if (Allowed.ContainsKey(rel)) continue;
                var text = File.ReadAllText(file);
                var m = Fields.Match(text);
                if (m.Success) offenders.Add($"{rel}: '{m.Value}'");
            }
            Assert.True(offenders.Count == 0,
                "Närmast anhörig/målsman är personuppgifter om en tredje person. Dessa filer läser dem utan att stå i " +
                "NextOfKinGuardTests.Allowed — pröva vem som får anropa dem, lägg sedan till filen med skäl:\n" + string.Join("\n", offenders));
        }

        [Fact]
        public void Klubbens_allmänna_medlemslista_bär_inga_anhörigsuppgifter()
        {
            var root = SiteRoot();
            var body = MethodBody(Path.Combine(root, "Controllers", "ClubController.cs"), "GetClubMembers");
            Assert.False(Fields.IsMatch(body) || Regex.IsMatch(body, "NextOfKin", RegexOptions.IgnoreCase),
                "ClubController.GetClubMembers läses av ALLA inloggade medlemmar — där får inga anhörig- eller målsmansuppgifter finnas.");
        }

        [Fact]
        public void Tävlingens_medlemslistor_och_skyttekortets_vanliga_svar_bär_inga_anhörigsuppgifter()
        {
            var root = SiteRoot();
            foreach (var (file, method) in new[]
            {
                ("CompetitionController.cs", "GetClubMembers"),
                ("CompetitionController.cs", "GetMemberDetails"),
                ("RegistrationAdminController.cs", "GetShooterInfo"),
                ("ClubAdminController.cs", "GetClubMembers"),
                ("ClubAdminController.cs", "GetClubMembersForClubAdmin"),
            })
            {
                var body = MethodBody(Path.Combine(root, "Controllers", file), method);
                Assert.False(Fields.IsMatch(body), $"{file}:{method} bär anhörig/målsman. De hämtas bara via GetShooterNextOfKin/GetMemberNextOfKin.");
            }
        }

        /// <summary>Texten från metodens namn till den klammer som stänger den.</summary>
        internal static string MethodBody(string file, string method)
        {
            var text = File.ReadAllText(file);
            var m = Regex.Match(text, @"Task<IActionResult>\s+" + Regex.Escape(method) + @"\s*\(");
            Assert.True(m.Success, $"Hittade inte {method} i {file}");
            var open = text.IndexOf('{', m.Index);
            Assert.True(open > 0, $"Hittade inte metodens kropp för {method}");
            var depth = 0;
            for (var i = open; i < text.Length; i++)
            {
                if (text[i] == '{') depth++;
                else if (text[i] == '}' && --depth == 0) return text.Substring(m.Index, i - m.Index + 1);
            }
            throw new InvalidOperationException($"Omatchade klamrar i {method}");
        }

        private static IEnumerable<string> SourceFiles(string root)
        {
            var stack = new Stack<string>();
            stack.Push(root);
            while (stack.Count > 0)
            {
                var dir = stack.Pop();
                foreach (var sub in Directory.GetDirectories(dir))
                    if (!SkipDirectories.Contains(Path.GetFileName(sub), StringComparer.OrdinalIgnoreCase))
                        stack.Push(sub);
                foreach (var f in Directory.GetFiles(dir))
                    if (f.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".cshtml", StringComparison.OrdinalIgnoreCase)
                        || f.EndsWith(".js", StringComparison.OrdinalIgnoreCase))
                        yield return f;
            }
        }

        private static string SiteRoot([CallerFilePath] string thisFile = "")
        {
            var src = Path.GetDirectoryName(Path.GetDirectoryName(thisFile))!;
            var site = Path.Combine(src, "HpskSite");
            Assert.True(Directory.Exists(site), $"Site source not found at {site}");
            return site;
        }
    }
}
