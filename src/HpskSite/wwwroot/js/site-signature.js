/* Signaturen i textrutan (Hemsidans textblock och nyhetsskrivningen). Delas av hemsidan.js och site-news-edit.js, så att de beter sig likadant.

   I texten lagras bara ett medlemsnummer: <hpsk-signatur member="123"></hpsk-signatur>. Namn, bild och roll hämtas när sidan visas (SiteSignatures på
   servern), så de följer med när personen byter bild eller får en ny roll. Här i redigeraren visas signaturen som en ruta (avatar, namn, roll) som går att
   markera och ta bort men inte skriva i. Man kan bara skriva under som sig själv: servern tar bort andras nummer vid sparning.

   Användning (textrutan är HpskEditor, se hpsk-editor.js):
     const sig = HpskSignature.create({ get: ids => Promise<{ success, me, reason, items }> });
     const c = sig.controls(h);
     HpskEditor.create(node, { signature: sig.editorOptions }).then(ed => { ...; c.bind(ed, html); });
   c.node är knappen Infoga signatur med en hjälprad. Inga prompt/confirm/alert. */
(function (global) {
  'use strict';
  const TAG = 'hpsk-signatur';
  const ID_RX = /<hpsk-signatur member="(\d{1,9})"/g;

  const idsIn = html => { const out = new Set(); let m; ID_RX.lastIndex = 0; while ((m = ID_RX.exec(html || ''))) out.add(parseInt(m[1], 10)); return [...out]; };
  const safePicture = u => typeof u === 'string' && u.length <= 500 && ((u.startsWith('/') && !u.startsWith('//')) || /^https:\/\//i.test(u));

  /** Fyller ett element med samma uppbyggnad som servern ritar (.hs-sig), eller en dämpad rad när medlemmen inte får visas. Bara textNode/DOM, aldrig innerHTML. */
  function fill(el, info) {
    el.textContent = '';
    if (!info) {
      const p = document.createElement('span');
      p.className = 'hs-sig-missing';
      p.textContent = info === undefined ? 'Hämtar signaturen…' : 'Signaturen visas inte (personen hör inte till föreningen).';
      el.append(p);
      return;
    }
    const wrap = document.createElement('div'); wrap.className = 'hs-sig';
    const av = document.createElement('span'); av.className = 'hs-sig-av'; av.setAttribute('aria-hidden', 'true');
    av.append(document.createTextNode(info.initials || '?'));
    if (safePicture(info.picture)) {
      const img = document.createElement('img'); img.alt = ''; img.src = info.picture;
      img.addEventListener('error', () => img.remove());
      av.append(img);
    }
    const who = document.createElement('span'); who.className = 'hs-sig-who';
    const nm = document.createElement('span'); nm.className = 'hs-sig-name'; nm.textContent = info.name || '';
    who.append(nm);
    if (info.role) { const rl = document.createElement('span'); rl.className = 'hs-sig-role'; rl.textContent = info.role; who.append(rl); }
    wrap.append(av, who);
    el.append(wrap);
  }

  function create(opts) {
    const cache = new Map();   // medlemsnummer -> info, eller null när medlemmen inte får visas
    const state = { me: null, reason: '', loaded: false, editors: new Set() };

    async function load(ids) {
      const need = ids.filter(i => !cache.has(i));
      let r = null;
      try { r = await opts.get(need); } catch { r = null; }
      if (!r || !r.success) return false;
      state.me = r.me || null; state.reason = r.reason || ''; state.loaded = true;
      if (r.me) cache.set(r.me.memberId, r.me);
      for (const it of (r.items || [])) cache.set(it.memberId, it);
      for (const i of need) if (!cache.has(i)) cache.set(i, null);
      return true;
    }

    // Ritar om alla signaturrutor i en redigerare när uppgifterna kommit (rutorna ritades först som "Hämtar signaturen …").
    function repaint(ed) {
      const root = ed.editable;
      if (!root) return;
      root.querySelectorAll('.hs-sig-edit').forEach(box => {
        const body = box.querySelector('.hs-sig-edit-body');
        const id = parseInt(box.getAttribute('data-sig-member'), 10);
        if (body) fill(body, cache.has(id) ? cache.get(id) : undefined);
      });
    }

    // Skickas som alternativ till HpskEditor.create: editorn ritar själv rutan (noden hpsk-signatur) och ber den här funktionen fylla den.
    const editorOptions = { render: (el, id) => fill(el, cache.has(id) ? cache.get(id) : undefined) };

    /** Knappen Infoga signatur med sin hjälprad. `h` är sidans egen elementbyggare. bind() kopplar den till textrutan och hämtar vem man är. */
    function controls(h) {
      const btn = h('button', { type: 'button', class: 'btn btn-sm btn-outline-secondary', 'data-sig-insert': '1' },
        h('i', { class: 'bi bi-person-badge me-1', 'aria-hidden': 'true' }), 'Infoga signatur');
      btn.disabled = true;
      const hint = h('span', { class: 'small text-muted ms-1', role: 'status' });
      const node = h('span', { class: 'd-inline-flex align-items-center' }, btn, hint);
      function bind(ed, html) {
        state.editors.add(ed);
        load(idsIn(html)).then(ok => {
          if (!ok) { hint.textContent = 'Signaturen kunde inte hämtas.'; return; }
          repaint(ed);
          if (state.me) { btn.disabled = false; btn.title = 'Lägger in ditt namn, din bild och din roll'; }
          else hint.textContent = state.reason;
        });
        btn.addEventListener('click', () => {
          if (!state.me) return;
          cache.set(state.me.memberId, state.me);
          ed.insertSignature(state.me.memberId);
        });
      }
      return { node, bind };
    }

    return { editorOptions, controls, _fill: fill };
  }

  global.HpskSignature = { create, idsIn };
})(window);
