/* Installera pistol.nu på hemskärmen — för inloggade medlemmar (laddas av _InstallPrompt.cshtml).
 *
 * Läge "install":
 *   Android (Chrome/Samsung Internet): webbläsaren skickar "beforeinstallprompt". Vi sparar händelsen och visar vår egen
 *   banner; knappen anropar prompt() och Android visar sin bekräftelsedialog. Ett tryck till, sedan ligger ikonen på hemskärmen.
 *   iPhone/iPad: ingen sida kan installera sig själv. Bannern fäller ut en tresteg-guide (Dela → Lägg till på hemskärmen).
 *   Visas först från medlemmens andra besök, inte i redan installerad app, inte i Play-appens webbvy, inte på sidor där ett
 *   fält ligger längst ner (klubbchatt, kortinmatning). "Inte nu" = tillbaka om 30 dagar, "Visa inte igen" = aldrig.
 *   Raden på Min sida (data-install-app-row) visas oavsett snooze, så länge appen går att installera.
 *
 * Läge "notif" (samma banner): en installerad app får inga notiser av sig själv. Direkt efter installationen
 *   (appinstalled) och vid appens start från hemskärmen frågar vi om notiser, om webbläsaren stöder det, tillståndet inte är
 *   avgjort och enheten inte redan prenumererar. Tillståndet delas mellan webbläsaren och den installerade appen (samma
 *   ursprung), så det spelar ingen roll var knappen trycks. Anmälan går till samma WebPush-ändpunkter som _WebPushSetup.
 */
