using System.Reflection;
using HpskSite.Models;
using HpskSite.Services;
using HpskSite.Services.Chat;
using HpskSite.Services.SitePages;
using HpskSite.Services.Suggestions;
using Microsoft.Data.SqlClient;
using NPoco;
using Xunit;

namespace HpskSite.Tests
{
    /// <summary>
    /// Förslagslistan (/forslag, 2026-12-08): reglerna som rena funktioner. Varje påstående har en motsats i samma test så att det kan falla.
    /// </summary>
    public class SuggestionRulesTests
    {
        [Fact]
        public void Bara_inloggade_som_fyllt_18_får_använda_sidan_och_allt_annat_faller_stängt()
        {
            Assert.True(SuggestionRules.CanUse(true, SuggestionRules.AccessFor(ChatAgeStatus.Adult)));
            Assert.False(SuggestionRules.CanUse(false, SuggestionRules.AccessFor(ChatAgeStatus.Adult)));       // utloggad ser ingenting
            Assert.False(SuggestionRules.CanUse(true, SuggestionRules.AccessFor(ChatAgeStatus.Minor)));        // under 18
            Assert.False(SuggestionRules.CanUse(true, SuggestionRules.AccessFor(ChatAgeStatus.Missing)));      // okänd ålder faller stängt
            Assert.False(SuggestionRules.CanUse(true, SuggestionRules.AccessFor(ChatAgeStatus.Invalid)));
        }

        [Fact]
        public void Statusorden_och_nycklarna_hänger_ihop_och_nycklarna_är_ASCII()
        {
            Assert.Equal(new[] { "new", "considering", "planned", "built", "rejected" }, SuggestionRules.Statuses);
            Assert.Equal("Nytt", SuggestionRules.Label("new"));
            Assert.Equal("Vi tittar på det", SuggestionRules.Label("considering"));
            Assert.Equal("Planerat", SuggestionRules.Label("planned"));
            Assert.Equal("Byggt", SuggestionRules.Label("built"));
            Assert.Equal("Inte aktuellt", SuggestionRules.Label("rejected"));
            Assert.True(SuggestionRules.IsStatus("built"));
            Assert.False(SuggestionRules.IsStatus("Byggt"));        // det svenska ordet lagras aldrig
            Assert.False(SuggestionRules.IsStatus(null));
            Assert.All(SuggestionRules.Statuses, s => Assert.True(s.All(char.IsAsciiLetterLower)));
        }

        [Fact]
        public void Bara_sajtadmin_sätter_status_men_nyheternas_moderator_släpper_in_klubbens_styrelse()
        {
            Assert.True(SuggestionRules.CanSetStatus(true));
            Assert.False(SuggestionRules.CanSetStatus(false));
            // Fällan: SiteCommentRules.CanModerate släpper in klubbens administratör och styrelse. Den får aldrig styra förslagens status.
            var board = new SiteViewer(LoggedIn: true, IsOwnerMember: true, IsOwnerBoard: true, IsOwnerAdmin: false);
            Assert.True(SiteCommentRules.CanModerate(board, false));
            // CanSetStatus tar bara ett enda sant/falskt: "är sajtadmin". Den kan inte matas med ett SiteViewer, så en klubbstyrelse eller klubbadmin kan aldrig råka släppas in.
            Assert.Equal(new[] { typeof(bool) }, typeof(SuggestionRules).GetMethod(nameof(SuggestionRules.CanSetStatus))!.GetParameters().Select(p => p.ParameterType).ToArray());
        }

        [Fact]
        public void Statusbyte_kräver_ny_status_och_motivering_för_Inte_aktuellt()
        {
            Assert.Null(SuggestionRules.CheckStatusChange("new", "considering", null));
            Assert.Null(SuggestionRules.CheckStatusChange("planned", "built", "  "));
            Assert.NotNull(SuggestionRules.CheckStatusChange("new", "new", null));                 // samma status är inget byte
            Assert.NotNull(SuggestionRules.CheckStatusChange("new", "klart", null));              // okänd status
            Assert.NotNull(SuggestionRules.CheckStatusChange("new", "rejected", null));           // motivering saknas
            Assert.NotNull(SuggestionRules.CheckStatusChange("new", "rejected", "   "));
            Assert.Null(SuggestionRules.CheckStatusChange("new", "rejected", "Täcks av Enkel klubbtävling."));
        }

        [Fact]
        public void Röstning_och_kommentarer_är_öppna_bara_på_öppna_synliga_förslag()
        {
            foreach (var open in new[] { "new", "considering", "planned" })
            {
                Assert.True(SuggestionRules.CanVote(open, hidden: false, merged: false));
                Assert.True(SuggestionRules.CanComment(open, false, false));
            }
            foreach (var closed in new[] { "built", "rejected" })
            {
                Assert.False(SuggestionRules.CanVote(closed, false, false));
                Assert.False(SuggestionRules.CanComment(closed, false, false));
            }
            Assert.False(SuggestionRules.CanVote("new", hidden: true, merged: false));
            Assert.False(SuggestionRules.CanVote("new", hidden: false, merged: true));
            Assert.False(SuggestionRules.CanComment("new", true, false));
        }

        [Fact]
        public void Författaren_ändrar_i_15_minuter_men_aldrig_efter_att_någon_annan_röstat_eller_kommenterat()
        {
            var created = new DateTime(2026, 12, 8, 10, 0, 0);
            Assert.True(SuggestionRules.CanEdit(true, created, created.AddMinutes(14), othersEngaged: false));
            Assert.False(SuggestionRules.CanEdit(true, created, created.AddMinutes(16), othersEngaged: false));   // för sent
            Assert.False(SuggestionRules.CanEdit(true, created, created.AddMinutes(5), othersEngaged: true));     // lockbetet: röster har samlats
            Assert.False(SuggestionRules.CanEdit(false, created, created.AddMinutes(5), othersEngaged: false));   // inte din
        }

        [Fact]
        public void Förslagsställarens_namn_visas_bara_för_dem_som_får_se_det()
        {
            // Utan kryss (anonymt): andra ser "Utan namn"; författaren och administratören ser namnet.
            Assert.Equal("Utan namn", SuggestionRules.ProposerName(true, viewerIsSiteAdmin: false, viewerIsAuthor: false, "Anna Svensson").Display);
            Assert.Equal("Anna Svensson", SuggestionRules.ProposerName(true, true, false, "Anna Svensson").Display);
            Assert.True(SuggestionRules.ProposerName(true, true, false, "Anna Svensson").HiddenFromOthers);
            Assert.Equal("Anna Svensson", SuggestionRules.ProposerName(true, false, true, "Anna Svensson").Display);
            // Med kryss: alla ser namnet.
            Assert.Equal("Anna Svensson", SuggestionRules.ProposerName(false, false, false, "Anna Svensson").Display);
            Assert.False(SuggestionRules.ProposerName(false, false, false, "Anna Svensson").HiddenFromOthers);
            // En medlem som inte finns längre.
            Assert.Equal("Tidigare medlem", SuggestionRules.ProposerName(false, false, false, null).Display);
            Assert.Equal("Tidigare medlem", SuggestionRules.ProposerName(false, false, false, "  ").Display);
            // Ett anonymt förslag vars namn saknas visar aldrig namnet för en vanlig tittare.
            Assert.Equal("Utan namn", SuggestionRules.ProposerName(true, false, false, null).Display);
        }

