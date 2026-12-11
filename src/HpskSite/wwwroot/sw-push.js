/* pistol.nu Web Push service worker — shows notifications and focuses the app on click. */
self.addEventListener('push', function (event) {
    var data = {};
    try { data = event.data ? event.data.json() : {}; } catch (e) { data = { body: event.data ? event.data.text() : '' }; }

    var title = data.title || 'pistol.nu';
    var options = {
        body: data.body || '',
        icon: '/assets/pwa/pwa-icon-192.png',
        badge: '/assets/pwa/pwa-icon-192.png',
        tag: data.tag || 'pistol-nu',
        renotify: true,
        data: { url: data.url || '/' }
    };
    event.waitUntil(self.registration.showNotification(title, options));
});

// Ett klick öppnar notisens sida. Är sidan redan öppen (samma sökväg, oavsett query och #) fokuseras fönstret och sidan får ett meddelande att byta till rätt vy:
// förut fokuserades bara fönstret, så den som tryckte på "3 nya i Hela klubben" hamnade där hen senast var. Finns ingen sådan flik öppnas notisens adress.
self.addEventListener('notificationclick', function (event) {
    event.notification.close();
    var url = (event.notification.data && event.notification.data.url) || '/';
    var path;
    try { path = new URL(url, self.location.origin).pathname; } catch (e) { path = null; }
    event.waitUntil(
        clients.matchAll({ type: 'window', includeUncontrolled: true }).then(function (list) {
            for (var i = 0; i < list.length; i++) {
                var c = list[i], same = false;
                // Adressen "/" (övriga notiser) fokuserade förut vilket fönster som helst; det behålls.
                try { same = path !== null && (path === '/' || new URL(c.url).pathname === path); } catch (e) { same = false; }
                if (same && 'focus' in c) {
                    try { c.postMessage({ type: 'hpsk-navigate', url: url }); } catch (e) { /* ingen lyssnare: sidan får stå kvar */ }
                    return c.focus();
                }
            }
            if (clients.openWindow) return clients.openWindow(url);
        })
    );
});
