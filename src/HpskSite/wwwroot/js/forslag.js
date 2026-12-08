/* /forslag — Förslagslistan: röstknappen, nytt förslag, "Finns det redan?", diskussionen och administratörens åtgärder.
   Skriptet avgör inget om vem som får göra vad: servern (ForslagController) prövar allt en gång till och felmeddelandena kommer därifrån och visas som de är.
   All text från användare sätts med textContent (aldrig innerHTML); kommentarsdelen hämtas som färdig, kodad HTML från servern. Inga alert/confirm/prompt. */
(function () {
  'use strict';
  var root = document.getElementById('fl-root');
  if (!root) return;

  function token() {
    var el = root.querySelector('input[name="__RequestVerificationToken"]');
    return el ? el.value : '';
  }

  /** POST med formulärfält. Ger alltid {success, message, ...}; nätverksfel blir ett vanligt felmeddelande. */
  async function post(url, fields) {
    var fd = new FormData();
    Object.keys(fields || {}).forEach(function (k) { fd.append(k, fields[k]); });
    try {
      var r = await fetch(url, { method: 'POST', credentials: 'same-origin', headers: { 'RequestVerificationToken': token() }, body: fd });
      if (!r.ok) return { success: false, message: 'Något gick fel (' + r.status + '). Ladda om sidan och försök igen.' };
      return await r.json();
    } catch (e) {
      return { success: false, message: 'Det gick inte att nå servern. Kontrollera uppkopplingen och försök igen.' };
    }
  }

  function say(el, text, kind) {
    if (!el) return;
    el.textContent = text || '';
    el.classList.toggle('is-error', kind === 'error');
    el.classList.toggle('is-ok', kind === 'ok');
  }

  function $(id) { return document.getElementById(id); }
  var sid = root.getAttribute('data-id');

  // ── Röstknappen (listan och detaljsidan) ────────────────────────────────
  // Listan sorteras om först vid nästa sidladdning, aldrig under fokus; knappen behåller sitt namn och byter bara aria-pressed.
  document.addEventListener('click', async function (ev) {
    var btn = ev.target.closest('[data-fl-vote]');
    if (!btn || btn.disabled) return;
    var id = btn.getAttribute('data-id');
    var on = btn.getAttribute('aria-pressed') === 'true';
    btn.disabled = true;
    var res = await post('/forslag/' + id + (on ? '/ta-tillbaka' : '/rosta'));
    btn.disabled = false;
    var live = $('fl-vote-status') || $('fl-count');
    if (!res.success) { if (live) live.textContent = res.message; return; }
    btn.setAttribute('aria-pressed', res.voted ? 'true' : 'false');
    btn.classList.toggle('is-on', !!res.voted);
    var word = btn.querySelector('.fl-vote-word'); if (word) word.textContent = res.voted ? 'Röstat' : 'Rösta';
    var count = btn.querySelector('[data-fl-count]'); if (count) count.textContent = res.count;
    if (live) live.textContent = res.voted ? 'Din röst är registrerad. Förslaget har nu ' + res.count + ' röster.' : 'Din röst är borttagen. Förslaget har nu ' + res.count + ' röster.';
  });

  // ── Nytt förslag ────────────────────────────────────────────────────────
  var form = $('fl-new');
  if (form) {
    var toggle = $('fl-new-toggle'), title = $('fl-title'), body = $('fl-body'), showName = $('fl-show-name'), msg = $('fl-new-msg');
    var KEY = 'fl-draft';
    function count() { $('fl-title-count').textContent = title.value.length; $('fl-body-count').textContent = body.value.length; }
    function saveDraft() { try { sessionStorage.setItem(KEY, JSON.stringify({ t: title.value, b: body.value, n: showName.checked })); } catch (e) { /* inget utkast */ } }
    function openForm(open) {
      form.hidden = !open;
      if (toggle) toggle.setAttribute('aria-expanded', open ? 'true' : 'false');
      if (open) { title.focus(); } else if (toggle) { toggle.focus(); }
    }
    try {
      var d = JSON.parse(sessionStorage.getItem(KEY) || 'null');
      if (d) { title.value = d.t || ''; body.value = d.b || ''; showName.checked = !!d.n; if (d.t || d.b) { form.hidden = false; if (toggle) toggle.setAttribute('aria-expanded', 'true'); } }
    } catch (e) { /* inget utkast */ }
    count();
    if (toggle) toggle.addEventListener('click', function () { openForm(form.hidden); });
    $('fl-new-cancel').addEventListener('click', function () { openForm(false); });
    body.addEventListener('input', function () { count(); saveDraft(); });

    // "Finns det redan?": efter minst tre tecken, med fördröjning, och bara en kort sammanfattning i live-regionen.
    var timer = null, last = '';
    title.addEventListener('input', function () {
      count(); saveDraft();
      clearTimeout(timer);
      var q = title.value.trim();
      var box = $('fl-similar');
      if (q.length < 3) { box.hidden = true; last = ''; return; }
      timer = setTimeout(async function () {
        if (q === last) return; last = q;
        try {
          var r = await fetch('/forslag/finns-redan?q=' + encodeURIComponent(q), { credentials: 'same-origin' });
          var res = r.ok ? await r.json() : null;
          if (!res || !res.success) { box.hidden = true; return; }
          var list = $('fl-similar-list'); list.textContent = '';
          if (!res.items.length) { box.hidden = true; return; }
          $('fl-similar-summary').textContent = res.items.length + (res.items.length === 1 ? ' liknande förslag hittades.' : ' liknande förslag hittades.');
          res.items.forEach(function (it) {
            var li = document.createElement('li'); li.className = 'd-flex flex-wrap gap-2 align-items-center justify-content-between py-1';
            var span = document.createElement('span');
            var a = document.createElement('a'); a.href = it.url; a.textContent = it.title;
            var meta = document.createElement('span'); meta.className = 'small'; meta.textContent = ' · ' + it.votes + ' röster · ' + it.statusLabel;
            span.append(a, meta); li.append(span);
            if (it.open) {
              var b = document.createElement('button'); b.type = 'button'; b.className = 'btn btn-sm btn-outline-primary'; b.textContent = 'Rösta på det här i stället';
              b.addEventListener('click', async function () {
                b.disabled = true;
                var v = await post('/forslag/' + it.id + '/rosta');
                if (v.success) { try { sessionStorage.removeItem(KEY); } catch (e) { /* ok */ } window.location.href = it.url; } else { b.disabled = false; say(msg, v.message, 'error'); }
              });
              li.append(b);
            }
            list.append(li);
          });
          box.hidden = false;
        } catch (e) { box.hidden = true; }
      }, 700);
    });

    $('fl-new-send').addEventListener('click', async function () {
      var btn = this; btn.disabled = true;
      var res = await post('/forslag/nytt', { title: title.value, body: body.value, showName: showName.checked ? 'true' : 'false' });
      btn.disabled = false;
      if (!res.success) { say(msg, res.message, 'error'); return; }
      try { sessionStorage.removeItem(KEY); } catch (e) { /* ok */ }
      window.location.href = res.url + '?nytt=1';
    });
  }

  // ── Detaljsidan ─────────────────────────────────────────────────────────
  if (!sid) {
    var att = $('fl-attest');
    if (att) att.addEventListener('click', async function () {
      att.disabled = true;
      var res = await post('/forslag/intyg');
      att.disabled = false;
      if (!res.success) { say($('fl-attest-msg'), res.message, 'error'); return; }
      window.location.href = '/forslag';
    });
    return;
  }

  async function refreshComments(statusText) {
    var box = $('fl-comments');
    if (!box) return;
    try {
      var r = await fetch('/forslag/' + sid + '/kommentarer', { credentials: 'same-origin' });
      if (r.ok) box.innerHTML = await r.text();
    } catch (e) { /* kvar som den var */ }
    var live = $('fl-comment-status');
    if (live && statusText) live.textContent = statusText;
    wireCommentBox();
  }

  function inline(li, build) {
    if (li.querySelector('.fl-inline')) return null;
    var wrap = document.createElement('div'); wrap.className = 'fl-inline';
    build(wrap);
    li.querySelector('.fl-comment').append(wrap);
    return wrap;
  }

  function button(text, cls, fn) {
    var b = document.createElement('button'); b.type = 'button'; b.className = 'btn btn-sm ' + cls; b.textContent = text; b.addEventListener('click', fn); return b;
  }

  function wireCommentBox() {
    var ta = $('fl-new-comment');
    if (ta) ta.addEventListener('input', function () { $('fl-comment-count').textContent = ta.value.length; });
    var send = $('fl-comment-send');
    if (send) send.addEventListener('click', async function () {
      send.disabled = true;
      var res = await post('/forslag/' + sid + '/kommentar', { body: ta.value });
      send.disabled = false;
      if (!res.success) { say($('fl-comment-msg'), res.message, 'error'); return; }
      await refreshComments('Kommentaren är publicerad.');
    });
    document.querySelectorAll('#fl-comments [data-fl-act]').forEach(function (el) {
      el.addEventListener('click', function () {
        var li = el.closest('li[data-comment-id]');
        var cid = li.getAttribute('data-comment-id');
        var act = el.getAttribute('data-fl-act');
        if (act === 'edit') {
          var p = li.querySelector('[data-body]');
          var wrap = inline(li, function (w) {
            var t = document.createElement('textarea'); t.className = 'form-control'; t.rows = 3; t.maxLength = 2000; t.value = p.textContent; t.setAttribute('aria-label', 'Ändra kommentaren');
            var m = document.createElement('span'); m.className = 'fl-msg'; m.setAttribute('role', 'status');
            var row = document.createElement('div'); row.className = 'd-flex flex-wrap gap-2 align-items-center';
            row.append(
              button('Spara', 'btn-primary', async function () {
                var res = await post('/forslag/' + sid + '/kommentar/andra', { commentId: cid, body: t.value });
                if (!res.success) { say(m, res.message, 'error'); return; }
                await refreshComments('Kommentaren är ändrad.');
              }),
              button('Avbryt', 'btn-outline-secondary', function () { w.remove(); p.hidden = false; el.focus(); }), m);
            w.append(t, row); p.hidden = true; t.focus();
          });
          return;
        }
        if (act === 'delete' || act === 'report') {
          inline(li, function (w) {
            var m = document.createElement('span'); m.className = 'fl-msg'; m.setAttribute('role', 'status');
            var row = document.createElement('div'); row.className = 'd-flex flex-wrap gap-2 align-items-center';
            if (act === 'report') {
              var r = document.createElement('input'); r.type = 'text'; r.className = 'form-control form-control-sm'; r.maxLength = 300; r.placeholder = 'Varför anmäler du kommentaren? (valfritt)'; r.setAttribute('aria-label', 'Varför anmäler du kommentaren?');
              w.append(r);
              row.append(button('Skicka anmälan', 'btn-primary', async function () {
                var res = await post('/forslag/' + sid + '/kommentar/anmal', { commentId: cid, reason: r.value });
                if (!res.success) { say(m, res.message, 'error'); return; }
                w.remove(); say($('fl-comment-status'), 'Tack, anmälan är skickad.'); $('fl-comment-status').textContent = 'Tack, anmälan är skickad.';
              }));
            } else {
              var q = document.createElement('span'); q.className = 'small'; q.textContent = 'Ta bort kommentaren?';
              row.append(q, button('Ja, ta bort', 'btn-danger', async function () {
                var res = await post('/forslag/' + sid + '/kommentar/ta-bort', { commentId: cid });
                if (!res.success) { say(m, res.message, 'error'); return; }
                await refreshComments('Kommentaren är borttagen.');
              }));
            }
            row.append(button('Avbryt', 'btn-outline-secondary', function () { w.remove(); el.focus(); }), m);
            w.append(row);
          });
          return;
        }
        (async function () {
          var url = act === 'restore' ? '/kommentar/aterstall' : '/kommentar/hanterad';
          var res = await post('/forslag/' + sid + url, { commentId: cid });
          if (res.success) await refreshComments(act === 'restore' ? 'Kommentaren är återställd.' : 'Anmälan är hanterad.');
          else $('fl-comment-status').textContent = res.message;
        })();
      });
    });
  }
  wireCommentBox();

  // ── Förslaget: ändra och anmäl ──────────────────────────────────────────
  var msgA = $('fl-article-msg');
  var editOpen = $('fl-edit-open');
  if (editOpen) editOpen.addEventListener('click', function () {
    var bodyEl = $('fl-suggestion-body'), h1 = $('fl-h1');
    if (document.getElementById('fl-edit-box')) return;
    var box = document.createElement('div'); box.id = 'fl-edit-box'; box.className = 'fl-inline mb-3';
    var t = document.createElement('input'); t.type = 'text'; t.className = 'form-control'; t.maxLength = 80; t.value = h1.textContent; t.setAttribute('aria-label', 'Rubrik');
    var b = document.createElement('textarea'); b.className = 'form-control'; b.rows = 5; b.maxLength = 2000; b.value = bodyEl.textContent; b.setAttribute('aria-label', 'Beskrivning');
    var m = document.createElement('span'); m.className = 'fl-msg'; m.setAttribute('role', 'status');
    var row = document.createElement('div'); row.className = 'd-flex flex-wrap gap-2 align-items-center';
    row.append(
      button('Spara', 'btn-primary', async function () {
        var res = await post('/forslag/' + sid + '/andra', { title: t.value, body: b.value });
        if (!res.success) { say(m, res.message, 'error'); return; }
        window.location.reload();
      }),
      button('Avbryt', 'btn-outline-secondary', function () { box.remove(); h1.hidden = false; bodyEl.hidden = false; editOpen.focus(); }), m);
    box.append(t, b, row);
    h1.hidden = true; bodyEl.hidden = true; bodyEl.before(box); t.focus();
  });

  // Författarens "Ta bort mitt förslag": två klick (ingen confirm). Om ingen annan engagerat sig raderas det helt, annars döljs det och administratören kan radera det helt.
  var delOpen = $('fl-delete-open');
  if (delOpen) delOpen.addEventListener('click', function () {
    if (document.getElementById('fl-delete-box')) return;
    var others = delOpen.getAttribute('data-others') === '1';
    var box = document.createElement('div'); box.id = 'fl-delete-box'; box.className = 'fl-inline w-100';
    var q = document.createElement('p'); q.className = 'small mb-0';
    q.textContent = others
      ? 'Andra har röstat eller kommenterat, så förslaget raderas inte helt. Det döljs för alla, och administratören kan radera det helt om du vill det. Vill du ta bort det?'
      : 'Förslaget och din röst raderas för gott. Det går inte att ångra. Vill du ta bort det?';
    var m = document.createElement('span'); m.className = 'fl-msg'; m.setAttribute('role', 'status');
    var row = document.createElement('div'); row.className = 'd-flex flex-wrap gap-2 align-items-center';
    row.append(
      button('Ja, ta bort', 'btn-danger', async function () {
        var res = await post('/forslag/' + sid + '/ta-bort-forslag', {});
        if (!res.success) { say(m, res.message, 'error'); return; }
        window.location.href = res.url;
      }),
      button('Avbryt', 'btn-outline-secondary', function () { box.remove(); delOpen.focus(); }), m);
    box.append(q, row);
    delOpen.parentElement.after(box);
    row.querySelector('button').focus();
  });
  var delSave = $('fl-delete-save');
  if (delSave) delSave.addEventListener('click', async function () {
    delSave.disabled = true;
    var res = await post('/forslag/' + sid + '/radera', {});
    delSave.disabled = false;
    if (!res.success) { say($('fl-delete-msg'), res.message, 'error'); return; }
    window.location.href = res.url;
  });

  var repOpen = $('fl-report-open');
  if (repOpen) repOpen.addEventListener('click', function () {
    if (document.getElementById('fl-report-box')) return;
    var box = document.createElement('div'); box.id = 'fl-report-box'; box.className = 'fl-inline w-100';
    var r = document.createElement('input'); r.type = 'text'; r.className = 'form-control form-control-sm'; r.maxLength = 300; r.placeholder = 'Varför anmäler du förslaget? (valfritt)'; r.setAttribute('aria-label', 'Varför anmäler du förslaget?');
    var m = document.createElement('span'); m.className = 'fl-msg'; m.setAttribute('role', 'status');
    var row = document.createElement('div'); row.className = 'd-flex flex-wrap gap-2 align-items-center';
    row.append(
      button('Skicka anmälan', 'btn-primary', async function () {
        var res = await post('/forslag/' + sid + '/anmal', { reason: r.value });
        if (!res.success) { say(m, res.message, 'error'); return; }
        box.remove(); say(msgA, 'Tack, anmälan är skickad.', 'ok');
      }),
      button('Avbryt', 'btn-outline-secondary', function () { box.remove(); repOpen.focus(); }), m);
    box.append(r, row);
    repOpen.parentElement.after(box); r.focus();
  });

  // ── Administratören ─────────────────────────────────────────────────────
  var st = $('fl-status-save');
  if (st) st.addEventListener('click', async function () {
    st.disabled = true;
    var res = await post('/forslag/' + sid + '/status', { status: $('fl-status-select').value, expected: root.getAttribute('data-status'), note: $('fl-status-note').value });
    st.disabled = false;
    if (!res.success) { say($('fl-status-msg'), res.message, 'error'); return; }
    window.location.reload();
  });
  var mg = $('fl-merge-save');
  if (mg) mg.addEventListener('click', async function () {
    var target = $('fl-merge-target').value;
    if (!target) { say($('fl-merge-msg'), 'Välj vilket förslag det ska slås ihop med.', 'error'); return; }
    mg.disabled = true;
    var res = await post('/forslag/' + sid + '/sla-ihop', { targetId: target, note: $('fl-merge-note').value });
    mg.disabled = false;
    if (!res.success) { say($('fl-merge-msg'), res.message, 'error'); return; }
    window.location.href = res.url;
  });
  var hd = $('fl-hide-save');
  if (hd) hd.addEventListener('click', async function () {
    hd.disabled = true;
    var res = await post('/forslag/' + sid + '/dolj', { reason: $('fl-hide-reason').value });
    hd.disabled = false;
    if (!res.success) { say($('fl-hide-msg'), res.message, 'error'); return; }
    window.location.reload();
  });
  document.querySelectorAll('[data-fl-admin]').forEach(function (el) {
    el.addEventListener('click', async function () {
      var act = el.getAttribute('data-fl-admin');
      var res = await post('/forslag/' + sid + (act === 'unhide' ? '/visa' : '/anmal-hanterad'));
      if (res.success) window.location.reload(); else say(msgA, res.message, 'error');
    });
  });

  // Efter ett nytt förslag: bekräftelsen står kvar tills sidan lämnas.
  if (/[?&]nytt=1/.test(window.location.search) && msgA) say(msgA, 'Tack, ditt förslag är inlagt. Du får ett mejl när något händer med det.', 'ok');
})();
