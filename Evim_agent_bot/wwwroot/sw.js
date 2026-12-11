// Keeps the app's own files on the phone so the app opens without internet.
// App files: network first (a deploy shows up at once), the saved copy when offline.
// lib/ (the map library, versioned): saved copy first. The API, photos and logins are never cached here.
"use strict"

const CACHE = "evim-app-v2"
const TELEGRAM_JS = "https://telegram.org/js/telegram-web-app.js"
const SHELL = ["/", "/index.html", "/styles.css", "/app.js", "/i18n.js", "/lib/maplibre-gl.js?v=5.24.1", "/lib/maplibre-gl.css?v=5.24.1"]

self.addEventListener("install", (event) => {
    event.waitUntil(caches.open(CACHE).then((c) => c.addAll(SHELL)).then(() => self.skipWaiting()))
})

self.addEventListener("activate", (event) => {
    event.waitUntil(
        caches.keys()
            .then((keys) => Promise.all(keys.filter((k) => k !== CACHE).map((k) => caches.delete(k))))
            .then(() => self.clients.claim()),
    )
})

self.addEventListener("fetch", (event) => {
    const req = event.request
    if (req.method !== "GET") return
    const url = new URL(req.url)
    // Telegram's own script: without it an app opened offline in Telegram forgets it is in Telegram
    // (no Back button, wrong account check). Network first, the saved copy when offline.
    if (req.url.split("?")[0] === TELEGRAM_JS) {
        event.respondWith(fetch(req).then((res) => save(req, res, true)).catch(() => caches.match(req, { ignoreSearch: true })))
        return
    }
    if (url.origin !== location.origin) return
    if (/^\/(api|auth|photos|telegram|healthz)/.test(url.pathname)) return

    if (url.pathname.startsWith("/lib/")) {
        event.respondWith(caches.match(req).then((hit) => hit || fetch(req).then((res) => save(req, res))))
        return
    }
    event.respondWith(
        fetch(req)
            .then((res) => save(req, res))
            .catch(() => caches.match(req, { ignoreSearch: url.pathname === "/" }).then((hit) => hit || caches.match("/index.html"))),
    )
})

function save(req, res, crossOrigin = false) {
    if ((res.ok && res.type === "basic") || (crossOrigin && (res.ok || res.type === "opaque"))) {
        const copy = res.clone()
        // The start page is opened with ever new "?v=..." or Telegram query strings: keep one copy of it.
        const key = new URL(req.url).pathname === "/" && !crossOrigin ? "/" : req
        caches.open(CACHE).then((c) => c.put(key, copy))
    }
    return res
}