        [Fact]
        public void Förslagsställarens_kommentar_på_ett_anonymt_förslag_visas_utan_namn_och_märket_avslöjar_inte()
        {
            // Märket "förslagsställare" skulle avslöja författaren: på ett anonymt förslag står det "Förslagsställaren", aldrig namnet.
            var other = SuggestionRules.CommenterName(isSuggestionAuthor: true, suggestionIsAnonymous: true, viewerIsSiteAdmin: false, viewerIsThisAuthor: false, "Anna Svensson", memberGone: false);
            Assert.Equal("Förslagsställaren", other.Display);
            Assert.DoesNotContain("Anna", other.Display);
            Assert.Equal("Anna Svensson", SuggestionRules.CommenterName(true, true, true, false, "Anna Svensson", false).Display);     // administratören ser
            Assert.Equal("Anna Svensson", SuggestionRules.CommenterName(true, true, false, true, "Anna Svensson", false).Display);     // och författaren själv
            // På ett förslag MED namn är det inget att dölja.
            Assert.Equal("Anna Svensson", SuggestionRules.CommenterName(true, false, false, false, "Anna Svensson", false).Display);
            // En annan kommentator visas med namn, och en borttagen medlem som "Tidigare medlem".
            Assert.Equal("Erik Lund", SuggestionRules.CommenterName(false, true, false, false, "Erik Lund", false).Display);
            Assert.Equal("Tidigare medlem", SuggestionRules.CommenterName(false, false, false, false, "Erik Lund", memberGone: true).Display);
        }

        [Fact]
        public void Initialerna_avslöjar_inget_när_namnet_är_dolt()
        {
            Assert.Equal("AS", SuggestionRules.Initials("Anna Svensson", true));
            Assert.Equal("E", SuggestionRules.Initials("Erik", true));
            Assert.Equal("?", SuggestionRules.Initials("Förslagsställaren", false));
            Assert.Equal("?", SuggestionRules.Initials("", true));
        }

        [Fact]
        public void Notiser_går_till_författaren_vid_varje_byte_och_till_röstarna_bara_när_förslaget_avgörs()
        {
            Assert.Equal(new SuggestionRules.NoticePlan(5, false), SuggestionRules.PlanNotices("considering", 5, actorMemberId: 1));
            Assert.Equal(new SuggestionRules.NoticePlan(5, false), SuggestionRules.PlanNotices("planned", 5, 1));
            Assert.Equal(new SuggestionRules.NoticePlan(5, true), SuggestionRules.PlanNotices("built", 5, 1));
            Assert.Equal(new SuggestionRules.NoticePlan(5, true), SuggestionRules.PlanNotices("rejected", 5, 1));
            Assert.Null(SuggestionRules.PlanNotices("built", 1, actorMemberId: 1).AuthorMemberId);       // aktören får aldrig en notis om sin egen ändring
            Assert.Null(SuggestionRules.PlanNotices("built", null, 1).AuthorMemberId);                   // en författare som gallrats
        }

        [Fact]
        public void Sammanslagning_vägrar_sig_själv_redan_sammanslagna_och_dolda()
        {
            Assert.Null(SuggestionRules.CheckMerge(1, 2, false, false, false, false));
            Assert.NotNull(SuggestionRules.CheckMerge(1, 1, false, false, false, false));
            Assert.NotNull(SuggestionRules.CheckMerge(1, 2, sourceMerged: true, targetMerged: false, false, false));
            Assert.NotNull(SuggestionRules.CheckMerge(1, 2, false, targetMerged: true, false, false));      // målet är redan sammanslaget: välj det som är kvar
            Assert.NotNull(SuggestionRules.CheckMerge(1, 2, false, false, sourceHidden: true, false));
            Assert.NotNull(SuggestionRules.CheckMerge(1, 2, false, false, false, targetHidden: true));
        }

        [Fact]
        public void Rubrik_beskrivning_och_motivering_rensas_och_prövas()
        {
            Assert.Equal("Visa resultat i Mitt", SuggestionRules.ValidateTitle("  Visa   resultat\ni  Mitt ").Title);   // en rad, blanksteg ihopklämda
            Assert.Equal("Rubrik", SuggestionRules.ValidateTitle("Ru‮brik").Title);                                      // dolda riktningstecken bort
            Assert.NotNull(SuggestionRules.ValidateTitle("ab").Error);                                                    // för kort
            Assert.NotNull(SuggestionRules.ValidateTitle("").Error);
            Assert.NotNull(SuggestionRules.ValidateTitle(new string('a', SuggestionRules.TitleMax + 1)).Error);
            Assert.Null(SuggestionRules.ValidateTitle(new string('a', SuggestionRules.TitleMax)).Error);                  // taket själv är tillåtet

            Assert.Equal("Rad ett\n\nrad två", SuggestionRules.ValidateBody("Rad ett\n\n\n\nrad två").Body);                // radbrytningar kvar, högst två i rad
            Assert.Contains("Beskrivningen", SuggestionRules.ValidateBody(new string('x', SuggestionRules.BodyMax + 1)).Error);
            Assert.NotNull(SuggestionRules.ValidateBody("   ").Error);

            var empty = SuggestionRules.ValidateNote("  ");                                                               // tom anteckning får saknas (CheckStatusChange avgör)
            Assert.Null(empty.Note); Assert.Null(empty.Error);
            Assert.Equal("Täcks av annat.", SuggestionRules.ValidateNote(" Täcks av annat. ").Note);
            Assert.NotNull(SuggestionRules.ValidateNote(new string('n', SuggestionRules.NoteMax + 1)).Error);
        }

        [Fact]
        public void Sökningen_delar_i_ord_kapar_ändelser_och_escapar_jokertecken()
        {
            Assert.Equal(new[] { "träningsmatch" }, SuggestionRules.Tokenize("träningsmatcher"));        // -er kapas
            var phrase = SuggestionRules.Tokenize("Visa resultat från träningsmatcher");
            Assert.Contains("träningsmatch", phrase);
            Assert.Contains("result", phrase);                                                            // -at kapas: "resultat" och "resultaten" ger samma ord
            Assert.DoesNotContain("från", phrase);                                                        // småord bort
            Assert.Empty(SuggestionRules.Tokenize("och att det"));                                        // bara småord
            Assert.Empty(SuggestionRules.Tokenize("ab"));                                                 // för kort
            Assert.Empty(SuggestionRules.Tokenize(null));
            Assert.True(SuggestionRules.Tokenize("alpha beta gamma delta epsilon zeta eta theta").Count <= 5);
            Assert.Equal(@"50\%", SuggestionRules.EscapeLike("50%"));
            Assert.Equal(@"a\_b", SuggestionRules.EscapeLike("a_b"));
            Assert.Equal(@"\[x", SuggestionRules.EscapeLike("[x"));
            Assert.Equal(@"a\\b", SuggestionRules.EscapeLike(@"a\b"));
        }

