using HpskSite.Services.Chat;
using Xunit;

namespace HpskSite.Tests
{
    /// <summary>Klubbchatten, steg 0: åldern ur personnummer (exakt födelsedag, kontrollsiffra) och den ENDA åtkomstregeln.</summary>
    public class ChatAccessTests
    {
        private static readonly DateOnly Today = new(2026, 12, 2);

        /// <summary>Bygger ett giltigt tiosiffrigt personnummer ur ÅÅMMDDNNN genom att räkna ut kontrollsiffran.</summary>
        private static string Pn(string nineDigits, char sep = '-')
        {
            int sum = 0;
            for (int i = 0; i < 9; i++)
            {
                int d = nineDigits[i] - '0';
                if (i % 2 == 0) { d *= 2; if (d > 9) d -= 9; }
                sum += d;
            }
            int check = (10 - sum % 10) % 10;
            return nineDigits[..6] + sep + nineDigits[6..] + check;
        }

        private static string Pn12(string century, string nineDigits) => century + Pn(nineDigits, '-').Replace("-", "");

        private static string BreakCheck(string pn)
        {
            char last = pn[^1];
            char other = last == '0' ? '1' : '0';
            return pn[..^1] + other;
        }

        [Fact]
        public void Vuxen_med_giltigt_personnummer()
        {
            var r = ChatAge.Evaluate(Pn("750512123"), Today);
            Assert.Equal(ChatAgeStatus.Adult, r.Status);
            Assert.Equal(new DateOnly(1975, 5, 12), r.BirthDate);
        }

        [Fact]
        public void Tolvsiffrigt_personnummer_gar_lika_bra()
        {
            var r = ChatAge.Evaluate(Pn12("19", "750512123"), Today);
            Assert.Equal(ChatAgeStatus.Adult, r.Status);
            Assert.Equal(new DateOnly(1975, 5, 12), r.BirthDate);
        }

        [Fact]
        public void Gransen_ar_exakt_artonarsdag_inte_kalenderar()
        {
            // Född 2008-12-03: fyller 18 imorgon (2026-12-03). Kalenderårsregeln (2026 − 2008 = 18) hade släppt in hen i dag.
            Assert.Equal(ChatAgeStatus.Minor, ChatAge.Evaluate(Pn("081203123"), Today).Status);
            // Född 2008-12-02: fyller 18 i dag → vuxen.
            Assert.Equal(ChatAgeStatus.Adult, ChatAge.Evaluate(Pn("081202123"), Today).Status);
            // Dagen före: redan vuxen.
            Assert.Equal(ChatAgeStatus.Adult, ChatAge.Evaluate(Pn("081201123"), Today).Status);
        }

        [Fact]
        public void Skottdagsfodd_blir_vuxen_senast_28_februari()
        {
            // Född 2008-02-29: 18-årsdagen är 2026-02-28 i .NET:s AddYears — aldrig senare.
            var pn = Pn("080229123");
            Assert.Equal(ChatAgeStatus.Minor, ChatAge.Evaluate(pn, new DateOnly(2026, 2, 27)).Status);
            Assert.Equal(ChatAgeStatus.Adult, ChatAge.Evaluate(pn, new DateOnly(2026, 2, 28)).Status);
        }

        [Fact]
        public void Minderarig_ger_Minor()
        {
            Assert.Equal(ChatAgeStatus.Minor, ChatAge.Evaluate(Pn("120101123"), Today).Status);
            Assert.Equal(ChatAgeStatus.Minor, ChatAge.Evaluate(Pn12("20", "120101123"), Today).Status);
        }

        [Fact]
        public void Tiosiffrigt_artionde_arhundradet_gissas_inte_framat()
        {
            // 010101 i 2026: 2001 (25 år), inte 1901.
            Assert.Equal(new DateOnly(2001, 1, 1), ChatAge.Evaluate(Pn("010101123"), Today).BirthDate);
            // 270101: 2027 ligger i framtiden → 1927.
            Assert.Equal(new DateOnly(1927, 1, 1), ChatAge.Evaluate(Pn("270101123"), Today).BirthDate);
        }

        [Fact]
        public void Plustecken_ger_ett_arhundrade_tidigare()
        {
            // 150101+ i 2026 = 1915 (inte 2015, som annars vore ett barn).
            var r = ChatAge.Evaluate(Pn("150101123", '+'), Today);
            Assert.Equal(new DateOnly(1915, 1, 1), r.BirthDate);
            Assert.Equal(ChatAgeStatus.Adult, r.Status);
        }

        [Fact]
        public void Samordningsnummer_ger_vuxen()
        {
            // dag + 60 → 1975-05-12 som 750572
            var r = ChatAge.Evaluate(Pn("750572123"), Today);
            Assert.Equal(ChatAgeStatus.Adult, r.Status);
            Assert.Equal(new DateOnly(1975, 5, 12), r.BirthDate);
        }

