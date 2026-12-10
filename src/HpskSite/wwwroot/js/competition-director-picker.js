// "Välj ur registret" för Tävlingsledare + e-post + telefon i tävlingsmodalerna (guiden, redigera,
// springskytte). Rullgardinen listar arrangörsklubbens medlemmar och fyller i de tre fälten; fälten
// förblir vanliga textfält, så man kan fylla i en annan person för hand.
(function () {
    var PREFIXES = ['wizard_', 'edit_', 'springEdit_'];
    var cache = {}; // clubId -> [{id,name,email,phone}]
    // Var den valda personen läggs som tävlingsledare. Guiden har ingen väljare, så där skapas ett dolt fält som
    // CreateCompetition läser (competitionManagerIds); redigeringsmodalerna har sitt dolda fält och sina badges.
    var MANAGER_TARGETS = {
        'wizard_': { field: 'wizard_competitionManagerIds', badges: null, createHidden: true },
        'edit_': { field: 'edit_competitionManagerIds', badges: 'selectedManagersBadges' },
        'springEdit_': { field: 'springEdit_competitionManagers_ids', badges: 'springEdit_managerBadges' }
    };

    function esc(s) { var d = document.createElement('div'); d.textContent = s == null ? '' : s; return d.innerHTML; }

    function load(clubId) {
        if (cache[clubId]) return Promise.resolve(cache[clubId]);
        return fetch('/umbraco/surface/CompetitionAdmin/GetMembersForManagerPicker?clubId=' + encodeURIComponent(clubId))
            .then(function (r) { return r.json(); })
            .then(function (d) {
                if (!d.success) throw new Error(d.message || 'fel');
                var items = (d.data && d.data.items) || [];
                cache[clubId] = items.map(function (m) {
                    return {
                        id: m.id,
                        name: ((m.firstName || '') + ' ' + (m.lastName || '')).trim() || m.email || '',
                        email: m.email || '',
                        phone: m.phoneNumber || ''
                    };
                });
                return cache[clubId];
            });
    }

    function init(prefix) {
        var dir = document.getElementById(prefix + 'competitionDirector');
        if (!dir || document.getElementById(prefix + 'directorPick')) return;
        var email = document.getElementById(prefix + 'contactEmail');
        var phone = document.getElementById(prefix + 'contactPhone');
        var clubSel = document.getElementById(prefix + 'clubId');

        var wrap = document.createElement('div');
        wrap.className = 'mb-2';
        wrap.innerHTML =
            '<label for="' + prefix + 'directorPick" class="form-label">Välj tävlingsledare ur registret</label>' +
            '<select class="form-select" id="' + prefix + 'directorPick"></select>' +
            '<div class="form-text">Fyller i namn, e-post och telefon och lägger till personen som tävlingsledare (kan hantera tävlingen). Du kan ändra uppgifterna eller skriva in någon annan nedan.</div>';
        var anchor = dir.closest('.mb-3') || dir.parentElement;
        anchor.parentElement.insertBefore(wrap, anchor);
        var sel = wrap.querySelector('select');

        var loadedFor = null;
        function setPlaceholder(text) { sel.innerHTML = '<option value="">' + esc(text) + '</option>'; }
        function refresh() {
            var clubId = clubSel ? clubSel.value : '';
            if (!clubId) { loadedFor = null; setPlaceholder('Välj arrangörsklubb först'); return; }
            if (loadedFor === clubId) return;
            loadedFor = clubId;
            setPlaceholder('Laddar klubbens medlemmar…');
            load(clubId).then(function (items) {
                if (loadedFor !== clubId) return; // klubben byttes under tiden
                sel.innerHTML = '<option value="">Välj tävlingsledare…</option>' + items.map(function (m) {
                    return '<option value="' + m.id + '">' + esc(m.name) + '</option>';
                }).join('');
            }).catch(function () { loadedFor = null; setPlaceholder('Kunde inte hämta medlemmar'); });
        }

        sel.addEventListener('focus', refresh);
        sel.addEventListener('mousedown', refresh);
        if (clubSel) clubSel.addEventListener('change', function () { loadedFor = null; refresh(); });
        // Personen som väljs blir också tävlingsledare (som i "Hantera tävlingsledare"), inte bara text. Annars säger sidan
        // "Saknas" tills man klickar i samma person en gång till. Byter man person tas den förra bort igen — men bara om
        // det var rullgardinen som lade till den.
        var target = MANAGER_TARGETS[prefix];
        var lastAdded = null;
        function readIds(field) {
            return (field.value || '').split(',').map(function (x) { return parseInt(x, 10); }).filter(function (x) { return !isNaN(x); });
        }
        function managerField() {
            var f = document.getElementById(target.field);
            if (f || !target.createHidden) return f;
            f = document.createElement('input');
            f.type = 'hidden'; f.id = target.field; f.name = 'competitionManagerIds';
            wrap.appendChild(f);
            if (dir.form) dir.form.addEventListener('reset', function () { f.value = ''; lastAdded = null; });
            return f;
        }
        function addAsManager(memberId) {
            var f = managerField();
            if (!f) return;
            var ids = readIds(f);
            if (lastAdded !== null && lastAdded !== memberId) ids = ids.filter(function (x) { return x !== lastAdded; });
            lastAdded = null;
            if (ids.indexOf(memberId) < 0) { ids.push(memberId); lastAdded = memberId; }
            f.value = ids.join(',');
            f.dispatchEvent(new Event('change', { bubbles: true }));
            if (target.badges && typeof window.refreshManagerBadgesFromIds === 'function') {
                window.refreshManagerBadgesFromIds(ids, target.field, target.badges);
            }
        }

        sel.addEventListener('change', function () {
            var clubId = clubSel ? clubSel.value : '';
            var m = (cache[clubId] || []).find(function (x) { return String(x.id) === sel.value; });
            if (!m) return;
            addAsManager(parseInt(m.id, 10));
            dir.value = m.name;
            if (email) email.value = m.email;
            if (phone) phone.value = m.phone;
            [dir, email, phone].forEach(function (el) {
                if (el) { el.dispatchEvent(new Event('input', { bubbles: true })); el.dispatchEvent(new Event('change', { bubbles: true })); }
            });
        });
        setPlaceholder('Välj arrangörsklubb först');
        refresh();
    }

    function initAll() { PREFIXES.forEach(init); }
    if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', initAll); else initAll();
})();
