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

        public NationalEntryService(IScopeProvider scopes, NationalHostService hosts, ICompetitionRegistrationStore registrations, ClubRosterService roster)
        {
            _scopes = scopes;
            _hosts = hosts;
            _registrations = registrations;
            _roster = roster;
        }

        /// <summary>
        /// Anmäler <paramref name="memberId"/> till klasserna <paramref name="classIds"/> (rikstävlingens register, <c>RT_…</c>) hos värdklubben.
        /// Klasser i samma vapengrupp som skytten redan skjuter hos en annan klubb vägras. Idempotent: samma anmälan en gång till ändrar inget.
        /// </summary>
        public async Task<NationalEntryResult> EnterAsync(int nationalId, int memberId, string memberName, int representedClubId,
            int hostClubId, string hostClubName, IReadOnlyCollection<string> classIds)
        {
            if (memberId <= 0) return NationalEntryResult.Fail("Du måste vara inloggad.");
            var starts = NationalStartProjection.Project(classIds ?? Array.Empty<string>());
            if (starts.Count == 0) return NationalEntryResult.Fail("Välj minst en klass.");
            if (!_roster.IsActiveInClub(memberId, representedClubId))
                return NationalEntryResult.Fail("Du kan bara tävla för en klubb där du är aktiv medlem.");

            NationalCompetitionInfo? national;
            using (var scope = _scopes.CreateScope())
            {
                national = NationalHostRows.GetCompetition(scope.Database, nationalId);
                scope.Complete();
            }
            if (national == null) return NationalEntryResult.Fail("Rikstävlingen finns inte.");
            if (national.IsArchived || national.Status != "Open") return NationalEntryResult.Fail("Rikstävlingen är inte öppen för anmälan.");
            if (national.RegistrationClosesAt != null && DateTime.Now > national.RegistrationClosesAt)
                return NationalEntryResult.Fail("Anmälan till rikstävlingen har stängt.");

            int hostId;
            try { hostId = await _hosts.EnsureHostAsync(nationalId, hostClubId, hostClubName); }
            catch (InvalidOperationException ex) { return NationalEntryResult.Fail(ex.Message); }

            using (var scope = _scopes.CreateScope())
            {
                var db = scope.Database;
                var existingClub = NationalEntryRows.GetRepresentedClub(db, nationalId, memberId);
                if (existingClub > 0 && existingClub != representedClubId)
                    return NationalEntryResult.Fail("Du tävlar redan för en annan klubb i rikstävlingen. Ta bort dina starter först om du vill byta.");
                foreach (var (group, _) in starts)
                {
                    var other = NationalEntryRows.HostForGroup(db, nationalId, memberId, group);
                    if (other > 0 && other != hostId)
                        return NationalEntryResult.Fail($"Du skjuter redan vapengrupp {group} hos en annan klubb. Ta bort den starten först.");
                }
                NationalEntryRows.EnsureEntry(db, nationalId, memberId, representedClubId);
                scope.Complete();
            }

            var reg = _registrations.FindForMember(hostId, memberId)?.Clone() ?? new RegistrationRecord
            {
                CompetitionId = hostId, MemberId = memberId, MemberName = memberName, RegisteredBy = "national", CreatedDate = DateTime.Now
            };
            // Värdtävlingens anmälan bär bara rikstävlingsklasserna; en tidigare vapengrupp hos samma klubb behålls.
            var keep = reg.Classes.Where(c => NationalClasses.GetById(c.Class) != null).Select(c => c.Class).ToList();
            var merged = NationalStartProjection.Project(keep.Concat(classIds!)
                .GroupBy(x => NationalClasses.GetById(x)?.Weapon.ToString() ?? x)
                .Select(g => g.Last()));
            reg.Classes = merged.Select(m => new ShootingClassEntry { Class = m.ClassKey }).ToList();
            reg.ClubId = representedClubId;
            reg.IsActive = true;
            reg.RegistrationDate = DateTime.Now;
            var id = _registrations.Save(reg);
            return new NationalEntryResult(true, null, hostId, id, merged.Count);
        }
    }
}
