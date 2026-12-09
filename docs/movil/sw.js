// Permite instalar la web como app y abrirla aunque falle la conexión un momento.
// Siempre intenta la versión nueva de internet; la copia guardada es solo por si no hay red.
const CACHE = 'grabadora-movil-v1';
const PROPIOS = ['./', './index.html', './app.js', './manifest.webmanifest', '../icono.png'];

self.addEventListener('install', e => e.waitUntil(caches.open(CACHE).then(c => c.addAll(PROPIOS)).then(() => self.skipWaiting())));
self.addEventListener('activate', e => e.waitUntil(self.clients.claim()));

self.addEventListener('fetch', e => {
  const url = new URL(e.request.url);
  if (e.request.method !== 'GET' || url.origin !== location.origin) return; // Google y OpenRouter, siempre directos
  e.respondWith(
    fetch(e.request)
      .then(r => { const copia = r.clone(); caches.open(CACHE).then(c => c.put(e.request, copia)); return r; })
      .catch(() => caches.match(e.request)));
});