(function () {
    'use strict';
    if (window.__hpskInstallInit) return;
    window.__hpskInstallInit = true;

    var K_VISITS = 'hpsk.install.visits', K_SNOOZE = 'hpsk.install.snoozeUntil', K_NEVER = 'hpsk.install.never';
    var K_N_SNOOZE = 'hpsk.install.notifSnoozeUntil', K_N_NEVER = 'hpsk.install.notifNever';
    var SNOOZE_DAYS = 30, MIN_VISITS = 2, SHOW_DELAY_MS = 4000;
    var NO_BANNER_PATHS = ['/klubbchatt', '/kortinmatning'];

    function ls(get, key, val) {
        try { return get ? localStorage.getItem(key) : localStorage.setItem(key, val); } catch (e) { return null; }
    }

    var ua = navigator.userAgent || '';
    var isIos = /iPhone|iPad|iPod/.test(ua) || (navigator.platform === 'MacIntel' && navigator.maxTouchPoints > 1);
    var isStandalone = (window.matchMedia && window.matchMedia('(display-mode: standalone)').matches) || navigator.standalone === true;
    var isWebView = /; wv\)/.test(ua); // Play-appens inbyggda webbvy: där finns ingenting att installera
    var isMobile = window.matchMedia && window.matchMedia('(pointer: coarse)').matches;
    var pushSupported = ('serviceWorker' in navigator) && ('PushManager' in window) && ('Notification' in window);

    var deferred = null;      // Androids installationshändelse
    var mode = 'install';     // vad bannern just nu frågar om: 'install' | 'notif'
    var justInstalled = false;

    var banner = document.getElementById('installPrompt');
    var rows = document.querySelectorAll('[data-install-app-row]');
    if (!banner && !rows.length) return;

    // Samma service worker som notiserna använder (samma fil och räckvidd, så ingen krock). Skadar inte, och äldre Chrome vill ha en.
    if ('serviceWorker' in navigator) { try { navigator.serviceWorker.register('/sw-push.js'); } catch (e) { /* ointressant */ } }

    // Räkna besök en gång per flik-session.
    try {
        if (!sessionStorage.getItem('hpsk.install.counted')) {
            sessionStorage.setItem('hpsk.install.counted', '1');
            ls(false, K_VISITS, String((parseInt(ls(true, K_VISITS), 10) || 0) + 1));
        }
    } catch (e) { /* privat läge: då räknas inget, och bannern visas aldrig */ }

    function el(id) { return document.getElementById(id); }
    // Ingen sparad "installerad"-flagga: den överlever en avinstallation och döljer då bannern för gott.
    // Android skickar inte beforeinstallprompt när appen finns, så den fångar redan fallet "installerad men öppnad i webbläsaren".
    function installed() { return isStandalone; }
    function canInstall() { return !isWebView && !installed() && isMobile && (deferred !== null || isIos); }
    function onBadPath() {
        var p = location.pathname.toLowerCase();
        for (var i = 0; i < NO_BANNER_PATHS.length; i++) if (p.indexOf(NO_BANNER_PATHS[i]) === 0) return true;
        return false;
    }

    function installBannerAllowed() {
        if (!banner || !canInstall()) return false;
        if (ls(true, K_NEVER) === '1') return false;
        if ((parseInt(ls(true, K_SNOOZE), 10) || 0) > Date.now()) return false;
        if ((parseInt(ls(true, K_VISITS), 10) || 0) < MIN_VISITS) return false;
        if (onBadPath()) return false;
        // Cookiebannern ligger längst ner: vänta tills den är besvarad så de inte krockar.
        if (!ls(true, 'cookieConsent')) return false;
        return true;
    }

    // Notisfrågan: bara i installerad app eller direkt efter installationen. iPhone kan bara ta emot notiser i den installerade appen.
    function notifWanted() {
        if (!banner || !pushSupported || isWebView || onBadPath()) return false;
        if (!(isStandalone || justInstalled)) return false;
        if (Notification.permission !== 'default') return false;
        if (ls(true, K_N_NEVER) === '1') return false;
        if ((parseInt(ls(true, K_N_SNOOZE), 10) || 0) > Date.now()) return false;
        return true;
    }

    function setRows() {
        var show = canInstall();
        for (var i = 0; i < rows.length; i++) rows[i].classList.toggle('d-none', !show);
    }

    function hideBanner() { if (banner) banner.classList.add('d-none'); }

    function showMode(m) {
        mode = m;
        var notif = m === 'notif';
        el('installPromptTitle').textContent = notif
            ? (justInstalled ? 'Appen är installerad! Vill du ha notiser?' : 'Vill du ha notiser?')
            : 'Lägg pistol.nu på hemskärmen';
        el('installPromptText').textContent = notif
            ? 'Få besked om schemaändringar, resultat, klubbchatt och dina uppdrag direkt i telefonen. Du kan stänga av dem när som helst.'
            : 'Öppna direkt med en ikon, och få notiser om tävlingar och chatt.';
        el('installPromptActionText').textContent = notif ? 'Aktivera notiser' : (isIos ? 'Visa hur' : 'Installera');
        el('installPromptActionIcon').className = notif ? 'bi bi-bell me-1' : 'bi bi-download me-1';
        el('installPromptIosSteps').classList.add('d-none');
        el('installPromptAction').classList.remove('d-none');
        el('installPromptAction').disabled = false;
        banner.classList.remove('d-none');
    }

    function snooze() {
        if (mode === 'notif') ls(false, K_N_SNOOZE, String(Date.now() + SNOOZE_DAYS * 86400000));
        else ls(false, K_SNOOZE, String(Date.now() + SNOOZE_DAYS * 86400000));
        hideBanner();
    }
    function never() {
        ls(false, mode === 'notif' ? K_N_NEVER : K_NEVER, '1');
        hideBanner();
    }

    var timer = null;
    function maybeShow() {
        setRows();
        if (timer) return;
        var wantNotif = notifWanted();
        if (!wantNotif && !installBannerAllowed()) return;
        var delay = wantNotif && justInstalled ? 600 : (wantNotif ? 2000 : SHOW_DELAY_MS);
        // Har enheten redan en prenumeration frågar vi inte om notiser.
        timer = setTimeout(function () {
            timer = null;
            if (notifWanted()) {
                navigator.serviceWorker.ready.then(function (reg) { return reg.pushManager.getSubscription(); })
                    .then(function (sub) { if (!sub && notifWanted()) showMode('notif'); })
                    .catch(function () { });
            } else if (installBannerAllowed()) {
                showMode('install');
            }
        }, delay);
    }

    function urlB64ToUint8Array(b64) {
        var pad = '='.repeat((4 - b64.length % 4) % 4);
        var raw = window.atob((b64 + pad).replace(/-/g, '+').replace(/_/g, '/'));
        var out = new Uint8Array(raw.length);
        for (var i = 0; i < raw.length; i++) out[i] = raw.charCodeAt(i);
        return out;
    }
    function afToken() {
        var e = document.querySelector('input[name="__RequestVerificationToken"]');
        return e ? e.value : '';
    }

    // Samma flöde som _WebPushSetup.subscribe(); träningsmatchens val sätts till Av (ingen sådan avisering är beställd härifrån).
    function enableNotifications() {
        var btn = el('installPromptAction');
        btn.disabled = true;
        var title = el('installPromptTitle'), text = el('installPromptText');
        function fail(msg) {
            title.textContent = 'Notiserna kunde inte slås på';
            text.textContent = msg;
            btn.classList.add('d-none');
            ls(false, K_N_SNOOZE, String(Date.now() + SNOOZE_DAYS * 86400000));
        }
        fetch('/umbraco/surface/WebPush/GetPublicKey', { credentials: 'same-origin' })
            .then(function (r) { return r.json(); })
            .then(function (j) {
                if (!j.success || !j.configured || !j.publicKey) throw 'no-key';
                return Notification.requestPermission().then(function (perm) {
                    if (perm !== 'granted') throw 'denied';
                    return navigator.serviceWorker.register('/sw-push.js').then(function (reg) {
                        return reg.pushManager.subscribe({ userVisibleOnly: true, applicationServerKey: urlB64ToUint8Array(j.publicKey) });
                    });
                });
            })
            .then(function (sub) {
                var payload = sub.toJSON();
                payload.matchPref = 'Off';
                return fetch('/umbraco/surface/WebPush/Subscribe', {
                    method: 'POST', credentials: 'same-origin',
                    headers: { 'Content-Type': 'application/json', 'RequestVerificationToken': afToken() },
                    body: JSON.stringify(payload)
                }).then(function (r) { if (!r.ok) throw 'save'; });
            })
            .then(function () {
                title.textContent = 'Klart! Du får nu notiser.';
                text.textContent = 'Vill du välja vilka, gör du det under Min sida → Profil → Notiser.';
                btn.classList.add('d-none');
                setTimeout(hideBanner, 4000);
            })
            .catch(function (e) {
                if (e === 'denied') fail('Du tillät inte notiser. Du kan slå på dem under Min sida → Profil → Notiser.');
                else if (e === 'no-key') fail('Notiser är inte aktiverade på servern än.');
                else fail('Något gick fel. Försök igen under Min sida → Profil → Notiser.');
            });
    }

    // Gemensam åtgärd för bannerknappen och raden på Min sida.
    function doInstall() {
        if (deferred) {
            var ev = deferred;
            deferred = null; // en händelse går bara att använda en gång
            ev.prompt();
            ev.userChoice.then(function (c) {
                if (c && c.outcome === 'accepted') { hideBanner(); }
                else { snooze(); }
                setRows();
            });
        } else if (isIos) {
            var steps = el('installPromptIosSteps');
            if (banner && steps) {
                mode = 'install';
                banner.classList.remove('d-none');
                steps.classList.remove('d-none');
                el('installPromptAction').classList.add('d-none'); // guiden är svaret; knappen gör inget mer
                banner.scrollIntoView({ block: 'end' });
            }
        }
    }

    window.addEventListener('beforeinstallprompt', function (e) {
        e.preventDefault();
        deferred = e;
        maybeShow();
    });
    window.addEventListener('appinstalled', function () {
        deferred = null;
        justInstalled = true;
        hideBanner();
        setRows();
        if (timer) { clearTimeout(timer); timer = null; }
        maybeShow(); // frågar om notiser direkt, medan användaren fortfarande tittar på sidan
    });

    if (banner) {
        el('installPromptAction').addEventListener('click', function () {
            if (mode === 'notif') enableNotifications(); else doInstall();
        });
        el('installPromptLater').addEventListener('click', snooze);
        el('installPromptClose').addEventListener('click', snooze);
        el('installPromptNever').addEventListener('click', never);
    }
    var rowBtns = document.querySelectorAll('[data-install-app-button]');
    for (var i = 0; i < rowBtns.length; i++) rowBtns[i].addEventListener('click', doInstall);

    maybeShow();
})();
