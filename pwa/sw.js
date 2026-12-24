const CACHE = 'kira-companion-v1';
self.addEventListener('install', e => e.waitUntil(caches.open(CACHE).then(c => c.addAll(['./index.html', './manifest.webmanifest']))));
self.addEventListener('fetch', e => {
  if (e.request.method !== 'GET') return; // never cache API calls
  e.respondWith(caches.match(e.request).then(r => r || fetch(e.request)));
});
