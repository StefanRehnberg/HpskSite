/* Pricken på "Förslag" i avatarmenyn. Hämtas först när menyn öppnas (ingen fråga per sidvisning). Pricken betyder "något av mina förslag eller något jag röstat på har fått svar"
   och drivs av en sedd-logg på servern, aldrig av en omräkning mot "senaste". Ett svar med show=false (under 18, brytaren av) lämnar länken orörd. */
(function () {
  'use strict';
  var menu = document.querySelector('.user-dropdown');
  var badge = document.getElementById('navForslagNy');
  var link = document.getElementById('navForslagLink');
  if (!menu || !badge || !link) return;
  var done = false;
  menu.addEventListener('show.bs.dropdown', async function () {
    if (done) return;
    done = true;
    try {
      var r = await fetch('/forslag/nav', { credentials: 'same-origin', cache: 'no-store' });
      if (!r.ok) return;
      var res = await r.json();
      if (res && res.show && res.unread > 0) {
        badge.textContent = '';
        badge.append(String(res.unread));
        var hidden = document.createElement('span'); hidden.className = 'visually-hidden'; hidden.textContent = ' förslag med nytt svar';
        badge.append(hidden);
        badge.style.display = '';
      }
    } catch (e) { /* ingen prick */ }
  });
})();
