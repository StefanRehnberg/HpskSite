/* Installera pistol.nu på hemskärmen — för inloggade medlemmar (laddas av _InstallPrompt.cshtml).
 *
 * Android (Chrome/Samsung Internet): webbläsaren skickar "beforeinstallprompt". Vi sparar händelsen och visar vår egen
 *   banner; knappen anropar prompt() och Android visar sin bekräftelsedialog. Ett tryck till, sedan ligger ikonen på hemskärmen.
 * iPhone/iPad: ingen sida kan installera sig själv. Bannern fäller ut en tresteg-guide (Dela → Lägg till på hemskärmen).
 *
 * Banner: visas först från medlemmens andra besök, inte i redan installerad app, inte i Play-appens webbvy,
 * inte på sidor där ett fält ligger längst ner (klubbchatt, kortinmatning). "Inte nu" = tillbaka om 30 dagar, "Visa inte igen" = aldrig.
 * Raden på Min sida (data-install-app-row) visas oavsett snooze, så länge appen går att installera.
 */
(function () {
    'use strict';
    if (window.__hpskInstallInit) return;
    window.__hpskInstallInit = true;

    var K_VISITS = 'hpsk.install.visits', K_SNOOZE = 'hpsk.install.snoozeUntil', K_NEVER = 'hpsk.install.never', K_DONE = 'hpsk.install.installed';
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

    var deferred = null; // Androids installationshändelse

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

    function installed() { return isStandalone || ls(true, K_DONE) === '1'; }
    function canInstall() { return !isWebView && !installed() && isMobile && (deferred !== null || isIos); }

    function bannerAllowed() {
        if (!banner || !canInstall()) return false;
        if (ls(true, K_NEVER) === '1') return false;
        if ((parseInt(ls(true, K_SNOOZE), 10) || 0) > Date.now()) return false;
        if ((parseInt(ls(true, K_VISITS), 10) || 0) < MIN_VISITS) return false;
        var p = location.pathname.toLowerCase();
        for (var i = 0; i < NO_BANNER_PATHS.length; i++) if (p.indexOf(NO_BANNER_PATHS[i]) === 0) return false;
        // Cookiebannern ligger längst ner: vänta tills den är besvarad så de inte krockar.
        if (!ls(true, 'cookieConsent')) return false;
        return true;
    }

    function setRows() {
        var show = canInstall();
        for (var i = 0; i < rows.length; i++) rows[i].classList.toggle('d-none', !show);
    }

    function hideBanner() { if (banner) banner.classList.add('d-none'); }
    function snooze() { ls(false, K_SNOOZE, String(Date.now() + SNOOZE_DAYS * 86400000)); hideBanner(); }

    var shownTimer = null;
    function maybeShowBanner() {
        setRows();
        if (shownTimer || !bannerAllowed()) return;
        shownTimer = setTimeout(function () {
            shownTimer = null;
            if (!bannerAllowed()) return;
            document.getElementById('installPromptActionText').textContent = isIos ? 'Visa hur' : 'Installera';
            banner.classList.remove('d-none');
        }, SHOW_DELAY_MS);
    }

    // Gemensam åtgärd för bannerknappen och raden på Min sida.
    function doInstall() {
        if (deferred) {
            var ev = deferred;
            deferred = null; // en händelse går bara att använda en gång
            ev.prompt();
            ev.userChoice.then(function (c) {
                if (c && c.outcome === 'accepted') { ls(false, K_DONE, '1'); hideBanner(); }
                else { snooze(); }
                setRows();
            });
        } else if (isIos) {
            var steps = document.getElementById('installPromptIosSteps');
            if (banner && steps) {
                banner.classList.remove('d-none');
                steps.classList.remove('d-none');
                document.getElementById('installPromptAction').classList.add('d-none'); // guiden är svaret; knappen gör inget mer
                banner.scrollIntoView({ block: 'end' });
            }
        }
    }

    window.addEventListener('beforeinstallprompt', function (e) {
        e.preventDefault();
        deferred = e;
        maybeShowBanner();
    });
    window.addEventListener('appinstalled', function () {
        ls(false, K_DONE, '1');
        deferred = null;
        hideBanner();
        setRows();
    });

    if (banner) {
        document.getElementById('installPromptAction').addEventListener('click', doInstall);
        document.getElementById('installPromptLater').addEventListener('click', snooze);
        document.getElementById('installPromptClose').addEventListener('click', snooze);
        document.getElementById('installPromptNever').addEventListener('click', function () { ls(false, K_NEVER, '1'); hideBanner(); });
    }
    var rowBtns = document.querySelectorAll('[data-install-app-button]');
    for (var i = 0; i < rowBtns.length; i++) rowBtns[i].addEventListener('click', doInstall);

    maybeShowBanner();
})();