        [Fact]
        public void Raderingsvägen_känner_till_förslagstabellerna_och_ClearSql_nämner_aldrig_medlemskolumnen()
        {
            Assert.Contains(MemberDataPurgeService.SubjectTables, t => t.Table == "SuggestionVote" && t.Column == "MemberId");
            Assert.Contains(MemberDataPurgeService.SubjectTables, t => t.Table == "SuggestionNotice" && t.Column == "MemberId");
            var cols = MemberDataPurgeService.AssignmentColumns;
            Assert.Contains(cols, c => c.Table == "Suggestion" && c.MemberColumn == "AuthorMemberId" && c.ClearSql.Contains("Body ="));            // texten töms vid raderingsbegäran
            Assert.Contains(cols, c => c.Table == "SuggestionComment" && c.MemberColumn == "AuthorMemberId" && c.ClearSql.Contains("Body ="));
            Assert.Contains(cols, c => c.Table == "SuggestionCommentReport" && c.MemberColumn == "ReporterMemberId" && c.ClearSql.Contains("Reason = NULL"));
            Assert.Contains(cols, c => c.Table == "SuggestionReport" && c.MemberColumn == "ReporterMemberId" && c.ClearSql.Contains("Reason = NULL"));
            Assert.Contains(cols, c => c.Table == "SuggestionEvent" && c.MemberColumn == "ByMemberId");
            foreach (var c in cols.Where(c => c.Table.StartsWith("Suggestion")))
                Assert.DoesNotContain(c.MemberColumn, c.ClearSql);
        }

        [Fact]
        public void Vymodellerna_bär_aldrig_en_medlems_id_eller_e_post()
        {
            // Spärrtest: en ny egenskap som heter MemberId/UserId/Email i en vymodell fäller bygget. Servern avgör namnet innan modellen byggs; ett id i modellen vore en läcka i en ny vy.
            var types = typeof(SuggestionCardModel).Assembly.GetTypes().Where(t => t.Namespace == "HpskSite.Models" && t.IsPublic && t.Name.StartsWith("Suggestion") && t.Name.EndsWith("Model"));
            Assert.NotEmpty(types);
            foreach (var t in types)
                foreach (var p in t.GetProperties(BindingFlags.Public | BindingFlags.Instance))
                    Assert.False(System.Text.RegularExpressions.Regex.IsMatch(p.Name, "MemberId|UserId|Email|PersonNumber|Personnummer", System.Text.RegularExpressions.RegexOptions.IgnoreCase), t.Name + "." + p.Name + " får inte finnas i en vymodell.");
        }
    }

    public class SuggestionMailTextTests
    {
        [Fact]
        public void Mejltexten_kodar_det_människor_skrivit_och_nämner_inga_andra_medlemmar()
        {
            var line = SuggestionMailText.Line("<b>Hej</b> & co", "status", "rejected", "Täcks av <i>annat</i>.", isAuthor: true);
            Assert.DoesNotContain("<b>Hej</b>", line);                       // rubriken är kodad
            Assert.Contains("&lt;b&gt;Hej&lt;/b&gt; &amp; co", line);
            Assert.Contains("&lt;i&gt;annat&lt;/i&gt;", line);               // motiveringen är kodad
            Assert.Contains("Ditt förslag", line);
            Assert.Contains("Inte aktuellt", line);
            var voter = SuggestionMailText.Line("X", "status", "built", null, isAuthor: false);
            Assert.Contains("Förslaget du röstat på", voter);
            Assert.Contains("Byggt", voter);
            Assert.DoesNotContain("<em>", voter);                            // ingen motivering ger ingen tom rad
            Assert.Contains("slagits ihop", SuggestionMailText.Line("X", "merged", null, null, true));
        }
    }

    /// <summary>GDPR-kartan mot den riktiga databasen: varje …MemberId-kolumn i en Suggestion-tabell ska stå i kartan, härlett ur schemat (en hårdkodad lista kan inte falla).</summary>
    [Collection(SiteSqlCollection.Name)]
    public class SuggestionGdprMapSchemaTests
    {
        private static List<string> Tables(SiteSqlFixture f) => f.Db.Fetch<string>("SELECT TABLE_NAME FROM INFORMATION_SCHEMA.TABLES WHERE TABLE_SCHEMA = 'dbo' AND TABLE_TYPE = 'BASE TABLE' AND TABLE_NAME LIKE 'Suggestion%'");

        [SqlFact]
        public void Tabellerna_harleds_ur_schemat_och_varje_medlemskolumn_finns_i_kartan()
        {
            using var f = new SiteSqlFixture();
            var tables = Tables(f);
            foreach (var must in new[] { "Suggestion", "SuggestionVote", "SuggestionComment", "SuggestionNotice", "SuggestionEvent" }) Assert.Contains(must, tables);
            var cols = f.Db.Fetch<(string T, string C)>("SELECT TABLE_NAME, COLUMN_NAME FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_SCHEMA = 'dbo' AND TABLE_NAME LIKE 'Suggestion%' AND COLUMN_NAME LIKE '%MemberId'");
            var mapped = MemberDataPurgeService.SubjectTables
                .Concat(MemberDataPurgeService.AssignmentColumns.Select(a => (a.Table, Column: a.MemberColumn)))
                .Select(x => (x.Table.ToLowerInvariant(), x.Column.ToLowerInvariant())).ToHashSet();
            Assert.NotEmpty(cols);
            var missing = cols.Where(c => !mapped.Contains((c.T.ToLowerInvariant(), c.C.ToLowerInvariant()))).Select(c => c.T + "." + c.C).ToList();
            Assert.True(missing.Count == 0, "Medlemskolumner som saknas i GDPR-kartan: " + string.Join(", ", missing));
        }

