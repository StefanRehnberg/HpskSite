using System.Globalization;

namespace HpskSite.Services.Chat
{
    public enum ChatAgeStatus
    {
        /// <summary>Giltigt personnummer och fyllda 18 (den dag man fyller 18 räknas man som vuxen).</summary>
        Adult,
        /// <summary>Giltigt personnummer, under 18.</summary>
        Minor,
        /// <summary>Inget personnummer är inlagt.</summary>
        Missing,
        /// <summary>Något är inlagt men det är inget giltigt personnummer (siffror, datum eller kontrollsiffra fel).</summary>
        Invalid
    }

    public readonly record struct ChatAgeResult(ChatAgeStatus Status, DateOnly? BirthDate);

    /// <summary>
    /// EN åldersfunktion för klubbchatten (Stefan 2026-12-02): åldern ur personnumret, gräns på EXAKT födelsedag
    /// (inte kalenderår som <c>MemberBirthYear</c>), giltigt personnummer med kontrollsiffra krävs. Ren — ingen databas,
    /// ingen klocka (<c>today</c> skickas in). Faller stängt: allt som inte är ett giltigt personnummer ger aldrig
    /// <see cref="ChatAgeStatus.Adult"/>. Födelsedatum (utan personnummer) räknas inte — chatten kräver personnummer.
    /// </summary>
    public static class ChatAge
    {
        public const int AdultAge = 18;

        /// <summary>
        /// Åldern med medlemmens eget intyg (Stefan 2026-12-04: "jag intygar att jag är minst 18" som alternativ till personnumret). Intyget ersätter BARA ett saknat eller oläsligt
        /// personnummer: ett giltigt personnummer som visar under 18 (eller 18+) gäller alltid före intyget — det faller stängt åt rätt håll och kan inte överstyras.
        /// </summary>
        public static ChatAgeResult Evaluate(string? personNumber, DateOnly today, bool attestedAdult)
        {
            var r = Evaluate(personNumber, today);
            return attestedAdult && r.Status is ChatAgeStatus.Missing or ChatAgeStatus.Invalid ? new(ChatAgeStatus.Adult, null) : r;
        }

        /// <summary>
        /// Personnumret på den form profilen visar (ÅÅÅÅMMDD-NNNK), eller null när det inte är ett giltigt personnummer. Samma kontroller som <see cref="Evaluate(string?, DateOnly)"/>:
        /// ett tiosiffrigt nummer får sekelsiffrorna ur födelsedatumet. Ett samordningsnummer behåller sin dagsiffra (+60).
        /// </summary>
        public static string? Normalize(string? personNumber, DateOnly today)
        {
            var r = Evaluate(personNumber, today);
            if (r.Status is not (ChatAgeStatus.Adult or ChatAgeStatus.Minor) || r.BirthDate is not DateOnly birth) return null;
            var digits = new string(personNumber!.Where(char.IsAsciiDigit).ToArray());
            var yy10 = digits.Length == 12 ? digits.Substring(2) : digits;
            return $"{birth.Year / 100:00}{yy10.Substring(0, 6)}-{yy10.Substring(6, 4)}";
        }

        public static ChatAgeResult Evaluate(string? personNumber, DateOnly today)
        {
            if (string.IsNullOrWhiteSpace(personNumber)) return new(ChatAgeStatus.Missing, null);

            // Bara siffror, mellanslag och ETT bindestreck/plus på rätt plats tillåts; allt annat är inget personnummer.
            foreach (var ch in personNumber)
                if (!(char.IsAsciiDigit(ch) || ch is ' ' or '-' or '+')) return new(ChatAgeStatus.Invalid, null);
            if (personNumber.Count(c => c is '-' or '+') > 1) return new(ChatAgeStatus.Invalid, null);

            bool plus = personNumber.Contains('+');
            var digits = new string(personNumber.Where(char.IsAsciiDigit).ToArray());

            string yy10;      // ÅÅMMDDNNNK
            int? fullYear = null;
            if (digits.Length == 12)
            {
                fullYear = int.Parse(digits.AsSpan(0, 4), CultureInfo.InvariantCulture);
                yy10 = digits.Substring(2);
                if (plus) return new(ChatAgeStatus.Invalid, null); // '+' hör bara till tiosiffriga
            }
            else if (digits.Length == 10) yy10 = digits;
            else return new(ChatAgeStatus.Invalid, null);

            if (!LuhnOk(yy10)) return new(ChatAgeStatus.Invalid, null);

            int yy = int.Parse(yy10.AsSpan(0, 2), CultureInfo.InvariantCulture);
            int mm = int.Parse(yy10.AsSpan(2, 2), CultureInfo.InvariantCulture);
            int dd = int.Parse(yy10.AsSpan(4, 2), CultureInfo.InvariantCulture);
            if (dd > 60) dd -= 60; // samordningsnummer

            DateOnly birth;
            if (fullYear is int fy)
            {
                if (!TryDate(fy, mm, dd, out birth)) return new(ChatAgeStatus.Invalid, null);
                if (fy % 100 != yy) return new(ChatAgeStatus.Invalid, null);
            }
            else
            {
                // Tiosiffrigt: århundradet ur datumet. '-' = under 100 år (senaste århundrade där datumet inte ligger
                // i framtiden), '+' = minst 100 år (ett århundrade tidigare).
                int year = 2000 + yy;
                if (!TryDate(year, mm, dd, out birth) || birth > today)
                {
                    year = 1900 + yy;
                    if (!TryDate(year, mm, dd, out birth)) return new(ChatAgeStatus.Invalid, null);
                }
                if (plus)
                {
                    year -= 100;
                    if (!TryDate(year, mm, dd, out birth)) return new(ChatAgeStatus.Invalid, null);
                }
            }

            if (birth > today) return new(ChatAgeStatus.Invalid, null);
            if (birth.Year < 1900) return new(ChatAgeStatus.Invalid, null);

            var eighteenth = birth.AddYears(AdultAge); // 29 feb → 28 feb (.NET): vuxen senast den 28:e, aldrig för sent
            return new(today >= eighteenth ? ChatAgeStatus.Adult : ChatAgeStatus.Minor, birth);
        }

        private static bool TryDate(int year, int month, int day, out DateOnly date)
        {
            date = default;
            if (month < 1 || month > 12 || day < 1 || year < 1 || year > 9999) return false;
            if (day > DateTime.DaysInMonth(year, month)) return false;
            date = new DateOnly(year, month, day);
            return true;
        }

        /// <summary>Luhn över de tio siffrorna ÅÅMMDDNNNK (kontrollsiffran sist).</summary>
        private static bool LuhnOk(string tenDigits)
        {
            int sum = 0;
            for (int i = 0; i < 10; i++)
            {
                int d = tenDigits[i] - '0';
                if (i % 2 == 0) { d *= 2; if (d > 9) d -= 9; }
                sum += d;
            }
            return sum % 10 == 0;
        }
    }
}
