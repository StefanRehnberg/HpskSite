using HpskSite.Models;
using HpskSite.Models.Registrations;
using HpskSite.Services.Registrations;
using Umbraco.Cms.Infrastructure.Scoping;

namespace HpskSite.Services.Competitions
{
    /// <summary>Utfallet av en rikstävlingsanmälan. <see cref="Error"/> är en text som kan visas för skytten.</summary>
    public sealed record NationalEntryResult(bool Ok, string? Error, int HostCompetitionId = 0, int RegistrationId = 0, int Starts = 0)
    {
        public static NationalEntryResult Fail(string error) => new(false, error);
    }

    /// <summary>
    /// Rikstävlingen, steg 3: skytten anmäler sig. EN klubb per skytt ("tävlar för", en aktiv medlemsklubb), men skytten kan skjuta olika
    /// vapengrupper hos olika klubbar — varje värdklubb får en vanlig anmälan i sin värdtävling, och <c>SqlRegistrationStore.Save</c>
    /// projicerar den till <c>NationalStart</c> (K1: en start per rikstävling, skytt och vapengrupp). Ingen betalning: värdtävlingen är normaliserad.
    /// </summary>
    public class NationalEntryService
    {
        private readonly IScopeProvider _scopes;
        private readonly NationalHostService _hosts;
        private readonly ICompetitionRegistrationStore _registrations;
        private readonly ClubRosterService _roster;

        private readonly HpskSite.Services.Hosting.DatabaseLock _lock;

        public NationalEntryService(IScopeProvider scopes, NationalHostService hosts, ICompetitionRegistrationStore registrations, ClubRosterService roster,
            HpskSite.Services.Hosting.DatabaseLock dbLock)
        {
            _lock = dbLock;
            _scopes = scopes;
            _hosts = hosts;
            _registrations = registrations;
            _roster = roster;
        }

        /// <summary>
        /// Anmäler <paramref name="memberId"/> till klasserna <paramref name="classIds"/> (rikstävlingens register, <c>RT_…</c>) hos värdklubben.
        /// Klasser i samma vapengrupp som skytten redan skjuter hos en annan klubb vägras. Idempotent: samma anmälan en gång till ändrar inget.
        /// </summary>
        public Task<NationalEntryResult> EnterAsync(int nationalId, int memberId, string memberName, int representedClubId,
            int hostClubId, string hostClubName, IReadOnlyCollection<string> classIds) =>
            EnterCoreAsync(nationalId, memberId, memberName, representedClubId, hostClubId, hostClubName, classIds, requireOpen: true);

        /// <summary>
        /// Flyttar skyttens start i EN vapengrupp till en annan värdklubb (wireframens tavla 3). "Tävlar för" ändras aldrig.
        /// Går bara före första serien: finns ett inmatat resultat hos den gamla värdklubben är flytten låst. Ut ur den gamla anmälan och in i
        /// den nya sker i EN transaktion (annars fäller K1-indexet, eller skytten står utan start om det andra steget misslyckas).
        /// Stängd anmälningstid hindrar inte: det är ingen ny anmälan.
        /// </summary>
        public async Task<NationalEntryResult> MoveStartAsync(int nationalId, int memberId, string memberName, string weaponGroup,
            int toHostClubId, string toHostClubName)
        {
            if (memberId <= 0) return NationalEntryResult.Fail("Du måste vara inloggad.");
            // En flytt åt gången per skytt (dubbelklick, två flikar): samtidiga flyttar fällde varandra med ett SQL-dödläge (1205) i provet.
            await using var lease = await _lock.TryAcquireAsync($"national-move:{nationalId}:{memberId}", TimeSpan.FromSeconds(15));
            if (lease == null) return NationalEntryResult.Fail("En annan flytt pågår redan. Vänta en stund och försök igen.");
            if (!_roster.IsActiveInClub(memberId, toHostClubId))
                return NationalEntryResult.Fail("Du kan bara skjuta hos en klubb där du är aktiv medlem.");

            int representedClub, oldHostId;
            string? classKey;
            bool moveMagnum;
            using (var scope = _scopes.CreateScope())
            {
                var national = NationalHostRows.GetCompetition(scope.Database, nationalId);
                if (national == null || national.IsArchived || national.Status == "Draft") return NationalEntryResult.Fail("Hemortens Banor finns inte.");
                moveMagnum = string.Equals(national.Discipline, NationalDisciplines.Magnum.Key, StringComparison.OrdinalIgnoreCase);
                representedClub = NationalEntryRows.GetRepresentedClub(scope.Database, nationalId, memberId);
                oldHostId = NationalEntryRows.HostForGroup(scope.Database, nationalId, memberId, weaponGroup);
                classKey = NationalEntryRows.ClassForGroup(scope.Database, nationalId, memberId, weaponGroup);
                scope.Complete();
            }
            if (oldHostId <= 0 || classKey == null) return NationalEntryResult.Fail("Du har ingen start i den vapengruppen.");

            int newHostId;
            try { newHostId = await _hosts.EnsureHostAsync(nationalId, toHostClubId, toHostClubName); }
            catch (InvalidOperationException ex) { return NationalEntryResult.Fail(ex.Message); }
            if (newHostId == oldHostId) return new NationalEntryResult(true, null, newHostId, 0, 0);

            using var tx = _scopes.CreateScope();
            if (NationalEntryRows.SeriesEntered(tx.Database, oldHostId, memberId, classKey))
                return NationalEntryResult.Fail("Låst: serien är inmatad. Kontakta arrangören om starten måste flyttas.");

            var old = _registrations.FindForMember(oldHostId, memberId)?.Clone();
            if (old == null) return NationalEntryResult.Fail("Anmälan hos den gamla klubben hittades inte.");
            // En skytt som anmälde sig före NationalEntry skrevs på alla vägar saknar raden: tävlar för = klubben anmälan bär.
            if (representedClub <= 0) representedClub = old.ClubId;
            // Klassen jämförs som kanonisk nyckel: startraden bär registrets id ("C_1u") medan en äldre anmälan kan bära det gamla "RT_C_1u" eller klartext.
            var movedKey = NationalCardRows.Norm(classKey);
            old.Classes = old.Classes.Where(c => NationalCardRows.Norm(c.Class ?? "") != movedKey).ToList();
            // Är inga rikstävlingsklasser kvar tas hela anmälan bort (delete städar även NationalStart), annars sparas resten.
            if (old.Classes.Count(c => IsStartClass(c.Class, moveMagnum)) == 0) _registrations.Delete(oldHostId, old.Id);
            else _registrations.Save(old);

            var entered = await EnterCoreAsync(nationalId, memberId, memberName, representedClub, toHostClubId, toHostClubName, new[] { classKey }, requireOpen: false);
            if (!entered.Ok) return entered;   // ingen Complete: hela flytten ångras
            tx.Complete();
            return entered;
        }