        [SqlFact]
        public void Startvaktens_lista_är_lika_med_tabellerna_och_alla_kartrader_pekar_på_riktiga_kolumner()
        {
            using var f = new SiteSqlFixture();
            var derived = Tables(f).Select(t => "dbo." + t).OrderBy(t => t, StringComparer.OrdinalIgnoreCase).ToList();
            Assert.Equal(derived, SuggestionSchemaGuardHostedService.RequiredTables.OrderBy(t => t, StringComparer.OrdinalIgnoreCase).ToList());
            var missingTables = SuggestionSchemaGuardHostedService.MissingTables(t => f.Db.ExecuteScalar<int>("SELECT CASE WHEN OBJECT_ID(@0) IS NULL THEN 0 ELSE 1 END", t) == 1);
            Assert.True(missingTables.Count == 0, "Saknas i dev: " + string.Join(", ", missingTables));
            var missingIx = SuggestionSchemaGuardHostedService.MissingIndexes((t, i) => f.Db.ExecuteScalar<int>("SELECT COUNT(*) FROM sys.indexes WHERE name = @1 AND object_id = OBJECT_ID(@0)", t, i) > 0);
            Assert.True(missingIx.Count == 0, "Unika index som saknas: " + string.Join(", ", missingIx));

            var real = f.Db.Fetch<(string T, string C)>("SELECT TABLE_NAME, COLUMN_NAME FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_SCHEMA = 'dbo'").Select(x => (x.T.ToLowerInvariant(), x.C.ToLowerInvariant())).ToHashSet();
            var bad = MemberDataPurgeService.SubjectTables.Concat(MemberDataPurgeService.AssignmentColumns.Select(a => (a.Table, Column: a.MemberColumn)))
                .Where(x => x.Table.StartsWith("Suggestion")).Where(x => !real.Contains((x.Table.ToLowerInvariant(), x.Column.ToLowerInvariant()))).Select(x => x.Table + "." + x.Column).ToList();
            Assert.True(bad.Count == 0, "Kartrader utan kolumn: " + string.Join(", ", bad));
        }
    }

    /// <summary>SQL-lagret mot dev-databasen (HPSK_TEST_SQL, migreringen <c>create-suggestion-tables.sql</c>) i en transaktion som alltid rullas tillbaka. Påhittade medlems-id 990300+.</summary>
    [Collection(SiteSqlCollection.Name)]
    public class SuggestionStoreTests
    {
        private const int Anna = 990301, Erik = 990302, Maria = 990303, Admin = 990399;
        private static readonly DateTime T0 = new(2026, 12, 8, 10, 0, 0);

        private static int Make(IDatabase db, int author = Anna, string title = "Träningsmatcher i Mitt", bool anonymous = true, DateTime? at = null)
        {
            var (r, id) = SuggestionStore.Create(db, author, title, "Beskrivning", anonymous, at ?? T0);
            Assert.Equal(SuggestionCreateResult.Ok, r);
            return id;
        }

        private static SuggestionRow Row(IDatabase db, int id, int viewer = Anna, bool admin = false) => SuggestionStore.Get(db, id, viewer, admin)!;

        [SqlFact]
        public void Nytt_förslag_får_författarens_egen_röst_och_en_första_rad_på_tidslinjen()
        {
            using var f = new SiteSqlFixture();
            var id = Make(f.Db);
            Assert.Equal(1, SuggestionStore.VoteCount(f.Db, id));
            Assert.True(SuggestionStore.HasVoted(f.Db, Anna, id));
            Assert.False(SuggestionStore.HasVoted(f.Db, Erik, id));
            Assert.Equal("new", Row(f.Db, id).Status);
            Assert.True(Row(f.Db, id).IsAnonymous);
            Assert.Equal(new[] { "created" }, SuggestionStore.Events(f.Db, id, admin: false).Select(e => e.Kind).ToArray());
        }

        [SqlFact]
        public void Taken_för_nya_förslag_sitter_i_INSERT_satsen_tre_per_dygn_och_tio_öppna()
        {
            using var f = new SiteSqlFixture();
            for (var i = 0; i < 3; i++) Make(f.Db, title: "Förslag " + i, at: T0.AddMinutes(i));
            Assert.Equal(SuggestionCreateResult.TooManyToday, SuggestionStore.Create(f.Db, Anna, "Fjärde", "x", true, T0.AddMinutes(10)).Result);
            Assert.Equal(SuggestionCreateResult.Ok, SuggestionStore.Create(f.Db, Erik, "Någon annan", "x", true, T0.AddMinutes(10)).Result);      // taket är per medlem
            Assert.Equal(SuggestionCreateResult.Ok, SuggestionStore.Create(f.Db, Anna, "Dagen efter", "x", true, T0.AddDays(2)).Result);              // ett dygn senare går det igen

            // Tio öppna: med två dagar emellan hamnar inget under dygnstaket.
            // (Samma transaktion: en andra anslutning skulle blockeras av den första transaktionens olåsta rader.)
            for (var i = 0; i < 10; i++) Make(f.Db, Maria, "Öppet " + i, at: T0.AddDays(i * 2));
            Assert.Equal(SuggestionCreateResult.TooManyOpen, SuggestionStore.Create(f.Db, Maria, "Elfte", "x", true, T0.AddDays(30)).Result);
        }

        [SqlFact]
        public void En_röst_per_medlem_och_dubbelklick_ändrar_inget()
        {
            using var f = new SiteSqlFixture();
            var id = Make(f.Db);
            Assert.Equal(SuggestionVoteResult.Ok, SuggestionStore.Vote(f.Db, Erik, id, T0));
            Assert.Equal(SuggestionVoteResult.Ok, SuggestionStore.Vote(f.Db, Erik, id, T0));       // dubbelklick
            Assert.Equal(2, SuggestionStore.VoteCount(f.Db, id));                                   // Anna (författaren) + Erik, aldrig tre
            SuggestionStore.Unvote(f.Db, Erik, id);
            Assert.Equal(1, SuggestionStore.VoteCount(f.Db, id));
            Assert.True(SuggestionStore.HasVoted(f.Db, Anna, id));                                  // bara den egna raden togs bort
            Assert.Throws<SqlException>(() => f.Db.Execute("INSERT INTO dbo.SuggestionVote (SuggestionId, MemberId) VALUES (@0, @1)", id, Anna));   // det unika indexet är domaren
        }

        [SqlFact]
        public void Röst_går_bara_på_öppna_synliga_förslag_och_villkoret_sitter_i_satsen()
        {
            using var f = new SiteSqlFixture();
            var id = Make(f.Db);
            Assert.True(SuggestionStore.SetStatus(f.Db, id, "new", "built", null, Admin, T0) == SuggestionChangeResult.Ok);
            Assert.Equal(SuggestionVoteResult.Closed, SuggestionStore.Vote(f.Db, Erik, id, T0));    // Byggt är avgjort
            var id2 = Make(f.Db, title: "Ett till", at: T0.AddDays(2));
            Assert.True(SuggestionStore.Hide(f.Db, id2, null, Admin, T0));
            Assert.Equal(SuggestionVoteResult.Closed, SuggestionStore.Vote(f.Db, Erik, id2, T0));  // dolt
            Assert.Equal(SuggestionVoteResult.Closed, SuggestionStore.Vote(f.Db, Erik, 987654321, T0));   // finns inte
        }

