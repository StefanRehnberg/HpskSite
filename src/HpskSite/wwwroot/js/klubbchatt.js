/* Klubbchatt (1a). Skalet ligger i Views/Klubbchatt.cshtml; all åtkomst prövas av ClubChatController per anrop.
   Text sätts ALLTID med textContent (aldrig innerHTML med användartext). Poll är korrekthetsvägen: ingen hubb i 1a. */
(function () {
    'use strict';

    var CFG = window.KC_CONFIG || {};
    var BASE = '/umbraco/surface/ClubChat/';
    var POLL_VISIBLE_MS = 20000;
    var POLL_HIDDEN_MS = 60000;
    var S = { st: null, admin: null, cur: null, timer: null, sending: false, view: { name: '', id: 0 } };

    // ── Hjälpare ──────────────────────────────────────────────────────────────────────────
    function $(id) { return document.getElementById(id); }
    function h(tag, props) {
        var el = document.createElement(tag);
        props = props || {};
        Object.keys(props).forEach(function (k) {
            var v = props[k];
            if (v == null || v === false) return;
            if (k === 'class') el.className = v;
            else if (k === 'text') el.textContent = v;
            else if (k.indexOf('on') === 0) el.addEventListener(k.slice(2), v);
            else el.setAttribute(k, v === true ? '' : v);
        });
        for (var i = 2; i < arguments.length; i++) append(el, arguments[i]);
        return el;
    }
    function append(el, kid) {
        if (kid == null || kid === false) return;
        if (Array.isArray(kid)) kid.forEach(function (k) { append(el, k); });
        else el.appendChild(typeof kid === 'string' ? document.createTextNode(kid) : kid);
    }
    function clear(el) { while (el.firstChild) el.removeChild(el.firstChild); }
    function token() { var t = document.querySelector('#kcApp input[name="__RequestVerificationToken"]'); return t ? t.value : ''; }
    function localToday() { var d = new Date(); return d.getFullYear() + '-' + ('0' + (d.getMonth() + 1)).slice(-2) + '-' + ('0' + d.getDate()).slice(-2); }
    function localYesterday() { var d = new Date(Date.now() - 86400000); return d.getFullYear() + '-' + ('0' + (d.getMonth() + 1)).slice(-2) + '-' + ('0' + d.getDate()).slice(-2); }
    function dayLabel(iso) {
        if (iso === localToday()) return 'Idag';
        if (iso === localYesterday()) return 'Igår';
        var p = iso.split('-'), months = ['januari', 'februari', 'mars', 'april', 'maj', 'juni', 'juli', 'augusti', 'september', 'oktober', 'november', 'december'];
        return parseInt(p[2], 10) + ' ' + months[parseInt(p[1], 10) - 1] + ' ' + p[0];
    }
    function initials(name) {
        var p = (name || '?').trim().split(/\s+/);
        return ((p[0] || '?')[0] + (p.length > 1 ? p[p.length - 1][0] : '')).toUpperCase();
    }
    function nonce() {
        var a = new Uint8Array(12);
        (window.crypto || window.msCrypto).getRandomValues(a);
        return Array.prototype.map.call(a, function (b) { return ('0' + b.toString(16)).slice(-2); }).join('');
    }
    function isMobile() { return window.matchMedia && window.matchMedia('(max-width: 991px)').matches; }

    function get(action, params) {
        var qs = Object.keys(params || {}).map(function (k) { return encodeURIComponent(k) + '=' + encodeURIComponent(params[k]); }).join('&');
        return fetch(BASE + action + (qs ? '?' + qs : ''), { credentials: 'same-origin', headers: { 'Accept': 'application/json' } })
            .then(parse);
    }
    function post(action, params) {
        var body = new URLSearchParams();
        Object.keys(params || {}).forEach(function (k) { if (params[k] != null) body.append(k, params[k]); });
        return fetch(BASE + action, {
            method: 'POST', credentials: 'same-origin',
            headers: { 'Content-Type': 'application/x-www-form-urlencoded', 'RequestVerificationToken': token(), 'Accept': 'application/json' },
            body: body.toString()
        }).then(parse);
    }
    function parse(r) {
        if (r.status === 401 || r.status === 403) return { success: false, code: 'login', message: 'Logga in igen.' };
        return r.json().catch(function () { return { success: false, message: 'Oväntat svar från servern.' }; });
    }

    function showMsg(text, kind) {
        var box = $('kcMsg'); clear(box);
        if (!text) return;
        box.appendChild(h('div', { class: 'alert alert-' + (kind || 'danger'), role: 'alert' }, text));
    }

    // Dialoger: EN för frågor, EN för formulär (aldrig confirm/prompt/alert).
    function modal(id) { return bootstrap.Modal.getOrCreateInstance($(id)); }
    function ask(title, text, okLabel, onOk, danger) {
        $('kcConfirmTitle').textContent = title;
        $('kcConfirmText').textContent = text;
        var ok = $('kcConfirmOk'); ok.textContent = okLabel || 'OK';
        ok.className = 'btn ' + (danger ? 'btn-danger' : 'btn-primary');
        var fresh = ok.cloneNode(true); ok.parentNode.replaceChild(fresh, ok);
        fresh.addEventListener('click', function () { modal('kcConfirmModal').hide(); onOk(); });
        modal('kcConfirmModal').show();
    }
    function form(title, bodyEl, okLabel, onOk) {
        $('kcFormTitle').textContent = title;
        var body = $('kcFormBody'); clear(body); body.appendChild(bodyEl);
        $('kcFormErr').classList.add('d-none');
        [].forEach.call(document.querySelectorAll('#kcFormModal .kc-extra'), function (n) { n.parentNode.removeChild(n); });
        var ok = $('kcFormOk'); ok.textContent = okLabel || 'OK'; ok.disabled = false;
        var fresh = ok.cloneNode(true); ok.parentNode.replaceChild(fresh, ok);
        fresh.addEventListener('click', function () {
            fresh.disabled = true;
            Promise.resolve(onOk()).then(function (err) {
                if (err) { $('kcFormErr').textContent = err; $('kcFormErr').classList.remove('d-none'); fresh.disabled = false; }
                else modal('kcFormModal').hide();
            });
        });
        modal('kcFormModal').show();
    }

    // ── Adress: #vy=kanal&id=5 ─────────────────────────────────────────────────────────────
    function readHash() {
        var out = { name: '', id: 0 };
        (location.hash || '').replace(/^#/, '').split('&').forEach(function (kv) {
            var p = kv.split('=');
            if (p[0] === 'vy') out.name = decodeURIComponent(p[1] || '');
            if (p[0] === 'id') out.id = parseInt(p[1], 10) || 0;
        });
        return out;
    }
    function go(name, id) {
        var next = '#vy=' + name + (id ? '&id=' + id : '');
        if (location.hash === next) route(); else location.hash = next;
    }

    // ── Start ──────────────────────────────────────────────────────────────────────────────
    function load(thenRoute) {
        return get('State', CFG.clubId ? { clubId: CFG.clubId } : {}).then(function (st) {
            if (!st.success) { S.st = null; renderError(st); return; }
            S.st = st;
            if (!CFG.clubId) CFG.clubId = st.clubId;
            renderRail();
            if (thenRoute !== false) route();
        });
    }

    function renderError(st) {
        $('kcOrg').textContent = 'Klubbchatt'; $('kcRole').textContent = '';
        clear($('kcRailLinks')); clear($('kcActions'));
        $('kcTitle').textContent = 'Klubbchatt'; $('kcSub').textContent = '';
        document.getElementById('kcApp').classList.add('kc-incanal');
        var body = $('kcBody'); clear(body);
        body.appendChild(card(st.code === 'login' ? 'Logga in för att använda klubbchatten' : 'Klubbchatten kunde inte öppnas',
            st.message || 'Något gick fel. Försök igen om en stund.'));
    }

    function card(title, text, extra) {
        return h('div', { class: 'kc-card' }, h('h2', { text: title }), text ? h('p', { class: 'kc-help mb-0', text: text }) : null, extra);
    }

    // ── Rälsen ─────────────────────────────────────────────────────────────────────────────
    function renderRail() {
        var st = S.st;
        $('kcOrg').textContent = st.clubName || 'Klubbchatt';
        $('kcRole').textContent = st.isModerator ? 'Ansvarig' : 'Medlem';
        var wrap = $('kcClubWrap'), sel = $('kcClub');
        if (st.clubs && st.clubs.length > 1) {
            wrap.classList.remove('d-none'); clear(sel);
            st.clubs.forEach(function (c) { sel.appendChild(h('option', { value: c.id, text: c.name, selected: c.id === st.clubId })); });
            sel.onchange = function () { CFG.clubId = parseInt(sel.value, 10); S.cur = null; location.hash = ''; load(); };
        } else wrap.classList.add('d-none');

        var rail = $('kcRailLinks'); clear(rail);
        if (!st.available || st.access !== 'Allowed') return;
        var here = readHash();
        function link(label, name, id, badge, warn) {
            var on = here.name === name && (!id || here.id === id);
            return h('a', { class: 'kc-nav' + (on ? ' on' : ''), href: '#vy=' + name + (id ? '&id=' + id : '') },
                h('span', { text: label }), badge ? h('span', { class: 'kc-badge' + (warn ? ' warn' : ''), text: badge }) : null);
        }
        rail.appendChild(h('div', { class: 'kc-h', text: 'Kanaler' }));
        var any = false;
        (st.channels || []).forEach(function (c) {
            any = true;
            rail.appendChild(link(c.name, 'kanal', c.id, c.unreadLabel || null));
        });
        if (!st.clubChannelOpened) rail.appendChild(link('Hela klubben', 'oppna', 0, st.canOpenClub ? 'Ej öppnad' : null, true));
        if (st.canOpenBoard) rail.appendChild(link('Öppna styrelsekanalen', 'oppna', 0, null));
        rail.appendChild(h('div', { class: 'kc-h', text: 'Mer' }));
        rail.appendChild(link('Notiser och tysta kanaler', 'notiser'));
        if (st.isModerator) rail.appendChild(link('Rapporter', 'rapporter', 0, st.reportsOpen > 0 ? String(st.reportsOpen) : null, true));
        if (st.isModerator) rail.appendChild(link('Räckvidd', 'rackvidd'));
        if (S.admin) rail.appendChild(link('Sajtadmin', 'admin', 0, S.admin.escalated && S.admin.escalated.length ? String(S.admin.escalated.length) : null, true));
        if (!any && st.clubChannelOpened) rail.appendChild(h('div', { class: 'kc-help px-3', text: 'Inga kanaler du kan se än.' }));
    }

    // ── Routning ───────────────────────────────────────────────────────────────────────────
    function route() {
        stopPoll();
        var st = S.st; if (!st) return;
        var app = $('kcApp');
        showMsg('');
        clear($('kcActions'));
        if (!st.available) { app.classList.add('kc-incanal'); return viewUnavailable(); }
        if (st.access !== 'Allowed') { app.classList.add('kc-incanal'); return viewLocked(); }

        var v = readHash();
        if (!v.name) {
            if (isMobile()) { app.classList.remove('kc-incanal'); return viewListHint(); }
            var first = (st.channels || [])[0];
            if (first) { history.replaceState(null, '', '#vy=kanal&id=' + first.id); v = { name: 'kanal', id: first.id }; }
            else { history.replaceState(null, '', '#vy=oppna'); v = { name: 'oppna', id: 0 }; }
        }
        S.view = v;
        app.classList.add('kc-incanal');
        renderRail();
        if (v.name === 'kanal') return viewChannel(v.id);
        if (v.name === 'oppna') return viewOpen();
        if (v.name === 'notiser') return viewNotifications();
        if (v.name === 'rapporter') return viewReports();
        if (v.name === 'rackvidd') return viewReach();
        if (v.name === 'admin') return viewAdmin();
        viewListHint();
    }

    function viewListHint() {
        $('kcTitle').textContent = 'Klubbchatt'; $('kcSub').textContent = S.st.clubName || '';
        var body = $('kcBody'); clear(body);
        body.appendChild(card('Välj en kanal', 'Kanalerna finns i listan.'));
    }

    // ── Ej öppen / låst läge ───────────────────────────────────────────────────────────────
    function viewUnavailable() {
        $('kcTitle').textContent = 'Klubbchatt'; $('kcSub').textContent = S.st.clubName || '';
        var r = S.st.reason, body = $('kcBody'); clear(body);
        body.appendChild(card(r === 'DpaMissing' ? 'Klubbens personuppgiftsavtal behöver godkännas först' : 'Klubbchatten är inte öppen för er klubb än',
            r === 'DpaMissing'
                ? 'Klubbens administratör godkänner avtalet (PUB) under klubbadmin. Därefter kan klubbchatten öppnas.'
                : 'Vi öppnar klubbchatten för klubbarna i omgångar. Du får veta när den är öppen.'));
    }

    function viewLocked() {
        $('kcTitle').textContent = 'Klubbchatt'; $('kcSub').textContent = S.st.clubName || '';
        var a = S.st.access, body = $('kcBody'); clear(body);
        var ic, title, text, extra = null;
        if (a === 'Minor') {
            ic = '18'; title = 'Klubbchatten är för medlemmar från 18 år';
            text = 'Du får fortfarande utskick, påminnelser och nyheter från klubben. Klubbchatten öppnar vi för yngre medlemmar senare.';
            extra = h('a', { class: 'btn btn-outline-secondary', href: '/' }, 'Till startsidan');
        } else if (a === 'AgeInvalid') {
            ic = '?'; title = 'Kontrollera ditt personnummer';
            text = 'Klubbchatten kräver att du är 18 år eller äldre. Vi läser åldern ur ditt personnummer, men det du lagt in går inte att läsa som ett giltigt personnummer. Rätta det så öppnas chatten direkt.';
            extra = h('a', { class: 'btn btn-primary', href: '/user-profile-page' }, 'Gå till din profil');
        } else {
            ic = '?'; title = 'Lägg in ditt personnummer för att komma in';
            text = 'Klubbchatten kräver att du är 18 år eller äldre. Vi läser åldern ur ditt personnummer, och det saknas i din profil. Lägg in det så öppnas chatten direkt.';
            extra = h('a', { class: 'btn btn-primary', href: '/user-profile-page' }, 'Lägg in personnummer');
        }
        body.appendChild(h('div', { class: 'kc-card' }, h('div', { class: 'kc-lock' },
            h('div', { class: 'kc-ic', text: ic }),
            h('div', null, h('h2', { class: 'h5', text: title }), h('p', { class: 'kc-help', text: text }), extra))));
    }

    // ── Öppna kanalen: ansvarsförbindelsen ─────────────────────────────────────────────────
    function viewOpen() {
        var st = S.st, body = $('kcBody'); clear(body);
        $('kcTitle').textContent = 'Öppna klubbchatten'; $('kcSub').textContent = st.clubName;
        var canClub = !st.clubChannelOpened && st.canOpenClub, canBoard = st.canOpenBoard;
        if (!canClub && !canBoard) {
            body.appendChild(card(st.clubChannelOpened ? 'Allt är öppnat' : 'Kanalen är inte öppnad än',
                st.clubChannelOpened ? 'Hela klubbens kanal är öppen.' : 'Klubbens ' + (st.clubHasBoard ? 'styrelse' : 'administratör') + ' öppnar kanalen när den är redo. Du får se den här så fort den är öppen.'));
            return;
        }
        if (canClub) body.appendChild(openCard('Club', 'Hela klubben', st.responsibleText));
        if (canBoard) body.appendChild(openCard('Board', 'Styrelsen', 'Styrelsen'));
        if (canClub && !st.clubHasBoard) body.appendChild(h('div', { class: 'kc-band' }, h('span', null,
            'Klubben har ingen styrelse inlagd i pistol.nu. Klubbadmin är ansvarig tills styrelsen lagts in. Kanalen blir inte skrivskyddad.')));
    }

    function openCard(kind, name, who) {
        var chk = h('input', { type: 'checkbox', id: 'kcAcc' + kind, class: 'form-check-input mt-1' });
        var btn = h('button', { class: 'btn btn-primary', type: 'button', disabled: true, text: 'Godkänn och öppna kanalen' });
        chk.addEventListener('change', function () { btn.disabled = !chk.checked; });
        btn.addEventListener('click', function () {
            btn.disabled = true;
            post('OpenChannel', { clubId: S.st.clubId, kind: kind, accepted: 'true' }).then(function (r) {
                if (!r.success) { showMsg(r.message); btn.disabled = false; return; }
                load(false).then(function () { go('kanal', r.channelId); });
            });
        });
        return h('div', { class: 'kc-card', style: 'border-color:var(--bs-primary)' },
            h('h2', { text: 'Innan kanalen "' + name + '" öppnas' }),
            h('p', { class: 'fw-semibold', text: who + ' ansvarar för kanalen.' }),
            h('ol', { class: 'ps-3' },
                h('li', { text: kind === 'Board' ? 'Styrelsens ledamöter tar bort inlägg som bryter mot klubbens regler.' : 'Ansvarig tar bort inlägg som bryter mot klubbens regler.' }),
                h('li', { text: 'Alla ansvariga får rapporter om inlägg. Någon av er svarar inom sju dagar, annars går rapporten vidare till pistol.nu.' }),
                h('li', { text: 'Byter styrelsen vid årsmötet går ansvaret till den nya styrelsen. Finns ingen styrelse inlagd är klubbadmin ansvarig tills ni lagt in den.' })),
            h('p', { class: 'kc-help', text: 'Om något uppenbart olagligt blir kvar kan den som har uppsikt vara ansvarig. Därför ska ansvaret alltid ligga hos någon som kan agera. Texten granskas av jurist före lansering.' }),
            h('label', { class: 'd-flex gap-2 align-items-start mb-3', for: 'kcAcc' + kind }, chk, h('span', { text: 'Jag har läst och godkänner för ' + who.toLowerCase() + 's räkning.' })),
            btn);
    }

    // ── Kanalen ────────────────────────────────────────────────────────────────────────────
    function channelOf(id) { return (S.st.channels || []).filter(function (c) { return c.id === id; })[0]; }

    function viewChannel(id) {
        var ch = channelOf(id), body = $('kcBody'); clear(body);
        if (!ch) { $('kcTitle').textContent = 'Klubbchatt'; body.appendChild(card('Kanalen finns inte', 'Välj en kanal i listan.')); return; }
        $('kcTitle').textContent = ch.name;
        var sub = ch.kind === 'Board' ? 'Bara styrelsen' : (S.st.responsibleText ? 'Ansvarig: ' + S.st.responsibleText : '');
        $('kcSub').textContent = sub;
        document.title = ch.name + ' – Klubbchatt';

        var acts = $('kcActions');
        acts.appendChild(h('span', { class: 'kc-state ' + (ch.writeMode === 'AdminOnly' ? 'wait' : 'blue'), text: ch.writeMode === 'AdminOnly' ? 'Bara admin skriver' : 'Alla skriver' }));
        acts.appendChild(h('button', { class: 'btn btn-sm btn-outline-secondary', type: 'button', text: ch.muted ? 'Slå på ljud' : 'Tysta kanalen',
            onclick: function () { post('Mute', { channelId: ch.id, muted: String(!ch.muted) }).then(function (r) { if (r.success) { ch.muted = !ch.muted; route(); } else showMsg(r.message); }); } }));
        acts.appendChild(h('button', { class: 'btn btn-sm btn-outline-secondary', type: 'button', text: 'Om kanalen', onclick: function () { aboutChannel(ch); } }));

        var bands = h('div', { id: 'kcBands' }), feed = h('div', { class: 'kc-feed' });
        var scroll = h('div', { class: 'kc-scroll', id: 'kcScroll', tabindex: '0', 'aria-label': 'Meddelanden' });
        feed.appendChild(scroll);
        var compose = h('div', { class: 'kc-compose', id: 'kcCompose' });
        feed.appendChild(compose);
        body.appendChild(bands); body.appendChild(feed);

        S.cur = { id: ch.id, latest: [], older: [], hasOlder: false, lastReadSent: ch.unread ? 0 : (ch.lastMessageId || 0), canWrite: ch.canWrite, sig: '' };
        fetchLatest(true);
        startPoll();
    }

    function fetchLatest(first) {
        var cur = S.cur; if (!cur) return Promise.resolve();
        return get('Messages', { channelId: cur.id }).then(function (r) {
            if (!S.cur || S.cur.id !== cur.id) return;
            if (!r.success) { if (first) { clear($('kcBody')); $('kcBody').appendChild(card('Kanalen kunde inte öppnas', r.message)); } return; }
            var sig = r.messages.map(function (m) { return m.id; }).join(',') + '|' + r.canWrite + '|' + r.readOnlyReason;
            cur.canWrite = r.canWrite; cur.readOnlyReason = r.readOnlyReason; cur.canModerate = r.canModerate;
            cur.hasOlder = cur.older.length ? cur.hasOlder : r.hasOlder;
            cur.historyFrom = r.historyFrom; cur.bandDismissed = r.bandDismissed;
            var changed = sig !== cur.sig;
            cur.sig = sig; cur.latest = r.messages; cur.lastMessageId = r.lastMessageId;
            if (first) renderBands();
            if (changed || first) renderFeed(first);
            if (first) renderCompose();
            markRead();
        });
    }

    function renderBands() {
        var cur = S.cur, ch = channelOf(cur.id), box = $('kcBands'); if (!box) return; clear(box);
        if (cur.historyFrom && !cur.bandDismissed) {
            box.appendChild(h('div', { class: 'kc-band info' },
                h('span', null, 'Klubbens medlemmar ser vad du skriver. pistol.nu läser det bara om någon rapporterar det. Du ser meddelanden från den dag du gick med, ' + dayLabel(cur.historyFrom) + '.'),
                h('button', { class: 'btn btn-sm btn-outline-primary', type: 'button', text: 'Uppfattat',
                    onclick: function () { post('DismissBand', { channelId: cur.id }).then(function () { cur.bandDismissed = true; renderBands(); }); } })));
        }
        var notifOff = (typeof Notification === 'undefined') || Notification.permission !== 'granted' || !S.st.pushOn;
        if (notifOff && ch && !ch.muted) {
            box.appendChild(h('div', { class: 'kc-band' },
                h('span', { text: 'Du får inga notiser från ' + ch.name + '. Slå på så märker du när något händer.' }),
                h('a', { class: 'btn btn-sm btn-outline-secondary', href: '/user-profile-page#notiser', text: 'Slå på' })));
        }
    }

    function allMessages() { return S.cur.older.concat(S.cur.latest); }

    // Dator: flödet har en egen scrollruta. Telefon: SIDAN scrollar (skrivrutan är fast nederst), så mätningen görs på dokumentet.
    function scroller() { return isMobile() ? (document.scrollingElement || document.documentElement) : $('kcScroll'); }

    function renderFeed(forceBottom) {
        var cur = S.cur, scroll = $('kcScroll'); if (!scroll) return;
        var sc = scroller();
        var atBottom = forceBottom || (sc.scrollHeight - sc.scrollTop - sc.clientHeight < 80);
        var prevHeight = sc.scrollHeight, prevTop = sc.scrollTop;
        clear(scroll);
        var msgs = allMessages();
        if (cur.hasOlder) {
            scroll.appendChild(h('div', { class: 'text-center py-2' }, h('button', { class: 'btn btn-sm btn-outline-secondary', type: 'button', text: 'Visa äldre', onclick: loadOlder })));
        }
        if (!msgs.length) {
            var ch = channelOf(cur.id);
            scroll.appendChild(h('div', { class: 'kc-empty' }, h('b', { text: ch && ch.kind === 'Board' ? 'Här samlas styrelsen' : 'Här samlas ' + (S.st.clubName || 'klubben') }),
                'Klubbens medlemmar skriver här. Ansvarig för kanalen är ' + (S.st.responsibleText || 'styrelsen').toLowerCase() + '. Alla medlemmar från 18 år ser det som skrivs.'));
        }
        var lastDay = '';
        msgs.forEach(function (m) {
            if (m.date !== lastDay) { lastDay = m.date; scroll.appendChild(h('div', { class: 'kc-day', text: dayLabel(m.date) })); }
            scroll.appendChild(messageEl(m));
        });
        if (atBottom) sc.scrollTop = sc.scrollHeight;
        else if (cur.prepended) { sc.scrollTop = sc.scrollHeight - prevHeight + prevTop; cur.prepended = false; }
        else sc.scrollTop = prevTop;
    }

    function messageEl(m) {
        var menuItems = [];
        if (m.canReport) menuItems.push(h('li', null, h('button', { class: 'dropdown-item', type: 'button', text: 'Rapportera', onclick: function () { reportDialog(m); } })));
        if (m.canDelete) {
            if (menuItems.length) menuItems.push(h('li', null, h('hr', { class: 'dropdown-divider' })));
            menuItems.push(h('li', null, h('button', { class: 'dropdown-item text-danger', type: 'button', text: 'Ta bort', onclick: function () { deleteMessage(m); } })));
        }
        var more = null;
        if (menuItems.length) {
            var toggle = h('button', { class: 'btn btn-sm', type: 'button', 'data-bs-toggle': 'dropdown', 'aria-label': 'Åtgärder', 'aria-expanded': 'false', text: '⋯' });
            more = h('div', { class: 'kc-more dropdown' }, toggle, h('ul', { class: 'dropdown-menu dropdown-menu-end' }, menuItems));
            new bootstrap.Dropdown(toggle, { popperConfig: { strategy: 'fixed' } });
        }
        return h('div', { class: 'kc-msg' + (m.isOwn ? ' own' : '') + (m.isSystem ? ' sys' : ''), 'data-id': m.id },
            h('div', { class: 'kc-av', 'aria-hidden': 'true', text: m.isOwn ? 'DU' : initials(m.authorName) }),
            h('div', { class: 'kc-body' },
                h('div', { class: 'kc-meta' }, h('b', { text: m.isOwn ? 'Du' : m.authorName }), h('span', { text: m.time })),
                h('p', { class: 'kc-text', text: m.body })),
            more);
    }

    function renderCompose() {
        var cur = S.cur, box = $('kcCompose'); if (!box) return; clear(box);
        if (!cur.canWrite) {
            var why = {
                'no-responsible': 'Kanalen är skrivskyddad tills en ansvarig har godkänt den.',
                'admin-only': 'Bara klubbens administratörer skriver i den här kanalen. Du kan läsa.',
                'closed': 'Kanalen är stängd.',
                'not-a-member': 'Du läser den här kanalen men är inte med i den.'
            }[cur.readOnlyReason] || 'Du kan läsa men inte skriva här.';
            box.appendChild(h('div', { class: 'kc-help', text: why }));
            return;
        }
        var ta = h('textarea', { class: 'form-control', id: 'kcText', rows: '2', maxlength: '2000', placeholder: 'Skriv till klubben, till exempel: Är någon på banan i kväll?', 'aria-label': 'Skriv till klubben' });
        var btn = h('button', { class: 'btn btn-primary', type: 'button', text: 'Skicka' });
        var counter = h('span', { class: 'kc-help', text: '' });
        ta.addEventListener('input', function () { counter.textContent = ta.value.length > 1800 ? (2000 - ta.value.length) + ' tecken kvar' : ''; });
        ta.addEventListener('keydown', function (e) { if ((e.ctrlKey || e.metaKey) && e.key === 'Enter') { e.preventDefault(); btn.click(); } });
        var pendingNonce = nonce();
        btn.addEventListener('click', function () {
            var text = ta.value.trim();
            if (!text || S.sending) return;
            S.sending = true; btn.disabled = true;
            post('Send', { channelId: cur.id, body: text, nonce: pendingNonce }).then(function (r) {
                S.sending = false; btn.disabled = false;
                if (!r.success) { showMsg(r.message || 'Meddelandet gick inte iväg.'); return; }
                showMsg('');
                ta.value = ''; counter.textContent = ''; pendingNonce = nonce();
                cur.sig = '';           // tvinga omritning
                fetchLatest(false).then(function () { var s = scroller(); if (s) s.scrollTop = s.scrollHeight; });
            });
        });
        box.appendChild(h('label', { class: 'kc-help d-block mb-1', for: 'kcText', text: 'Skriv till klubben' }));
        box.appendChild(ta);
        box.appendChild(h('div', { class: 'kc-sendrow d-flex justify-content-between align-items-center mt-2 gap-2 flex-wrap' }, counter, btn));
    }

    function loadOlder() {
        var cur = S.cur; if (!cur) return;
        var first = allMessages()[0]; if (!first) return;
        get('Messages', { channelId: cur.id, before: first.id }).then(function (r) {
            if (!S.cur || S.cur.id !== cur.id || !r.success) return;
            cur.older = r.messages.concat(cur.older); cur.hasOlder = r.hasOlder; cur.prepended = true;
            renderFeed(false);
        });
    }

    function markRead() {
        var cur = S.cur; if (!cur || !cur.lastMessageId) return;
        if (document.hidden || cur.lastReadSent >= cur.lastMessageId) return;
        var upTo = cur.lastMessageId;
        post('MarkRead', { channelId: cur.id, lastId: upTo }).then(function (r) {
            if (r.success) {
                cur.lastReadSent = upTo;
                var ch = channelOf(cur.id); if (ch) { ch.unread = 0; ch.unreadLabel = ''; renderRail(); }
            }
        });
    }

    function deleteMessage(m) {
        ask('Ta bort meddelandet', 'Meddelandet tas bort för alla i kanalen. Det går inte att ångra.', 'Ta bort', function () {
            post('Delete', { channelId: S.cur.id, messageId: m.id }).then(function (r) {
                if (!r.success) { showMsg(r.message); return; }
                S.cur.older = S.cur.older.filter(function (x) { return x.id !== m.id; });
                S.cur.latest = S.cur.latest.filter(function (x) { return x.id !== m.id; });
                S.cur.sig = ''; renderFeed(false);
            });
        }, true);
    }

    function radio(name, value, label, small, checked, severe) {
        var input = h('input', { type: 'radio', class: 'form-check-input mt-1', name: name, value: value, checked: checked });
        return h('label', { class: 'd-flex gap-2 align-items-start border rounded p-2 mb-2' + (severe ? ' border-danger' : '') }, input,
            h('span', null, h('b', { text: label }), h('small', { class: 'd-block kc-help', text: small })));
    }

    function reportDialog(m) {
        var wrap = h('div', null,
            h('div', { class: 'kc-quote', text: m.authorName + ', ' + m.time + ': ' + m.body }),
            radio('kcWhy', 'Inappropriate', 'Olämpligt eller otrevligt', 'Går till klubbens ansvariga.', true),
            radio('kcWhy', 'Spam', 'Spam eller reklam', 'Går till klubbens ansvariga.', false),
            radio('kcWhy', 'Serious', 'Olagligt eller allvarligt', 'Hot, övergrepp eller något som rör barn. Går direkt till pistol.nu och inlägget döljs tills det granskats.', false, true),
            h('label', { class: 'form-label mt-2', for: 'kcWhyTxt', text: 'Vill du lägga till något? (frivilligt)' }),
            h('textarea', { class: 'form-control', id: 'kcWhyTxt', rows: '2', maxlength: '500' }));
        form('Rapportera meddelande', wrap, 'Skicka rapport', function () {
            var cat = wrap.querySelector('input[name="kcWhy"]:checked').value;
            return post('Report', { channelId: S.cur.id, messageId: m.id, category: cat, comment: wrap.querySelector('#kcWhyTxt').value }).then(function (r) {
                if (!r.success) return r.message || 'Rapporten gick inte iväg.';
                showMsg(r.serious
                    ? 'Tack. Inlägget är dolt och har gått till pistol.nu för granskning. Den som skrev inlägget får inte veta vem som rapporterade.'
                    : 'Tack. Klubbens ansvariga har fått din rapport. Om ingen svarar inom ' + (r.dueDays || 7) + ' dagar går den vidare till pistol.nu. Den som skrev inlägget får inte veta vem som rapporterade.', 'info');
                if (r.serious) { S.cur.sig = ''; fetchLatest(false); }
                return null;
            });
        });
    }

    function aboutChannel(ch) {
        var st = S.st;
        var wrap = h('div', null,
            h('p', null, h('b', { text: 'Ansvarig: ' }), st.responsibleText || 'Styrelsen'),
            h('p', { class: 'kc-help', text: 'Du ser meddelanden från den dag du gick med' + (S.cur && S.cur.historyFrom ? ', ' + dayLabel(S.cur.historyFrom) : '') + '. Klubbens medlemmar ser vad du skriver. pistol.nu läser det bara om någon rapporterar det.' }));
        if (ch.canModerate) {
            var sel = h('select', { class: 'form-select', id: 'kcMode' },
                h('option', { value: 'All', text: 'Alla skriver', selected: ch.writeMode === 'All' }),
                h('option', { value: 'AdminOnly', text: 'Bara admin skriver (medlemmar läser)', selected: ch.writeMode === 'AdminOnly' }));
            wrap.appendChild(h('label', { class: 'form-label', for: 'kcMode', text: 'Vem får skriva?' }));
            wrap.appendChild(sel);
            form('Om kanalen', wrap, 'Spara', function () {
                return post('SetWriteMode', { channelId: ch.id, mode: sel.value }).then(function (r) {
                    if (!r.success) return r.message || 'Det gick inte att spara.';
                    ch.writeMode = sel.value; load(); return null;
                });
            });
        } else {
            form('Om kanalen', wrap, 'Stäng', function () { return null; });
        }
    }

    // ── Poll ───────────────────────────────────────────────────────────────────────────────
    function startPoll() {
        if (S.timer) { clearTimeout(S.timer); S.timer = null; }   // bara timern: stopPoll() nollar också S.cur
        function tick() {
            S.timer = setTimeout(function () { if (S.cur) fetchLatest(false).then(tick, tick); }, document.hidden ? POLL_HIDDEN_MS : POLL_VISIBLE_MS);
        }
        tick();
    }
    function stopPoll() { if (S.timer) { clearTimeout(S.timer); S.timer = null; } S.cur = null; }

    // ── Notiser och tysta kanaler ──────────────────────────────────────────────────────────
    function viewNotifications() {
        var st = S.st, body = $('kcBody'); clear(body);
        $('kcTitle').textContent = 'Notiser och tysta kanaler'; $('kcSub').textContent = st.clubName;
        var chk = h('input', { type: 'checkbox', class: 'form-check-input', id: 'kcPush', checked: !!st.pushOn });
        chk.addEventListener('change', function () {
            post('SetPush', { enabled: String(chk.checked) }).then(function (r) { if (r.success) st.pushOn = chk.checked; else { showMsg(r.message); chk.checked = !chk.checked; } });
        });
        var permission = (typeof Notification === 'undefined') ? 'saknas' : Notification.permission;
        body.appendChild(h('div', { class: 'kc-card' }, h('h2', { text: 'Notiser från klubbchatten' }),
            h('div', { class: 'form-check form-switch mb-2' }, chk, h('label', { class: 'form-check-label', for: 'kcPush', text: 'Skicka mig notis när det finns nytt' })),
            h('p', { class: 'kc-help', text: 'Notisen säger bara att det finns nytt, till exempel "3 nya i Hela klubben", aldrig vad som står i meddelandet.' }),
            permission !== 'granted'
                ? h('div', { class: 'kc-band' }, h('span', { text: 'Den här webbläsaren får inte skicka notiser än. På iPhone måste du först lägga till pistol.nu på hemskärmen.' }),
                    h('a', { class: 'btn btn-sm btn-outline-secondary', href: '/user-profile-page#notiser', text: 'Slå på notiser' }))
                : null));
        var list = h('div', { class: 'kc-card' }, h('h2', { text: 'Tysta kanaler' }));
        (st.channels || []).forEach(function (c) {
            var sw = h('input', { type: 'checkbox', class: 'form-check-input', id: 'kcMute' + c.id, checked: !!c.muted });
            sw.addEventListener('change', function () {
                post('Mute', { channelId: c.id, muted: String(sw.checked) }).then(function (r) { if (r.success) c.muted = sw.checked; else { showMsg(r.message); sw.checked = !sw.checked; } });
            });
            list.appendChild(h('div', { class: 'kc-row' }, h('span', { text: c.name }),
                h('div', { class: 'form-check form-switch m-0' }, sw, h('label', { class: 'form-check-label', for: 'kcMute' + c.id, text: 'Tyst' }))));
        });
        if (!(st.channels || []).length) list.appendChild(h('p', { class: 'kc-help mb-0', text: 'Det finns inga kanaler att tysta än.' }));
        body.appendChild(list);
    }

    // ── Rapporter (klubbens ansvariga) ─────────────────────────────────────────────────────
    var CAT = { Inappropriate: 'Olämpligt', Spam: 'Spam eller reklam', Serious: 'Olagligt eller allvarligt' };

    function viewReports() {
        var body = $('kcBody'); clear(body);
        $('kcTitle').textContent = 'Rapporter att behandla'; $('kcSub').textContent = S.st.clubName;
        body.appendChild(h('div', { class: 'text-center py-4' }, h('div', { class: 'spinner-border', role: 'status' })));
        get('Reports', { clubId: S.st.clubId }).then(function (r) {
            clear(body);
            if (!r.success) { body.appendChild(card('Rapporterna kunde inte läsas', r.message)); return; }
            S.st.reportsOpen = r.reports.length; renderRail();
            if (!r.reports.length) { body.appendChild(card('Inga rapporter just nu', 'När någon rapporterar ett inlägg dyker det upp här. Ni får också ett mejl.')); return; }
            var c = h('div', { class: 'kc-card' }, h('h2', null, 'Rapporter ', h('span', { class: 'kc-badge warn', text: String(r.reports.length) })),
                h('p', { class: 'kc-help', text: 'Rapporter om inlägg i klubbens egna kanaler går till styrelsen.' }));
            r.reports.forEach(function (x) {
                c.appendChild(h('div', { class: 'kc-row flex-column flex-md-row align-items-stretch align-items-md-start' },
                    h('div', { style: 'min-width:0;flex:1' },
                        h('b', { text: x.authorName }), h('span', { class: 'kc-help', text: (x.channelName ? ' · i kanalen ' + x.channelName : '') + ' · rapporterad ' + dayLabel(x.reportedDate).toLowerCase() }),
                        h('div', { class: 'kc-quote', text: x.body }),
                        x.comment ? h('div', { class: 'kc-help', text: 'Kommentar: ' + x.comment }) : null,
                        h('span', { class: 'kc-help', text: 'Orsak: ' + (CAT[x.category] || x.category) + ' · ' + x.daysLeft + ' dagar kvar innan den går vidare' })),
                    h('div', { class: 'd-flex gap-2 flex-wrap' },
                        h('button', { class: 'btn btn-sm btn-outline-danger', type: 'button', text: 'Ta bort inlägget', onclick: function () { handleReport(x, true); } }),
                        h('button', { class: 'btn btn-sm btn-outline-secondary', type: 'button', text: 'Behåll', onclick: function () { handleReport(x, false); } }))));
            });
            body.appendChild(c);
        });
    }
    function handleReport(x, remove) {
        ask(remove ? 'Ta bort inlägget' : 'Behåll inlägget',
            remove ? 'Inlägget tas bort för alla i kanalen och rapporten markeras som behandlad.' : 'Inlägget stannar kvar och rapporten markeras som behandlad.',
            remove ? 'Ta bort' : 'Behåll', function () {
                post('HandleReport', { reportId: x.id, remove: String(remove) }).then(function (r) { if (!r.success) showMsg(r.message); load(); });
            }, remove);
    }

    function copyText(text, okMsg) {
        function fallback() {
            var ta = h('textarea', { style: 'position:fixed;left:-9999px', 'aria-hidden': 'true' }); ta.value = text; document.body.appendChild(ta); ta.select();
            var okCopy = false; try { okCopy = document.execCommand('copy'); } catch (e) { okCopy = false; }
            document.body.removeChild(ta);
            showMsg(okCopy ? okMsg : 'Kunde inte kopiera. Länken är: ' + text, okCopy ? 'success' : 'warning');
        }
        if (navigator.clipboard && navigator.clipboard.writeText) navigator.clipboard.writeText(text).then(function () { showMsg(okMsg, 'success'); }, fallback);
        else fallback();
    }

    // "Mejla inbjudan" = klubbens vanliga mejlruta (ClubEmailModal) med mallen "Klubbchatten är öppen". Textredigeraren laddas först när den behövs.
    function openInviteMail() {
        function open() {
            if (typeof window.showClubEmailModal !== 'function') { showMsg('Mejlrutan kunde inte öppnas.', 'danger'); return; }
            window.showClubEmailModal(null, { clubId: S.st.clubId, template: 'chatInvite' });
        }
        if (window.ClassicEditor) { open(); return; }
        var s = document.createElement('script');
        s.src = 'https://cdn.ckeditor.com/ckeditor5/41.0.0/classic/ckeditor.js';
        s.onload = open;
        s.onerror = function () { showMsg('Textredigeraren kunde inte laddas. Försök igen.', 'danger'); };
        document.head.appendChild(s);
    }

    // ── Räckvidd (styrelsen / klubbadmin) ──────────────────────────────────────────────────
    function viewReach() {
        var body = $('kcBody'); clear(body);
        $('kcTitle').textContent = 'Räckvidd'; $('kcSub').textContent = S.st.clubName;
        body.appendChild(h('div', { class: 'text-center py-4' }, h('div', { class: 'spinner-border', role: 'status' })));
        get('Reach', { clubId: S.st.clubId }).then(function (r) {
            clear(body);
            if (!r.success) { body.appendChild(card('Räckvidden kunde inte läsas', r.message)); return; }
            function row(label, n, cls) { return h('div', { class: 'kc-row' }, h('span', { text: label }), h('span', { class: 'kc-badge ' + (cls || ''), text: String(n) })); }
            if (!r.clubHasBoard) {
                body.appendChild(h('div', { class: 'kc-band', id: 'kcNoBoardBand' },
                    h('span', null, h('b', { text: 'Klubben har ingen styrelse inlagd i pistol.nu. ' }),
                        'Klubbadmin är ansvarig tills styrelsen lagts in. Kanalen blir inte skrivskyddad, och ansvaret går över till styrelsen när den finns.'),
                    h('a', { class: 'btn btn-sm btn-outline-secondary', href: '/styrelse?type=0&id=' + S.st.clubId, text: 'Lägg in styrelsen' })));
            }
            var remindBtn = h('button', { class: 'btn btn-primary', type: 'button', id: 'kcRemindUnread', text: 'Påminn dem som inte läst (' + r.unreadMembers + ')' });
            if (!r.channelOpened || r.unreadMembers === 0) { remindBtn.disabled = true; remindBtn.title = r.channelOpened ? 'Alla som kan använda chatten har läst.' : 'Kanalen Hela klubben är inte öppnad än.'; }
            remindBtn.addEventListener('click', function () {
                ask('Påminn dem som inte läst', 'Ett mejl går till de ' + r.unreadMembers + ' som har olästa meddelanden i Hela klubben. Mejlet säger bara att det finns nytt, inte vad. Det går högst en gång per dygn.', 'Skicka påminnelse', function () {
                    remindBtn.disabled = true;
                    post('RemindUnread', { clubId: S.st.clubId }).then(function (x) {
                        if (x.success) showMsg('Påminnelsen är skickad till ' + x.sent + ' medlemmar.' + (x.capped ? ' Det fanns fler än ' + x.max + '; resten fick ingen. Försök igen i morgon.' : ''), 'success');
                        else { showMsg(x.message, x.code === 'already' || x.code === 'none' ? 'info' : 'danger'); remindBtn.disabled = false; }
                    });
                });
            });
            var acts = h('div', { class: 'd-flex flex-wrap gap-2 mt-3' }, remindBtn);
            if (r.canMail) acts.appendChild(h('button', { class: 'btn btn-outline-secondary', type: 'button', id: 'kcInvite', text: 'Mejla inbjudan', onclick: function () { openInviteMail(); } }));
            acts.appendChild(h('button', { class: 'btn btn-outline-secondary', type: 'button', id: 'kcCopyLink', text: 'Kopiera länk', onclick: function () { copyText(r.url, 'Länken till klubbchatten är kopierad.'); } }));
            var c = h('div', { class: 'kc-card' },
                h('h2', { text: r.reachable + ' av ' + r.total + ' aktiva medlemmar når du med notis' }),
                row('Har notiser på', r.reachable),
                row('Kan använda chatten men har inte notiser (ingen prenumeration, till exempel iPhone utan hemskärm)', r.noSubscription, 'warn'),
                row('Har stängt av notiser från klubbchatten', r.topicOff),
                h('p', { class: 'kc-help mt-2 mb-0', text: 'Namnen visas inte här. De som kan använda chatten är ' + r.canUse + ' av ' + r.total + '. Ser du att få har läst kan du påminna dem som inte öppnat kanalen. Mejlet säger bara att det finns nytt, inte vad, och går högst en gång per dygn.' }),
                acts);
            body.appendChild(c);

            var blocked = r.missingPersonNumber + r.invalidPersonNumber + r.minors + r.noAccount;
            var c2 = h('div', { class: 'kc-card' }, h('h2', { text: blocked + ' medlemmar kommer inte in än' }),
                row('Personnummer saknas', r.missingPersonNumber, 'warn'),
                row('Personnumret är inte giltigt', r.invalidPersonNumber, 'warn'),
                row('Under 18 år', r.minors),
                row('Kontot är inte godkänt eller är låst', r.noAccount));
            if (r.needPersonNumber && r.needPersonNumber.length) {
                c2.appendChild(h('div', { class: 'kc-h mt-2', text: 'Behöver lägga in personnummer' }));
                r.needPersonNumber.forEach(function (x) {
                    var btn = h('button', { class: 'btn btn-sm btn-outline-secondary', type: 'button', 'data-kc-pn': x.id, text: 'Skicka påminnelse' });
                    btn.addEventListener('click', function () {
                        btn.disabled = true;
                        post('RemindPersonNumber', { clubId: S.st.clubId, targetMemberId: x.id }).then(function (res) {
                            if (res.success) { btn.textContent = 'Påmind'; showMsg('Påminnelsen är skickad till ' + x.name + '.', 'success'); }
                            else { btn.textContent = res.code === 'already' ? 'Påmind nyligen' : 'Skicka påminnelse'; btn.disabled = res.code === 'already'; showMsg(res.message, res.code === 'already' ? 'info' : 'danger'); }
                        });
                    });
                    c2.appendChild(h('div', { class: 'kc-row' }, h('span', null, x.name + ' ', h('span', { class: 'kc-help', text: '· ' + (x.invalid ? 'personnumret är ogiltigt' : 'personnummer saknas') })), btn));
                });
                c2.appendChild(h('p', { class: 'kc-help mt-2 mb-0', text: 'Du ser aldrig numret, bara att det saknas. Medlemmen får själv veta det när hen öppnar klubbchatten.' }));
            }
            body.appendChild(c2);
        });
    }

    // ── Sajtadmin ──────────────────────────────────────────────────────────────────────────
    function viewAdmin() {
        var body = $('kcBody'); clear(body);
        $('kcTitle').textContent = 'Klubbchatt, sajtadmin'; $('kcSub').textContent = '';
        get('AdminState').then(function (a) {
            if (!a.success) { body.appendChild(card('Bara sajtadministratörer', a.message)); return; }
            S.admin = a; renderRail();
            var sel = h('select', { class: 'form-select', id: 'kcSiteMode' },
                [['off', 'Av (all data bevaras)'], ['pilot', 'Pilot (bara valda klubbar)'], ['on', 'På (alla klubbar med godkänt avtal)']].map(function (o) { return h('option', { value: o[0], text: o[1], selected: a.mode === o[0] }); }));
            sel.addEventListener('change', function () { post('SetMode', { mode: sel.value }).then(function (r) { showMsg(r.success ? 'Läget är ' + r.mode + '.' : r.message, r.success ? 'success' : 'danger'); }); });
            body.appendChild(h('div', { class: 'kc-card' }, h('h2', { text: 'Brytare' }), h('label', { class: 'form-label', for: 'kcSiteMode', text: 'Klubbchatten på sajten' }), sel,
                h('p', { class: 'kc-help mt-2 mb-0', text: 'Förval är Av. Varje klubb behöver dessutom ha godkänt PUB-avtalet.' })));

            var idIn = h('input', { type: 'number', class: 'form-control', id: 'kcPilotId', placeholder: 'Klubbens nod-id', min: '1' });
            var on = h('button', { class: 'btn btn-outline-primary', type: 'button', text: 'Lägg till i piloten' });
            var off = h('button', { class: 'btn btn-outline-secondary', type: 'button', text: 'Ta bort ur piloten' });
            function pilot(enabled) { post('SetPilot', { clubId: idIn.value, enabled: String(enabled) }).then(function (r) { showMsg(r.success ? 'Klart.' : r.message, r.success ? 'success' : 'danger'); }); }
            on.addEventListener('click', function () { pilot(true); }); off.addEventListener('click', function () { pilot(false); });
            body.appendChild(h('div', { class: 'kc-card' }, h('h2', { text: 'Pilotklubbar' }), h('div', { class: 'd-flex gap-2 flex-wrap' }, idIn, on, off)));

            var c = h('div', { class: 'kc-card' }, h('h2', null, 'Rapporter som väntar på pistol.nu ', h('span', { class: 'kc-badge warn', text: String(a.escalated.length) })));
            if (!a.escalated.length) c.appendChild(h('p', { class: 'kc-help mb-0', text: 'Inga rapporter väntar.' }));
            a.escalated.forEach(function (e) {
                c.appendChild(h('div', { class: 'kc-row' }, h('span', { text: e.clubName + ' · ' + (CAT[e.category] || e.category) + ' · ' + e.reportedDate }),
                    h('button', { class: 'btn btn-sm btn-outline-secondary', type: 'button', text: 'Öppna i stödläge', onclick: function () { reviewDialog(e); } })));
            });
            c.appendChild(h('p', { class: 'kc-help mt-2 mb-0', text: 'Stödläge: du anger orsak, åtkomsten loggas och klubben får ett mejl.' }));
            body.appendChild(c);
        });
    }
    function reviewDialog(e) {
        var reason = h('textarea', { class: 'form-control', rows: '2', id: 'kcReason', maxlength: '300', placeholder: 'Minst 10 tecken, till exempel: Rapporterad som allvarlig, granskar innehållet.' });
        var wrap = h('div', null, h('label', { class: 'form-label', for: 'kcReason', text: 'Orsak' }), reason);
        form('Öppna rapporten i stödläge', wrap, 'Öppna', function () {
            return post('AdminReview', { reportId: e.id, reason: reason.value }).then(function (r) {
                if (!r.success) return r.message || 'Det gick inte.';
                var res = h('div', null, h('p', null, h('b', { text: r.authorName }), ' · ' + (CAT[r.category] || r.category)), h('div', { class: 'kc-quote', text: r.body }),
                    r.comment ? h('p', { class: 'kc-help', text: 'Kommentar: ' + r.comment }) : null);
                setTimeout(function () {
                    form('Rapporterat inlägg', res, 'Ta bort inlägget', function () {
                        return post('AdminHandle', { reportId: e.id, remove: 'true' }).then(function (x) { if (!x.success) return x.message; viewAdmin(); return null; });
                    });
                    var keep = h('button', { class: 'btn btn-outline-secondary me-auto kc-extra', type: 'button', text: 'Behåll' });
                    keep.addEventListener('click', function () { post('AdminHandle', { reportId: e.id, remove: 'false' }).then(function () { modal('kcFormModal').hide(); viewAdmin(); }); });
                    document.querySelector('#kcFormModal .modal-footer').insertBefore(keep, document.querySelector('#kcFormModal .modal-footer').firstChild);
                }, 350);
                return null;
            });
        });
    }

    // ── Start ──────────────────────────────────────────────────────────────────────────────
    window.addEventListener('hashchange', function () { if (S.st) route(); });
    document.addEventListener('visibilitychange', function () { if (!document.hidden && S.cur) fetchLatest(false); });
    $('kcMobileBack').addEventListener('click', function (e) { e.preventDefault(); stopPoll(); history.replaceState(null, '', location.pathname + location.search); $('kcApp').classList.remove('kc-incanal'); renderRail(); });

    load().then(function () {
        // Sajtadmin får en plats i rälsen; ett nekat svar är det vanliga och ignoreras.
        get('AdminState').then(function (a) { if (a && a.success) { S.admin = a; if (S.st) renderRail(); } });
    });
})();