        /// <summary>Är klassen en av grenens startklasser? Precision: rikstävlingens register. Magnum: M1–M9.</summary>
        private static bool IsStartClass(string? classKey, bool magnum) =>
            magnum ? ShootingClasses.GetById(classKey ?? "") is { Weapon: WeaponClass.M } : NationalClasses.GetById(classKey ?? "") != null;

        private async Task<NationalEntryResult> EnterCoreAsync(int nationalId, int memberId, string memberName, int representedClubId,
            int hostClubId, string hostClubName, IReadOnlyCollection<string> classIds, bool requireOpen)
        {
            if (memberId <= 0) return NationalEntryResult.Fail("Du måste vara inloggad.");
            if (!_roster.IsActiveInClub(memberId, representedClubId))
                return NationalEntryResult.Fail("Du kan bara tävla för en klubb där du är aktiv medlem.");

            NationalCompetitionInfo? national;
            using (var scope = _scopes.CreateScope())
            {
                national = NationalHostRows.GetCompetition(scope.Database, nationalId);
                scope.Complete();
            }
            if (national == null) return NationalEntryResult.Fail("Hemortens Banor finns inte.");
            // Magnum: M1–M9 är var sin start (startplats = klassen); Precision: en start per vapengrupp.
            var magnum = string.Equals(national.Discipline, NationalDisciplines.Magnum.Key, StringComparison.OrdinalIgnoreCase);
            var starts = NationalStartProjection.Project(classIds ?? Array.Empty<string>(), magnum);
            if (starts.Count == 0) return NationalEntryResult.Fail("Välj minst en klass.");
            if (national.IsArchived || (requireOpen ? national.Status != "Open" : national.Status == "Draft")) return NationalEntryResult.Fail("Hemortens Banor är inte öppen för anmälan.");
            if (requireOpen && national.RegistrationClosesAt != null && DateTime.Now > national.RegistrationClosesAt)
                return NationalEntryResult.Fail("Anmälan till Hemortens har stängt.");

            int hostId;
            try { hostId = await _hosts.EnsureHostAsync(nationalId, hostClubId, hostClubName); }
            catch (InvalidOperationException ex) { return NationalEntryResult.Fail(ex.Message); }

            using (var scope = _scopes.CreateScope())
            {
                var db = scope.Database;
                var existingClub = NationalEntryRows.GetRepresentedClub(db, nationalId, memberId);
                if (existingClub > 0 && existingClub != representedClubId)
                    return NationalEntryResult.Fail("Du tävlar redan för en annan klubb i Hemortens. Ta bort dina starter först om du vill byta.");
                foreach (var (group, slot, _) in starts)
                {
                    var other = NationalEntryRows.HostForGroup(db, nationalId, memberId, slot);
                    if (other > 0 && other != hostId)
                        return NationalEntryResult.Fail(magnum
                            ? $"Du skjuter redan {slot} hos en annan klubb. Ta bort den starten först."
                            : $"Du skjuter redan vapengrupp {group} hos en annan klubb. Ta bort den starten först.");
                }
                NationalEntryRows.EnsureEntry(db, nationalId, memberId, representedClubId);
                scope.Complete();
            }

            var reg = _registrations.FindForMember(hostId, memberId)?.Clone() ?? new RegistrationRecord
            {
                CompetitionId = hostId, MemberId = memberId, MemberName = memberName, RegisteredBy = "national", CreatedDate = DateTime.Now
            };
            // Värdtävlingens anmälan bär bara rikstävlingsklasserna; en tidigare vapengrupp hos samma klubb behålls.
            var keep = reg.Classes.Where(c => IsStartClass(c.Class, magnum)).Select(c => c.Class).ToList();
            var merged = NationalStartProjection.Project(keep.Concat(classIds!)
                .GroupBy(x => magnum ? x : NationalClasses.GetById(x)?.Weapon.ToString() ?? x)
                .Select(g => g.Last()), magnum);
            reg.Classes = merged.Select(m => new ShootingClassEntry { Class = m.ClassKey }).ToList();
            reg.ClubId = representedClubId;
            reg.IsActive = true;
            reg.RegistrationDate = DateTime.Now;
            var id = _registrations.Save(reg);
            return new NationalEntryResult(true, null, hostId, id, merged.Count);
        }
    }
}