        [SqlFact]
        public void En_röst_vars_medlem_saknas_räknas_ändå()
        {
            // Stefan 2026-12-08: efter en kontosammanslagning kan en röst peka på en medlem som inte finns. Den räknas, för räknaren är COUNT över raderna.
            using var f = new SiteSqlFixture();
            var id = Make(f.Db);
            f.Db.Execute("INSERT INTO dbo.SuggestionVote (SuggestionId, MemberId) VALUES (@0, @1)", id, 2147483000);   // ingen sådan medlem
            Assert.Equal(2, SuggestionStore.VoteCount(f.Db, id));
            Assert.Equal(2, Row(f.Db, id).VoteCount);
        }

        [SqlFact]
        public void Statusbyte_är_ett_villkorat_UPDATE_med_notiser_i_samma_transaktion()
        {
            using var f = new SiteSqlFixture();
            var id = Make(f.Db);
            SuggestionStore.Vote(f.Db, Erik, id, T0);
            SuggestionStore.Vote(f.Db, Maria, id, T0);
            // Fel förväntad status = konflikt: två flikar hos administratören ger en vinnare.
            Assert.Equal(SuggestionChangeResult.Conflict, SuggestionStore.SetStatus(f.Db, id, "planned", "considering", null, Admin, T0));
            Assert.Equal(SuggestionChangeResult.NotFound, SuggestionStore.SetStatus(f.Db, 987654321, "new", "considering", null, Admin, T0));
            // Mellanstatus: bara författaren får en notis.
            Assert.Equal(SuggestionChangeResult.Ok, SuggestionStore.SetStatus(f.Db, id, "new", "considering", null, Admin, T0));
            var n1 = f.Db.Fetch<(int MemberId, string Reason, int MailState)>("SELECT MemberId, Reason, CAST(MailState AS INT) AS MailState FROM dbo.SuggestionNotice WHERE SuggestionId = @0", id);
            Assert.Equal(new[] { (Anna, "author", 1) }, n1.ToArray());
            // Avgjort: författaren OCH röstarna (men inte aktören), och den äldre oskickade notisen ersätts.
            Assert.Equal(SuggestionChangeResult.Ok, SuggestionStore.SetStatus(f.Db, id, "considering", "built", null, Admin, T0.AddHours(1)));
            var n2 = f.Db.Fetch<(int MemberId, string Reason, int MailState, int EventId)>("SELECT MemberId, Reason, CAST(MailState AS INT) AS MailState, EventId FROM dbo.SuggestionNotice WHERE SuggestionId = @0 ORDER BY Id", id);
            Assert.Equal(new[] { Anna, Erik, Maria }.OrderBy(x => x), n2.Where(n => n.MailState == 1).Select(n => n.MemberId).OrderBy(x => x));
            Assert.Equal(1, n2.Count(n => n.MailState == 3));                                       // den första notisen är ersatt
            Assert.DoesNotContain(n2, n => n.MemberId == Admin);
            Assert.Equal("built", Row(f.Db, id).Status);
            // Tidslinjen: skapad, två statusbyten.
            Assert.Equal(new[] { "status", "status", "created" }, SuggestionStore.Events(f.Db, id, false).Select(e => e.Kind).ToArray());
        }

        [SqlFact]
        public void Inte_aktuellt_utan_motivering_stoppas_även_av_databasen()
        {
            using var f = new SiteSqlFixture();
            var id = Make(f.Db);
            Assert.Throws<SqlException>(() => SuggestionStore.SetStatus(f.Db, id, "new", "rejected", null, Admin, T0));   // CK_SuggestionEvent_RejectedNote
        }

        [SqlFact]
        public void Sammanslagning_flyttar_röster_utan_dubbelräkning_och_blir_en_hänvisning()
        {
            using var f = new SiteSqlFixture();
            var a = Make(f.Db, Anna, "Egen sida för träningsmatcher");
            var b = Make(f.Db, Erik, "Träningsmatcher på en sida", at: T0.AddDays(2));
            SuggestionStore.Vote(f.Db, Maria, a, T0);          // Maria röstade på båda
            SuggestionStore.Vote(f.Db, Maria, b, T0);
            Assert.NotNull(SuggestionStore.AddComment(f.Db, b, Erik, "Erik", "Kommentar på B", T0));
            var (r, error, moved) = SuggestionStore.Merge(f.Db, b, a, "Samma sak", Admin, T0.AddDays(3));
            Assert.Equal(SuggestionChangeResult.Ok, r);
            Assert.Null(error);
            Assert.Equal(1, moved);                                                                   // Erik flyttades; Maria fanns redan på A
            Assert.Equal(3, SuggestionStore.VoteCount(f.Db, a));                                      // Anna, Maria, Erik: aldrig fyra
            Assert.Equal(0, SuggestionStore.VoteCount(f.Db, b));
            Assert.Equal(a, Row(f.Db, b, admin: true).MergedIntoId);
            Assert.Equal(1, SuggestionStore.ListComments(f.Db, a, admin: false, 0, 50).Total);       // diskussionen följde med
            Assert.DoesNotContain(SuggestionStore.List(f.Db, Anna, false, null, Array.Empty<string>(), true, false, 0, 50).Rows, x => x.Id == b);   // listan visar inte det sammanslagna
            // Går inte att slå in i det som redan är sammanslaget, eller i sig självt.
            Assert.Equal(SuggestionChangeResult.Refused, SuggestionStore.Merge(f.Db, a, b, null, Admin, T0).Result);
            Assert.Equal(SuggestionChangeResult.Refused, SuggestionStore.Merge(f.Db, a, a, null, Admin, T0).Result);
        }

        [SqlFact]
        public void Kedjor_plattas_ut_vid_sammanslagning()
        {
            using var f = new SiteSqlFixture();
            var a = Make(f.Db, Anna, "AAA", at: T0);
            var b = Make(f.Db, Erik, "BBB", at: T0.AddDays(2));
            var c = Make(f.Db, Maria, "CCC", at: T0.AddDays(4));
            Assert.Equal(SuggestionChangeResult.Ok, SuggestionStore.Merge(f.Db, a, b, null, Admin, T0).Result);   // A -> B
            Assert.Equal(SuggestionChangeResult.Ok, SuggestionStore.Merge(f.Db, b, c, null, Admin, T0).Result);   // B -> C: A ska nu peka på C
            Assert.Equal(c, Row(f.Db, a, admin: true).MergedIntoId);
        }

