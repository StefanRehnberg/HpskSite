/* Klubbchatt (1a). Skalet ligger i Views/Klubbchatt.cshtml; all åtkomst prövas av ClubChatController per anrop.
   Text sätts ALLTID med textContent (aldrig innerHTML med användartext). Poll är korrekthetsvägen: ingen hubb i 1a. */
(function () {
    'use strict';

    var CFG = window.KC_CONFIG || {};
    var BASE = '/umbraco/surface/ClubChat/';
    var IMG = BASE + 'Image?';
    var POLL_VISIBLE_MS = 20000;
    var POLL_HIDDEN_MS = 60000;
    var PULSE_MS = 5000, PULSE_TALK_MS = 2000;
    var S = { st: null, all: {}, order: [], cur: null, timer: null, sending: false, view: { name: '', id: 0 } };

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
    function localIso(d) { return d.getFullYear() + '-' + ('0' + (d.getMonth() + 1)).slice(-2) + '-' + ('0' + d.getDate()).slice(-2); }
    function localToday() { return localIso(new Date()); }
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
        $('kcFormCancel').classList.toggle('d-none', okLabel === 'Stäng');   // en ruta som bara informerar har inget att avbryta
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
        var out = { name: '', id: 0, club: 0 };
        (location.hash || '').replace(/^#/, '').split('&').forEach(function (kv) {
            var p = kv.split('=');
            if (p[0] === 'vy') out.name = decodeURIComponent(p[1] || '');
            if (p[0] === 'id') out.id = parseInt(p[1], 10) || 0;
            if (p[0] === 'club') out.club = parseInt(p[1], 10) || 0;
        });
        return out;
    }
    // En kanal, inbjudan eller överlämning hör till sin klubb via id:t; övriga vyer (egna kanaler, rapporter, ny kanal …) bär klubben i adressen.
    function go(name, id) {
        var byId = name === 'kanal' || name === 'om' || name === 'inbjudan' || name === 'overlamning';
        var next = '#vy=' + name + (id ? '&id=' + id : '') + (!byId && name !== 'notiser' && S.st ? '&club=' + S.st.clubId : '');
        if (location.hash === next) route(); else location.hash = next;
    }

    // ── Start ──────────────────────────────────────────────────────────────────────────────
    // En inkorg som i SMS och Signal: ALLA kanaler från ALLA klubbar du är med i ligger i EN lista (ett State-anrop per klubb, parallellt).
    // S.all har klubbarnas State, S.st är klubben vars kanal eller sida som är öppen just nu. Alla vyer läser S.st, så de behöver inte veta att det finns fler klubbar.
    function allStates() { return (S.order || []).map(function (id) { return S.all[id]; }).filter(Boolean); }
    function useClub(id) { var st = S.all && S.all[id]; if (!st) return false; S.st = st; CFG.clubId = id; return true; }
    function usable(st) { return !!st && st.available && st.access === 'Allowed'; }

    // Kretsens kanaler (Hela kretsen, Kretsstyrelsen) kommer i State.region. De läggs i EN klubbs kanallista med märket isRegion, så att listan, olästa,
    // kanalvyn och pollningen går genom samma kod som klubbens. En krets visas en gång även om du är med i flera av dess klubbar: den första klubben i ordningen äger sektionen.
    function mergeRegions() {
        var seen = {};
        (S.order || []).forEach(function (id) {
            var st = S.all[id]; if (!st) return;
            st.channels = (st.channels || []).filter(function (c) { return !c.isRegion; });
            st.invites = (st.invites || []).filter(function (i) { return !i.isRegion; });
            st.regionOwner = false;
            var r = st.region;
            if (!r || !usable(st) || seen[r.id]) return;
            seen[r.id] = true; st.regionOwner = true;
            (r.invites || []).forEach(function (i) { var x = {}; Object.keys(i).forEach(function (k) { x[k] = i[k]; }); x.isRegion = true; st.invites.push(x); });
            (r.channels || []).forEach(function (c) { var x = {}; Object.keys(c).forEach(function (k) { x[k] = c[k]; }); x.isRegion = true; x.regionName = r.name; st.channels.push(x); });
        });
    }
    function regionNeedsDpa(st) { return !!(st && st.regionOwner && st.region && st.region.available === false && st.region.canAccept); }
    function regionCanOpen(st) { return !!(st && st.regionOwner && st.region && (st.region.canOpenRegion || st.region.canOpenBoard)); }

    function load(thenRoute) {
        return get('State', CFG.clubId ? { clubId: CFG.clubId } : {}).then(function (first) {
            if (!first.success) { S.st = null; renderError(first); return; }
            var clubs = first.clubs && first.clubs.length ? first.clubs : [{ id: first.clubId, name: first.clubName }];
            var all = {}; all[first.clubId] = first;
            return Promise.all(clubs.filter(function (c) { return c.id !== first.clubId; }).map(function (c) {
                return get('State', { clubId: c.id }).then(function (st) { if (st && st.success) all[c.id] = st; }, function () { /* en klubb som inte svarar stoppar inte listan */ });
            })).then(function () {
                S.all = all;
                S.order = clubs.map(function (c) { return c.id; }).filter(function (id) { return all[id]; });
                mergeRegions();
                useClub(all[CFG.clubId] ? CFG.clubId : first.clubId);
                renderRail();
                if (thenRoute !== false) route();
            });
        });
    }

    function renderError(st) {
        $('kcOrg').textContent = 'Klubbchatt'; $('kcRole').textContent = '';
        clear($('kcRailLinks')); clear($('kcActions'));
        $('kcTitle').textContent = 'Klubbchatt'; $('kcSub').textContent = '';
        document.getElementById('kcApp').classList.add('kc-incanal');
        var body = $('kcBody'); clear(body);
        if (st.code === 'noclub') { body.appendChild(card('Klubbchatten är för klubbens medlemmar', 'Du är inte medlem i någon klubb, så det finns ingen chatt att öppna här. Är du administratör hittar du översikten över klubbens chatt under Klubbchatt i klubbadminpanelen.', h('a', { class: 'btn btn-outline-secondary mt-3', href: '/' }, 'Till startsidan'))); return; }
        body.appendChild(card(st.code === 'login' ? 'Logga in för att använda klubbchatten' : 'Klubbchatten kunde inte öppnas',
            st.message || 'Något gick fel. Försök igen om en stund.'));
    }

    function card(title, text, extra) {
        return h('div', { class: 'kc-card' }, h('h2', { text: title }), text ? h('p', { class: 'kc-help mb-0', text: text }) : null, extra);
    }

    // ── Inkorgen ───────────────────────────────────────────────────────────────────────────
    // Konversationerna, senaste aktivitet överst (meddelande-id:n räknas upp över alla klubbar, så de går att jämföra).
    function conversations() {
        var list = [];
        allStates().forEach(function (s) { if (usable(s)) (s.channels || []).forEach(function (c) { list.push({ c: c, s: s }); }); });
        list.sort(function (a, b) { return (b.c.lastMessageId || 0) - (a.c.lastMessageId || 0) || (b.c.id - a.c.id); });
        return list;
    }

    // Klubbar där chatten inte är startad än (eller där något krävs av dig) visas som en dämpad rad längst ned, aldrig som ett val.
    function notStarted() {
        var out = [];
        allStates().forEach(function (s) {
            if (!s.available) out.push({ s: s, label: 'Hela klubben', logo: s.logoUrl, sub: 'Chatten är inte startad', note: s.isClubAdmin ? 'Starta' : null });
            else if (s.access !== 'Allowed') out.push({ s: s, label: 'Hela klubben', logo: s.logoUrl, sub: 'Något krävs av dig', note: 'Öppna' });
            else {
                if (!s.clubChannelOpened) out.push({ s: s, label: 'Hela klubben', logo: s.logoUrl, sub: 'Inte startad', note: s.canOpenClub ? 'Starta' : null });
                if (s.canOpenBoard) out.push({ s: s, label: 'Styrelsen', logo: null, sub: 'Inte startad', note: 'Starta' });
                if (s.regionOwner && s.region && s.region.available === false) out.push({ s: s, region: true, label: 'Kretsens chatt', logo: null, sub: 'Kretsens avtal är inte godkänt', note: 'Godkänn' });
                if (s.regionOwner && s.region && s.region.canOpenRegion) out.push({ s: s, region: true, label: 'Hela kretsen', logo: null, sub: 'Inte startad', note: 'Starta' });
                if (s.regionOwner && s.region && s.region.canOpenBoard) out.push({ s: s, region: true, label: 'Kretsstyrelsen', logo: null, sub: 'Inte startad', note: 'Starta' });
            }
        });
        return out;
    }

    // Avatar: Hela klubben har klubbens logotyp, alla andra kanaler har sina initialer. Laddas bilden inte visas initialerna.
    function avatar(label, imageUrl, kind) {
        var el = h('span', { class: 'kc-av', text: initials(label) });
        if (!imageUrl) return el;
        var img = h('img', { src: imageUrl, alt: '', loading: 'lazy' });
        img.addEventListener('error', function () { el.className = 'kc-av'; el.textContent = initials(label); });
        el.className = 'kc-av ' + (kind === 'photo' ? 'kc-av-photo' : 'kc-av-logo'); el.textContent = ''; el.appendChild(img);
        return el;
    }

    // Flikens rubrik bär antalet olästa i alla klubbar: "(3) Klubbchatt". Ligger fliken i bakgrunden är det så man ser att något hänt.
    var titleBase = (document.title || 'Klubbchatt').replace(/^\(\d+\+?\)\s*/, '');
    function setTitle(t) { titleBase = t; applyTabBadge(); }
    function applyTabBadge() {
        var n = 0;
        Object.keys(S.all || {}).forEach(function (k) { ((S.all[k] && S.all[k].channels) || []).forEach(function (c) { if (c.unread > 0 && !c.muted) n += c.unread; }); });
        document.title = (n > 0 ? '(' + (n > 99 ? '99+' : n) + ') ' : '') + titleBase;
    }

    function renderRail() {
        applyTabBadge();
        $('kcOrg').textContent = 'Klubbchatt'; $('kcRole').textContent = '';
        var rail = $('kcRailLinks'); clear(rail);
        var states = allStates(), multi = states.length > 1, here = readHash();

        function row(o) {
            var on = o.name && here.name === o.name && (o.id ? here.id === o.id : (here.club || 0) === (o.club || 0));
            return h('a', { class: 'kc-nav kc-conv' + (on ? ' on' : '') + (o.dim ? ' kc-dim' : ''), href: o.href },
                avatar(o.label, o.logo),
                h('span', { class: 'kc-conv-main' },
                    h('span', { class: 'kc-conv-name' + (o.unread ? ' kc-unread' : ''), text: o.label }),
                    o.sub ? h('span', { class: 'kc-conv-sub', text: o.sub }) : null),
                o.badge ? h('span', { class: 'kc-badge' + (o.warn ? ' warn' : ''), text: o.badge }) : null,
                o.note ? h('span', { class: 'kc-conv-note', text: o.note }) : null,
                h('i', { class: 'bi bi-chevron-right kc-chev', 'aria-hidden': 'true' }));   // pilen säger "tryck här": raden är en länk, inte en rubrik
        }

        // Listhuvudet: Ny kanal (när någon klubb tillåter det) och Notiser. Allt annat är en konversation i listan.
        var creators = states.filter(function (s) { return usable(s) && s.createRefusal !== 'NotAllowed'; });
        var head = h('div', { class: 'kc-listhead' });
        if (creators.length) head.appendChild(h('a', { class: 'btn btn-sm btn-primary', href: '#vy=ny&club=' + creators[0].clubId, text: '＋ Ny kanal' }));
        // Kugghjulet öppnar dina egna inställningar för chatten (notiser och tystade kanaler). Ingen annan ser dem.
        head.appendChild(h('a', { class: 'btn btn-sm btn-outline-secondary ms-auto', id: 'kcSettingsBtn', href: '#vy=notiser', title: 'Mina inställningar', 'aria-label': 'Mina inställningar' }, h('i', { class: 'bi bi-gear' })));
        rail.appendChild(head);
        rail.appendChild(h('div', { class: 'kc-listhelp', text: 'Här är dina kanaler. Tryck på en kanal för att läsa och skriva i den.' }));

        // Att svara på: inbjudningar, överlämningar och rapporter, överst och aldrig inblandade i sorteringen.
        var todo = [];
        states.forEach(function (s) {
            (s.invites || []).forEach(function (i) { todo.push({ label: 'Inbjudan: ' + i.name, sub: multi ? s.clubName : '', name: 'inbjudan', id: i.id, href: '#vy=inbjudan&id=' + i.id, badge: 'Ny', warn: true }); });
            (s.delegations || []).forEach(function (d) { todo.push({ label: 'Överlämning: ' + d.channelName, sub: multi ? s.clubName : '', name: 'overlamning', id: d.id, href: '#vy=overlamning&id=' + d.id, badge: 'Ny', warn: true }); });
            if (usable(s) && s.isModerator && s.reportsOpen > 0)
                todo.push({ label: plural(s.reportsOpen, 'rapport', 'rapporter') + ' att behandla', sub: multi ? s.clubName : '', name: 'rapporter', club: s.clubId, href: '#vy=rapporter&club=' + s.clubId, badge: String(s.reportsOpen), warn: true });
            if (s.regionOwner && s.region && s.region.isModerator && s.region.reportsOpen > 0)
                todo.push({ label: plural(s.region.reportsOpen, 'rapport', 'rapporter') + ' att behandla', sub: s.region.name, name: 'kretsrapporter', club: s.clubId, href: '#vy=kretsrapporter&club=' + s.clubId, badge: String(s.region.reportsOpen), warn: true });
        });
        if (todo.length) { rail.appendChild(h('div', { class: 'kc-h', text: 'Att svara på' })); todo.forEach(function (o) { rail.appendChild(row(o)); }); }

        // Grupperat efter klubb (en rubrik per klubb när du är med i flera). Klubben där något skrevs senast står först; inom en klubb ligger senaste aktivitet överst,
        // och det som inte är startat än ligger sist, dämpat.
        var pendingAll = notStarted();
        var groups = states.map(function (s) {
            var chans = usable(s) ? (s.channels || []).filter(function (c) { return !c.isRegion; }).sort(function (a, b) { return (b.lastMessageId || 0) - (a.lastMessageId || 0) || (b.id - a.id); }) : [];
            return { s: s, chans: chans, pending: pendingAll.filter(function (o) { return o.s === s && !o.region; }), last: chans.reduce(function (m, c) { return Math.max(m, c.lastMessageId || 0); }, 0) };
        });
        // Kretsens sektion: egen rubrik (kretsens namn) efter klubbens grupper, med de kanaler kretsen har och det som inte är startat.
        var regionGroups = states.filter(function (s) { return s.regionOwner; }).map(function (s) {
            return { s: s, region: s.region, chans: (s.channels || []).filter(function (c) { return c.isRegion; }), pending: pendingAll.filter(function (o) { return o.s === s && o.region; }) };
        }).filter(function (g) { return g.chans.length || g.pending.length; });
        var showClubHead = multi || regionGroups.length > 0;
        groups.sort(function (a, b) { return (b.last - a.last) || String(a.s.clubName).localeCompare(String(b.s.clubName), 'sv'); });
        var any = false;
        if (!multi && todo.length && groups.some(function (g) { return g.chans.length; })) rail.appendChild(h('div', { class: 'kc-h', text: 'Konversationer' }));
        groups.forEach(function (g) {
            if (!g.chans.length && !g.pending.length) return;
            any = true;
            if (showClubHead) rail.appendChild(h('div', { class: 'kc-h kc-club', 'data-club': g.s.clubId, title: g.s.clubName, text: g.s.clubShortName || g.s.clubName }));   // kortnamnet (Pistolklubb → PK), hela namnet som tooltip
            g.chans.forEach(function (c) {
                rail.appendChild(row({ label: c.name, logo: c.kind === 'Club' ? g.s.logoUrl : null, sub: isCustom(c) ? plural(c.memberCount, 'medlem', 'medlemmar') : c.kind === 'Club' ? 'Alla i klubben' : c.kind === 'Board' ? 'Bara styrelsen' : '', name: 'kanal', id: c.id, href: '#vy=kanal&id=' + c.id,
                    badge: c.unreadLabel ? (c.mentioned && !c.muted ? '@ ' : '') + c.unreadLabel : null, unread: c.unread > 0 }));
            });
            g.pending.forEach(function (o) { rail.appendChild(row({ label: o.label, logo: o.logo, sub: o.sub, note: o.note, dim: true, name: 'start', club: g.s.clubId, href: '#vy=start&club=' + g.s.clubId })); });
        });
        regionGroups.forEach(function (g) {
            any = true;
            rail.appendChild(h('div', { class: 'kc-h kc-club kc-region', 'data-region': g.region.id, title: g.region.name, text: g.region.name }));
            g.chans.slice().sort(function (a, b) { return (a.kind === 'Region' ? 0 : 1) - (b.kind === 'Region' ? 0 : 1) || (b.lastMessageId || 0) - (a.lastMessageId || 0) || (b.id - a.id); }).forEach(function (c) {
                rail.appendChild(row({ label: c.name, logo: null, sub: c.kind === 'RegionBoard' ? 'Bara kretsstyrelsen' : isCustom(c) ? plural(c.memberCount, 'medlem', 'medlemmar') : '', name: 'kanal', id: c.id, href: '#vy=kanal&id=' + c.id,
                    badge: c.unreadLabel ? c.unreadLabel : null, unread: c.unread > 0 }));
            });
            g.pending.forEach(function (o) { rail.appendChild(row({ label: o.label, logo: o.logo, sub: o.sub, note: o.note, dim: true, name: 'start', club: g.s.clubId, href: '#vy=start&club=' + g.s.clubId })); });
        });
        if (!any && !todo.length) rail.appendChild(h('div', { class: 'kc-help px-3 py-2', text: 'Du är inte med i någon klubbchatt än.' }));
    }

    function isCustom(c) { return !!c && c.kind === 'Custom'; }
    function plural(n, one, many) { return n + ' ' + (n === 1 ? one : many); }

    // ── Routning ───────────────────────────────────────────────────────────────────────────
    // Vilken klubb en vy hör till: ?club= i adressen, annars ur kanalen, inbjudan eller överlämningen som id:t pekar på.
    function clubOfView(v) {
        if (v.name === 'kretsrapporter') { var ro = allStates().filter(function (s) { return s.regionOwner; })[0]; return ro ? ro.clubId : 0; }   // mejlets länk bär ingen klubb
        if (v.club && S.all[v.club]) return v.club;
        var hit = 0;
        allStates().forEach(function (s) {
            if ((v.name === 'kanal' || v.name === 'om') && (s.channels || []).some(function (c) { return c.id === v.id; })) hit = s.clubId;
            if (v.name === 'inbjudan' && (s.invites || []).some(function (i) { return i.id === v.id; })) hit = s.clubId;
            if (v.name === 'overlamning' && (s.delegations || []).some(function (d) { return d.id === v.id; })) hit = s.clubId;
        });
        return hit;
    }

    function route() {
        stopPoll();
        if (!S.st) return;
        var app = $('kcApp');
        showMsg('');
        if (S.flash) { showMsg(S.flash.text, S.flash.kind); S.flash = null; }   // ett besked som ska överleva ett vybyte (efter skapa, gå med, stäng)
        clear($('kcActions'));

        var v = readHash();
        if (!v.name) {
            if (isMobile()) { app.classList.remove('kc-incanal'); renderRail(); return viewListHint(); }
            // Dator: öppna det som hänt senast, annars det som väntar på svar, annars det som inte är startat.
            var first = conversations()[0], todoClub = null, todo = null;
            allStates().forEach(function (s) { if (!todo && (s.invites || [])[0]) { todo = { name: 'inbjudan', id: s.invites[0].id }; } });
            var ns = notStarted()[0];
            if (first) v = { name: 'kanal', id: first.c.id };
            else if (todo) v = todo;
            else if (ns) v = { name: 'start', id: 0, club: ns.s.clubId };
            else { renderRail(); return viewListHint(); }
            history.replaceState(null, '', '#vy=' + v.name + (v.id ? '&id=' + v.id : '') + (v.club ? '&club=' + v.club : ''));
        }
        var club = clubOfView(v);
        if (club) useClub(club);
        else if (v.name === 'kanal' || v.name === 'om' || v.name === 'inbjudan' || v.name === 'overlamning') { renderRail(); app.classList.add('kc-incanal'); return viewListHint(); }

        S.view = v;
        app.classList.add('kc-incanal');
        renderRail();
        if (v.name === 'notiser') return viewNotifications();
        var st = S.st;
        if (v.name === 'start' || !st.available || st.access !== 'Allowed') return viewStart();
        if (v.name === 'kanal') return viewChannel(v.id);
        if (v.name === 'inbjudan') return viewInvite(v.id);
        if (v.name === 'overlamning') return viewDelegation(v.id);
        if (v.name === 'ny') return viewNewChannel();
        if (v.name === 'om') return viewAbout(v.id);
        if (v.name === 'egna') return viewClubChannels();
        if (v.name === 'oppna') return viewOpen();
        if (v.name === 'rapporter') return viewReports(false);
        if (v.name === 'kretsrapporter') return viewReports(true);
        if (v.name === 'rackvidd') return viewReach();
        viewListHint();
    }

    function viewListHint() {
        $('kcTitle').textContent = 'Klubbchatt'; $('kcSub').textContent = '';
        var body = $('kcBody'); clear(body);
        body.appendChild(card('Välj en kanal', 'Tryck på en kanal i listan för att öppna den.'));
    }

    // ── Chatten är inte startad: nästa steg för just dig ────────────────────────────────────
    // Klubbadmin godkänner personuppgiftsavtalet (PUB) i klubbadmin. När det finns startar styrelsen eller klubbadmin kanalen här. Alla andra kan be om det.
    function askButton(st, label) {
        var slot = h('div');
        var btn = h('button', { class: 'btn btn-outline-primary', type: 'button', text: label || 'Be klubben starta chatten' });
        btn.addEventListener('click', function () {
            btn.disabled = true;
            post('RequestStart', { clubId: st.clubId }).then(function (r) {
                if (r.success) { clear(slot); slot.appendChild(h('p', { class: 'mb-0 text-success', role: 'status', text: 'Klart. Klubbens ansvariga har fått ett mejl. Det syns här när chatten är startad.' })); }
                else { showMsg(r.message || 'Det gick inte.', 'warning'); btn.disabled = r.code === 'rate'; }
            });
        });
        slot.appendChild(btn);
        return slot;
    }

    // Klubbadmin godkänner personuppgiftsavtalet (PUB) HÄR, med en knapp som gör det (samma intygande och samma anrop som i klubbadminpanelen).
    // En knapp som bara pekar mot en annan sida lämnar den som inte är van vid datorn att leta. Efteråt visas nästa steg direkt.
    function viewAcceptDpa(st) {
        var err = h('div', { class: 'text-danger small mt-2', id: 'kcDpaErr', role: 'alert' });
        var chk = h('input', { type: 'checkbox', id: 'kcDpaOk', class: 'form-check-input mt-1' });
        var btn = h('button', { class: 'btn btn-primary', type: 'button', id: 'kcDpaAccept', disabled: true, text: 'Godkänn avtalet för klubben' });
        chk.addEventListener('change', function () { btn.disabled = !chk.checked; });
        btn.addEventListener('click', function () {
            btn.disabled = true; err.textContent = '';
            fetch('/umbraco/surface/Dpa/AcceptDpa', {
                method: 'POST', credentials: 'same-origin',
                headers: { 'Content-Type': 'application/json', 'RequestVerificationToken': token(), 'Accept': 'application/json' },
                body: JSON.stringify({ clubId: st.clubId })
            }).then(parse).then(function (r) {
                if (!r.success) { err.textContent = r.message || 'Det gick inte att godkänna avtalet. Försök igen.'; btn.disabled = false; return; }
                S.flash = { text: 'Avtalet är godkänt. Nu startar du klubbchatten här.', kind: 'success' };
                load();
            }, function () { err.textContent = 'Det gick inte att nå servern. Försök igen.'; btn.disabled = false; });
        });
        return card('Starta klubbchatten för ' + st.clubName,
            'För att starta klubbchatten måste klubben först godkänna ett personuppgiftsavtal (PUB) med pistol.nu. Det är ett vanligt GDPR-avtal. Du godkänner det här, på klubbens vägnar. Därefter startar du chatten på nästa sida, och medlemmarna kommer in direkt.',
            h('div', { class: 'mt-3' },
                h('p', { class: 'mb-3' }, h('a', { href: '/personuppgiftsbitradesavtal', target: '_blank', rel: 'noopener', text: 'Läs avtalet (öppnas i ny flik)' })),
                h('label', { class: 'd-flex gap-2 align-items-start mb-3', for: 'kcDpaOk' }, chk,
                    h('span', { text: 'Jag har behörighet att ingå avtalet för föreningens räkning. Det är föreningens ansvar att rätt person godkänner (t.ex. efter styrelsebeslut).' })),
                btn, err));
    }

    // Kretsens administratör godkänner samma PUB-avtal för kretsen. Ser ingen annan: State.region är null för alla utom kretsens egen administratör.
    function viewAcceptRegionDpa(st) {
        var err = h('div', { class: 'text-danger small mt-2', id: 'kcRegDpaErr', role: 'alert' });
        var chk = h('input', { type: 'checkbox', id: 'kcRegDpaOk', class: 'form-check-input mt-1' });
        var btn = h('button', { class: 'btn btn-primary', type: 'button', id: 'kcRegDpaAccept', disabled: true, text: 'Godkänn avtalet för kretsen' });
        chk.addEventListener('change', function () { btn.disabled = !chk.checked; });
        btn.addEventListener('click', function () {
            btn.disabled = true; err.textContent = '';
            post('AcceptRegionDpa', { clubId: st.clubId, accepted: 'true' }).then(function (r) {
                if (!r.success) { err.textContent = r.message || 'Det gick inte att godkänna avtalet. Försök igen.'; btn.disabled = false; return; }
                S.flash = { text: 'Avtalet är godkänt. Nu startar du kretsens kanaler här.', kind: 'success' };
                load();
            });
        });
        return card('Starta kretschatten för ' + st.region.name,
            'För att starta kretschatten måste kretsen först godkänna samma personuppgiftsavtal (PUB) med pistol.nu som klubbarna. Det är ett vanligt GDPR-avtal. Du godkänner det här, på kretsens vägnar.',
            h('div', { class: 'mt-3' },
                h('p', { class: 'mb-3' }, h('a', { href: '/personuppgiftsbitradesavtal', target: '_blank', rel: 'noopener', text: 'Läs avtalet (öppnas i ny flik)' })),
                h('label', { class: 'd-flex gap-2 align-items-start mb-3', for: 'kcRegDpaOk' }, chk,
                    h('span', { text: 'Jag har behörighet att ingå avtalet för kretsens räkning. Det är kretsens ansvar att rätt person godkänner (till exempel efter beslut i kretsstyrelsen).' })),
                btn, err));
    }

    function viewStart() {
        var st = S.st, body = $('kcBody'); clear(body);
        $('kcTitle').textContent = st.clubName; $('kcSub').textContent = 'Klubbchatt';
        if (st.available && st.access !== 'Allowed') return viewLocked();
        if (!st.available) {
            if (st.isClubAdmin) {
                body.appendChild(viewAcceptDpa(st));
            } else {
                body.appendChild(card('Klubbchatten är inte startad än',
                    'Klubbens administratör behöver först godkänna personuppgiftsavtalet (PUB). Det syns här när chatten är öppen.',
                    st.isMember ? h('div', { class: 'mt-3' }, askButton(st)) : null));
            }
            return;
        }
        if ((!st.clubChannelOpened && st.canOpenClub) || st.canOpenBoard || regionCanOpen(st) || regionNeedsDpa(st)) return viewOpen();
        if (!st.clubChannelOpened) {
            body.appendChild(card('Chatten är nästan klar',
                'Klubbens styrelse eller klubbadmin behöver starta den. Det syns här så fort den är öppen.', h('div', { class: 'mt-3' }, askButton(st))));
            return;
        }
        viewListHint();
    }

    function viewLocked() {
        $('kcTitle').textContent = 'Klubbchatt'; $('kcSub').textContent = S.st.clubName || '';
        var a = S.st.access, body = $('kcBody'); clear(body);
        var ic, title, text, extra = null;
        if (a === 'Minor') {
            ic = '18'; title = 'Klubbchatten är för medlemmar från 18 år';
            text = 'Du får fortfarande utskick, påminnelser och nyheter från klubben. Klubbchatten öppnar vi för yngre medlemmar senare.';
            extra = h('a', { class: 'btn btn-outline-secondary', href: '/' }, 'Till startsidan');
        } else {
            viewAgeChoice(a === 'AgeInvalid');
            return;
        }
        body.appendChild(h('div', { class: 'kc-card' }, h('div', { class: 'kc-lock' },
            h('div', { class: 'kc-ic', text: ic }),
            h('div', null, h('h2', { class: 'h5', text: title }), h('p', { class: 'kc-help', text: text }), extra))));
    }

    // Klubbchatten är för medlemmar från 18 år. Två vägar in, direkt i kortet (ingen jakt i profilen): skriv in personnumret (rekommenderas, och förklaras) eller intyga att man är minst 18.
    // Ett giltigt personnummer som visar under 18 gäller alltid före ett intyg (servern prövar det). Fel visas i kortet, aldrig i en dialog.
    function viewAgeChoice(invalid) {
        var body = $('kcBody');
        var err = h('div', { class: 'text-danger small mt-2', id: 'kcAgeErr', role: 'alert' });
        var pn = h('input', { type: 'text', class: 'form-control', id: 'kcPersonNumber', placeholder: 'ÅÅÅÅMMDD-XXXX', inputmode: 'numeric', autocomplete: 'off', maxlength: '16', 'aria-label': 'Personnummer' });
        var save = h('button', { class: 'btn btn-primary', type: 'button', id: 'kcSavePn', text: 'Spara och öppna chatten' });
        var attest = h('button', { class: 'btn btn-outline-secondary', type: 'button', id: 'kcAttest', text: 'Jag intygar att jag är minst 18 år' });
        function busy(on) { save.disabled = on; attest.disabled = on; }
        function done(r, minorText) {
            busy(false);
            if (!r.success) { err.textContent = r.message || 'Det gick inte att spara.'; return; }
            if (r.minor) { flash('Ditt personnummer visar att du är under 18 år, så klubbchatten öppnas inte för dig än.', 'info'); }
            load();
        }
        save.addEventListener('click', function () {
            err.textContent = '';
            if (!pn.value.trim()) { err.textContent = 'Skriv ditt personnummer, eller intyga att du är minst 18 år.'; pn.focus(); return; }
            busy(true); post('SavePersonNumber', { personNumber: pn.value.trim() }).then(done);
        });
        pn.addEventListener('keydown', function (e) { if (e.key === 'Enter') { e.preventDefault(); save.click(); } });
        attest.addEventListener('click', function () { err.textContent = ''; busy(true); post('AttestAdult', {}).then(done); });

        body.appendChild(h('div', { class: 'kc-card' },
            h('h2', { class: 'h5', text: 'Bekräfta att du är 18 år för att komma in' }),
            h('p', { class: 'kc-help', text: 'Klubbchatten är för medlemmar från 18 år. Välj ett av alternativen nedan, så öppnas chatten direkt.' }),
            invalid ? h('p', { class: 'kc-help', text: 'Personnumret som finns i din profil går inte att läsa som ett giltigt personnummer. Skriv in det igen här.' }) : null,
            h('div', { class: 'kc-opt recommended' },
                h('div', { class: 'd-flex align-items-center gap-2 mb-1' }, h('b', { text: 'Skriv in ditt personnummer' }), h('span', { class: 'kc-pill', text: 'Rekommenderas' })),
                h('p', { class: 'kc-help', text: 'Du behöver bara göra det en gång. Personnumret sparas i din profil och används till Föreningsintyg, åldersavdrag för guldserier och annat där din ålder spelar roll, så du slipper fylla i det på flera ställen. Det visas aldrig för andra medlemmar.' }),
                h('div', { class: 'd-flex gap-2 flex-wrap' }, h('div', { style: 'flex:1 1 12rem;min-width:0' }, pn), save)),
            h('div', { class: 'kc-opt' },
                h('div', { class: 'mb-1' }, h('b', { text: 'Eller intyga din ålder' })),
                h('p', { class: 'kc-help', text: 'Du kan nöja dig med att intyga att du är minst 18 år. Då sparas inget personnummer, och intyget gäller bara klubbchatten. Du kan lägga in personnumret senare i din profil.' }),
                attest),
            err));
    }

    // ── Öppna kanalen: ansvarsförbindelsen ─────────────────────────────────────────────────
    function viewOpen() {
        var st = S.st, body = $('kcBody'); clear(body);
        $('kcTitle').textContent = 'Öppna klubbchatten'; $('kcSub').textContent = st.clubName;
        if (regionNeedsDpa(st)) body.appendChild(viewAcceptRegionDpa(st));
        var canClub = !st.clubChannelOpened && st.canOpenClub, canBoard = st.canOpenBoard;
        var canReg = !!(st.regionOwner && st.region && st.region.canOpenRegion), canRegBoard = !!(st.regionOwner && st.region && st.region.canOpenBoard);
        if (!canClub && !canBoard && !canReg && !canRegBoard) {
            if (regionNeedsDpa(st)) return;
            body.appendChild(card(st.clubChannelOpened ? 'Allt är öppnat' : 'Kanalen är inte öppnad än',
                st.clubChannelOpened ? 'Hela klubbens kanal är öppen.' : 'Klubbens styrelse eller klubbadmin öppnar kanalen när den är redo. Du får se den här så fort den är öppen.'));
            return;
        }
        if (canClub) body.appendChild(openCard('Club', 'Hela klubben', st.responsibleText));
        if (canBoard) body.appendChild(openCard('Board', 'Styrelsen', 'Styrelsen'));
        if (canReg) body.appendChild(openCard('Region', 'Hela kretsen', 'Kretsstyrelsen'));
        if (canRegBoard) body.appendChild(openCard('RegionBoard', 'Kretsstyrelsen', 'Kretsstyrelsen'));
        if (canClub && !st.clubHasBoard) body.appendChild(h('div', { class: 'kc-band' }, h('span', null,
            'Klubben har ingen styrelse inlagd i pistol.nu. Klubbadmin är ansvarig tills styrelsen lagts in. Kanalen blir inte skrivskyddad.')));
    }

    function openCard(kind, name, who) {
        var isReg = kind === 'Region' || kind === 'RegionBoard';
        var chk = h('input', { type: 'checkbox', id: 'kcAcc' + kind, class: 'form-check-input mt-1' });
        var btn = h('button', { class: 'btn btn-primary', type: 'button', disabled: true, text: 'Godkänn och öppna kanalen' });
        chk.addEventListener('change', function () { btn.disabled = !chk.checked; });
        btn.addEventListener('click', function () {
            btn.disabled = true;
            post(kind === 'Region' || kind === 'RegionBoard' ? 'OpenRegionChannel' : 'OpenChannel', { clubId: S.st.clubId, kind: kind, accepted: 'true' }).then(function (r) {
                if (!r.success) { showMsg(r.message); btn.disabled = false; return; }
                load(false).then(function () { go('kanal', r.channelId); });
            });
        });
        return h('div', { class: 'kc-card', style: 'border-color:var(--bs-primary)' },
            h('h2', { text: 'Innan kanalen "' + name + '" öppnas' }),
            h('p', { class: 'fw-semibold', text: who + ' ansvarar för kanalen.' }),
            h('ol', { class: 'ps-3' },
                h('li', { text: isReg ? 'Kretsstyrelsens ledamöter tar bort inlägg som bryter mot kretsens regler.' : kind === 'Board' ? 'Styrelsens ledamöter tar bort inlägg som bryter mot klubbens regler.' : 'Ansvarig tar bort inlägg som bryter mot klubbens regler.' }),
                h('li', { text: 'Alla ansvariga får rapporter om inlägg. Någon av er svarar inom sju dagar, annars går rapporten vidare till pistol.nu.' }),
                h('li', { text: isReg ? 'Byter kretsstyrelsen vid årsmötet går ansvaret till den nya styrelsen. Finns ingen styrelse inlagd är kretsens administratör ansvarig tills ni lagt in den.' : 'Byter styrelsen vid årsmötet går ansvaret till den nya styrelsen. Finns ingen styrelse inlagd är klubbadmin ansvarig tills ni lagt in den.' })),
            h('p', { class: 'kc-help', text: 'Om något uppenbart olagligt blir kvar kan den som har uppsikt vara ansvarig. Därför ska ansvaret alltid ligga hos någon som kan agera.' }),
            h('label', { class: 'd-flex gap-2 align-items-start mb-3', for: 'kcAcc' + kind }, chk, h('span', { text: 'Jag har läst och godkänner för ' + who.toLowerCase() + 's räkning.' })),
            btn);
    }

    // ── Kanalen ────────────────────────────────────────────────────────────────────────────
    function channelOf(id) { return (S.st.channels || []).filter(function (c) { return c.id === id; })[0]; }

    function viewChannel(id) {
        var ch = channelOf(id), body = $('kcBody'); clear(body);
        if (!ch) { $('kcTitle').textContent = 'Klubbchatt'; body.appendChild(card('Kanalen finns inte', 'Välj en kanal i listan.')); return; }
        $('kcTitle').textContent = ch.name;
        var sub;
        if (ch.kind === 'RegionBoard') sub = 'Bara kretsstyrelsen · ' + (ch.regionName || '');
        else if (ch.kind === 'Region') sub = 'Alla medlemmar i ' + (ch.regionName || 'kretsen');
        else if (ch.kind === 'Board') sub = 'Bara styrelsen';
        else if (isCustom(ch)) sub = plural(ch.memberCount, 'medlem', 'medlemmar') + (ch.responsibleName && ch.hasResponsible ? ' · ansvarig: ' + ch.responsibleName : ' · ingen ansvarig');
        else sub = S.st.responsibleText ? 'Ansvarig: ' + S.st.responsibleText : '';
        $('kcSub').textContent = sub;
        document.title = ch.name + ' – Klubbchatt';

        var acts = $('kcActions');
        // Märket visas bara när skrivandet är begränsat. "Alla skriver" är det vanliga och behöver inget märke.
        if (ch.writeMode === 'AdminOnly') acts.appendChild(h('span', { class: 'kc-state wait', title: 'Medlemmarna kan läsa kanalen, men bara klubbens ansvariga kan skriva i den.', text: 'Bara ansvariga skriver' }));
        if (!ch.isRegion || isCustom(ch)) acts.appendChild(h('button', { class: 'btn btn-sm btn-outline-secondary', type: 'button', text: 'Om kanalen',
            onclick: function () { if (isCustom(ch)) go('om', ch.id); else aboutChannel(ch); } }));

        var bands = h('div', { id: 'kcBands' }), feed = h('div', { class: 'kc-feed' });
        var scroll = h('div', { class: 'kc-scroll', id: 'kcScroll', tabindex: '0', 'aria-label': 'Meddelanden' });
        feed.appendChild(scroll);
        var compose = h('div', { class: 'kc-compose', id: 'kcCompose' });
        feed.appendChild(compose);
        body.appendChild(bands); body.appendChild(feed);
        if (window.ResizeObserver) {
            // Mät om flödets höjd när något ovanför eller under det ändrar storlek (banden, rubriken, skrivrutan med förhandsvisning).
            var ro = new ResizeObserver(fitFeed);
            [bands, compose, $('kcMsg'), body.parentNode && body.parentNode.querySelector('.kc-head')].forEach(function (el) { if (el) ro.observe(el); });
        }
        fitFeed();

        S.cur = { id: ch.id, latest: [], older: [], hasOlder: false, lastReadSent: ch.unread ? 0 : (ch.lastMessageId || 0), canWrite: ch.canWrite, sig: '' };
        fetchLatest(true);
        startPoll();
    }

    function fetchLatest(first) {
        var cur = S.cur; if (!cur) return Promise.resolve();
        // visible: fliken är framme, så servern räknar mig som närvarande i kanalen och skickar ingen notis om det jag redan ser.
        return get('Messages', { channelId: cur.id, visible: document.hidden ? 'false' : 'true' }).then(function (r) {
            if (!S.cur || S.cur.id !== cur.id) return;
            if (!r.success) {
                if (first) { clear($('kcBody')); $('kcBody').appendChild(card('Kanalen kunde inte öppnas', r.message)); }
                else if (r.code === 'notfound') { flash('Du har inte längre tillgång till kanalen.', 'info'); history.replaceState(null, '', location.pathname + location.search); load(); }   // borttagen, utträdd eller stängd medan den var öppen
                return;
            }
            var sig = r.messages.map(function (m) { return m.id + (m.edited ? 'e' + m.editedDate : '') + 'r' + JSON.stringify(m.reactions || {}) + (m.myReaction || '') + 's' + (m.seenCount == null ? '' : m.seenCount); }).join(',') + '|' + r.canWrite + '|' + r.readOnlyReason;
            cur.canWrite = r.canWrite; cur.readOnlyReason = r.readOnlyReason; cur.canModerate = r.canModerate;
            cur.hasOlder = cur.older.length ? cur.hasOlder : r.hasOlder;
            cur.historyFrom = r.historyFrom; cur.bandDismissed = r.bandDismissed;
            if (first) cur.readMark = r.lastReadId || 0;   // där jag slutade läsa när kanalen öppnades; linjen "Nya meddelanden" står kvar hela besöket
            var changed = sig !== cur.sig;
            cur.sig = sig; cur.latest = r.messages; cur.lastMessageId = r.lastMessageId; cur.lastFull = Date.now();
            if (first) renderBands();
            if (changed || first) renderFeed(first);
            if (first) renderCompose();
            markRead();
        });
    }

    function renderBands() {
        var cur = S.cur, ch = channelOf(cur.id), box = $('kcBands'); if (!box) return; clear(box);
        if (cur.historyFrom && !cur.bandDismissed) {
            // Texten byggs av kanalens uppgifter och är sann för just den här kanalen (tavla 7): en egen kanal läses inte av styrelsen, och bara dess medlemmar ser den.
            var bandText = ch.isRegion && !isCustom(ch)
                ? 'Kretsens medlemmar ser vad du skriver' + (ch.kind === 'RegionBoard' ? ' (här: bara kretsstyrelsen)' : '') + '. pistol.nu läser det bara om någon rapporterar det. Du ser meddelanden från den dag du gick med, ' + dayLabel(cur.historyFrom).toLowerCase() + '.'
                : isCustom(ch)
                ? customBandText(ch, cur)
                : 'Klubbens medlemmar ser vad du skriver. pistol.nu läser det bara om någon rapporterar det. Du ser meddelanden från den dag du gick med, ' + dayLabel(cur.historyFrom).toLowerCase() + '.';
            box.appendChild(h('div', { class: 'kc-band info' },
                h('span', null, bandText),
                h('button', { class: 'btn btn-sm btn-outline-primary', type: 'button', text: 'Uppfattat',
                    onclick: function () { post('DismissBand', { channelId: cur.id }).then(function () { cur.bandDismissed = true; renderBands(); }); } })));
        }
        notifBand(box, ch);
    }

    // Provnotis: en notis till medlemmens egna enheter. Svaret säger om någon enhet nåddes; nådde den ingen står det klart i stället för att knappen verkar ha fungerat.
    function testPushButton(onResult) {
        var b = h('button', { class: 'btn btn-sm btn-outline-primary', type: 'button', id: 'kcTestPush', text: 'Skicka en provnotis till mig' });
        b.addEventListener('click', function () {
            b.disabled = true; b.textContent = 'Skickar…';
            post('TestPush', {}).then(function (r) {
                b.disabled = false; b.textContent = 'Skicka en provnotis till mig';
                var msg, kind = 'info';
                if (!r.success) { msg = r.message || 'Provnotisen gick inte att skicka.'; kind = 'danger'; }
                else if (!r.attempted) { msg = 'Den här enheten är inte registrerad för notiser. Slå på dem först.'; kind = 'warning'; }
                else if (r.delivered > 0) { msg = 'Provnotisen är skickad. Dyker den inte upp inom en minut: kontrollera att notiser är tillåtna för webbläsaren eller appen i telefonens inställningar.'; kind = 'success'; }
                else { msg = 'Provnotisen nådde ingen enhet. Slå av och på notiser här och försök igen.'; kind = 'warning'; }
                if (onResult) onResult(msg, kind); else showMsg(msg, kind);
            });
        });
        return b;
    }

    // Notisbandet: bygger på vad DEN HÄR ENHETEN faktiskt har (webbläsarens riktiga prenumeration via HpskWebPush, samma kontroll som Min sida), inte bara på tillståndet och ämnet.
    // Notiser är kopplade till enhet och webbläsare, så en ny telefon är tyst fast kontot ser påslaget ut. Knappen slår på dem direkt, utan omväg via profilen.
    function notifBand(box, ch) {
        if (!ch || ch.muted) return;
        var cur = S.cur, wp = window.HpskWebPush;
        var holder = h('div', { id: 'kcNotifBand' }); box.appendChild(holder);   // platsen hålls medan webbläsaren svarar
        function show(text, action, kind) {
            if (S.cur !== cur) return;
            clear(holder);
            holder.appendChild(h('div', { class: 'kc-band' + (kind ? ' ' + kind : '') }, h('span', { text: text }), action));
        }
        function hide() { if (S.cur === cur) clear(holder); }
        if (!wp || !wp.isSupported || typeof Notification === 'undefined') {
            // Webbläsare utan push (till exempel iPhone som inte lagt sajten på hemskärmen): förklaringen och iPhone-guiden finns på Min sida.
            show('Du får inga notiser från ' + ch.name + ' i den här webbläsaren. På iPhone måste du först lägga till pistol.nu på hemskärmen.',
                h('a', { class: 'btn btn-sm btn-outline-secondary', href: '/user-profile-page#notiser', text: 'Så gör du' }));
            return;
        }
        if (Notification.permission === 'denied') {
            show('Notiser är blockerade för pistol.nu i den här webbläsaren. Tillåt dem i webbläsarens inställningar för sajten så märker du när något händer.', null);
            return;
        }
        var perm = Notification.permission;
        wp.getSubscription().then(function (sub) {
            if (S.cur !== cur) return;
            if (!sub || perm !== 'granted') {
                var on = h('button', { class: 'btn btn-sm btn-primary', type: 'button', id: 'kcEnablePush', text: 'Slå på notiser' });
                on.addEventListener('click', function () {
                    on.disabled = true; on.textContent = 'Slår på…';
                    wp.subscribe().then(function (ok) {
                        if (!ok) {
                            on.disabled = false; on.textContent = 'Slå på notiser';
                            show(Notification.permission === 'denied'
                                ? 'Notiser blockerades. Tillåt dem för pistol.nu i webbläsarens inställningar och försök igen.'
                                : 'Det gick inte att slå på notiser här. Försök igen, eller tillåt dem i webbläsarens inställningar.', on, 'warn');
                            return;
                        }
                        // Enheten är prenumererad. Står ämnet "Klubbchatt" av på kontot slås det på här, annars vore knappen en halv åtgärd.
                        var topic = S.st.pushOn ? Promise.resolve() : post('SetPush', { enabled: 'true' }).then(function (r) { if (r.success) S.st.pushOn = true; });
                        topic.then(function () { show('Klart! Den här enheten får nu notiser när det finns nytt i klubbchatten. Prova gärna att det fungerar.', testPushButton(function (m, k) { show(m, null, k); }), 'info'); });
                    });
                });
                show('Den här enheten får inga notiser från ' + ch.name + ' än. Slå på dem här så märker du när något händer.', on);
            } else if (!S.st.pushOn) {
                var topicOn = h('button', { class: 'btn btn-sm btn-primary', type: 'button', id: 'kcEnableTopic', text: 'Slå på' });
                topicOn.addEventListener('click', function () {
                    topicOn.disabled = true;
                    post('SetPush', { enabled: 'true' }).then(function (r) {
                        if (r.success) { S.st.pushOn = true; hide(); } else { topicOn.disabled = false; showMsg(r.message); }
                    });
                });
                show('Du har stängt av notiser från klubbchatten. Slå på dem så märker du när något händer.', topicOn);
            } else hide();
        }, hide);
    }

    function customBandText(ch, cur) {
        var others = Math.max((ch.memberCount || 1) - 1, 0);
        return 'Du' + (others > 0 ? ' och ' + (others === 1 ? '1 annan är' : others + ' andra är') : ' är') + ' med här.'
            + (ch.hasResponsible && ch.responsibleName ? ' Ansvarig: ' + ch.responsibleName + '.' : '')
            + (ch.isRegion ? ' Kretsstyrelsen' : ' Styrelsen') + ' kan inte läsa kanalen men kan ta över ansvaret om ansvarig saknas. Du ser meddelanden från den dag du gick med, ' + dayLabel(cur.historyFrom).toLowerCase() + '.'
            + ' Meddelanden äldre än ' + (ch.retentionMonths || 12) + ' månader tas bort automatiskt.';
    }

    function allMessages() { return S.cur.older.concat(S.cur.latest); }

    // Dator: flödet fyller resten av skärmen. Höjden mäts (rutans överkant, skrivrutans höjd) i stället för att gissas i CSS, och mäts om när något ovanför eller under ändras
    // (banden stängs, en bildförhandsvisning visas, fönstret ändras). Telefon: sidan scrollar och rutan har ingen egen höjd.
    function fitFeed() {
        var sc = $('kcScroll'); if (!sc) return;
        if (isMobile()) { sc.style.maxHeight = ''; return; }
        var compose = $('kcCompose');
        var top = sc.getBoundingClientRect().top + (window.pageYOffset || 0);
        var room = window.innerHeight - top - (compose ? compose.offsetHeight : 0) - 28;
        sc.style.maxHeight = Math.max(320, Math.round(room)) + 'px';
    }
    window.addEventListener('resize', fitFeed);

    // Dator: flödet har en egen scrollruta. Telefon: SIDAN scrollar (skrivrutan är fast nederst), så mätningen görs på dokumentet.
    function scroller() { return isMobile() ? (document.scrollingElement || document.documentElement) : $('kcScroll'); }

    function renderFeed(forceBottom) {
        var cur = S.cur, scroll = $('kcScroll'); if (!scroll) return;
        var sc = scroller();
        var atBottom = forceBottom || (sc.scrollHeight - sc.scrollTop - sc.clientHeight < 80);
        var prevHeight = sc.scrollHeight, prevTop = sc.scrollTop;
        var msgs = allMessages();
        // Inkrementell: ett meddelande som inte ändrats behåller sitt element (ingen blinkning, öppen meny och inladdad bild står kvar, scrollen rör sig inte).
        // Cachen nycklas på meddelande-id och en signatur av hela meddelandet; bara nya eller ändrade element byggs, och bara det som saknas på sin plats flyttas.
        var cache = cur.els || (cur.els = {});
        var wanted = [], used = {};
        function want(key, sig, build) {
            var c = cache[key];
            if (!c || c.sig !== sig) { c = cache[key] = { sig: sig, el: build() }; }
            used[key] = true; wanted.push(c.el);
        }
        if (cur.hasOlder) {
            want('older', '1', function () { return h('div', { class: 'text-center py-2' }, h('button', { class: 'btn btn-sm btn-outline-secondary', type: 'button', text: 'Visa äldre', onclick: loadOlder })); });
        }
        if (!msgs.length && !outboxFor(cur.id).length) {
            var ch = channelOf(cur.id);
            want('empty', ch ? ch.id + ':' + ch.name + ':' + ch.responsibleName : '', function () {
                if (isCustom(ch)) {
                    return h('div', { class: 'kc-empty' }, h('b', { text: 'Här samlas ' + ch.name }),
                        (ch.description ? ch.description + ' ' : '') + 'Det finns inga meddelanden än. Bara de som är med i kanalen ser det som skrivs'
                        + (ch.responsibleName && ch.hasResponsible ? ', och ' + ch.responsibleName + ' ansvarar för kanalen.' : '.'));
                }
                return h('div', { class: 'kc-empty' }, h('b', { text: ch && ch.kind === 'Board' ? 'Här samlas styrelsen' : 'Här samlas ' + (S.st.clubName || 'klubben') }),
                    'Klubbens medlemmar skriver här. Ansvarig för kanalen är ' + (S.st.responsibleText || 'styrelsen').toLowerCase() + '. Alla medlemmar från 18 år ser det som skrivs.');
            });
        }
        var lastDay = '';
        cur.dividerPlaced = false;
        msgs.forEach(function (m) {
            if (m.date !== lastDay) { lastDay = m.date; want('d' + m.date, m.date, function () { return h('div', { class: 'kc-day', text: dayLabel(m.date) }); }); }
            if (cur.readMark > 0 && !cur.dividerPlaced && m.id > cur.readMark && !m.isOwn && !m.isSystem) {
                cur.dividerPlaced = true;
                want('unread', '1', function () { return h('div', { class: 'kc-day kc-newdiv', role: 'separator', text: 'Nya meddelanden' }); });
            }
            want('m' + m.id, JSON.stringify(m) + (cur.canWrite ? 'w' : ''), function () { return messageEl(m); });
        });
        // Osända egna meddelanden sist, med sin status.
        outboxFor(cur.id).forEach(function (e) {
            want('o' + e.nonce, e.state + (e.error || ''), function () { return pendingEl(e); });
        });
        Object.keys(cache).forEach(function (k) { if (!used[k]) delete cache[k]; });
        // Stäm av barnlistan mot önskad ordning: ett element som redan står rätt rörs inte.
        for (var i = 0; i < wanted.length; i++) {
            if (scroll.children[i] !== wanted[i]) scroll.insertBefore(wanted[i], scroll.children[i] || null);
        }
        while (scroll.children.length > wanted.length) scroll.removeChild(scroll.lastChild);
        if (atBottom) sc.scrollTop = sc.scrollHeight;
        else if (cur.prepended) { sc.scrollTop = sc.scrollHeight - prevHeight + prevTop; cur.prepended = false; }
        else sc.scrollTop = prevTop;
    }

    function messageEl(m) {
        // Systemraden (till exempel "Per Holm ur styrelsen har gått med för att ta över ansvaret.") är en rad för alla i kanalen, ingen bubbla.
        if (m.isSystem) return h('div', { class: 'kc-sysrow', 'data-id': m.id, role: 'status' }, h('span', { text: m.body }), h('span', { class: 'kc-help ms-2', text: m.time }));
        var menuItems = [];
        var canReply = !!(S.cur && S.cur.canWrite);
        // Reaktioner: samma fem som nyheterna och Träningsmatcherna (hjärtat = gilla) som en rad överst i menyn. Egen reaktion igen = ta bort. Bara andras meddelanden.
        if (m.canReact) {
            var row = h('div', { class: 'kc-emoji-row', role: 'group', 'aria-label': 'Reagera på meddelandet' });
            REACTIONS.forEach(function (k) {
                row.appendChild(h('button', { class: 'kc-emoji', type: 'button', 'data-react': k[0], 'aria-pressed': m.myReaction === k[0] ? 'true' : 'false', 'aria-label': k[2], title: k[2], text: k[1],
                    onclick: function () { react(m, k[0]); } }));
            });
            // "…" efter den sista: öppnar hela emojibiblioteket (Stefan 2026-12-16). Den valda emojin lagras som tecknet; de fem ovan som sina nycklar.
            row.appendChild(h('button', { class: 'kc-emoji kc-emoji-more', type: 'button', 'data-react-more': m.id, 'aria-label': 'Fler reaktioner', title: 'Fler reaktioner', text: '…',
                onclick: function () { openEmojiPicker({ title: 'Välj reaktion', selected: m.myReaction, onPick: function (e) { react(m, reactionKey(e)); } }); } }));
            menuItems.push(h('li', null, row));
            if (canReply || m.canEdit || m.canReport || m.canDelete) menuItems.push(h('li', null, h('hr', { class: 'dropdown-divider' })));
        }
        if (canReply) menuItems.push(h('li', null, h('button', { class: 'dropdown-item', type: 'button', 'data-reply': m.id, text: 'Svara', onclick: function () { startReply(m); } })));
        if (m.canEdit) menuItems.push(h('li', null, h('button', { class: 'dropdown-item', type: 'button', 'data-edit': m.id, text: 'Redigera', onclick: function () { editMessage(m); } })));
        if (m.canEdit && (m.canReport || m.canDelete)) menuItems.push(h('li', null, h('hr', { class: 'dropdown-divider' })));
        if (m.canReport) menuItems.push(h('li', null, h('button', { class: 'dropdown-item', type: 'button', text: 'Rapportera', onclick: function () { reportDialog(m); } })));
        if (m.canDelete) {
            if (menuItems.length && menuItems[menuItems.length - 1].querySelector && !menuItems[menuItems.length - 1].querySelector('hr')) menuItems.push(h('li', null, h('hr', { class: 'dropdown-divider' })));
            menuItems.push(h('li', null, h('button', { class: 'dropdown-item text-danger', type: 'button', text: 'Ta bort', onclick: function () { deleteMessage(m); } })));
        }
        var more = null;
        if (menuItems.length) {
            var toggle = h('button', { class: 'btn btn-sm', type: 'button', 'data-bs-toggle': 'dropdown', 'aria-label': 'Åtgärder', 'aria-expanded': 'false', text: '⋯' });
            more = h('div', { class: 'kc-more dropdown' }, toggle, h('ul', { class: 'dropdown-menu dropdown-menu-end' }, menuItems));
            new bootstrap.Dropdown(toggle, { popperConfig: { strategy: 'fixed' } });
        }
        // Kortet tar hela bredden: avatar och meny ligger i kortets övre rad (andras: avatar först, egna: avatar och meny längst till höger), inte vid sidan om det.
        var av = (function () { var a = avatar(m.authorName, m.authorPicture, 'photo'); a.setAttribute('aria-hidden', 'true'); return a; })();
        var meta = h('div', { class: 'kc-meta' }, h('b', { text: m.isOwn ? 'Du' : m.authorName }), m.authorIsResponsible ? h('span', { class: 'kc-pill', text: 'Ansvarig' }) : null, h('span', { text: m.time }), m.edited ? h('span', { class: 'kc-help', title: 'Ändrad ' + m.editedDate, text: '(redigerad)' }) : null);
        var head =m.isOwn ? h('div', { class: 'kc-head' }, meta, av, more) : h('div', { class: 'kc-head' }, av, meta, more);
        return h('div', { class: 'kc-msg' + (m.isOwn ? ' own' : '') + (m.isSystem ? ' sys' : ''), 'data-id': m.id },
            h('div', { class: 'kc-body' }, head,
                m.replyTo ? quoteEl(m.replyTo) : null,
                m.body ? bodyEl(m) : null,
                m.image ? imageEl(m) : null,
                reactionPills(m),
                seenEl(m)));
    }

    // Sett av: antalet ser alla i en kanal som har det påslaget (klubbadmin väljer per kanal). Namnen hämtas först när skribenten, kanalens ansvariga eller sajtadmin trycker på antalet;
    // servern prövar det igen (SeenBy), så knappen är bara en bekvämlighet. Ingen sett = ingen rad.
    function seenEl(m) {
        if (!m.seenCount) return null;
        var label = 'Sett av ' + m.seenCount;
        // Längst ned till höger i meddelandet, i liten stil.
        if (!m.canSeeReaders) return h('div', { class: 'kc-seenrow' }, h('span', { class: 'kc-help kc-seen', 'data-seen': m.id, text: label }));
        return h('div', { class: 'kc-seenrow' }, h('button', { class: 'btn btn-link btn-sm p-0 kc-help kc-seen', type: 'button', 'data-seen': m.id, title: 'Visa vilka som sett meddelandet', text: label,
            onclick: function () { seenDialog(m); } }));
    }
    function seenDialog(m) {
        var list = h('div', null, h('p', { class: 'kc-help', text: 'Hämtar…' }));
        form('Sett av', list, 'Stäng', function () { return null; });
        get('SeenBy', { channelId: S.cur.id, messageId: m.id }).then(function (r) {
            clear(list);
            if (!r.success) { list.appendChild(h('p', { class: 'text-danger mb-0', text: r.message || 'Det gick inte att hämta listan.' })); return; }
            list.appendChild(h('p', { class: 'kc-help', text: r.names.length ? 'De som haft meddelandet på skärmen i kanalen. Det betyder inte att det är läst.' : 'Ingen har sett meddelandet ännu.' }));
            if (r.names.length) list.appendChild(h('ul', { class: 'mb-0 ps-3' }, r.names.map(function (n) { return h('li', { text: n }); })));
        }).catch(function () { clear(list); list.appendChild(h('p', { class: 'text-danger mb-0', text: 'Det gick inte att hämta listan.' })); });
    }

    // Svar: citatet överst i bubblan. Innehållet kommer färdigprövat från servern (historikgolv, borttaget, maskade namn); klienten visar bara det den får.
    function quoteEl(q) {
        var visible = q.state === 'Visible';
        var label = visible ? q.snippet || '' : (q.state === 'BeforeHistory' ? 'Ett äldre meddelande' : 'Meddelandet är borttaget');
        var el = h('div', { class: 'kc-quote' + (visible ? '' : ' gone'), 'data-quote': q.id },
            visible ? h('b', { text: q.authorName }) : null, h('span', { text: label }));
        if (visible) {
            el.setAttribute('role', 'button'); el.setAttribute('tabindex', '0'); el.setAttribute('aria-label', 'Gå till meddelandet från ' + q.authorName);
            var jump = function () {
                var target = document.querySelector('#kcScroll .kc-msg[data-id="' + q.id + '"]');
                if (!target) { showMsg('Det äldre meddelandet är inte laddat. Välj Visa äldre först.'); return; }
                target.scrollIntoView({ block: 'center', behavior: 'smooth' });
                target.classList.add('kc-flash'); setTimeout(function () { target.classList.remove('kc-flash'); }, 1600);
            };
            el.addEventListener('click', jump);
            el.addEventListener('keydown', function (e) { if (e.key === 'Enter' || e.key === ' ') { e.preventDefault(); jump(); } });
        }
        return el;
    }

    function startReply(m) {
        var cur = S.cur; if (!cur) return;
        cur.reply = { id: m.id, name: m.isOwn ? 'dig själv' : m.authorName, snippet: m.body ? m.body.slice(0, 140) : (m.image ? 'Bild' : '') };
        if (cur.drawReply) cur.drawReply();
        var ta = $('kcText'); if (ta) ta.focus();
    }

    // Länkar i text: bara http(s), byggda som DOM-noder (aldrig innerHTML), så text förblir text. Skiljetecken i slutet (. , ! ? ) ;) hör inte till adressen.
    var URL_RE = /\bhttps?:\/\/[^\s<>"']+/gi;
    function linkedText(body) {
        var p = h('p', { class: 'kc-text' }), last = 0, m;
        URL_RE.lastIndex = 0;
        while ((m = URL_RE.exec(body)) !== null) {
            var url = m[0], trail = '';
            var t = /[.,!?:;)\]]+$/.exec(url);
            if (t) { trail = t[0]; url = url.slice(0, url.length - trail.length); }
            if (!url) continue;
            if (m.index > last) p.appendChild(document.createTextNode(body.slice(last, m.index)));
            p.appendChild(h('a', { href: url, target: '_blank', rel: 'noopener noreferrer nofollow', text: url }));
            if (trail) p.appendChild(document.createTextNode(trail));
            last = m.index + m[0].length;
        }
        if (last < body.length) p.appendChild(document.createTextNode(body.slice(last)));
        return p;
    }

    // @-omnämnanden (steg 2b). Servern skickar `body` renderad (aldrig en token) och `bodyParts` [{text, memberId}] för markering. Skrivrutan innehåller vanlig text "@Namn";
    // de omnämnanden man VALT i väljaren kodas till @[m:id] först vid sändning (encodeMentions). Ett "@" utan val förblir vanlig text, så skrivandet fungerar även om väljaren strular.
    function bodyEl(m) {
        if (!m.bodyParts || !m.bodyParts.length) return linkedText(m.body);
        var p = h('p', { class: 'kc-text' });
        m.bodyParts.forEach(function (part) {
            if (part.memberId != null) { p.appendChild(h('span', { class: 'kc-mention', text: part.text })); return; }
            var t = linkedText(part.text);
            while (t.firstChild) p.appendChild(t.firstChild);
        });
        return p;
    }
    function escRe(s) { return s.replace(/[.*+?^${}()|[\]\\]/g, '\\$&'); }
    // Längsta namn först så att "@Per Holm" inte tas som "@Per". Kräver att namnet inte följs av en bokstav/siffra (så "@Per" ≠ "@Persson").
    function encodeMentions(text, mentions) {
        var seen = {}, list = (mentions || []).filter(function (x) { if (seen[x.id]) return false; seen[x.id] = 1; return true; })
            .sort(function (a, b) { return b.name.length - a.name.length; });
        list.forEach(function (x) {
            var re = new RegExp('(^|[^\\w@])@' + escRe(x.name) + '(?![\\p{L}\\p{N}])', 'gu');
            text = text.replace(re, function (all, pre) { return pre + '@[m:' + x.id + ']'; });
        });
        return text;
    }
    function mentionsOf(m) { return (m.bodyParts || []).filter(function (p) { return p.memberId != null; }).map(function (p) { return { id: p.memberId, name: p.text.slice(1) }; }); }

    // Samma fem som nyheterna (SitePostReactionKinds) och Träningsmatcherna: [nyckel, emoji, namn]. Nycklar lagras, aldrig emojin.
    var REACTIONS = [['heart', '❤️', 'Hjärta (gilla)'], ['thumbs', '👍', 'Tumme upp'], ['fire', '🔥', 'Eld'], ['sad', '😢', 'Ledsen'], ['target', '🎯', 'Prickskytt']];

    // Antalen under meddelandet, som i nyheterna (runda märken, bara antal, aldrig namn). Ett tryck på en sort = reagera med den (eller ta bort sin egen).
    // Alla sorter som har ett antal: de fem nycklarna först (i sin vanliga ordning), därefter övriga emojis, flest först. [nyckel, emoji att visa, namn]
    function reactionKinds(m) {
        var counts = m.reactions || {}, out = [];
        REACTIONS.forEach(function (k) { if (counts[k[0]] > 0) out.push(k); });
        Object.keys(counts).filter(function (key) { return counts[key] > 0 && !REACTIONS.some(function (k) { return k[0] === key; }); })
            .sort(function (a, b) { return counts[b] - counts[a] || (a < b ? -1 : 1); })
            .forEach(function (key) { out.push([key, key, emojiName(key)]); });
        return out;
    }

    function reactionPills(m) {
        var pills = reactionKinds(m);
        if (!pills.length) return null;
        return h('div', { class: 'kc-reacts', 'aria-live': 'polite' }, pills.map(function (k) {
            var mine = m.myReaction === k[0], n = m.reactions[k[0]];
            var attrs = { class: 'kc-react' + (mine ? ' mine' : ''), type: 'button', title: k[2], 'aria-pressed': mine ? 'true' : 'false', 'data-react-count': k[0] };
            if (!m.canReact) { attrs.disabled = true; }
            else attrs.onclick = function () { react(m, k[0]); };
            return h('button', attrs, h('span', { 'aria-hidden': 'true', text: k[1] }), ' ' + n, h('span', { class: 'visually-hidden', text: ' ' + k[2] }));
        }));
    }

    // ── Emojibiblioteket (reaktioner) ──
    // Datan (/js/emoji-sv.json, Unicode 16, svenska namn och sökord, byggd av tools/emoji-data) hämtas först när någon trycker på "…", aldrig med sidan.
    var EMOJI_VER = '16.0.3', emojiData = null, emojiLoading = null, EMOJI_NAME = {};
    function bareEmoji(s) { return String(s).replace(/️/g, ''); }
    // 👍 ur biblioteket och 👍 ur snabbraden är samma reaktion: de fem lagras som sina nycklar (servern gör samma sak, det här gör bara att tryck och markering stämmer).
    function reactionKey(kind) {
        for (var i = 0; i < REACTIONS.length; i++) if (bareEmoji(REACTIONS[i][1]) === bareEmoji(kind)) return REACTIONS[i][0];
        return kind;
    }
    function emojiName(e) { return EMOJI_NAME[bareEmoji(e)] || 'Reaktion ' + e; }
    function loadEmoji() {
        if (emojiData) return Promise.resolve(emojiData);
        return emojiLoading || (emojiLoading = fetch('/js/emoji-sv.json?v=' + EMOJI_VER, { credentials: 'same-origin' }).then(function (r) { if (!r.ok) throw new Error('emoji'); return r.json(); }).then(function (d) {
            emojiData = d;
            d.groups.forEach(function (g) { g.i.forEach(function (e) { EMOJI_NAME[bareEmoji(e[0])] = e[1].charAt(0).toUpperCase() + e[1].slice(1); }); });
            return d;
        }).catch(function (err) { emojiLoading = null; throw err; }));
    }
    // Vilken Unicode-version enheten kan RITA. Ett äldre typsnitt (Windows 10 stannar vid en av de äldre emojiversionerna) visar nyare emojis som en tom ruta, så de döljs i biblioteket.
    // Provet: rita en emoji som kom i just den versionen i en canvas och se om den är FÄRGAD; en ruta ritas i enbart den svarta textfärgen. Resultatet sparas.
    var emojiSupported = null;
    var EMOJI_PROBES = [[12, '🥱'], [13, '🥲'], [14, '🫠'], [15, '🫨'], [16, '🫩']];   // 🥱 🥲 🫠 🫨 🫩
    function emojiRenders(ch) {
        try {
            var c = document.createElement('canvas'); c.width = 36; c.height = 36;
            var x = c.getContext('2d', { willReadFrequently: true }); if (!x) return true;
            x.textBaseline = 'top'; x.font = '24px sans-serif'; x.fillStyle = '#000'; x.fillText(ch, 2, 2);
            var px = x.getImageData(0, 0, 36, 36).data;
            for (var i = 0; i < px.length; i += 4) if (px[i + 3] > 0 && (Math.abs(px[i] - px[i + 1]) > 12 || Math.abs(px[i + 1] - px[i + 2]) > 12)) return true;
            return false;
        } catch (e) { return true; }   // kan inte provas: visa allt hellre än inget
    }
    function supportedEmojiVersion() {
        if (emojiSupported != null) return emojiSupported;
        var v = 11;
        for (var i = 0; i < EMOJI_PROBES.length; i++) { if (emojiRenders(EMOJI_PROBES[i][1])) v = EMOJI_PROBES[i][0]; else break; }
        return (emojiSupported = v);
    }
    function emojiShown(e) { return Math.floor(e[3] || 0) <= supportedEmojiVersion(); }
    function recentEmoji() { try { var r = JSON.parse(localStorage.getItem('kcRecentEmoji') || '[]'); return Array.isArray(r) ? r.filter(function (x) { return typeof x === 'string'; }).slice(0, 16) : []; } catch (e) { return []; } }
    function rememberEmoji(e) { try { localStorage.setItem('kcRecentEmoji', JSON.stringify([e].concat(recentEmoji().filter(function (x) { return bareEmoji(x) !== bareEmoji(e); })).slice(0, 16))); } catch (x) { /* privat läge */ } }

    // Biblioteket väljer EN emoji och lämnar den till onPick: reaktionerna ("…") och skrivrutan (😊) använder samma. opts: { title, selected (reaktionsnyckel att markera), onPick(emoji) }.
    function openEmojiPicker(opts) {
        var wrap = h('div', { class: 'kc-ep', id: 'kcEmojiPicker' });
        var search = h('input', { class: 'form-control', type: 'search', id: 'kcEmojiSearch', placeholder: 'Sök, till exempel hjärta eller bil', 'aria-label': 'Sök emoji', autocomplete: 'off', maxlength: '40' });
        var tabs = h('div', { class: 'kc-ep-tabs', role: 'tablist', 'aria-label': 'Kategorier' });
        var grid = h('div', { class: 'kc-ep-grid', role: 'group', 'aria-label': 'Emojis' });
        var status = h('div', { class: 'kc-help kc-ep-status', 'aria-live': 'polite' });
        wrap.appendChild(search); wrap.appendChild(tabs); wrap.appendChild(status); wrap.appendChild(grid);
        grid.appendChild(h('div', { class: 'kc-help', text: 'Hämtar emojis…' }));
        form(opts.title, wrap, 'Stäng', function () { return null; });

        function pick(e) {
            rememberEmoji(e);
            modal('kcFormModal').hide();
            opts.onPick(e);
        }
        function cell(e, name) {
            var emoji = typeof e === 'string' ? e : e[0];   // "senast använda" är bara tecknen, bibliotekets rader är [tecken, namn, sökord]
            var key = reactionKey(emoji);
            return h('button', { class: 'kc-ep-cell', type: 'button', 'aria-label': name || emojiName(emoji), title: name || emojiName(emoji), 'aria-pressed': opts.selected && opts.selected === key ? 'true' : 'false', text: emoji, onclick: function () { pick(emoji); } });
        }
        loadEmoji().then(function (d) {
            var current = 'recent', recent = recentEmoji();
            if (!recent.length) current = d.groups[0].k;
            function draw() {
                clear(tabs); clear(grid); status.textContent = '';
                var q = search.value.trim().toLowerCase();
                if (q) {
                    var terms = q.split(/\s+/), hits = [];
                    d.groups.forEach(function (g) { g.i.forEach(function (e) {
                        if (!emojiShown(e)) return;
                        var name = e[1].toLowerCase(), hay = name + ' ' + e[2].toLowerCase();
                        if (!terms.every(function (t) { return hay.indexOf(t) >= 0; })) return;
                        // Träff på själva namnet går före träff på ett sökord (raket → 🚀 före astronauten): namnet börjar med ordet, innehåller det, annars bara sökordet.
                        var rank = name.indexOf(terms[0]) === 0 ? 0 : name.indexOf(terms[0]) > 0 ? 1 : 2;
                        hits.push({ e: e, rank: rank });
                    }); });
                    hits.sort(function (a, b) { return a.rank - b.rank; });   // stabil sortering: inom en rang behålls biblioteksordningen
                    hits = hits.map(function (x) { return x.e; });
                    var shown = hits.slice(0, 150);
                    status.textContent = hits.length ? (hits.length > 150 ? 'Visar de första 150 av ' + hits.length + ' träffar. Skriv mer för att begränsa.' : hits.length + (hits.length === 1 ? ' träff' : ' träffar')) : 'Ingen emoji matchar "' + search.value.trim() + '".';
                    shown.forEach(function (e) { grid.appendChild(cell(e, e[1].charAt(0).toUpperCase() + e[1].slice(1))); });
                    return;
                }
                if (recent.length) tabs.appendChild(h('button', { class: 'kc-ep-tab' + (current === 'recent' ? ' on' : ''), type: 'button', role: 'tab', 'aria-selected': current === 'recent' ? 'true' : 'false', title: 'Senast använda', 'aria-label': 'Senast använda', text: '🕘', onclick: function () { current = 'recent'; draw(); } }));
                d.groups.forEach(function (g) {
                    tabs.appendChild(h('button', { class: 'kc-ep-tab' + (current === g.k ? ' on' : ''), type: 'button', role: 'tab', 'aria-selected': current === g.k ? 'true' : 'false', title: g.n, 'aria-label': g.n, text: g.i[0][0], onclick: function () { current = g.k; draw(); } }));
                });
                if (current === 'recent') { status.textContent = 'Senast använda'; recent.forEach(function (e) { grid.appendChild(cell(e)); }); }
                else {
                    var grp = d.groups.filter(function (g) { return g.k === current; })[0] || d.groups[0];
                    status.textContent = grp.n;
                    grp.i.filter(emojiShown).forEach(function (e) { grid.appendChild(cell(e, e[1].charAt(0).toUpperCase() + e[1].slice(1))); });
                }
            }
            search.addEventListener('input', draw);
            draw();
            if (!(window.matchMedia && window.matchMedia('(pointer: coarse)').matches)) setTimeout(function () { search.focus(); }, 250);   // på telefon öppnar fokus tangentbordet över biblioteket
        }).catch(function () { clear(grid); grid.appendChild(h('div', { class: 'text-danger', text: 'Emojibiblioteket gick inte att hämta. Försök igen.' })); });
    }

    function react(m, kind) {
        kind = reactionKey(kind);
        var same = m.myReaction === kind;
        var params = { channelId: S.cur.id, messageId: m.id };
        if (!same) params.kind = kind;
        post(same ? 'ClearReaction' : 'React', params).then(function (r) {
            if (!r.success) { showMsg(r.message || 'Det gick inte att spara din reaktion.'); return; }
            m.reactions = r.reactions || {}; m.myReaction = r.myReaction || null;
            var old = document.querySelector('#kcScroll .kc-msg[data-id="' + m.id + '"]') || document.querySelector('.kc-msg[data-id="' + m.id + '"]');
            if (old) old.replaceWith(messageEl(m));
        });
    }

    // Outbox: osända textmeddelanden per kanal (finns kvar när man byter kanal, men inte efter omladdning). Ett meddelande är 'sending' eller 'failed'.
    S.outbox = {};
    function outboxFor(channelId) { return S.outbox[channelId] || (S.outbox[channelId] = []); }
    function dropEntry(entry) {
        var list = outboxFor(entry.channelId), i = list.indexOf(entry);
        if (i >= 0) list.splice(i, 1);
        if (S.cur && S.cur.els) delete S.cur.els['o' + entry.nonce];
    }
    function sendEntry(entry) {
        entry.state = 'sending'; if (S.cur && S.cur.id === entry.channelId) renderFeed(false);
        post('Send', { channelId: entry.channelId, body: entry.body, nonce: entry.nonce, replyTo: entry.replyTo }).then(function (r) {
            if (r && r.success) {
                dropEntry(entry);
                if (S.cur && S.cur.id === entry.channelId) { S.cur.talkUntil = Date.now() + 30000; S.cur.sig = ''; fetchLatest(false).then(function () { var s = scroller(); if (s) s.scrollTop = s.scrollHeight; }); }
                return;
            }
            if (r && r.code === 'login') { entry.state = 'failed'; entry.error = 'Logga in igen och försök igen.'; }
            else if (r && r.message && r.message !== 'Oväntat svar från servern.') {
                // Servern har sagt nej (ingen behörighet, för långt, spärrad): att skicka samma sak igen hjälper inte. Texten läggs tillbaka i skrivrutan.
                dropEntry(entry);
                var ta = $('kcText');
                if (ta && S.cur && S.cur.id === entry.channelId && !ta.value) { ta.value = entry.shown != null ? entry.shown : entry.body; ta.dispatchEvent(new Event('input')); }
                showMsg(r.message);
                if (S.cur && S.cur.id === entry.channelId) renderFeed(false);
                return;
            }
            else { entry.state = 'failed'; entry.error = 'Ingen uppkoppling.'; }
            if (S.cur && S.cur.id === entry.channelId) renderFeed(false);
        }, function () { entry.state = 'failed'; entry.error = 'Ingen uppkoppling.'; if (S.cur && S.cur.id === entry.channelId) renderFeed(false); });
    }
    // Kommer nätet tillbaka skickas de som fastnat av sig själva.
    window.addEventListener('online', function () {
        Object.keys(S.outbox).forEach(function (k) { S.outbox[k].forEach(function (e) { if (e.state === 'failed') sendEntry(e); }); });
    });
    function pendingEl(e) {
        var failed = e.state === 'failed';
        var meta = h('div', { class: 'kc-meta' }, h('b', { text: 'Du' }),
            h('span', { class: failed ? 'text-danger' : 'kc-help', role: 'status', text: failed ? 'Skickades inte. ' + (e.error || '') : 'Skickas…' }));
        var actions = failed ? h('div', { class: 'd-flex gap-2 mt-1' },
            h('button', { class: 'btn btn-sm btn-primary', type: 'button', 'data-retry': e.nonce, text: 'Försök igen', onclick: function () { sendEntry(e); } }),
            h('button', { class: 'btn btn-sm btn-outline-secondary', type: 'button', 'data-discard': e.nonce, text: 'Ta bort', onclick: function () { dropEntry(e); renderFeed(false); } })) : null;
        return h('div', { class: 'kc-msg own kc-pending' + (failed ? ' failed' : ''), 'data-pending': e.nonce, style: failed ? '' : 'opacity:.65' },
            h('div', { class: 'kc-body' }, h('div', { class: 'kc-head' }, meta),
                e.reply ? h('div', { class: 'kc-quote' }, h('b', { text: e.reply.name }), h('span', { text: e.reply.snippet })) : null,
                linkedText(e.shown != null ? e.shown : e.body), actions));
    }

    function renderCompose() {
        var cur = S.cur, box = $('kcCompose'); if (!box) return; clear(box);
        var chn = channelOf(cur.id), custom = isCustom(chn);
        if (!cur.canWrite) {
            var why = {
                'no-responsible': custom
                    ? 'Kanalen är skrivskyddad. Den som var ansvarig är inte längre med i klubben. Be styrelsen ta över ansvaret så kan ni skriva igen. Du läser fortfarande allt som skrivits sedan du gick med.'
                    : 'Kanalen är skrivskyddad tills en ansvarig har godkänt den.',
                'admin-only': custom ? 'Bara kanalens ansvariga skriver här just nu. Du kan läsa.' : 'Bara klubbens administratörer skriver i den här kanalen. Du kan läsa.',
                'closed': 'Kanalen är stängd.',
                'not-a-member': 'Du läser den här kanalen men är inte med i den.'
            }[cur.readOnlyReason] || 'Du kan läsa men inte skriva här.';
            box.appendChild(h('div', { class: custom && cur.readOnlyReason === 'no-responsible' ? 'kc-band mb-0' : 'kc-help', text: why }));
            return;
        }
        var writeTo = custom ? chn.name : chn.kind === 'RegionBoard' ? 'kretsstyrelsen' : chn.isRegion ? 'kretsen' : 'klubben';
        var ta = h('textarea', { class: 'form-control', id: 'kcText', rows: isMobile() ? '3' : '2', maxlength: '2000',
            placeholder: custom ? 'Skriv ett meddelande' : chn.isRegion ? 'Skriv ett meddelande till ' + writeTo : 'Skriv till klubben, till exempel: Är någon på banan i kväll?', 'aria-label': 'Skriv till ' + writeTo });
        var btn = h('button', { class: 'btn btn-primary', type: 'button', id: 'kcSend', text: 'Skicka' });
        var counter = h('span', { class: 'kc-help', text: '' });
        ta.addEventListener('input', function () {
            counter.textContent = ta.value.length > 1800 ? (2000 - ta.value.length) + ' tecken kvar' : '';
            if (isMobile()) { ta.style.height = 'auto'; ta.style.height = Math.max(Math.min(ta.scrollHeight + 2, 200), 84) + 'px'; }   // minst tre rader, växer med texten
        });
        // ── @-väljaren (steg 2b). OPROVAD på riktig Android (SwiftKey/Gboard) och iPhone — se överlämningen. Texten i rutan är alltid vanlig text; väljaren lägger bara till "@Namn"
        // och minns id:t (cur.mentions). Går den fel (listan kommer inte, tangentbordet krånglar) skriver man "@" som vanlig text och inget annat händer.
        cur.mentions = [];
        var pickBox = h('ul', { class: 'kc-mention-list list-unstyled mb-1', id: 'kcMentionList', role: 'listbox', 'aria-label': 'Välj vem du vill nämna', hidden: 'hidden' });
        var pickItems = [], pickIdx = 0, pickAt = -1, pickHint = '';
        function pickClose() { clearTimeout(pickTimer); pickItems = []; pickHint = ''; pickAt = -1; pickBox.hidden = true; clear(pickBox); ta.removeAttribute('aria-activedescendant'); }
        function pickDraw() {
            clear(pickBox);
            pickItems.forEach(function (p, i) {
                var li = h('li', { class: 'kc-mention-item' + (i === pickIdx ? ' active' : ''), role: 'option', id: 'kcMention' + i, 'aria-selected': i === pickIdx ? 'true' : 'false', text: p.name });
                // pointerdown + preventDefault: skrivrutan behåller fokus och tangentbordet stannar uppe (annars stängs det på telefon innan valet registrerats).
                li.addEventListener('pointerdown', function (e) { e.preventDefault(); pickChoose(i); });
                pickBox.appendChild(li);
            });
            // Tom lista: en förklaring i stället för ingenting (inget alternativ, kan inte väljas).
            if (!pickItems.length && pickHint) pickBox.appendChild(h('li', { class: 'kc-mention-hint kc-help px-2 py-1', id: 'kcMentionHint', text: pickHint }));
            pickBox.hidden = !pickItems.length && !pickHint;
            if (pickItems.length) ta.setAttribute('aria-activedescendant', 'kcMention' + pickIdx); else ta.removeAttribute('aria-activedescendant');
        }
        function pickChoose(i) {
            var p = pickItems[i]; if (!p || pickAt < 0) return;
            var caret = ta.selectionStart, v = ta.value;
            var ins = '@' + p.name + ' ';
            ta.value = v.slice(0, pickAt) + ins + v.slice(caret);
            var pos = pickAt + ins.length; ta.setSelectionRange(pos, pos);
            if (!cur.mentions.some(function (x) { return x.id === p.id; })) cur.mentions.push({ id: p.id, name: p.name });
            pickClose();
            ta.dispatchEvent(new Event('input'));   // utkast, räknare, höjd
            ta.focus();
        }
        // Servern ger högst åtta namn per fråga (aldrig hela klubben), så vi frågar med det som skrivits. Svaren minns vi per sökord i kanalen.
        cur.mentionCache = {};
        var pickTimer = null;
        function pickLoad(q) {
            if (cur.mentionCache[q]) return Promise.resolve(cur.mentionCache[q]);
            return get('Mentionables', { channelId: cur.id, q: q }).then(function (r) {
                if (r && r.success) { cur.mentionCache[q] = r.people || []; return cur.mentionCache[q]; }
                return null;   // fel: ingen hjälptext, bara vanlig text
            }, function () { return null; });
        }
        function pickUpdate() {
            var before = ta.value.slice(0, ta.selectionStart || 0);
            var mm = /(^|\s)@([^\s@]{0,30})$/u.exec(before);
            if (!mm) { pickClose(); return; }
            var q = mm[2].toLowerCase();
            clearTimeout(pickTimer);
            var run = function () {
                pickLoad(q).then(function (list) {
                    // Svaret kan komma efter att man skrivit vidare: gäller bara om texten fortfarande ger samma sökord.
                    var b2 = ta.value.slice(0, ta.selectionStart || 0), m2 = /(^|\s)@([^\s@]{0,30})$/u.exec(b2);
                    if (!m2) { pickClose(); return; }
                    if (m2[2].toLowerCase() !== q) return;   // en nyare fråga är på väg
                    if (list === null) { pickClose(); return; }
                    pickAt = b2.length - m2[2].length - 1;
                    pickItems = list.slice(0, 8);
                    pickHint = pickItems.length ? '' : (q ? 'Ingen träff' : 'Ingen annan i kanalen kan nämnas än');
                    pickIdx = 0; pickDraw();
                });
            };
            if (cur.mentionCache[q]) run(); else pickTimer = setTimeout(run, 120);
        }
        ta.addEventListener('input', pickUpdate);
        ta.addEventListener('click', pickUpdate);
        ta.addEventListener('blur', function () { setTimeout(pickClose, 150); });
        // Tangenter när listan är öppen. true = tangenten är förbrukad.
        function pickerKey(e) {
            if (pickBox.hidden || !pickItems.length) return false;
            if (e.key === 'ArrowDown') { pickIdx = (pickIdx + 1) % pickItems.length; pickDraw(); e.preventDefault(); return true; }
            if (e.key === 'ArrowUp') { pickIdx = (pickIdx - 1 + pickItems.length) % pickItems.length; pickDraw(); e.preventDefault(); return true; }
            if (e.key === 'Escape') { pickClose(); e.preventDefault(); return true; }
            if ((e.key === 'Enter' && !e.ctrlKey && !e.metaKey) || e.key === 'Tab') { pickChoose(pickIdx); e.preventDefault(); return true; }
            return false;
        }
        // Dator: Enter skickar och Skift+Enter ger en ny rad (som Signal och WhatsApp Web); Ctrl/Cmd+Enter skickar också. Telefon: Enter är alltid en ny rad (knappen skickar).
        // Aldrig under pågående IME-inmatning (e.isComposing), annars skickas ett halvskrivet tecken.
        ta.addEventListener('keydown', function (e) {
            if (!e.isComposing && e.keyCode !== 229 && pickerKey(e)) return;
            if (e.key !== 'Enter' || e.isComposing || e.keyCode === 229) return;
            if (e.ctrlKey || e.metaKey || (!isMobile() && !e.shiftKey && !e.altKey)) { e.preventDefault(); btn.click(); }
        });
        var pendingNonce = nonce();
        // Utkast: texten sparas i fliken (sessionStorage, per kanal; en delad dator behåller inget när fliken stängs) medan man skriver och läggs tillbaka när kanalen öppnas igen. Tas bort när meddelandet gått iväg. Bara text, aldrig bilden.
        var draftKey = 'kcDraft:' + S.st.clubId + ':' + cur.id;
        function readDraft() { try { return sessionStorage.getItem(draftKey) || ''; } catch (e) { return ''; } }
        function writeDraft(v) { try { if (v) sessionStorage.setItem(draftKey, v); else sessionStorage.removeItem(draftKey); } catch (e) { /* privat läge eller full lagring: utkastet är bara en bekvämlighet */ } }
        ta.value = readDraft();
        ta.addEventListener('input', function () { writeDraft(ta.value); });

        // Bild: en per meddelande, text valfri. Bifoga utan `capture` (kamera ELLER bibliotek väljs av telefonen), förhandsvisning med "Ta bort bilden",
        // förlopp och Avbryt medan den laddas upp. Klienten förminskar först; servern omkodar ändå och litar aldrig på det.
        var picked = null;   // { blob, name, url }
        var fileInput = h('input', { type: 'file', id: 'kcImageInput', accept: 'image/jpeg,image/png,image/webp', class: 'd-none', 'aria-label': 'Välj en bild' });
        var attach = h('button', { class: 'btn btn-outline-secondary', type: 'button', id: 'kcAttach', text: 'Lägg till bild' });
        // Emoji i texten (Stefan 2026-12-16): bara med mus och tangentbord. På en pekskärm har tangentbordet redan emoji, och en andra väljare bredvid vore dubbelt upp och tar plats.
        // Windows och Mac har en egen panel, men få känner till den, och den visar inte bara det enheten kan rita. Valet sätts in där markören står och fokus stannar i rutan.
        var coarse = !!(window.matchMedia && window.matchMedia('(pointer: coarse)').matches);
        var emojiBtn = coarse ? null : h('button', { class: 'btn btn-outline-secondary', type: 'button', id: 'kcEmojiBtn', title: 'Lägg in emoji', 'aria-label': 'Lägg in emoji', text: '😊' });
        if (emojiBtn) emojiBtn.addEventListener('click', function () {
            openEmojiPicker({ title: 'Välj emoji', selected: null, onPick: function (e) {
                if (ta.value.length + e.length > 2000) { showMsg('Meddelandet är för långt för att få plats med emojin.'); return; }
                var s = ta.selectionStart == null ? ta.value.length : ta.selectionStart, en = ta.selectionEnd == null ? s : ta.selectionEnd;
                ta.value = ta.value.slice(0, s) + e + ta.value.slice(en);
                var pos = s + e.length;
                // Dialogen stängs med en toning; fokus tillbaka först när den är borta, annars tar dialogen tillbaka det.
                setTimeout(function () { ta.focus(); ta.setSelectionRange(pos, pos); }, 350);
                ta.dispatchEvent(new Event('input', { bubbles: true }));   // utkast, räknare, höjd
            } });
        });
        var preview = h('div', { id: 'kcImagePreview' });
        // Svarsfältet ovanför skrivrutan: "Svarar Per Holm" + utdrag + Avbryt. Ett svar följer bara med en textmeddelande (en bild skickas utan svar).
        var replyBar = h('div', { id: 'kcReplyBar' });
        cur.reply = null;
        cur.drawReply = function () {
            clear(replyBar);
            if (!cur.reply) return;
            replyBar.appendChild(h('div', { class: 'kc-replybar d-flex gap-2 align-items-center mb-2' },
                h('div', { class: 'flex-grow-1', style: 'min-width:0' }, h('div', { class: 'small fw-semibold', text: 'Svarar ' + cur.reply.name }), h('div', { class: 'small text-truncate kc-help', text: cur.reply.snippet })),
                h('button', { class: 'btn btn-sm btn-outline-secondary', type: 'button', id: 'kcReplyCancel', 'aria-label': 'Avbryt svaret', text: 'Avbryt', onclick: function () { cur.reply = null; cur.drawReply(); } })));
        };
        function clearPicked() { if (picked) URL.revokeObjectURL(picked.url); picked = null; clear(preview); fileInput.value = ''; btn.disabled = false; }
        function drawPreview(progressBar) {
            clear(preview);
            if (!picked) return;
            var remove = h('button', { class: 'btn btn-sm btn-outline-secondary', type: 'button', id: 'kcImageRemove', text: 'Ta bort bilden', onclick: clearPicked });
            preview.appendChild(h('div', { class: 'kc-imgprev d-flex gap-2 align-items-center mb-2' },
                h('img', { src: picked.url, alt: 'Förhandsvisning av bilden du valt', class: 'kc-imgprev-thumb' }),
                h('div', { class: 'flex-grow-1', style: 'min-width:0' }, h('div', { class: 'small text-truncate', text: picked.name }), progressBar || remove)));
        }
        attach.addEventListener('click', function () { fileInput.click(); });
        fileInput.addEventListener('change', function () {
            var f = fileInput.files && fileInput.files[0];
            if (!f) return;
            if (['image/jpeg', 'image/png', 'image/webp'].indexOf(f.type) < 0) { showMsg('Bara JPEG, PNG och WebP går att skicka. GIF och andra format stöds inte.'); fileInput.value = ''; return; }
            showMsg('');
            btn.disabled = true;
            downscale(f).then(function (blob) {
                if (picked) URL.revokeObjectURL(picked.url);
                picked = { blob: blob, name: f.name, url: URL.createObjectURL(blob) };
                btn.disabled = false; drawPreview();
            }, function () { showMsg('Bilden gick inte att läsa. Välj en annan.'); fileInput.value = ''; btn.disabled = false; });
        });

        btn.addEventListener('click', function () {
            var shown = ta.value.trim();
            var text = encodeMentions(shown, cur.mentions);   // valda omnämnanden → @[m:id]; resten är vanlig text (servern saneras ändå)
            // Text utan bild går genom outboxen: bubblan syns direkt med "Skickas…", och misslyckas det står den kvar med Försök igen (samma nonce, servern tar aldrig emot den två gånger).
            if (text && !picked) {
                ta.value = ''; writeDraft(''); counter.textContent = ''; ta.style.height = ''; cur.mentions = []; pickClose();
                var entry = { nonce: pendingNonce, channelId: cur.id, body: text, shown: shown, replyTo: cur.reply ? cur.reply.id : 0, reply: cur.reply, state: 'sending', at: new Date() };
                pendingNonce = nonce();
                cur.reply = null; cur.drawReply();
                showMsg('');
                outboxFor(cur.id).push(entry);
                renderFeed(true);
                sendEntry(entry);
                ta.focus();
                return;
            }
            if ((!text && !picked) || S.sending) return;
            S.sending = true; btn.disabled = true;
            function done(r) {
                S.sending = false; btn.disabled = false;
                if (!r.success) { if (!r.aborted) showMsg(r.message || 'Meddelandet gick inte iväg.'); if (picked) drawPreview(); return; }
                showMsg('');
                ta.value = ''; writeDraft(''); counter.textContent = ''; pendingNonce = nonce(); cur.mentions = []; pickClose();
                cur.reply = null; cur.drawReply();
                clearPicked();
                cur.sig = '';           // tvinga omritning
                fetchLatest(false).then(function () { var s = scroller(); if (s) s.scrollTop = s.scrollHeight; });
            }
            if (picked) {
                var bar = h('div', { class: 'd-flex align-items-center gap-2' },
                    h('div', { class: 'progress flex-grow-1', role: 'progressbar', 'aria-label': 'Uppladdning', style: 'height:.6rem' }, h('div', { class: 'progress-bar', id: 'kcImageProgress', style: 'width:0%' })),
                    h('button', { class: 'btn btn-sm btn-outline-secondary', type: 'button', id: 'kcImageCancel', text: 'Avbryt', onclick: function () { if (S.xhr) S.xhr.abort(); } }));
                drawPreview(bar);
                uploadImage(cur.id, picked.blob, picked.name, text, pendingNonce, function (p) { var el = $('kcImageProgress'); if (el) el.style.width = Math.round(p * 100) + '%'; }).then(done);
            } else {
                post('Send', { channelId: cur.id, body: text, nonce: pendingNonce, replyTo: cur.reply ? cur.reply.id : 0 }).then(done);
            }
        });
        box.appendChild(h('label', { class: 'kc-help d-block mb-1', for: 'kcText', text: 'Skriv till ' + writeTo }));
        box.appendChild(replyBar);
        box.appendChild(pickBox);
        box.appendChild(ta);
        box.appendChild(preview);
        box.appendChild(fileInput);
        box.appendChild(h('div', { class: 'kc-sendrow d-flex justify-content-between align-items-center mt-2 gap-2 flex-wrap' }, h('span', { class: 'd-flex align-items-center gap-2' }, attach, emojiBtn, counter), btn));
    }

    // Förminskar en vald bild i webbläsaren innan den laddas upp (mobilbilder är ofta 8–12 MB): längsta sidan högst 1600 px, JPEG. Redan små bilder skickas orörda.
    // Orienteringen tas ur EXIF av webbläsaren (imageOrientation). Servern omkodar ändå och tar bort all metadata.
    function downscale(file) {
        var MAX = 1600;
        return new Promise(function (resolve, reject) {
            if (!window.createImageBitmap) { resolve(file); return; }
            createImageBitmap(file, { imageOrientation: 'from-image' }).then(function (bmp) {
                var big = Math.max(bmp.width, bmp.height) > MAX;
                if (!big && file.size <= 1500000) { if (bmp.close) bmp.close(); resolve(file); return; }
                var scale = big ? MAX / Math.max(bmp.width, bmp.height) : 1;
                var w = Math.max(1, Math.round(bmp.width * scale)), hgt = Math.max(1, Math.round(bmp.height * scale));
                var canvas = document.createElement('canvas'); canvas.width = w; canvas.height = hgt;
                var ctx = canvas.getContext('2d'); ctx.fillStyle = '#fff'; ctx.fillRect(0, 0, w, hgt); ctx.drawImage(bmp, 0, 0, w, hgt);
                if (bmp.close) bmp.close();
                canvas.toBlob(function (blob) { blob ? resolve(blob) : resolve(file); }, 'image/jpeg', 0.85);
            }, reject);
        });
    }

    function uploadImage(channelId, blob, name, text, nonceValue, onProgress) {
        return new Promise(function (resolve) {
            var xhr = new XMLHttpRequest(), fd = new FormData();
            fd.append('channelId', channelId); fd.append('body', text); fd.append('nonce', nonceValue);
            // Filnamnet bär bara en ändelse som servern prövar mot innehållet: typen avgör, aldrig namnet.
            fd.append('image', blob, blob.type === 'image/png' ? 'bild.png' : blob.type === 'image/webp' ? 'bild.webp' : 'bild.jpg');
            xhr.open('POST', BASE + 'SendImage'); xhr.withCredentials = true;
            xhr.setRequestHeader('RequestVerificationToken', token()); xhr.setRequestHeader('Accept', 'application/json');
            xhr.upload.onprogress = function (e) { if (e.lengthComputable) onProgress(e.loaded / e.total); };
            xhr.onload = function () {
                if (xhr.status === 401 || xhr.status === 403) { resolve({ success: false, message: 'Logga in igen.' }); return; }
                if (xhr.status === 413) { resolve({ success: false, message: 'Bilden är för stor (högst 10 MB). Förminska den och försök igen.' }); return; }
                try { resolve(JSON.parse(xhr.responseText)); } catch (e) { resolve({ success: false, message: 'Oväntat svar från servern.' }); }
            };
            xhr.onerror = function () { resolve({ success: false, message: 'Uppladdningen avbröts. Kontrollera uppkopplingen och försök igen.' }); };
            xhr.onabort = function () { resolve({ success: false, aborted: true }); };
            S.xhr = xhr; xhr.send(fd);
        });
    }

    // En bild i en bubbla: förhandsbilden hämtas genom Image (kanalens gate per anrop). Klick öppnar den stora. Saknas bilden (borttagen, gallrad) står en text, aldrig en trasig ikon.
    function imageEl(m) {
        var wrap = h('div', { class: 'kc-photo' });
        var ratio = m.image.w && m.image.h ? Math.min(m.image.w / m.image.h, 3) : 1.33;
        var img = h('img', { src: IMG + 'id=' + m.image.id + '&t=1', alt: 'Bild från ' + (m.isOwn ? 'dig' : m.authorName), loading: 'lazy', width: String(m.image.w || 320), height: String(m.image.h || 240),
            class: 'kc-photo-img', style: 'aspect-ratio:' + ratio });
        img.addEventListener('error', function () { clear(wrap); wrap.appendChild(h('div', { class: 'kc-photo-gone', text: 'Bilden är borttagen' })); });
        var open = h('button', { class: 'kc-photo-btn', type: 'button', 'aria-label': 'Visa bilden i full storlek', onclick: function () { showImage(IMG + 'id=' + m.image.id, img.alt); } }, img);
        wrap.appendChild(open);
        return wrap;
    }

    // Den anmälda bilden i rapportvyn (beviset). Hämtas genom ReportImage/AdminReportImage, aldrig ett filnamn. Sajtadmins bild visas först efter ett klick, och varje visning loggas.
    function reportImageEl(action, reportId, onClickOnly) {
        var box = h('div', { class: 'kc-photo my-2' });
        function show() {
            clear(box);
            var src = BASE + action + '?reportId=' + reportId;
            var img = h('img', { src: src + '&t=1', alt: 'Den rapporterade bilden', class: 'kc-photo-img', style: 'aspect-ratio:1.33', width: '320', height: '240' });
            img.addEventListener('error', function () { clear(box); box.appendChild(h('div', { class: 'kc-photo-gone', text: 'Bilden finns inte längre' })); });
            box.appendChild(h('button', { class: 'kc-photo-btn', type: 'button', 'aria-label': 'Visa bilden i full storlek', onclick: function () { showImage(src, 'Den rapporterade bilden'); } }, img));
        }
        if (onClickOnly) box.appendChild(h('button', { class: 'btn btn-sm btn-outline-secondary', type: 'button', id: 'kcShowReportImage', text: 'Visa bilden (loggas)', onclick: show }));
        else show();
        return box;
    }

    function showImage(src, alt) {
        var el = $('kcImageFull'); el.src = src; el.alt = alt || 'Bild';
        modal('kcImageModal').show();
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
                var ch = channelOf(cur.id); if (ch) { ch.unread = 0; ch.mentioned = false; ch.unreadLabel = ''; renderRail(); }
            }
        }, function () { /* inget nät just nu: lastReadSent är oförändrad, så nästa hämtning försöker igen */ });
    }

    // Redigera: en dialog med texten förifylld (inte i flödet, som ritas om av pollen). Bara texten ändras; en bild lämnas orörd.
    function editMessage(m) {
        var area = h('textarea', { class: 'form-control', id: 'kcEditBody', rows: '4', maxlength: '2000', 'aria-label': 'Meddelandets text' });
        area.value = m.body || '';
        var wrap = h('div', null, area,
            h('p', { class: 'kc-help mt-2 mb-0', text: 'Alla i kanalen ser att meddelandet är ändrat. Du kan ändra det i 24 timmar, och inte om det har rapporterats.' + (m.image ? ' Bilden ändras inte.' : '') }));
        form('Redigera meddelandet', wrap, 'Spara', function () {
            var text = area.value;
            if (!text.trim() && !m.image) return 'Skriv något först, eller ta bort meddelandet.';
            if (text === (m.body || '')) return null;   // ingen ändring: stäng bara
            // Texten visar "@Namn"; omnämnandena som redan fanns kodas tillbaka till token. (Nya omnämnanden görs i skrivrutan, inte här.)
            return post('EditMessage', { channelId: S.cur.id, messageId: m.id, body: encodeMentions(text, mentionsOf(m)) }).then(function (r) {
                if (!r.success) return r.message || 'Det gick inte att spara.';
                var cur = S.cur; if (!cur) return null;
                [cur.latest, cur.older].forEach(function (arr) { for (var i = 0; i < arr.length; i++) if (arr[i].id === r.message.id) arr[i] = r.message; });
                cur.sig = ''; renderFeed(false);
                return null;
            });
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
            h('p', { class: 'kc-help', text: 'Du ser meddelanden från den dag du gick med' + (S.cur && S.cur.historyFrom ? ', ' + dayLabel(S.cur.historyFrom).toLowerCase() : '') + '. Klubbens medlemmar ser vad du skriver. pistol.nu läser det bara om någon rapporterar det.' }));
        wrap.appendChild(muteRow(ch));
        // Klubbens inställningar (vem som får skriva, hur länge meddelanden sparas, egna kanaler …) hanteras på klubbens adminsida, inte här.
        if (ch.canModerate && st.clubAdminUrl) wrap.appendChild(h('p', { class: 'kc-help mt-3 mb-0' }, 'Vem som får skriva, hur länge meddelanden sparas och klubbens andra inställningar ändras i ',
            h('a', { href: st.clubAdminUrl.replace(/#.*$/, '') + '#clubAdmin/clubChat', text: 'klubbadminpanelen under Klubbchatt' }), '.'));
        form('Om kanalen', wrap, 'Stäng', function () { return null; });
    }

    // Tysta notiser från en kanal: en personlig inställning, så den bor i Om kanalen (som i Signal), inte som en egen knapp bredvid flödet.
    function muteRow(ch) {
        var status = h('small', { class: 'd-block kc-help', id: 'kcMuteStatus' });
        var sel = h('select', { class: 'form-select form-select-sm mt-1', id: 'kcMuteFor', 'aria-label': 'Tysta en tid' },
            h('option', { value: '', text: 'Tysta en tid…' }),
            h('option', { value: '1', text: 'I 1 timme' }), h('option', { value: '8', text: 'I 8 timmar' }),
            h('option', { value: 'morgon', text: 'Till i morgon bitti (07:00)' }), h('option', { value: '168', text: 'I en vecka' }),
            h('option', { value: '0', text: 'Ta bort tidstystning' }));
        function drawStatus() {
            var until = ch.mutedUntil ? new Date(ch.mutedUntil) : null;
            if (until && until.getTime() > Date.now()) {
                var sameDay = until.toDateString() === new Date().toDateString();
                var hh = ('0' + until.getHours()).slice(-2) + ':' + ('0' + until.getMinutes()).slice(-2);
                status.textContent = 'Tyst till ' + (sameDay ? 'kl. ' + hh : dayLabel(localIso(until)).toLowerCase() + ' kl. ' + hh) + '.';
            } else status.textContent = '';
        }
        drawStatus();
        var sw = h('input', { type: 'checkbox', class: 'form-check-input', id: 'kcMuteSw', checked: !!ch.muted });
        sw.addEventListener('change', function () {
            post('Mute', { channelId: ch.id, muted: String(sw.checked) }).then(function (r) { if (r.success) { ch.muted = sw.checked; ch.mutedUntil = null; drawStatus(); } else { showMsg(r.message); sw.checked = !sw.checked; } });
        });
        sel.addEventListener('change', function () {
            var v = sel.value; sel.value = '';
            if (v === '') return;
            var hours = 0;
            if (v === 'morgon') { var t = new Date(); t.setDate(t.getDate() + 1); t.setHours(7, 0, 0, 0); hours = Math.max(1, Math.ceil((t - new Date()) / 3600000)); }
            else hours = parseInt(v, 10) || 0;
            post('Mute', { channelId: ch.id, muted: 'false', hours: String(hours) }).then(function (r) {
                if (!r.success) { showMsg(r.message); return; }
                ch.muted = false; sw.checked = false; ch.mutedUntil = r.mutedUntil; drawStatus();
            });
        });
        return h('div', { class: 'mt-3' },
            h('div', { class: 'form-check form-switch' }, sw, h('label', { class: 'form-check-label', for: 'kcMuteSw', text: 'Tysta notiser från den här kanalen' }),
                h('small', { class: 'd-block kc-help', text: 'Du får ingen notis när något nytt skrivs, men kanalen finns kvar och du kan läsa den som vanligt. Gäller bara dig.' })),
            sel, status);
    }

    // ── Poll ───────────────────────────────────────────────────────────────────────────────
    function startPoll() {
        if (S.timer) { clearTimeout(S.timer); S.timer = null; }   // bara timern: stopPoll() nollar också S.cur
        // Puls: en billig fråga efter kanalens löpnummer var 5:e sekund (var 2:a i 30 s efter att jag själv skrivit), och flödet hämtas först när numret ändrats.
        // Dold flik: ingen puls, bara en helhämtning i minuten (flikrubrikens olästa räknas av kanallistan). Utan löpnummer på servern (-1) eller vid fel: hämta flödet som förut.
        // Helhämtning minst var minut även när inget ändrats, så att det som ingen trigger fångar (medlemskap, kanalens läge) ändå slår igenom.
        function tick() {
            var cur = S.cur; if (!cur) return;
            var talking = cur.talkUntil && Date.now() < cur.talkUntil;
            var delay = document.hidden ? POLL_HIDDEN_MS : (cur.pulseOk === false ? POLL_VISIBLE_MS : (talking ? PULSE_TALK_MS : PULSE_MS));
            S.timer = setTimeout(function () { if (S.cur === cur) pulseOnce(cur).then(tick, tick); }, delay);
        }
        tick();
    }
    function pulseOnce(cur) {
        var full = function () { cur.lastFull = Date.now(); return fetchLatest(false); };
        if (document.hidden || cur.pulseOk === false) return full();
        return get('Pulse', { channelId: cur.id, visible: 'true' }).then(function (r) {
            if (!S.cur || S.cur.id !== cur.id) return;
            if (!r || !r.success || typeof r.seq !== 'number' || r.seq < 0) { if (r && r.success) cur.pulseOk = false; return full(); }
            var changed = r.seq !== cur.seq, stale = !cur.lastFull || Date.now() - cur.lastFull > 60000;
            if (!changed && !stale) return;
            cur.seq = r.seq;   // löpnumret FÖRE hämtningen: en ändring under hämtningen ger en ny hämtning vid nästa puls
            return full();
        }, full);
    }
    // Fliken blir synlig igen: kolla direkt i stället för att vänta ut timern.
    document.addEventListener('visibilitychange', function () { if (!document.hidden && S.cur) { if (S.timer) clearTimeout(S.timer); pulseOnce(S.cur).then(startPoll, startPoll); } });
    function stopPoll() { if (S.timer) { clearTimeout(S.timer); S.timer = null; } S.cur = null; }

    // ── Egna kanaler (1b-1) ────────────────────────────────────────────────────────────────
    // Tavlorna 7–9. Servern prövar varje åtgärd per anrop; knapparna här följer bara de flaggor State/ChannelMembers lämnar.

    function kv(label, value) { return h('div', { class: 'kc-row' }, h('span', { class: 'kc-help', text: label }), h('span', null, value)); }
    function spinner() { return h('div', { class: 'text-center py-4' }, h('div', { class: 'spinner-border', role: 'status' })); }
    var MONTHS_SHORT = ['jan', 'feb', 'mar', 'apr', 'maj', 'jun', 'jul', 'aug', 'sep', 'okt', 'nov', 'dec'];
    function shortDate(iso) {
        if (!iso) return '';
        var p = iso.split('-'), s = parseInt(p[2], 10) + ' ' + MONTHS_SHORT[parseInt(p[1], 10) - 1];
        return p[0] === String(new Date().getFullYear()) ? s : s + ' ' + p[0];
    }
    function flash(text, kind) { S.flash = { text: text, kind: kind || 'success' }; }

    // Inbjudan är ett eget objekt, aldrig en kanal: den inbjudna ser det som avgör om hen vill vara med, men aldrig innehåll eller medlemslista (tavla 8).
    function viewInvite(id) {
        var body = $('kcBody'); clear(body);
        var inv = (S.st.invites || []).filter(function (i) { return i.id === id; })[0];
        $('kcSub').textContent = S.st.clubName || '';
        if (!inv) {
            $('kcTitle').textContent = 'Inbjudan';
            body.appendChild(card('Inbjudan finns inte längre', 'Den kan ha dragits tillbaka eller redan besvarats. Dina kanaler finns i listan.'));
            return;
        }
        $('kcTitle').textContent = 'Inbjudan till ' + inv.name;
        var join = h('button', { class: 'btn btn-primary', type: 'button', id: 'kcInvJoin', text: 'Gå med' });
        var decline = h('button', { class: 'btn btn-outline-secondary', type: 'button', id: 'kcInvDecline', text: 'Avböj' });
        function respond(accept) {
            join.disabled = true; decline.disabled = true;
            post('RespondInvite', { channelId: inv.id, accept: String(accept) }).then(function (r) {
                if (!r.success) { flash(r.message || 'Det gick inte.', 'danger'); history.replaceState(null, '', location.pathname + location.search); load(); return; }
                if (accept) { flash('Du är med i ' + inv.name + '. Du ser meddelanden från i dag.'); load(false).then(function () { go('kanal', inv.id); }); }
                else { history.replaceState(null, '', location.pathname + location.search); load(); }
            });
        }
        join.addEventListener('click', function () { respond(true); });
        decline.addEventListener('click', function () { respond(false); });
        var by = [inv.invitedByName];
        if (inv.responsibleName && inv.responsibleName === inv.invitedByName) by.push(' ', h('span', { class: 'kc-pill', text: 'Ansvarig' }));
        body.appendChild(h('div', { class: 'kc-card', id: 'kcInvite' },
            h('h2', { text: 'Inbjudan till ' + inv.name }),
            kv('Inbjuden av', by),
            kv('Medlemmar', plural(inv.memberCount, 'person', 'personer')),
            kv('Du ser', 'Meddelanden från den dag du går med'),
            kv('Gallring', 'Meddelanden äldre än ' + inv.retentionMonths + ' månader tas bort'),
            kv('Styrelsen', 'Kan inte läsa kanalen, kan ta över ansvaret'),
            kv('Lämna', 'När du vill'),
            h('p', { class: 'kc-help mt-2 mb-3', text: 'Vad som skrivs och vilka som är med ser du först när du gått med.' }),
            h('div', { class: 'd-flex gap-2 flex-wrap' }, join, decline)));
    }

    // Överlämning av ansvar: mottagaren godkänner själv med samma tre punkter som skaparen. Tills dess ligger ansvaret kvar hos den som lämnar över (tavla 8).
    function viewDelegation(id) {
        var body = $('kcBody'); clear(body);
        var d = (S.st.delegations || []).filter(function (x) { return x.id === id; })[0];
        $('kcSub').textContent = S.st.clubName || '';
        if (!d) {
            $('kcTitle').textContent = 'Överlämning';
            body.appendChild(card('Överlämningen finns inte längre', 'Den kan ha dragits tillbaka, redan besvarats eller förfallit. Dina kanaler finns i listan.'));
            return;
        }
        $('kcTitle').textContent = 'Överlämning av ansvaret för ' + d.channelName;
        var chk = h('input', { type: 'checkbox', id: 'kcDelegOk', class: 'form-check-input mt-1' });
        var take = h('button', { class: 'btn btn-primary', type: 'button', id: 'kcDelegAccept', disabled: true, text: 'Ta över ansvaret' });
        var decline = h('button', { class: 'btn btn-outline-secondary', type: 'button', id: 'kcDelegDecline', text: 'Avböj' });
        chk.addEventListener('change', function () { take.disabled = !chk.checked; });
        function respond(accept) {
            take.disabled = true; decline.disabled = true;
            post('RespondDelegation', { delegationId: d.id, accept: String(accept), accepted: String(chk.checked) }).then(function (r) {
                if (!r.success) { flash(r.message || 'Det gick inte.', 'danger'); history.replaceState(null, '', location.pathname + location.search); load(); return; }
                if (accept) { flash('Du är nu ansvarig för ' + d.channelName + '.'); load(false).then(function () { go('kanal', d.channelId); }); }
                else { history.replaceState(null, '', location.pathname + location.search); load(); }
            });
        }
        take.addEventListener('click', function () { respond(true); });
        decline.addEventListener('click', function () { respond(false); });
        body.appendChild(h('div', { class: 'kc-card', id: 'kcDeleg', style: 'border-color:var(--bs-primary)' },
            h('h2', { text: d.fromName + ' vill lämna över ansvaret för ' + d.channelName + ' till dig' }),
            responsibilityList(),
            h('label', { class: 'd-flex gap-2 align-items-start mb-3', for: 'kcDelegOk' }, chk, h('span', { text: 'Jag har läst och tar över ansvaret för kanalen.' })),
            h('div', { class: 'd-flex gap-2 flex-wrap' }, take, decline),
            h('p', { class: 'kc-help mt-3 mb-0', text: 'Tills du godkänt är ' + d.fromName + ' ansvarig och kanalen fungerar som vanligt. Förslaget förfaller ' + shortDate(d.expires) + ' om du inte svarar.' })));
    }

    // Dialogen "Lämna över ansvaret": välj en annan aktiv medlem i kanalen. Ansvaret byter inte hand förrän hen själv godkänt.
    function delegateDialog(ch, members) {
        var candidates = members.filter(function (m) { return m.state === 'Active' && !m.isMe && !m.isResponsible; });
        if (!candidates.length) { showMsg('Det finns ingen annan medlem i kanalen att lämna över till än. Bjud in någon först, så kan hen ta över när hen gått med.', 'warning'); return; }
        var sel = h('select', { class: 'form-select', id: 'kcDelegTo' }, candidates.map(function (m) { return h('option', { value: String(m.id), text: m.name }); }));
        var wrap = h('div', null,
            h('label', { class: 'form-label', for: 'kcDelegTo', text: 'Vem ska ta över?' }), sel,
            h('p', { class: 'kc-help mt-3 mb-0', text: 'Hen får en fråga och måste själv godkänna. Tills dess är du ansvarig och kanalen fungerar som vanligt. Svarar hen inte inom 14 dagar förfaller förslaget och du får veta det.' }));
        form('Lämna över ansvaret för ' + ch.name, wrap, 'Skicka förslaget', function () {
            return post('ProposeDelegation', { channelId: ch.id, toMemberId: sel.value }).then(function (r) {
                if (!r.success) return r.message || 'Det gick inte att skicka förslaget.';
                flash('Förslaget är skickat. Du är ansvarig tills hen godkänt.', 'success');
                load(false).then(function () { route(); });
                return null;
            });
        });
    }

    // Sökning bland dem som går att bjuda in, med valda som "chips". Servern lämnar bara namn på dem som går att bjuda in; de som inte går räknas utan namn.
    // inRegion: kandidaterna är kretsens aktiva medlemmar (en ny kretskanal, eller en befintlig; servern avgör själv om en befintlig är kretsens).
    function inviteChooser(channelId, inRegion) {
        var picked = {}, seq = 0, timer = null;
        var chips = h('div', { class: 'd-flex flex-wrap gap-2 mt-2', id: 'kcChips' });
        var results = h('div', { class: 'kc-results', id: 'kcResults' });
        var info = h('div', { id: 'kcCannot' });
        var input = h('input', { type: 'search', class: 'form-control', id: 'kcInvSearch', placeholder: 'Sök på namn', autocomplete: 'off' });
        function drawChips() {
            clear(chips);
            Object.keys(picked).forEach(function (id) {
                chips.appendChild(h('span', { class: 'kc-chip' }, picked[id],
                    h('button', { class: 'kc-chip-x', type: 'button', 'aria-label': 'Ta bort ' + picked[id], text: '✕', onclick: function () { delete picked[id]; drawChips(); } })));
            });
        }
        function search(q) {
            var mine = ++seq;
            get('Invitable', { clubId: inRegion && S.st ? S.st.clubId : CFG.clubId, channelId: channelId, q: q, region: inRegion ? 'true' : 'false' }).then(function (r) {
                if (mine !== seq) return;
                clear(results); clear(info);
                if (!r.success) { results.appendChild(h('div', { class: 'kc-help', text: r.message || 'Sökningen gick inte.' })); return; }
                var shown = r.matches.filter(function (m) { return !picked[m.id]; });
                shown.forEach(function (m) {
                    results.appendChild(h('button', { class: 'kc-result', type: 'button', 'data-member': m.id, text: m.name,
                        onclick: function () { picked[m.id] = m.name; drawChips(); input.value = ''; clear(results); input.focus(); } }));
                });
                if (q.length >= 2 && !shown.length) results.appendChild(h('div', { class: 'kc-help', text: 'Ingen träff bland dem som går att bjuda in.' }));
                if (r.cannotInvite > 0) {
                    var band = h('div', { class: 'kc-band mt-3 mb-0' }, h('span', { id: 'kcCannotText',
                        text: plural(r.cannotInvite, 'medlem kan', 'medlemmar kan') + ' inte bjudas in än (saknar personnummer, är under 18 eller har inget godkänt konto).' }));
                    if (r.missingPersonNumber > 0) {
                        var remind = h('button', { class: 'btn btn-sm btn-outline-secondary', type: 'button', id: 'kcRemindPn', text: 'Påminn dem som saknar personnummer' });
                        remind.addEventListener('click', function () {
                            remind.disabled = true;
                            post('RemindMissingPersonNumbers', { clubId: CFG.clubId }).then(function (x) {
                                if (x.success) { remind.textContent = 'Påminnelse skickad'; showMsg('Påminnelsen är skickad till ' + plural(x.sent, 'medlem', 'medlemmar') + '.', 'success'); }
                                else { remind.disabled = x.code === 'already'; showMsg(x.message, x.code === 'already' ? 'info' : 'danger'); }
                            });
                        });
                        band.appendChild(remind);
                    }
                    info.appendChild(band);
                }
            });
        }
        input.addEventListener('input', function () { clearTimeout(timer); timer = setTimeout(function () { search(input.value.trim()); }, 250); });
        search('');
        return {
            el: h('div', null, h('label', { class: 'form-label', for: 'kcInvSearch', text: 'Bjud in medlemmar' }), input, results, chips, info),
            ids: function () { return Object.keys(picked); },
        };
    }

    function inviteSummary(x) {
        if (!x.success) return { text: x.message || 'Inbjudningarna gick inte iväg.', kind: 'danger' };
        var parts = [x.invited === 1 ? '1 inbjudan skickad' : x.invited + ' inbjudningar skickade'];
        if (x.notEligible) parts.push(plural(x.notEligible, 'kunde', 'kunde') + ' inte bjudas in');
        if (x.already) parts.push(plural(x.already, 'är', 'är') + ' redan med eller inbjuden');
        if (x.tooSoon) parts.push(plural(x.tooSoon, 'tackade', 'tackade') + ' nej för mindre än 30 dagar sedan och kan inte bjudas in än');
        if (x.full) parts.push('kanalen är full');
        if (x.dayCap) parts.push('högsta antalet inbjudningar per dygn är nått');
        return { text: parts.join('. ') + '.', kind: x.invited ? 'success' : 'warning' };
    }

    function responsibilityList() {
        return h('ol', { class: 'ps-3' },
            h('li', { text: 'Du tar bort inlägg som bryter mot reglerna.' }),
            h('li', { text: 'Rapporter om inlägg i kanalen går till klubbens styrelse. Styrelsen kan ta bort ett rapporterat inlägg men ser inte övriga meddelanden.' }),
            h('li', { text: 'Du kan lämna över ansvaret till en annan medlem som själv godkänner. Lämnar du klubben blir kanalen skrivskyddad tills styrelsen tagit över.' }));
    }

    function viewNewChannel() {
        var st = S.st, body = $('kcBody'); clear(body);
        $('kcTitle').textContent = 'Ny kanal'; $('kcSub').textContent = st.clubName;
        // Är du med i flera klubbar där du får skapa kanaler väljer du här vilken klubb kanalen ska tillhöra.
        var makers = allStates().filter(function (s) { return usable(s) && s.createRefusal !== 'NotAllowed'; });
        if (makers.length > 1) {
            var pick = h('select', { class: 'form-select', id: 'kcNewClub' }, makers.map(function (s) { return h('option', { value: s.clubId, text: s.clubName, selected: s.clubId === st.clubId }); }));
            pick.addEventListener('change', function () { location.hash = '#vy=ny&club=' + pick.value; });
            body.appendChild(h('div', { class: 'kc-card' }, h('label', { class: 'form-label', for: 'kcNewClub', text: 'Vilken klubb ska kanalen tillhöra?' }), pick));
        }
        if (st.createRefusal && st.createRefusal !== 'None') {
            var why = {
                NotAllowed: 'Klubben har valt att bara styrelsen och klubbadmin skapar egna kanaler.',
                ClubFull: 'Klubben har redan ' + st.limits.maxChannels + ' öppna egna kanaler. Stäng en som inte används, så går det att skapa en ny.',
                TooManyToday: 'Du har redan skapat ' + st.limits.maxPerDay + ' kanaler det senaste dygnet. Försök igen i morgon.',
            }[st.createRefusal] || 'Du kan inte skapa en kanal just nu.';
            body.appendChild(card('Du kan inte skapa en kanal just nu', why));
            return;
        }
        var name = h('input', { class: 'form-control', id: 'kcNewName', type: 'text', maxlength: '60', placeholder: 'Till exempel Nybörjargrupp 2027' });
        var desc = h('textarea', { class: 'form-control', id: 'kcNewDesc', rows: '2', maxlength: '300', placeholder: 'Vad är kanalen till för? (frivilligt)' });
        var chooser = inviteChooser(0);
        // Urval (styrelse och klubbadmin): grupper som läggs till direkt när kanalen skapas. Hela klubben och träningsgrupper följer med över tid.
        var pickedAud = {};
        var audBox = h('div', { id: 'kcAudiences' });
        if (st.canAddGroups) {
            audBox.appendChild(spinner());
            get('AudienceOptions', { clubId: st.clubId }).then(function (r) {
                clear(audBox);
                if (!r.success || !r.options.length) return;
                audBox.appendChild(h('div', { class: 'fw-semibold mb-1', text: 'Vilka ska vara med från start?' }));
                var groups = {};
                r.options.forEach(function (o) { (groups[o.group] = groups[o.group] || []).push(o); });
                Object.keys(groups).forEach(function (g) {
                    audBox.appendChild(h('div', { class: 'kc-help mt-2', text: g }));
                    groups[g].forEach(function (o) {
                        var cb = h('input', { type: 'checkbox', class: 'form-check-input mt-1', id: 'kcAud_' + o.key.replace(/[^a-z0-9]/gi, '_'), 'data-aud': o.key });
                        cb.addEventListener('change', function () { if (cb.checked) pickedAud[o.key] = true; else delete pickedAud[o.key]; });
                        audBox.appendChild(h('label', { class: 'd-flex gap-2 align-items-start', for: cb.id }, cb,
                            h('span', null, o.label + ' ', h('span', { class: 'kc-help', text: '(' + plural(o.count, 'medlem', 'medlemmar') + (o.follows ? ', nya i urvalet följer med' : '') + ')' }))));
                    });
                });
                if (r.cannotAdd > 0) audBox.appendChild(h('p', { class: 'kc-help mt-2 mb-0', text: plural(r.cannotAdd, 'medlem', 'medlemmar') + ' kan inte läggas till än (saknar personnummer, är under 18 eller har inget godkänt konto).' }));
                audBox.appendChild(h('p', { class: 'kc-help mt-2', text: 'De som läggs till får kanalen i sin lista och kan lämna den när de vill. De ser meddelanden från den dag de läggs till.' }));
            });
        }
        var chk = h('input', { type: 'checkbox', id: 'kcNewOk', class: 'form-check-input mt-1' });
        var btn = h('button', { class: 'btn btn-primary', type: 'button', id: 'kcNewCreate', disabled: true, text: 'Skapa kanalen' });
        chk.addEventListener('change', function () { btn.disabled = !chk.checked; });
        btn.addEventListener('click', function () {
            var ids = chooser.ids(); btn.disabled = true;
            post('CreateChannel', { clubId: st.clubId, name: name.value, description: desc.value, accepted: 'true', audiences: Object.keys(pickedAud).join(';') }).then(function (r) {
                if (!r.success) { showMsg(r.message || 'Kanalen gick inte att skapa.'); btn.disabled = !chk.checked; return; }
                function done(f) { if (f) flash(f.text, f.kind); load(false).then(function () { go('kanal', r.channelId); }); }
                var lead = 'Kanalen är skapad.';
                if (r.added > 0) lead += ' ' + plural(r.added, 'medlem', 'medlemmar') + ' lades till.';
                if (r.notAdded > 0) lead += ' ' + plural(r.notAdded, 'fick', 'fick') + ' inte plats (högst ' + st.limits.maxMembers + ' per kanal).';
                if (r.notAdded < 0) lead += ' Urvalet kunde inte läggas till. Försök igen under Om kanalen.';
                if (!ids.length) { done({ text: lead + (r.added > 0 ? '' : ' Bjud in medlemmar under Om kanalen.') }); return; }
                post('Invite', { channelId: r.channelId, memberIds: ids.join(',') }).then(function (x) { var s = inviteSummary(x); done({ text: lead + ' ' + s.text, kind: s.kind }); });
            });
        });
        body.appendChild(h('div', { class: 'kc-card', id: 'kcNew' },
            h('h2', { text: 'Ny kanal' }),
            h('label', { class: 'form-label', for: 'kcNewName', text: 'Namn' }), name,
            h('label', { class: 'form-label mt-3', for: 'kcNewDesc', text: 'Syfte' }), desc,
            st.canAddGroups ? h('div', { class: 'mt-3' }, audBox) : null,
            h('div', { class: 'mt-3' }, chooser.el),
            h('p', { class: 'kc-help mt-3', text: 'De du bjuder in får ett mejl och en rad i chatten. De ser meddelanden från den dag de går med. Den som lämnar klubben lämnar också kanalen.' }),
            h('div', { class: 'fw-semibold mb-1', text: 'Innan kanalen öppnas' }),
            responsibilityList(),
            h('label', { class: 'd-flex gap-2 align-items-start mb-3', for: 'kcNewOk' }, chk, h('span', { text: 'Jag har läst och tar ansvaret för kanalen.' })),
            btn,
            h('p', { class: 'kc-help mt-3 mb-0', text: 'Högst ' + st.limits.maxChannels + ' öppna egna kanaler per klubb och ' + st.limits.maxMembers + ' medlemmar per kanal. Kanalen är till för klubbens medlemmar från 18 år.' })));
    }

    // Om kanalen: medlemmarna, vem som ansvarar, vad som händer med meddelandena, och åtgärderna (tavla 9).
    function viewAbout(id) {
        var ch = channelOf(id), body = $('kcBody'); clear(body);
        clear($('kcActions'));
        if (!ch || !isCustom(ch)) { $('kcTitle').textContent = 'Klubbchatt'; body.appendChild(card('Kanalen finns inte', 'Välj en kanal i listan.')); return; }
        $('kcTitle').textContent = ch.name; $('kcSub').textContent = 'Om kanalen';
        $('kcActions').appendChild(h('button', { class: 'btn btn-sm btn-outline-secondary', type: 'button', text: '← Till kanalen', onclick: function () { go('kanal', ch.id); } }));
        body.appendChild(spinner());
        get('ChannelMembers', { channelId: ch.id }).then(function (r) {
            clear(body);
            if (!r.success) { body.appendChild(card('Medlemmarna kunde inte läsas', r.message)); return; }
            var c = h('div', { class: 'kc-card', id: 'kcAbout' }, h('h2', { text: ch.name + ' · ' + plural(ch.memberCount, 'medlem', 'medlemmar') }));
            if (ch.description) c.appendChild(h('p', { class: 'kc-help', text: ch.description }));
            r.members.forEach(function (m) {
                var right = h('span', { class: 'd-flex align-items-center gap-2 flex-wrap justify-content-end' });
                if (m.state === 'Invited') right.appendChild(h('span', { class: 'kc-help', text: 'Har inte svarat' }));
                else if (m.since) right.appendChild(h('span', { class: 'kc-help', text: 'sedan ' + shortDate(m.since) }));
                if (m.canRemove) right.appendChild(h('button', { class: 'btn btn-sm btn-outline-danger', type: 'button', 'data-remove': m.id, text: m.state === 'Invited' ? 'Dra tillbaka' : 'Ta bort ur kanalen',
                    onclick: function () { removeMember(ch, m); } }));
                c.appendChild(h('div', { class: 'kc-row', 'data-member-row': m.id },
                    h('span', null, h('b', { text: m.isMe ? m.name + ' (du)' : m.name }), m.isResponsible ? ' ' : null, m.isResponsible ? h('span', { class: 'kc-pill', text: 'Ansvarig' }) : null,
                        m.state === 'Invited' ? h('span', { class: 'kc-help', text: ' · inbjuden' }) : null), right));
            });
            c.appendChild(h('p', { class: 'kc-help mt-2 mb-0', text: 'Medlemslistan syns bara för dem som är med.' }));
            body.appendChild(c);

            if (r.declined && r.declined.length) {
                var d = h('div', { class: 'kc-card', id: 'kcDeclined' }, h('h2', { text: 'Tackat nej' }));
                r.declined.forEach(function (x) {
                    d.appendChild(h('div', { class: 'kc-row' }, h('span', { text: x.name }),
                        h('span', { class: 'kc-help', text: 'Avböjde ' + shortDate(x.date) + (x.canInviteAgain ? '' : ' · kan bjudas in igen efter ' + shortDate(x.canInviteAgainFrom)) })));
                });
                body.appendChild(d);
            }

            var rules = h('div', { class: 'kc-card' }, h('h2', { text: 'Regler för kanalen' }),
                kv('Gallring', 'Meddelanden äldre än ' + (ch.retentionMonths || 12) + ' månader tas bort automatiskt. ' + (ch.isRegion ? 'Kretsen' : 'Klubben') + ' bestämmer tiden.'),
                kv(ch.isRegion ? 'Kretsstyrelsen' : 'Styrelsen', 'Kan inte läsa kanalen. Den kan ta över ansvaret om ansvarig saknas, eller stänga kanalen.'),
                kv('Du ser', 'Meddelanden från den dag du gick med' + (S.cur && S.cur.historyFrom ? ', ' + dayLabel(S.cur.historyFrom).toLowerCase() : '')));
            rules.appendChild(muteRow(ch));
            if (ch.canModerate) {
                var sel = h('select', { class: 'form-select form-select-sm w-auto', id: 'kcMode' },
                    h('option', { value: 'All', text: 'Alla skriver', selected: ch.writeMode === 'All' }),
                    h('option', { value: 'AdminOnly', text: 'Bara ansvarig skriver', selected: ch.writeMode === 'AdminOnly' }));
                sel.addEventListener('change', function () {
                    post('SetWriteMode', { channelId: ch.id, mode: sel.value }).then(function (x) { if (x.success) { ch.writeMode = sel.value; showMsg('Sparat.', 'success'); } else showMsg(x.message); });
                });
                rules.appendChild(h('div', { class: 'kc-row' }, h('label', { for: 'kcMode', class: 'kc-help', text: 'Vem får skriva?' }), sel));
            }
            body.appendChild(rules);

            var acts = h('div', { class: 'kc-card', id: 'kcAboutActs' }, h('h2', { text: 'Åtgärder' }));
            var row = h('div', { class: 'd-flex gap-2 flex-wrap' });
            if (ch.canInvite) {
                var slot = h('div', { class: 'mt-3 d-none', id: 'kcMoreInvite' });
                var more = h('button', { class: 'btn btn-outline-primary', type: 'button', id: 'kcInviteMore', text: 'Bjud in fler' });
                more.addEventListener('click', function () {
                    if (!slot.firstChild) {
                        var chooser = inviteChooser(ch.id, !!ch.isRegion);
                        var send = h('button', { class: 'btn btn-primary mt-3', type: 'button', id: 'kcInviteSend', text: 'Skicka inbjudan' });
                        send.addEventListener('click', function () {
                            var ids = chooser.ids(); if (!ids.length) { showMsg('Välj vilka som ska bjudas in.', 'warning'); return; }
                            send.disabled = true;
                            post('Invite', { channelId: ch.id, memberIds: ids.join(',') }).then(function (x) { var s = inviteSummary(x); flash(s.text, s.kind); load(false).then(function () { route(); }); });
                        });
                        slot.appendChild(chooser.el); slot.appendChild(send);
                    }
                    slot.classList.toggle('d-none');
                });
                row.appendChild(more);
                acts.appendChild(slot);
            }
            // Överlämning av ansvar: ett väntande förslag visas med datum och Dra tillbaka, annars kan den ansvariga föreslå en annan aktiv medlem.
            if (ch.delegation) {
                var undo = h('button', { class: 'btn btn-sm btn-outline-secondary', type: 'button', id: 'kcDelegCancel', text: 'Dra tillbaka' });
                undo.addEventListener('click', function () {
                    undo.disabled = true;
                    post('CancelDelegation', { channelId: ch.id }).then(function (x) {
                        if (!x.success) { showMsg(x.message); undo.disabled = false; return; }
                        flash('Överlämningen är tillbakadragen.'); load(false).then(function () { route(); });
                    });
                });
                acts.insertBefore(h('div', { class: 'kc-band mb-3', id: 'kcDelegPending' },
                    h('span', null, h('b', { text: 'Överlämning till ' + ch.delegation.toName + ' väntar på svar. ' }),
                        'Du är ansvarig tills hen godkänt. Förslaget förfaller ' + shortDate(ch.delegation.expires) + '.'), undo), acts.firstChild.nextSibling);
            } else if (ch.canDelegate) {
                row.appendChild(h('button', { class: 'btn btn-outline-primary', type: 'button', id: 'kcDelegate', text: 'Lämna över ansvaret', onclick: function () { delegateDialog(ch, r.members); } }));
            }
            if (ch.canLeave) row.appendChild(h('button', { class: 'btn btn-outline-secondary', type: 'button', id: 'kcLeave', text: 'Lämna kanalen', onclick: function () { leaveDialog(ch); } }));
            if (ch.canClose) row.appendChild(h('button', { class: 'btn btn-outline-danger', type: 'button', id: 'kcClose', text: 'Stäng kanalen', onclick: function () { closeDialog(ch.id, ch.name, false, ch.isRegion); } }));
            if (row.firstChild) acts.insertBefore(row, acts.firstChild.nextSibling);
            if (ch.isResponsible) acts.appendChild(h('p', { class: 'kc-help mt-3 mb-0', text: ch.canDelegate ? 'Du är ansvarig för kanalen. Lämna över ansvaret eller stäng kanalen innan du lämnar.' : 'Du är ansvarig för kanalen. Stäng kanalen när den inte behövs längre.' }));
            if (!row.firstChild && !ch.isResponsible) acts.appendChild(h('p', { class: 'kc-help mb-0', text: 'Du kan bara läsa och skriva här.' }));
            body.appendChild(acts);
        });
    }

    function removeMember(ch, m) {
        var invited = m.state === 'Invited';
        ask(invited ? 'Dra tillbaka inbjudan?' : 'Ta bort ' + m.name + ' ur kanalen?',
            invited ? m.name + ' kan inte längre gå med. Du kan bjuda in hen igen.' : m.name + ' ser inga fler meddelanden i kanalen. Det hen skrivit ligger kvar. Du kan bjuda in hen igen, och då ser hen bara det som skrivs från den dagen.',
            invited ? 'Dra tillbaka' : 'Ta bort', function () {
                post('RemoveMember', { channelId: ch.id, targetMemberId: m.id }).then(function (r) {
                    if (!r.success) { showMsg(r.message); return; }
                    flash(invited ? 'Inbjudan är tillbakadragen.' : m.name + ' är borttagen ur kanalen.');
                    load(false).then(function () { route(); });
                });
            }, true);
    }

    function leaveDialog(ch) {
        ask('Lämna ' + ch.name + '?',
            'Du ser inga fler meddelanden i kanalen.\nDet du skrivit ligger kvar.\nAnsvarig kan bjuda in dig igen. Då ser du bara det som skrivs från den dagen.',
            'Lämna kanalen', function () {
                post('LeaveChannel', { channelId: ch.id }).then(function (r) {
                    if (!r.success) { showMsg(r.message); return; }
                    flash('Du har lämnat ' + ch.name + '.');
                    history.replaceState(null, '', location.pathname + location.search);
                    load();
                });
            });
    }

    function closeDialog(id, name, backToList, isRegion) {
        ask('Stäng kanalen ' + name + '?',
            'Kanalen blir skrivskyddad och försvinner ur listan för medlemmarna. Innehållet tas bort enligt ' + (isRegion ? 'kretsens' : 'klubbens') + ' gallringstid. Den kan inte öppnas igen.',
            'Stäng kanalen', function () {
                post('CloseChannel', { channelId: id }).then(function (r) {
                    if (!r.success) { showMsg(r.message); return; }
                    flash('Kanalen ' + name + ' är stängd.');
                    if (backToList) load(false).then(function () { go('egna'); });
                    else { history.replaceState(null, '', location.pathname + location.search); load(); }
                });
            }, true);
    }

    // Klubbens inställningar för chatten (hur länge meddelanden sparas, vem som får skapa egna kanaler, egna kanaler att ta över eller stänga) hanteras på klubbens
    // adminsida under Klubbchatt, inte här i chatten (Stefan 2026-12-03). Den gamla adressen visar bara en hänvisning dit.
    function viewClubChannels() {
        var st = S.st, body = $('kcBody'); clear(body);
        $('kcTitle').textContent = 'Inställningar för klubbens chatt'; $('kcSub').textContent = st.clubName;
        var go2 = st.clubAdminUrl ? h('a', { class: 'btn btn-primary mt-3', href: st.clubAdminUrl.replace(/#.*$/, '') + '#clubAdmin/clubChat' }, 'Öppna klubbadmin → Klubbchatt') : null;
        body.appendChild(card('Inställningarna finns på klubbens adminsida',
            'Hur länge meddelanden sparas, vem som får skapa egna kanaler och klubbens egna kanaler hanteras under Klubbchatt i klubbadminpanelen, inte här i chatten.', go2));
    }

    // Inbjudningar, nya meddelanden och nystartade klubbar som kommer medan sidan är öppen syns annars aldrig: listan läses om var minut (inte flödet).
    setInterval(function () {
        if (!S.order || !S.order.length) return;   // också i bakgrunden: det är då flikens olästa-räknare behövs
        function sig(x) {
            if (!x) return '';
            return JSON.stringify([x.available, x.access, x.clubChannelOpened, x.reportsOpen,
                (x.invites || []).map(function (i) { return i.id; }), (x.delegations || []).map(function (d) { return d.id; }),
                (x.channels || []).filter(function (c) { return !c.isRegion; }).map(function (c) { return [c.id, c.unread, c.mentioned, c.lastMessageId, c.memberCount, c.hasResponsible]; }),
                x.region ? [x.region.canOpenRegion, x.region.canOpenBoard, x.region.canCreate, x.region.reportsOpen, (x.region.invites || []).map(function (i) { return i.id; }), (x.region.channels || []).map(function (c) { return [c.id, c.unread, c.lastMessageId]; })] : null,
                (x.existence || []).map(function (e) { return [e.id, e.hasResponsible, e.memberCount]; })]);
        }
        S.order.forEach(function (id) {
            get('State', { clubId: id }).then(function (st) {
                if (!st || !st.success || !S.all) return;
                if (sig(st) === sig(S.all[id])) return;
                S.all[id] = st; mergeRegions(); if (S.st && S.st.clubId === id) S.st = st;
                renderRail();
            }, function () { /* inget nät just nu (t.ex. telefonen väcks): försök igen om en minut, utan felruta */ });
        });
    }, 60000);

    // ── Notiser och tysta kanaler ──────────────────────────────────────────────────────────
    function viewNotifications() {
        var st = S.st, body = $('kcBody'); clear(body);
        $('kcTitle').textContent = 'Mina inställningar'; $('kcSub').textContent = 'Notiser och tysta kanaler';
        var chk = h('input', { type: 'checkbox', class: 'form-check-input', id: 'kcPush', checked: !!st.pushOn });
        chk.addEventListener('change', function () {
            post('SetPush', { enabled: String(chk.checked) }).then(function (r) { if (r.success) st.pushOn = chk.checked; else { showMsg(r.message); chk.checked = !chk.checked; } });
        });
        var senderChk = h('input', { type: 'checkbox', class: 'form-check-input', id: 'kcPushSender', checked: st.pushSender !== false });
        senderChk.addEventListener('change', function () {
            post('SetPushSender', { enabled: String(senderChk.checked) }).then(function (r) { if (r.success) st.pushSender = senderChk.checked; else { showMsg(r.message); senderChk.checked = !senderChk.checked; } });
        });
        var permission = (typeof Notification === 'undefined') ? 'saknas' : Notification.permission;
        body.appendChild(h('div', { class: 'kc-card' }, h('h2', { text: 'Notiser från klubbchatten' }),
            h('div', { class: 'form-check form-switch mb-2' }, chk, h('label', { class: 'form-check-label', for: 'kcPush', text: 'Skicka mig notis när det finns nytt' })),
            h('p', { class: 'kc-help', text: 'Notisen säger bara att det finns nytt och från vem, till exempel "Per Holm skrev i Hela klubben", aldrig vad som står i meddelandet.' }),
            h('div', { class: 'form-check form-switch mb-2' }, senderChk, h('label', { class: 'form-check-label', for: 'kcPushSender', text: 'Visa vem som skrivit i notisen' })),
            h('p', { class: 'kc-help', text: 'Slår du av det står bara hur många nya det är, till exempel "3 nya i Hela klubben". Namnet syns annars på telefonens låsskärm.' }),
            h('p', { class: 'kc-help', text: 'Det här är dina egna inställningar. Alla som använder klubbchatten har dem, och ingen annan ser vad du valt.' }),
            permission !== 'granted'
                ? h('div', { class: 'kc-band' }, h('span', { text: 'Den här webbläsaren får inte skicka notiser än. På iPhone måste du först lägga till pistol.nu på hemskärmen.' }),
                    h('a', { class: 'btn btn-sm btn-outline-secondary', href: '/user-profile-page#notiser', text: 'Slå på notiser' }))
                : h('div', { class: 'mt-2' }, testPushButton())));
        var list = h('div', { class: 'kc-card' }, h('h2', { text: 'Tysta kanaler' }));
        var muteList = [], multiClubs = allStates().length > 1;
        allStates().forEach(function (s) { if (usable(s)) (s.channels || []).forEach(function (c) { muteList.push({ c: c, club: s.clubName }); }); });
        muteList.forEach(function (x) {
            var c = x.c;
            var sw = h('input', { type: 'checkbox', class: 'form-check-input', id: 'kcMute' + c.id, checked: !!c.muted });
            sw.addEventListener('change', function () {
                post('Mute', { channelId: c.id, muted: String(sw.checked) }).then(function (r) { if (r.success) c.muted = sw.checked; else { showMsg(r.message); sw.checked = !sw.checked; } });
            });
            list.appendChild(h('div', { class: 'kc-row' }, h('span', { text: c.name + (multiClubs ? ' · ' + x.club : '') }),
                h('div', { class: 'form-check form-switch m-0' }, sw, h('label', { class: 'form-check-label', for: 'kcMute' + c.id, text: 'Tyst' }))));
        });
        if (!muteList.length) list.appendChild(h('p', { class: 'kc-help mb-0', text: 'Det finns inga kanaler att tysta än.' }));
        body.appendChild(list);
    }

    // ── Rapporter (klubbens ansvariga) ─────────────────────────────────────────────────────
    var CAT = { Inappropriate: 'Olämpligt', Spam: 'Spam eller reklam', Serious: 'Olagligt eller allvarligt' };

    function viewReports(region) {
        var body = $('kcBody'); clear(body);
        $('kcTitle').textContent = 'Rapporter att behandla'; $('kcSub').textContent = region && S.st.region ? S.st.region.name : S.st.clubName;
        body.appendChild(h('div', { class: 'text-center py-4' }, h('div', { class: 'spinner-border', role: 'status' })));
        get(region ? 'RegionReports' : 'Reports', { clubId: S.st.clubId }).then(function (r) {
            clear(body);
            if (!r.success) { body.appendChild(card('Rapporterna kunde inte läsas', r.message)); return; }
            if (region && S.st.region) S.st.region.reportsOpen = r.reports.length; else S.st.reportsOpen = r.reports.length;
            renderRail();
            if (!r.reports.length) { body.appendChild(card('Inga rapporter just nu', 'När någon rapporterar ett inlägg dyker det upp här. Ni får också ett mejl.')); return; }
            var c = h('div', { class: 'kc-card' }, h('h2', null, 'Rapporter ', h('span', { class: 'kc-badge warn', text: String(r.reports.length) })),
                h('p', { class: 'kc-help', text: region ? 'Rapporter om inlägg i kretsens kanaler går till kretsstyrelsen.' : 'Rapporter om inlägg i klubbens egna kanaler går till styrelsen.' }));
            r.reports.forEach(function (x) {
                c.appendChild(h('div', { class: 'kc-row flex-column flex-md-row align-items-stretch align-items-md-start' },
                    h('div', { style: 'min-width:0;flex:1' },
                        h('b', { text: x.authorName }), h('span', { class: 'kc-help', text: (x.channelName ? ' · i kanalen ' + x.channelName : '') + ' · rapporterad ' + dayLabel(x.reportedDate).toLowerCase() }),
                        h('div', { class: 'kc-quote', text: x.body }),
                        x.hasImage ? reportImageEl('ReportImage', x.id) : null,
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
        if (window.HpskEditor) { open(); return; }
        if (!document.querySelector('link[href^="/css/hpsk-editor.css"]')) {
            var css = document.createElement('link'); css.rel = 'stylesheet'; css.href = '/css/hpsk-editor.css?v=3'; document.head.appendChild(css);
        }
        var s = document.createElement('script');
        s.src = '/js/hpsk-editor.js?v=3';
        s.onload = open;
        s.onerror = function () { showMsg('Textredigeraren kunde inte laddas. Försök igen.', 'danger'); };
        document.head.appendChild(s);
    }

    // "Flytta gruppen": den verkliga spärren är att alla flyttar samtidigt. Färdig text att klistra in i den gamla gruppen, och en affisch med QR-kod för anslagstavlan eller klubbhuset.
    // Texten nämner ingen annan tjänst vid namn och lovar inget om vad som händer med den gamla gruppen.
    function moveGroupCard(url) {
        var clubName = S.st.clubName || 'klubben';
        var text = 'Hej! ' + clubName + ' har nu en egen klubbchatt på pistol.nu, med notiser i telefonen. Logga in och öppna den här: ' + url
            + '\nDu behöver vara medlem och minst 18 år. Slå på notiser första gången du öppnar den, så missar du inget. Från och med nu lägger vi det som rör klubben där.';
        var ta = h('textarea', { class: 'form-control', id: 'kcMoveText', rows: '5', readonly: 'readonly', 'aria-label': 'Text att klistra in i den gamla gruppen' });
        ta.value = text;
        var qr = h('img', { src: BASE + 'JoinQr?clubId=' + S.st.clubId, alt: 'QR-kod till klubbchatten', id: 'kcMoveQr', width: '160', height: '160', style: 'background:#fff;padding:6px;border:1px solid #ccc' });
        qr.addEventListener('error', function () { qr.replaceWith(h('span', { class: 'kc-help', text: 'QR-koden kunde inte laddas.' })); });
        var poster = h('button', { class: 'btn btn-outline-secondary', type: 'button', id: 'kcMovePoster', text: 'Skriv ut affisch' });
        poster.addEventListener('click', function () {
            var w = window.open('', '_blank');
            if (!w) { showMsg('Webbläsaren blockerade fönstret. Tillåt popup-fönster för pistol.nu och försök igen.', 'warning'); return; }
            var d = w.document; d.title = 'Klubbchatten';
            var st = d.createElement('style'); st.textContent = 'body{font-family:system-ui,sans-serif;text-align:center;padding:40px}h1{font-size:2.2rem}p{font-size:1.3rem}img{width:360px;height:360px}.u{font-size:1.1rem;word-break:break-all}';
            d.head.appendChild(st);
            var add = function (tag, t) { var e = d.createElement(tag); e.textContent = t; d.body.appendChild(e); return e; };
            add('h1', clubName + ' har en klubbchatt');
            add('p', 'Skanna koden med telefonens kamera, logga in och slå på notiser.');
            var im = d.createElement('img'); im.src = qr.src; im.alt = 'QR-kod till klubbchatten'; d.body.appendChild(im);
            add('p', 'Eller gå till:').className = '';
            add('p', url).className = 'u';
            im.onload = function () { w.focus(); w.print(); };
        });
        return h('div', { class: 'kc-card', id: 'kcMoveGroup' }, h('h2', { text: 'Flytta gruppen' }),
            h('p', { class: 'kc-help', text: 'Det är svårast när alla inte flyttar samtidigt. Klistra in texten i den gamla gruppen och sätt upp affischen i klubbhuset.' }),
            ta,
            h('div', { class: 'd-flex flex-wrap align-items-center gap-3 mt-2' }, qr,
                h('div', { class: 'd-flex flex-wrap gap-2' },
                    h('button', { class: 'btn btn-primary', type: 'button', id: 'kcMoveCopy', text: 'Kopiera texten', onclick: function () { copyText(text, 'Texten är kopierad. Klistra in den i den gamla gruppen.'); } }), poster)));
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
            body.appendChild(moveGroupCard(r.url));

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

    // ── Start ──────────────────────────────────────────────────────────────────────────────
    window.addEventListener('hashchange', function () { if (S.st) route(); });
    // Framme: hämta direkt och säg att jag tittar. Dold: säg det också, så servern slutar räkna mig som närvarande och notiserna kommer (annars först när närvaron löpt ut).
    // Telefonen som väcks har inget nät på en stund: ett misslyckat bakgrundsanrop ska vara tyst (pollen tar över), inte visa sajtens felruta.
    document.addEventListener('visibilitychange', function () { if (S.cur) fetchLatest(false).catch(function () { /* inget nät just nu */ }); });
    // Ett klick på en notis medan chatten redan är öppen: service workern ber sidan byta till notisens kanal (adressens #-del). Sidan laddas inte om.
    if ('serviceWorker' in navigator) {
        navigator.serviceWorker.onmessage = function (e) {
            var d = e && e.data; if (!d || d.type !== 'hpsk-navigate' || !d.url) return;
            try {
                var u = new URL(d.url, location.origin);
                if (u.pathname === location.pathname && u.hash && u.hash !== location.hash) location.hash = u.hash;
            } catch (x) { /* en adress vi inte kan tolka lämnar sidan som den är */ }
        };
    }
    $('kcMobileBack').addEventListener('click', function (e) { e.preventDefault(); stopPoll(); history.replaceState(null, '', location.pathname + location.search); $('kcApp').classList.remove('kc-incanal'); renderRail(); });

    load();
})();
