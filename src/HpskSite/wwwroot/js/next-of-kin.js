/* Närmast anhörig och målsman — EN visning för klubbens medlemslista och tävlingens skyttekort.
   window.hpskNextOfKin.html(data)  -> HTML (rader, "Ej ifyllt" där något saknas)
   window.hpskNextOfKin.load(url, target, button) -> hämtar och fyller target; en läsning loggas på servern.
   Uppgifterna hämtas först när någon trycker på knappen — de ligger aldrig i en lista. */
(function () {
    function esc(s) {
        return String(s == null ? '' : s).replace(/[&<>"']/g, function (c) {
            return { '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c];
        });
    }
    function tel(n) {
        if (!n) return '';
        var clean = String(n).replace(/[^\d+]/g, '');
        return '<a href="tel:' + encodeURIComponent(clean) + '">' + esc(n) + '</a>';
    }
    function mail(a) {
        if (!a) return '';
        return '<a href="mailto:' + encodeURIComponent(a) + '">' + esc(a) + '</a>';
    }
    function row(label, valueHtml) {
        var shown = valueHtml || '<span class="text-muted">Ej ifyllt</span>';
        return '<div class="row g-0 py-1 border-bottom">' +
            '<div class="col-5 col-sm-4 text-muted small">' + esc(label) + '</div>' +
            '<div class="col-7 col-sm-8">' + shown + '</div></div>';
    }
    function group(title, rows) {
        return '<h6 class="text-uppercase text-muted small mt-3 mb-1">' + esc(title) + '</h6>' + rows;
    }

    function html(d) {
        d = d || {};
        var out = '';
        out += group('Närmast anhörig',
            row('Namn', esc(d.emergencyName)) +
            row('Telefon', tel(d.emergencyPhone)));
        out += group('Målsman 1',
            row('Namn', esc(d.guardian1Name)) +
            row('Telefon', tel(d.guardian1Mobile)) +
            row('E-post', mail(d.guardian1Email)));
        // Målsman 2 visas bara när något finns — de flesta har en eller ingen.
        if (d.guardian2Name || d.guardian2Mobile || d.guardian2Email) {
            out += group('Målsman 2',
                row('Namn', esc(d.guardian2Name)) +
                row('Telefon', tel(d.guardian2Mobile)) +
                row('E-post', mail(d.guardian2Email)));
        }
        return out;
    }

    async function load(url, target, button) {
        if (button) button.disabled = true;
        target.classList.remove('d-none');
        target.innerHTML = '<div class="text-muted small py-2"><span class="spinner-border spinner-border-sm me-2"></span>Hämtar…</div>';
        var res;
        try {
            var resp = await fetch(url, { headers: { 'X-Requested-With': 'XMLHttpRequest' } });
            res = await resp.json();
        } catch (e) {
            res = { success: false, message: 'Kunde inte hämta uppgifterna. Kontrollera nätverket.' };
        }
        if (!res || !res.success) {
            target.innerHTML = '<div class="alert alert-warning py-2 small mb-0">' +
                esc((res && res.message) || 'Kunde inte hämta uppgifterna.') + '</div>';
            if (button) button.disabled = false;
            return;
        }
        target.innerHTML = html(res.data);
        if (button) button.classList.add('d-none');
    }

    window.hpskNextOfKin = { html: html, load: load };
})();
