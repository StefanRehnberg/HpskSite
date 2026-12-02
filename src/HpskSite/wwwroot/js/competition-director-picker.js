// "Välj ur registret" för Tävlingsledare + e-post + telefon i tävlingsmodalerna (guiden, redigera,
// springskytte). Rullgardinen listar arrangörsklubbens medlemmar och fyller i de tre fälten; fälten
// förblir vanliga textfält, så man kan fylla i en annan person för hand.
(function () {
    var PREFIXES = ['wizard_', 'edit_', 'springEdit_'];
    var cache = {}; // clubId -> [{id,name,email,phone}]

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
            '<div class="form-text">Fyller i tävlingsledarens namn, e-post och telefon. Du kan ändra uppgifterna eller skriva in någon annan nedan.</div>';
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
        sel.addEventListener('change', function () {
            var clubId = clubSel ? clubSel.value : '';
            var m = (cache[clubId] || []).find(function (x) { return String(x.id) === sel.value; });
            if (!m) return;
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
