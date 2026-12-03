using HpskSite.Services;
using HpskSite.Services.Chat;
using HpskSite.Services.Security;
using Microsoft.AspNetCore.Mvc;

namespace HpskSite.Controllers
{
    /// <summary>
    /// Överlämning av ansvar (klubbchatten 1b-4). Den ansvariga föreslår en annan aktiv medlem; ansvaret ligger kvar tills mottagaren själv godkänt (en transaktion som prövar allt
    /// på nytt, <see cref="ChatStore.AcceptDelegation"/>). Samma gate som övriga anrop: kanalens klubb ur kanalen, en kanal man inte får läsa svarar "finns inte".
    /// </summary>
    public partial class ClubChatController
    {
        [HttpPost]
        [ValidateAntiForgeryToken]
        [InCodeAuth("inloggad; kanalens gate (CanRead) + ChatDelegationRules.CanPropose: bara kanalens ansvariga medlem; mottagaren en annan aktiv medlem som får använda chatten")]
        public async Task<IActionResult> ProposeDelegation(int channelId, int toMemberId)
        {
            var g = await ChannelGateAsync(channelId);
            if (g.Error != null) return g.Error;
            if (!ChatDelegationRules.CanPropose(g.CF, g.VF)) return Fail("Bara kanalens ansvariga kan lämna över ansvaret.", "denied");
            if (Throttled($"chat-delegate:{g.MemberId}", 10, TimeSpan.FromHours(1))) return Fail("För många försök. Vänta en stund.", "rate");

            var clubId = g.Channel!.OwnerId;
            var member = _store.GetMember(channelId, toMemberId);
            var target = await _actors.ResolveAsync(toMemberId, clubId);
            var check = ChatDelegationRules.CheckTarget(member?.State == "Active", target?.Access == ChatAccessDecision.Allowed, toMemberId == g.MemberId, g.View!.RespMemberId == toMemberId);
            if (check != ChatDelegationTarget.Ok)
                return Fail(check switch
                {
                    ChatDelegationTarget.Self => "Du är redan ansvarig. Välj en annan medlem.",
                    ChatDelegationTarget.AlreadyResponsible => "Den personen är redan ansvarig.",
                    ChatDelegationTarget.CannotUseChat => "Den personen kan inte använda klubbchatten just nu.",
                    _ => "Ansvaret kan bara lämnas över till en annan medlem i kanalen.",
                }, "target");

            var outcome = _store.ProposeDelegation(channelId, g.MemberId, toMemberId, ChatDelegationRules.ExpiresAt(DateTime.Now));
            switch (outcome)
            {
                case ChatStore.ProposeOutcome.AlreadyPending: return Fail("Det finns redan en överlämning som väntar på svar. Dra tillbaka den först.", "pending");
                case ChatStore.ProposeOutcome.NotResponsible: return Fail("Bara kanalens ansvariga kan lämna över ansvaret.", "denied");
                case ChatStore.ProposeOutcome.NotActiveMember: return Fail("Ansvaret kan bara lämnas över till en annan medlem i kanalen.", "target");
                case ChatStore.ProposeOutcome.Closed: return NotFoundJson();
            }

            // Mejl och push efter att skrivningen gjorts; ett fel stoppar aldrig överlämningen (den ligger kvar och syns i rälsen).
            try
            {
                var d = _store.PendingDelegation(channelId);
                var m = _memberService.GetById(toMemberId);
                var url = Request.PublicBase() + "/klubbchatt?clubId=" + clubId + "#vy=overlamning&id=" + d?.Id;
                if (d != null && m != null) await _alerts.DelegationProposedAsync(clubId, ClubName(clubId), d.Id, m.Name ?? "", m.Email ?? "", g.Viewer!.DisplayName, g.Channel.Name, url);
                if (d != null && _prefs.IsEnabled(toMemberId, NotificationTopics.ClubChat))
                    await _pushSubscriptions.SendToMemberAsync(toMemberId, "Klubbchatt", "Du har fått en överlämning att svara på", url, $"chat-deleg:{d.Id}");
            }
            catch { /* loggas i tjänsterna */ }
            return Json(new { success = true });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [InCodeAuth("inloggad; kanalens gate (mottagaren är aktiv medlem) + ChatDelegationRules.CanRespond: bara mottagaren av den egna obesvarade överlämningen")]
        public async Task<IActionResult> RespondDelegation(int delegationId, bool accept, bool accepted)
        {
            var d = _store.GetDelegation(delegationId);
            if (d == null) return NotFoundJson();
            var g = await ChannelGateAsync(d.ChannelId);
            if (g.Error != null) return g.Error;
            var state = ChatDelegationRules.EffectiveState(d.State, d.ExpiresDate <= DateTime.Now);
            if (!ChatDelegationRules.CanRespond(state, d.ToMemberId == g.MemberId, g.VF))
                return d.ToMemberId == g.MemberId ? Fail(state == ChatDelegationState.Expired ? "Överlämningen har förfallit." : "Överlämningen finns inte längre.", "notfound") : NotFoundJson();
            if (Throttled($"chat-delegate-respond:{g.MemberId}", 30, TimeSpan.FromMinutes(1))) return Fail("För många anrop. Vänta en stund.", "rate");

            if (!accept)
            {
                if (!_store.DeclineDelegation(d.Id, g.MemberId)) return Fail("Överlämningen finns inte längre.", "notfound");
                await NotifyProposerAsync(d, g, declined: true);
                return Json(new { success = true });
            }
            if (!accepted) return Fail("Du måste godkänna ansvaret för att ta över kanalen.", "notaccepted");
            var result = _store.AcceptDelegation(d.Id, g.MemberId, g.Viewer!.DisplayName, recipientCanUseChat: g.VF.Access == ChatAccessDecision.Allowed);
            return result switch
            {
                ChatDelegationAccept.Ok => Json(new { success = true, channelId = d.ChannelId }),
                ChatDelegationAccept.Expired => Fail("Överlämningen har förfallit.", "expired"),
                ChatDelegationAccept.SenderNoLongerResponsible => Fail("Den som ville lämna över är inte längre ansvarig, så överlämningen gäller inte längre.", "changed"),
                ChatDelegationAccept.ChannelClosed => Fail("Kanalen är stängd.", "changed"),
                ChatDelegationAccept.RecipientNotMember => Fail("Du är inte längre med i kanalen.", "changed"),
                _ => Fail("Överlämningen gick inte att godkänna. Försök igen.", "changed"),
            };
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [InCodeAuth("inloggad; kanalens gate (CanRead) + CanPropose: bara den som lämnade över drar tillbaka, och bara medan den är obesvarad")]
        public async Task<IActionResult> CancelDelegation(int channelId)
        {
            var g = await ChannelGateAsync(channelId);
            if (g.Error != null) return g.Error;
            if (!ChatDelegationRules.CanPropose(g.CF, g.VF)) return Fail("Bara kanalens ansvariga kan dra tillbaka en överlämning.", "denied");
            return _store.CancelDelegation(channelId, g.MemberId) ? Json(new { success = true }) : Fail("Det finns ingen väntande överlämning att dra tillbaka.", "notfound");
        }

        private async Task NotifyProposerAsync(ChatDelegationRow d, ChannelCtx g, bool declined)
        {
            try
            {
                if (!d.FromMemberId.HasValue) return;
                var from = _memberService.GetById(d.FromMemberId.Value);
                var clubId = g.Channel!.OwnerId;
                if (from != null)
                    await _alerts.DelegationEndedAsync(clubId, ClubName(clubId), d.Id, from.Name ?? "", from.Email ?? "", g.Viewer!.DisplayName, g.Channel.Name, declined,
                        Request.PublicBase() + "/klubbchatt?clubId=" + clubId + "#vy=om&id=" + d.ChannelId);
            }
            catch { /* loggas i tjänsterna */ }
        }
    }
}
