using HpskSite.Models;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Security;
using Umbraco.Cms.Core.Services;

namespace HpskSite.Services
{
    /// <summary>
    /// Närmast anhörig och målsman — EN plats för vem som får läsa dem, vad som läses och loggen.
    ///
    /// Uppgifterna gäller en tredje person som inte själv har samtyckt, därför:
    /// <list type="bullet">
    /// <item><b>Medlemmens klubbar:</b> klubbadmin eller aktiv styrelseledamot (<c>IsBoardMember</c>)
    /// i NÅGON av medlemmens klubbar, eller sajtadmin. Revisorer räknas inte (som i
    /// <see cref="BoardWorkAccess"/>).</item>
    /// <item><b>Tävlingen:</b> funktionärerna prövas av anroparen (<c>HasCompetitionStaffAccessAsync</c>)
    /// och går genom <see cref="ReadForCompetition"/>.</item>
    /// <item>Varje läsning loggas (vem, vems, varifrån) — uppgifterna ligger bakom en knapp, aldrig i listan.</item>
    /// </list>
    /// </summary>
    public class MemberNextOfKinService
    {
        private readonly IMemberService _memberService;
        private readonly IMemberManager _memberManager;
        private readonly AdminAuthorizationService _auth;
        private readonly BoardRoleService _boardRoles;
        private readonly MemberClubService _memberClubs;
        private readonly ILogger<MemberNextOfKinService> _logger;

        public MemberNextOfKinService(IMemberService memberService, IMemberManager memberManager,
            AdminAuthorizationService auth, BoardRoleService boardRoles, MemberClubService memberClubs,
            ILogger<MemberNextOfKinService> logger)
        {
            _memberService = memberService;
            _memberManager = memberManager;
            _auth = auth;
            _boardRoles = boardRoles;
            _memberClubs = memberClubs;
            _logger = logger;
        }

        public record NextOfKinInfo(
            string MemberName,
            string EmergencyName, string EmergencyPhone,
            string Guardian1Name, string Guardian1Mobile, string Guardian1Email,
            string Guardian2Name, string Guardian2Mobile, string Guardian2Email)
        {
            public bool IsEmpty =>
                string.IsNullOrEmpty(EmergencyName) && string.IsNullOrEmpty(EmergencyPhone)
                && string.IsNullOrEmpty(Guardian1Name) && string.IsNullOrEmpty(Guardian1Mobile) && string.IsNullOrEmpty(Guardian1Email)
                && string.IsNullOrEmpty(Guardian2Name) && string.IsNullOrEmpty(Guardian2Mobile) && string.IsNullOrEmpty(Guardian2Email);
        }

        /// <summary>Sajtadmin, klubbadmin eller styrelseledamot i någon av medlemmens klubbar.</summary>
        public async Task<bool> CanReadViaClubAsync(int memberId)
        {
            if (memberId <= 0) return false;
            if (await _auth.IsCurrentUserAdminAsync()) return true;

            var member = _memberService.GetById(memberId);
            if (member == null) return false;

            // Klubbadmin i någon av klubbarna (samma regel som att ändra personuppgifter).
            if (await _auth.CanEditMemberAsync(memberId)) return true;

            var me = await CurrentMemberIdAsync();
            if (me <= 0) return false;
            foreach (var clubId in _memberClubs.GetAllClubIds(member))
            {
                if (_boardRoles.IsBoardMemberOf(DocumentOwnerType.Club, clubId, me)) return true;
            }
            return false;
        }

        /// <summary>Läser uppgifterna för klubbens admin/styrelse. Anroparen har prövat <see cref="CanReadViaClubAsync"/>.</summary>
        public async Task<NextOfKinInfo?> ReadForClubAsync(int memberId) =>
            await ReadAsync(memberId, "klubb", null);

        /// <summary>Läser uppgifterna för en tävlings funktionär. Anroparen har prövat tävlingens behörighet.</summary>
        public async Task<NextOfKinInfo?> ReadForCompetition(int memberId, int competitionId) =>
            await ReadAsync(memberId, "tävling", competitionId);

        private async Task<NextOfKinInfo?> ReadAsync(int memberId, string via, int? competitionId)
        {
            var member = memberId > 0 ? _memberService.GetById(memberId) : null;
            if (member == null) return null;

            var me = await CurrentMemberIdAsync();
            _logger.LogInformation(
                "Närmast anhörig/målsman lästes: läsare {ReaderId}, medlem {MemberId}, via {Via}{Comp}",
                me, memberId, via, competitionId.HasValue ? $" {competitionId}" : "");

            return new NextOfKinInfo(
                member.Name ?? "",
                Val(member, "emergencyContactName"), Val(member, "emergencyContactPhone"),
                Val(member, "guardian1Name"), Val(member, "guardian1Mobile"), Val(member, "guardian1Email"),
                Val(member, "guardian2Name"), Val(member, "guardian2Mobile"), Val(member, "guardian2Email"));
        }

        private static string Val(IMember member, string alias) =>
            member.HasProperty(alias) ? (member.GetValue<string>(alias) ?? "").Trim() : "";

        private async Task<int> CurrentMemberIdAsync()
        {
            var cur = await _memberManager.GetCurrentMemberAsync();
            return cur?.Email == null ? 0 : (_memberService.GetByEmail(cur.Email)?.Id ?? 0);
        }
    }
}