        [SqlFact]
        public void Dolt_förslag_finns_bara_för_administratören()
        {
            using var f = new SiteSqlFixture();
            var id = Make(f.Db);
            Assert.True(SuggestionStore.Hide(f.Db, id, "Olämpligt", Admin, T0));
            Assert.False(SuggestionStore.Hide(f.Db, id, null, Admin, T0));                        // redan dolt
            Assert.Null(SuggestionStore.Get(f.Db, id, Erik, admin: false));                       // medlemmen: finns inte
            Assert.NotNull(SuggestionStore.Get(f.Db, id, Admin, admin: true));
            Assert.DoesNotContain(SuggestionStore.List(f.Db, Erik, false, null, Array.Empty<string>(), true, false, 0, 50).Rows, x => x.Id == id);
            Assert.Contains(SuggestionStore.List(f.Db, Admin, true, null, Array.Empty<string>(), true, false, 0, 50).Rows, x => x.Id == id);
            Assert.DoesNotContain(SuggestionStore.Events(f.Db, id, admin: false), e => e.Kind == "hidden");   // den interna händelsen syns inte för medlemmar
            Assert.Contains(SuggestionStore.Events(f.Db, id, admin: true), e => e.Kind == "hidden");
            Assert.True(SuggestionStore.Unhide(f.Db, id, Admin, T0));
            Assert.NotNull(SuggestionStore.Get(f.Db, id, Erik, false));
        }

        [SqlFact]
        public void Kommentarer_ändras_och_tas_bort_bara_av_sin_skribent_inom_förslaget_och_inom_15_minuter()
        {
            using var f = new SiteSqlFixture();
            var s1 = Make(f.Db, Anna, "Första");
            var s2 = Make(f.Db, Erik, "Andra", at: T0.AddDays(2));
            var c = SuggestionStore.AddComment(f.Db, s1, Anna, "Anna", "Min kommentar", T0)!.Value;
            Assert.False(SuggestionStore.EditComment(f.Db, c, s1, Erik, "Kapad", T0.AddMinutes(1)));           // någon annans kommentar
            Assert.False(SuggestionStore.EditComment(f.Db, c, s2, Anna, "Fel förslag", T0.AddMinutes(1)));     // IDOR: rätt kommentar, fel förslag
            Assert.True(SuggestionStore.EditComment(f.Db, c, s1, Anna, "Ändrad", T0.AddMinutes(14)));
            Assert.False(SuggestionStore.EditComment(f.Db, c, s1, Anna, "För sent", T0.AddMinutes(16)));
            Assert.False(SuggestionStore.SoftDelete(f.Db, c, s2, Erik, onlyAuthorId: Erik, T0));               // fel förslag
            Assert.False(SuggestionStore.SoftDelete(f.Db, c, s1, Erik, onlyAuthorId: Erik, T0));               // inte hans
            Assert.True(SuggestionStore.SoftDelete(f.Db, c, s1, Admin, onlyAuthorId: null, T0));               // administratören (null = alla)
            // Raderad: administratören ser texten, andra ser en markering utan text och namn.
            var forMember = SuggestionStore.ListComments(f.Db, s1, admin: false, 0, 50).Rows.Single();
            Assert.Equal("", forMember.Body); Assert.Equal("", forMember.AuthorName); Assert.Null(forMember.AuthorMemberId);
            Assert.Equal("Ändrad", SuggestionStore.ListComments(f.Db, s1, admin: true, 0, 50).Rows.Single().Body);
            Assert.True(SuggestionStore.RestoreComment(f.Db, c, s1, T0.AddDays(1)));
            Assert.False(SuggestionStore.SoftDelete(f.Db, c, s1, Admin, null, T0) && SuggestionStore.RestoreComment(f.Db, c, s1, T0.AddDays(40)));   // 30 dagar
        }

        [SqlFact]
        public void Kommentarer_tas_inte_emot_på_avgjorda_dolda_eller_sammanslagna_förslag()
        {
            using var f = new SiteSqlFixture();
            var open = Make(f.Db);
            Assert.NotNull(SuggestionStore.AddComment(f.Db, open, Erik, "Erik", "Hej", T0));
            SuggestionStore.SetStatus(f.Db, open, "new", "rejected", "Inte aktuellt", Admin, T0);
            Assert.Null(SuggestionStore.AddComment(f.Db, open, Erik, "Erik", "Sent", T0));
            var hidden = Make(f.Db, title: "Dolt", at: T0.AddDays(2));
            SuggestionStore.Hide(f.Db, hidden, null, Admin, T0);
            Assert.Null(SuggestionStore.AddComment(f.Db, hidden, Erik, "Erik", "Hej", T0));
        }

        [SqlFact]
        public void Förslagsställarens_kommentar_märks_i_raden_men_visas_utan_namn_via_reglerna()
        {
            using var f = new SiteSqlFixture();
            var id = Make(f.Db, Anna, anonymous: true);
            SuggestionStore.AddComment(f.Db, id, Anna, "Anna Svensson", "Tack!", T0);
            SuggestionStore.AddComment(f.Db, id, Erik, "Erik Lund", "Håller med", T0);
            var rows = SuggestionStore.ListComments(f.Db, id, admin: false, 0, 50).Rows;
            Assert.True(rows[0].IsAuthorOfSuggestion);
            Assert.False(rows[1].IsAuthorOfSuggestion);
            var shown = SuggestionRules.CommenterName(rows[0].IsAuthorOfSuggestion, Row(f.Db, id).IsAnonymous, viewerIsSiteAdmin: false, viewerIsThisAuthor: false, rows[0].AuthorName, memberGone: false);
            Assert.Equal("Förslagsställaren", shown.Display);
        }

        [SqlFact]
        public void Anmälan_går_inte_på_det_egna_och_bara_en_gång_per_person()
        {
            using var f = new SiteSqlFixture();
            var id = Make(f.Db, Anna);
            var c = SuggestionStore.AddComment(f.Db, id, Erik, "Erik", "Text", T0)!.Value;
            Assert.False(SuggestionStore.ReportComment(f.Db, c, id, Erik, null, T0));       // inte den egna
            Assert.True(SuggestionStore.ReportComment(f.Db, c, id, Maria, "Olämplig", T0));
            Assert.False(SuggestionStore.ReportComment(f.Db, c, id, Maria, null, T0));      // en gång per person (unikt index)
            Assert.False(SuggestionStore.ReportComment(f.Db, c, id + 1, Anna, null, T0));   // fel förslag
            Assert.False(SuggestionStore.ReportSuggestion(f.Db, id, Anna, null, T0));       // inte det egna förslaget
            Assert.True(SuggestionStore.ReportSuggestion(f.Db, id, Erik, null, T0));
            Assert.False(SuggestionStore.ReportSuggestion(f.Db, id, Erik, null, T0));
            Assert.Equal(2, Row(f.Db, id, Admin, admin: true).OpenReports);                 // en på förslaget, en på kommentaren
            Assert.Equal(0, Row(f.Db, id, Erik, admin: false).OpenReports);                 // medlemmar ser aldrig antalet
        }

