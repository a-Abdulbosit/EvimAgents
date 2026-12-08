// Keeps the app's own files on the phone so the app opens without internet.
// App files: network first (a deploy shows up at once), the saved copy when offline.
// lib/ (the map library, versioned): saved copy first. The API, photos and logins are never cached here.
"use strict"

const CACHE = "evim-app-v1"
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

function save(req, res) {
    if (res.ok && res.type === "basic") {
        const copy = res.clone()
        caches.open(CACHE).then((c) => c.put(req, copy))
    }
    return res
}
