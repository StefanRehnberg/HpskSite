using HpskSite.Models.Competitions;

namespace HpskSite.Services.Competitions
{
    /// <summary>
    /// Sista anmälningsdag på klubbens Hemortens-tävling (Stefan 2026-12-18). Klubbarna anmäler sina skyttar, klasser och lag till
    /// förbundet (MAP och blankett, pistol.nu är inte sanktionerad) före <b>förbundets</b> sista anmälningsdag
    /// (<c>NationalCompetition.RegistrationClosesAt</c>), och de behöver några dagar på sig att samla in anmälningarna. Därför har varje
    /// klubbtävling en egen sista anmälningsdag (<c>RegistrationCloseDate</c>) som klubben ändrar själv, aldrig senare än förbundets.
    /// Efter den dagen är anmälan skickad och betald: <b>skytten</b> kan inte anmäla sig, ändra klass eller avanmäla sig i sajten.
    /// Klubbens funktionärer (tävlingens administratörer) berörs inte: de hanterar sin tävling som alla andra (resultat, rättelser).
    /// Rena funktioner, ingen databas.
    /// </summary>
    public static class NationalRegistrationClosing
    {
        /// <summary>Så många dagar före förbundets sista dag får en ny klubbtävling som förval, så att klubben hinner skicka in.</summary>
        public const int ClubLeadDays = 3;

        /// <summary>Förval för klubbens sista anmälningsdag: <see cref="ClubLeadDays"/> dagar före förbundets. Null när förbundets dag saknas.</summary>
        public static DateTime? DefaultClubCloseDate(DateTime? nationalClosesAt) =>
            nationalClosesAt?.Date.AddDays(-ClubLeadDays);

        /// <summary>
        /// Texten till en SKYTT som försöker anmäla sig, ändra eller avanmäla sig efter klubbens sista anmälningsdag, annars null.
        /// Gäller bara klubbens Hemortens-tävling (<c>NationalSeasonId</c> &gt; 0) med en satt dag; en vanlig tävling rörs aldrig här.
        /// Dagen gäller hela dagen (anmälan är öppen till och med den).
        /// </summary>
        public static string? SelfServiceRefusal(CompetitionInfo c, DateTime now)
        {
            if (c.NationalSeasonId <= 0 || c.RegistrationCloseDate is not DateTime close) return null;
            if (now.Date <= close.Date) return null;
            return $"Anmälan stängde {close.ToString("d MMMM", new System.Globalization.CultureInfo("sv-SE"))}. Efter sista anmälningsdag går det inte att anmäla sig, ändra klass eller avanmäla sig här, eftersom klubben då redan skickat anmälan till förbundet. Kontakta din klubb.";
        }

        /// <summary>
        /// Klubbens val av sista anmälningsdag: får inte saknas och inte ligga efter förbundets sista dag. Null = godkänt.
        /// Förbundets dag saknas (ett äldre år): ingen övre gräns.
        /// </summary>
        public static string? CloseDateRefusal(DateTime? clubDate, DateTime? nationalClosesAt)
        {
            if (clubDate is not DateTime d) return "Ange sista anmälningsdag.";
            if (nationalClosesAt is DateTime n && d.Date > n.Date)
                return $"Sista anmälningsdag kan inte ligga efter förbundets ({n.ToString("d MMMM", new System.Globalization.CultureInfo("sv-SE"))}). Klubben behöver några dagar på sig att skicka in anmälan till förbundet, så välj en dag före.";
            return null;
        }
    }
}
