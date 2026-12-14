/*
 * En skjutbanas karta — samma form som tävlingssidans (Views/Competition.cshtml, "Skjutbana:"):
 * OpenStreetMap, en röd punkt, zoom 14 och en Vägbeskrivning-länk till Google Maps.
 * Används av banans egen sida (/skjutbana/{id}), klubbsidans flik Banor, tävlingssidan och
 * händelsesidan (2026-10-11). Skriv ingen egen kopia av kartan — anropa render.
 *
 * Vallar (2026-12-14): har skjutbanan vallar med egen plats ritas de som blå prickar med namn, och kartan zoomas så att alla syns.
 * En vall utan plats ligger vid skjutbanans punkt och ritas inte (listan under kartan säger hur många som saknar plats).
 * ⚠️ Vallarnas platser kommer från servern efter skjutbanans sekretess (RangeSectionRules.VisiblePosition) — rita aldrig
 * en plats som servern inte skickat.
 *
 * Kräver Leaflet (L). Kartan ritas först när behållaren syns: Leaflet räknar fel i en dold ruta,
 * så anroparen kallar refresh() när fliken eller delen visas.
 */
(function () {
    'use strict';

    function hasPos(r) { return r && r.latitude != null && r.longitude != null; }

    function directionsUrl(r) {
        return hasPos(r) ? 'https://www.google.com/maps/dir/?api=1&destination=' + r.latitude + ',' + r.longitude : '';
    }

    function addressText(r) {
        if (!r) return '';
        var place = [r.postcode, r.city].filter(Boolean).join(' ');
        return [r.address, place].filter(Boolean).join(', ');
    }

    function esc(s) {
        return String(s == null ? '' : s).replace(/[&<>"]/g, function (c) {
            return { '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' }[c];
        });
    }

    /** Vallarna som har en plats. */
    function placed(sections) {
        return (sections || []).filter(function (s) { return s && s.latitude != null && s.longitude != null; });
    }

    /**
     * Ritar kartan i el. Returnerar { map, refresh } eller null när det inte finns något att rita.
     * sections (valfritt): vallar med latitude/longitude. opts.highlight: vall-id:n som ska framhävas (övriga tonas ner),
     * t.ex. tävlingens vallar. opts.onPick(section): anropas när någon trycker på en vall.
     */
    function render(el, r, sections, opts) {
        opts = opts || {};
        var secs = placed(sections);
        if (!el || typeof L === 'undefined' || !(hasPos(r) || secs.length)) return null;
        if (el._hpskRangeMap) { el._hpskRangeMap.refresh(); return el._hpskRangeMap; }
        var center = hasPos(r) ? [r.latitude, r.longitude] : [secs[0].latitude, secs[0].longitude];
        var map = L.map(el, { scrollWheelZoom: false }).setView(center, 14);
        L.tileLayer('https://{s}.tile.openstreetmap.org/{z}/{x}/{y}.png', { maxZoom: 19, attribution: '© OpenStreetMap' }).addTo(map);
        var points = [];
        if (hasPos(r)) {
            L.circleMarker([r.latitude, r.longitude], { radius: 9, color: '#fff', weight: 2, fillColor: '#dc3545', fillOpacity: 1 })
                .addTo(map).bindPopup(esc(r.name));
            points.push([r.latitude, r.longitude]);
        }
        var hl = (opts.highlight || []).map(String);
        secs.forEach(function (s) {
            var on = !hl.length || hl.indexOf(String(s.id)) >= 0;
            var m = L.circleMarker([s.latitude, s.longitude], {
                radius: 7, color: '#fff', weight: 2, fillColor: on ? '#0d6efd' : '#8a8f98', fillOpacity: on ? 1 : .75
            }).addTo(map);
            m.bindTooltip(esc(s.label), { permanent: true, direction: 'right', offset: [8, 0], className: 'hpsk-vall-label' });
            if (opts.onPick) m.on('click', function () { opts.onPick(s); });
            points.push([s.latitude, s.longitude]);
        });
        function fit() {
            // Flera punkter: zooma så att alla syns, men aldrig närmare än 18 (vallar ligger 20–100 m från varandra).
            if (points.length > 1) map.fitBounds(L.latLngBounds(points), { padding: [30, 30], maxZoom: 18 });
            else map.setView(points[0], map.getZoom());
        }
        var api = {
            map: map,
            refresh: function () { setTimeout(function () { map.invalidateSize(); fit(); }, 80); }
        };
        el._hpskRangeMap = api;
        api.refresh();
        return api;
    }

    window.hpskRangeMap = { render: render, directionsUrl: directionsUrl, addressText: addressText, hasPos: hasPos, placed: placed };
})();