        [SqlFact]
        public void Författaren_ändrar_texten_bara_i_15_minuter_och_inte_efter_att_andra_röstat()
        {
            using var f = new SiteSqlFixture();
            var id = Make(f.Db, Anna);
            Assert.False(SuggestionStore.EditText(f.Db, id, Erik, "Kapad", "x", T0.AddMinutes(1)));      // inte hans
            Assert.True(SuggestionStore.EditText(f.Db, id, Anna, "Bättre rubrik", "Ny text", T0.AddMinutes(5)));
            Assert.Equal("Bättre rubrik", Row(f.Db, id).Title);
            SuggestionStore.Vote(f.Db, Erik, id, T0);
            Assert.False(SuggestionStore.EditText(f.Db, id, Anna, "Bytt efter röster", "x", T0.AddMinutes(6)));   // lockbetet
            var id2 = Make(f.Db, Anna, "Sent", at: T0.AddDays(2));
            Assert.False(SuggestionStore.EditText(f.Db, id2, Anna, "För sent", "x", T0.AddDays(2).AddMinutes(16)));
        }

        [SqlFact]
        public void Sökningen_är_accent_okänslig_tar_med_avgjorda_och_aldrig_dolda_eller_sammanslagna()
        {
            using var f = new SiteSqlFixture();
            var a = Make(f.Db, Anna, "Egen sida för träningsmatcher");
            var b = Make(f.Db, Erik, "Mörkt läge överallt", at: T0.AddDays(2));
            var c = Make(f.Db, Maria, "Träningsmatch i fält", at: T0.AddDays(4));
            SuggestionStore.SetStatus(f.Db, c, "new", "rejected", "Täcks av annat", Admin, T0);                 // avgjort: ska ändå hittas
            var found = SuggestionStore.Similar(f.Db, SuggestionRules.Tokenize("traningsmatcher"), 5).Select(x => x.Id).ToList();   // utan å/ä
            Assert.Contains(a, found);
            Assert.Contains(c, found);
            Assert.DoesNotContain(b, found);
            SuggestionStore.Hide(f.Db, a, null, Admin, T0);
            Assert.DoesNotContain(a, SuggestionStore.Similar(f.Db, SuggestionRules.Tokenize("traningsmatcher"), 5).Select(x => x.Id));   // dolt
            // Jokertecken i sökningen betyder ingenting: "%" hittar inte allt.
            Assert.Empty(SuggestionStore.Similar(f.Db, new[] { "%%%" }, 5));
            Assert.Empty(SuggestionStore.Similar(f.Db, Array.Empty<string>(), 5));
        }

        [SqlFact]
        public void Listan_sorterar_på_röster_och_filtrerar_på_status_sida_för_sida()
        {
            using var f = new SiteSqlFixture();
            var a = Make(f.Db, Anna, "Lågt", at: T0);
            var b = Make(f.Db, Erik, "Högt", at: T0.AddDays(2));
            SuggestionStore.Vote(f.Db, Anna, b, T0); SuggestionStore.Vote(f.Db, Maria, b, T0);
            var top = SuggestionStore.List(f.Db, Anna, false, null, Array.Empty<string>(), true, false, 0, 50).Rows.Select(r => r.Id).Where(id => id == a || id == b).ToList();
            Assert.Equal(new[] { b, a }, top);                                                         // flest röster först
            var latest = SuggestionStore.List(f.Db, Anna, false, null, Array.Empty<string>(), false, false, 0, 50).Rows.Select(r => r.Id).Where(id => id == a || id == b).ToList();
            Assert.Equal(new[] { b, a }, latest);                                                      // senast skapad först
            SuggestionStore.SetStatus(f.Db, a, "new", "planned", null, Admin, T0);
            Assert.Equal(new[] { a }, SuggestionStore.List(f.Db, Anna, false, "planned", Array.Empty<string>(), true, false, 0, 50).Rows.Select(r => r.Id).Where(id => id == a || id == b));
            Assert.Equal(1, SuggestionStore.List(f.Db, Anna, false, null, Array.Empty<string>(), true, true, 0, 50).Rows.Count(r => r.Id == a));   // "Mina förslag"
            Assert.Equal(0, SuggestionStore.List(f.Db, Erik, false, null, Array.Empty<string>(), true, true, 0, 50).Rows.Count(r => r.Id == a));
        }

        [SqlFact]
        public void Författaren_raderar_sitt_förslag_helt_när_ingen_annan_engagerat_sig_och_dras_annars_tillbaka()
        {
            using var f = new SiteSqlFixture();
            // Ensam: raderas helt, och rösten, tidslinjen och notiserna följer med.
            var alone = Make(f.Db, Anna, "Ensamt förslag");
            SuggestionStore.SetStatus(f.Db, alone, "new", "considering", null, Admin, T0);    // ger en notis till Anna
            Assert.Equal(SuggestionDeleteResult.NotFound, SuggestionStore.DeleteOwn(f.Db, alone, Erik, T0));   // inte Eriks: orört
            Assert.NotNull(SuggestionStore.Get(f.Db, alone, Anna, false));
            Assert.Equal(SuggestionDeleteResult.Deleted, SuggestionStore.DeleteOwn(f.Db, alone, Anna, T0));
            Assert.Null(SuggestionStore.Get(f.Db, alone, Anna, true));
            foreach (var t in new[] { "SuggestionVote", "SuggestionEvent", "SuggestionNotice" })
                Assert.Equal(0, f.Db.ExecuteScalar<int>($"SELECT COUNT(*) FROM dbo.{t} WHERE SuggestionId = @0", alone));

            // Någon annan har röstat: dras tillbaka (dolt), raderas inte, och administratören kan visa det igen.
            var voted = Make(f.Db, Anna, "Med en röst", at: T0.AddDays(2));
            SuggestionStore.Vote(f.Db, Erik, voted, T0);
            Assert.Equal(SuggestionDeleteResult.Withdrawn, SuggestionStore.DeleteOwn(f.Db, voted, Anna, T0));
            var hidden = SuggestionStore.Get(f.Db, voted, Admin, true)!;
            Assert.NotNull(hidden.HiddenDate);
            Assert.Equal("Tillbakadraget av författaren", hidden.HiddenReason);
            Assert.Equal(2, SuggestionStore.VoteCount(f.Db, voted));                                  // andras röster raderades inte
            Assert.Null(SuggestionStore.Get(f.Db, voted, Erik, false));                               // men andra ser det inte
            Assert.Equal(SuggestionDeleteResult.Withdrawn, SuggestionStore.DeleteOwn(f.Db, voted, Anna, T0));   // en andra gång ändrar inget

            // Bara en kommentar från någon annan räcker för att det inte raderas.
            var commented = Make(f.Db, Anna, "Med en kommentar", at: T0.AddDays(4));
            SuggestionStore.AddComment(f.Db, commented, Maria, "Maria", "Hej", T0);
            Assert.Equal(SuggestionDeleteResult.Withdrawn, SuggestionStore.DeleteOwn(f.Db, commented, Anna, T0));

            // Förslagsställarens EGEN kommentar hindrar inte en radering.
            var ownComment = Make(f.Db, Anna, "Med egen kommentar", at: T0.AddDays(6));
            SuggestionStore.AddComment(f.Db, ownComment, Anna, "Anna", "Mitt eget tillägg", T0);
            Assert.Equal(SuggestionDeleteResult.Deleted, SuggestionStore.DeleteOwn(f.Db, ownComment, Anna, T0));

            // Ett förslag som andra slagits ihop i raderas inte; ett sammanslaget förslag har inget att ta bort.
            var target = Make(f.Db, Anna, "Målet", at: T0.AddDays(8));
            var source = Make(f.Db, Erik, "Källan", at: T0.AddDays(10));
            Assert.Equal(SuggestionChangeResult.Ok, SuggestionStore.Merge(f.Db, source, target, null, Admin, T0).Result);
            Assert.Equal(SuggestionDeleteResult.Withdrawn, SuggestionStore.DeleteOwn(f.Db, target, Anna, T0));   // Erik har röstat in sig + en sammanslagning
            Assert.Equal(SuggestionDeleteResult.NotFound, SuggestionStore.DeleteOwn(f.Db, source, Erik, T0));
        }