        [Fact]
        public void Fel_kontrollsiffra_ar_Invalid_aldrig_Adult()
        {
            Assert.Equal(ChatAgeStatus.Invalid, ChatAge.Evaluate(BreakCheck(Pn("750512123")), Today).Status);
            Assert.Equal(ChatAgeStatus.Invalid, ChatAge.Evaluate(BreakCheck(Pn12("19", "750512123")), Today).Status);
        }

        [Theory]
        [InlineData("750512-123")]          // för kort
        [InlineData("abc")]
        [InlineData("19750512-12345")]      // 13 siffror
        [InlineData("7505-12-1234")]        // två bindestreck
        [InlineData("750512–1234")]         // tankstreck
        public void Skrap_ar_Invalid(string text)
        {
            Assert.Equal(ChatAgeStatus.Invalid, ChatAge.Evaluate(text, Today).Status);
        }

        [Fact]
        public void Omojligt_datum_ar_Invalid_aven_med_ratt_kontrollsiffra()
        {
            Assert.Equal(ChatAgeStatus.Invalid, ChatAge.Evaluate(Pn("750230123"), Today).Status); // 30 februari
            Assert.Equal(ChatAgeStatus.Invalid, ChatAge.Evaluate(Pn("751312123"), Today).Status); // månad 13
        }

        [Fact]
        public void Tolvsiffrigt_med_arhundrade_som_inte_stammer_ar_Invalid()
        {
            // "20" + "75…": år 2075 ligger i framtiden.
            Assert.Equal(ChatAgeStatus.Invalid, ChatAge.Evaluate(Pn12("20", "750512123"), Today).Status);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        public void Saknat_personnummer_ar_Missing(string? text)
        {
            var r = ChatAge.Evaluate(text, Today);
            Assert.Equal(ChatAgeStatus.Missing, r.Status);
            Assert.Null(r.BirthDate);
        }

        // ── ChatAccess: matris över alla villkor ──

        private static ChatMemberFacts Facts(bool approved = true, bool locked = false, bool member = true, ChatAgeStatus age = ChatAgeStatus.Adult)
            => new(approved, locked, member, new ChatAgeResult(age, null));

        [Fact]
        public void Alla_villkor_uppfyllda_ger_Allowed()
        {
            Assert.Equal(ChatAccessDecision.Allowed, ChatAccess.Decide(Facts()));
            Assert.True(ChatAccess.CanAccess(Facts()));
        }

        [Fact]
        public void Ej_godkand_nekas() => Assert.Equal(ChatAccessDecision.NotApproved, ChatAccess.Decide(Facts(approved: false)));

        [Fact]
        public void Last_nekas() => Assert.Equal(ChatAccessDecision.Locked, ChatAccess.Decide(Facts(locked: true)));

        [Fact]
        public void Utan_aktivt_medlemskap_nekas() => Assert.Equal(ChatAccessDecision.NotMember, ChatAccess.Decide(Facts(member: false)));

        [Theory]
        [InlineData(ChatAgeStatus.Minor, ChatAccessDecision.Minor)]
        [InlineData(ChatAgeStatus.Missing, ChatAccessDecision.AgeUnknown)]
        [InlineData(ChatAgeStatus.Invalid, ChatAccessDecision.AgeInvalid)]
        public void Ej_vuxen_nekas_med_ratt_skal(ChatAgeStatus age, ChatAccessDecision expected)
        {
            Assert.Equal(expected, ChatAccess.Decide(Facts(age: age)));
            Assert.False(ChatAccess.CanAccess(Facts(age: age)));
        }

        [Fact]
        public void Okant_aldersvarde_faller_stangt()
        {
            Assert.Equal(ChatAccessDecision.AgeInvalid, ChatAccess.Decide(Facts(age: (ChatAgeStatus)99)));
        }

        [Fact]
        public void Utradd_far_aldrig_veta_nagot_om_sin_alder()
        {
            // Ordningen: icke-åldersvillkor först. En utträdd minderårig får NotMember, inte Minor.
            Assert.Equal(ChatAccessDecision.NotMember, ChatAccess.Decide(Facts(member: false, age: ChatAgeStatus.Minor)));
            Assert.Equal(ChatAccessDecision.NotApproved, ChatAccess.Decide(Facts(approved: false, member: false, age: ChatAgeStatus.Missing)));
        }

        [Fact]
        public void Varje_ickeallowed_kombination_nekas()
        {
            foreach (var approved in new[] { true, false })
            foreach (var locked in new[] { true, false })
            foreach (var member in new[] { true, false })
            foreach (var age in Enum.GetValues<ChatAgeStatus>())
            {
                bool expected = approved && !locked && member && age == ChatAgeStatus.Adult;
                Assert.Equal(expected, ChatAccess.CanAccess(Facts(approved, locked, member, age)));
            }
        }
    }
}