        [SqlFact]
        public void Administratören_raderar_vilket_förslag_som_helst_för_gott_med_allt_som_hör_till_det_även_förslag_som_slagits_ihop_i_det()
        {
            using var f = new SiteSqlFixture();
            var id = Make(f.Db, Anna, "Ska bort");
            SuggestionStore.Vote(f.Db, Erik, id, T0);
            var c = SuggestionStore.AddComment(f.Db, id, Erik, "Erik", "Text", T0)!.Value;
            SuggestionStore.ReportComment(f.Db, c, id, Maria, "Olämplig", T0);
            SuggestionStore.ReportSuggestion(f.Db, id, Maria, null, T0);
            SuggestionStore.SetStatus(f.Db, id, "new", "built", null, Admin, T0);       // notiser till Anna och Erik
            Assert.True(f.Db.ExecuteScalar<int>("SELECT COUNT(*) FROM dbo.SuggestionNotice WHERE SuggestionId = @0", id) >= 2);
            Assert.Equal(SuggestionDeleteResult.Deleted, SuggestionStore.DeleteHard(f.Db, id));
            Assert.Null(SuggestionStore.Get(f.Db, id, Admin, true));
            foreach (var t in new[] { "SuggestionVote", "SuggestionComment", "SuggestionReport", "SuggestionEvent", "SuggestionNotice" })
                Assert.Equal(0, f.Db.ExecuteScalar<int>($"SELECT COUNT(*) FROM dbo.{t} WHERE SuggestionId = @0", id));
            Assert.Equal(0, f.Db.ExecuteScalar<int>("SELECT COUNT(*) FROM dbo.SuggestionCommentReport WHERE CommentId = @0", c));   // anmälan på kommentaren följde med
            Assert.Equal(SuggestionDeleteResult.NotFound, SuggestionStore.DeleteHard(f.Db, id));                                   // finns inte längre

            var target = Make(f.Db, Anna, "Behåll", at: T0.AddDays(2));
            var src = Make(f.Db, Erik, "Slås in", at: T0.AddDays(4));
            SuggestionStore.Merge(f.Db, src, target, null, Admin, T0);
            // Förslaget som andra slagits ihop i går också att radera (oavsett vem som skrivit det): hänvisningarna försvinner med det.
            Assert.Equal(SuggestionDeleteResult.Deleted, SuggestionStore.DeleteHard(f.Db, target));
            Assert.Null(SuggestionStore.Get(f.Db, target, Admin, true));
            Assert.Null(SuggestionStore.Get(f.Db, src, Admin, true));
            Assert.Equal(0, f.Db.ExecuteScalar<int>("SELECT COUNT(*) FROM dbo.SuggestionVote WHERE SuggestionId IN (@0, @1)", target, src));

            // Ett förslag som någon annan skrivit, med röster och kommentarer, raderas också (administratören är inte författaren).
            var foreign = Make(f.Db, Maria, "Någon annans", at: T0.AddDays(8));
            SuggestionStore.Vote(f.Db, Erik, foreign, T0);
            SuggestionStore.AddComment(f.Db, foreign, Erik, "Erik", "Hej", T0);
            Assert.Equal(SuggestionDeleteResult.Deleted, SuggestionStore.DeleteHard(f.Db, foreign));
            Assert.Null(SuggestionStore.Get(f.Db, foreign, Admin, true));

            // Och en källa för sig (sammanslagen i ett annat förslag) går att radera utan att målet påverkas.
            var t2 = Make(f.Db, Anna, "Mål två", at: T0.AddDays(10));
            var s2 = Make(f.Db, Erik, "Källa två", at: T0.AddDays(12));
            SuggestionStore.Merge(f.Db, s2, t2, null, Admin, T0);
            Assert.Equal(SuggestionDeleteResult.Deleted, SuggestionStore.DeleteHard(f.Db, s2));
            Assert.NotNull(SuggestionStore.Get(f.Db, t2, Admin, true));
        }

        [SqlFact]
        public void Pricken_är_en_sedd_logg_som_släcks_när_förslaget_öppnas()
        {
            using var f = new SiteSqlFixture();
            var id = Make(f.Db, Anna);
            var before = SuggestionStore.UnreadCount(f.Db, Anna);
            SuggestionStore.SetStatus(f.Db, id, "new", "planned", null, Admin, T0);
            Assert.Equal(before + 1, SuggestionStore.UnreadCount(f.Db, Anna));
            Assert.Equal(1, Row(f.Db, id, Anna).HasUnread);
            Assert.Equal(0, Row(f.Db, id, Erik).HasUnread);                                  // någon annan har ingen
            SuggestionStore.MarkRead(f.Db, Anna, id, T0);
            Assert.Equal(before, SuggestionStore.UnreadCount(f.Db, Anna));
        }

        [SqlFact]
        public void Gallringen_tar_bort_raderade_kommentarer_efter_30_dagar_och_rensar_anmälningstext()
        {
            using var f = new SiteSqlFixture();
            var id = Make(f.Db, Anna);
            var c = SuggestionStore.AddComment(f.Db, id, Erik, "Erik", "Text", T0)!.Value;
            SuggestionStore.ReportComment(f.Db, c, id, Maria, "Olämplig", T0);
            SuggestionStore.HandleCommentReports(f.Db, c, id, Admin, T0);
            SuggestionStore.SoftDelete(f.Db, c, id, Admin, null, T0);
            SuggestionStore.PurgeOld(f.Db, T0.AddDays(10));
            Assert.Equal(1, SuggestionStore.ListComments(f.Db, id, true, 0, 50).Total);        // 10 dagar: kvar (kan återställas)
            Assert.NotNull(f.Db.ExecuteScalar<string>("SELECT Reason FROM dbo.SuggestionCommentReport WHERE CommentId = @0", c));
            SuggestionStore.PurgeOld(f.Db, T0.AddDays(95));
            Assert.Equal(0, SuggestionStore.ListComments(f.Db, id, true, 0, 50).Total);        // 95 dagar: borta
        }
    }
}
