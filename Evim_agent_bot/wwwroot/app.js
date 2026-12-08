"use strict"

// Evim Agents — Telegram Mini App for sales agents (also works in a normal browser for managers).

const tg = window.Telegram && window.Telegram.WebApp && window.Telegram.WebApp.initData ? window.Telegram.WebApp : null

const state = {
    me: null, // { id, name, role, language }
    lang: "ru",
    options: { passwordLogin: false, yandexMapsApiKey: null },
    today: null, // "yyyy-mm-dd" in Tashkent
    shops: [],
    myPos: null, // { lat, lng }
    view: "map",
    mapFilter: "all",
    listFilter: "all",
    search: "",
    agents: null, // manager only
}

// ---------------------------------------------------------------- helpers

const $ = (id) => document.getElementById(id)

function t(key, vars) {
    const dict = window.I18N[state.lang] || window.I18N.ru
    let text = dict[key] ?? window.I18N.ru[key] ?? key
    if (vars) for (const [k, v] of Object.entries(vars)) text = text.replaceAll(`{${k}}`, v)
    return text
}

// Escape text before putting it into HTML (shop names, comments etc. come from users).
function esc(value) {
    return String(value ?? "")
        .replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/>/g, "&gt;")
        .replace(/"/g, "&quot;").replace(/'/g, "&#39;")
}

async function api(method, url, body) {
    const init = { method, headers: {} }
    if (body instanceof FormData) init.body = body
    else if (body !== undefined) {
        init.headers["Content-Type"] = "application/json"
        init.body = JSON.stringify(body)
    }
    let res
    try {
        res = await fetch(url, init)
    } catch {
        throw { status: 0, message: t("error_network") }
    }
    if (res.status === 401 && state.me) {
        window.location.reload() // session ended: log in again
        throw { status: 401 }
    }
    const text = await res.text()
    const data = text ? JSON.parse(text) : null
    if (!res.ok) throw { status: res.status, data, message: errorText(data, res.status) }
    return data
}

function errorText(data, status) {
    if (data && data.error) {
        const key = "err_" + data.error
        return window.I18N.ru[key] ? t(key) : `${t("error")}: ${data.error}`
    }
    return `${t("error")} ${status}`
}

let toastTimer = null
function toast(message, isError = false) {
    const el = $("toast")
    el.textContent = message
    el.className = "toast" + (isError ? " error" : "")
    el.hidden = false
    clearTimeout(toastTimer)
    toastTimer = setTimeout(() => (el.hidden = true), 3000)
}

function haptic(type = "success") {
    if (tg && tg.HapticFeedback) tg.HapticFeedback.notificationOccurred(type)
}

function openLink(url) {
    if (tg && /^https:/.test(url)) tg.openLink(url)
    else window.open(url, "_blank", "noopener")
}

function dateOnly(d) {
    return d.toISOString().slice(0, 10)
}

function addDays(isoDate, n) {
    const d = new Date(isoDate + "T00:00:00Z")
    d.setUTCDate(d.getUTCDate() + n)
    return dateOnly(d)
}

function daysBetween(fromIso, toIso) {
    return Math.round((new Date(toIso + "T00:00:00Z") - new Date(fromIso + "T00:00:00Z")) / 86400000)
}

function formatDate(iso) {
    if (!iso) return ""
    const [y, m, d] = iso.slice(0, 10).split("-")
    return `${d}.${m}.${y}`
}

function formatDateTime(iso) {
    if (!iso) return ""
    const d = new Date(iso.endsWith("Z") || iso.includes("+") ? iso : iso + "Z")
    return d.toLocaleString(state.lang === "uz" ? "uz-UZ" : "ru-RU", {
        day: "2-digit", month: "2-digit", year: "numeric", hour: "2-digit", minute: "2-digit", timeZone: "Asia/Tashkent",
    })
}

function distanceM(lat1, lng1, lat2, lng2) {
    const R = 6371000, rad = (x) => (x * Math.PI) / 180
    const a = Math.sin(rad(lat2 - lat1) / 2) ** 2 +
        Math.cos(rad(lat1)) * Math.cos(rad(lat2)) * Math.sin(rad(lng2 - lng1) / 2) ** 2
    return 2 * R * Math.asin(Math.min(1, Math.sqrt(a)))
}

function formatDistance(m) {
    return m >= 1000 ? t("km", { n: (m / 1000).toFixed(1) }) : t("m", { n: Math.round(m) })
}

function distanceTo(shop) {
    return state.myPos ? distanceM(state.myPos.lat, state.myPos.lng, shop.latitude, shop.longitude) : null
}

// overdue | today | planned | inactive
function visitState(shop) {
    if (shop.status === 2) return "inactive"
    if (!shop.nextVisitOn || shop.nextVisitOn < state.today) return "overdue"
    if (shop.nextVisitOn === state.today) return "today"
    return "planned"
}

function nextVisitText(shop) {
    if (!shop.nextVisitOn) return t("never")
    const diff = daysBetween(state.today, shop.nextVisitOn)
    if (diff < 0) return t("overdue_days", { n: -diff })
    if (diff === 0) return t("due_today")
    return `${formatDate(shop.nextVisitOn)} (${t("in_days", { n: diff })})`
}

function routeUrl(shop) {
    const from = state.myPos ? `${state.myPos.lat.toFixed(6)},${state.myPos.lng.toFixed(6)}` : ""
    return `https://yandex.uz/maps/?rtt=auto&rtext=${from}~${shop.latitude.toFixed(6)},${shop.longitude.toFixed(6)}`
}

// Shrink photos before upload: faster on mobile data.
function resizeImage(file, maxSide = 1280) {
    return new Promise((resolve, reject) => {
        const img = new Image()
        img.onload = () => {
            const scale = Math.min(1, maxSide / Math.max(img.width, img.height))
            const canvas = document.createElement("canvas")
            canvas.width = Math.round(img.width * scale)
            canvas.height = Math.round(img.height * scale)
            canvas.getContext("2d").drawImage(img, 0, 0, canvas.width, canvas.height)
            canvas.toBlob((b) => (b ? resolve(b) : reject()), "image/jpeg", 0.82)
            URL.revokeObjectURL(img.src)
        }
        img.onerror = reject
        img.src = URL.createObjectURL(file)
    })
}

async function uploadPhoto(file) {
    if (!file) return null
    const blob = await resizeImage(file).catch(() => file)
    const fd = new FormData()
    fd.append("file", blob, "photo.jpg")
    const res = await api("POST", "/api/photos", fd)
    return res.id
}

// ---------------------------------------------------------------- language

function applyLanguage() {
    document.documentElement.lang = state.lang
    document.querySelectorAll("[data-i18n]").forEach((el) => (el.textContent = t(el.dataset.i18n)))
    document.querySelectorAll("[data-i18n-placeholder]").forEach((el) => (el.placeholder = t(el.dataset.i18nPlaceholder)))
    $("langToggle").textContent = state.lang === "ru" ? "UZ" : "RU"
    $("topbarTitle").textContent = state.me ? state.me.name || t("app_title") : t("app_title")

    const statusSelect = document.querySelector("#addForm select[name=status]")
    statusSelect.innerHTML = [0, 1, 2].map((s) => `<option value="${s}">${esc(t("status_" + s))}</option>`).join("")
    const everySelect = document.querySelector("#addForm select[name=visitEveryDays]")
    everySelect.innerHTML = [7, 14, 21, 30, 60].map((n) =>
        `<option value="${n}" ${n === 14 ? "selected" : ""}>${esc(t("every_days", { n }))}</option>`).join("")
    document.querySelector("#agentForm select[name=role]").innerHTML =
        `<option value="agent">${esc(t("role_agent"))}</option><option value="manager">${esc(t("role_manager"))}</option>`

    renderChips()
    renderLegend()
    renderCurrentView()
}

async function toggleLanguage() {
    state.lang = state.lang === "ru" ? "uz" : "ru"
    localStorage.setItem("lang", state.lang)
    applyLanguage()
    if (state.me && state.me.id) api("PUT", "/api/me/language", { language: state.lang }).catch(() => {})
}

// ---------------------------------------------------------------- login

function showLogin(message, allowPassword) {
    $("login").hidden = false
    $("loginMessage").textContent = message
    $("passwordForm").hidden = !allowPassword
    $("passwordInput").placeholder = t("password")
    document.querySelector("#passwordForm button").textContent = t("login")
}

async function login() {
    state.options = await api("GET", "/auth/options").catch(() => state.options)

    try {
        state.me = await api("GET", "/api/me")
        return
    } catch { /* not logged in yet */ }

    if (tg) {
        try {
            state.me = await api("POST", "/auth/telegram", { initData: tg.initData })
            return
        } catch (e) {
            if (e.status === 403 && e.data) {
                showLogin(t("no_access", { id: e.data.telegramId }), false)
                return new Promise(() => {}) // stay here
            }
        }
    }

    showLogin(t(state.options.passwordLogin ? "login_or_password" : "login_telegram"), state.options.passwordLogin)
    return new Promise((resolve) => {
        $("passwordForm").addEventListener("submit", async (event) => {
            event.preventDefault()
            try {
                state.me = await api("POST", "/auth/password", { password: $("passwordInput").value })
                $("login").hidden = true
                resolve()
            } catch (e) {
                $("passwordInput").value = ""
                $("loginMessage").textContent = e.status === 429 ? t("too_many") : t("wrong_password")
            }
        })
    })
}

// ---------------------------------------------------------------- data

async function loadShops() {
    const data = await api("GET", "/api/shops")
    state.today = data.today
    state.shops = data.shops
    updateMap()
    if (state.view === "shops") renderShopList()
}

function watchPosition() {
    if (!navigator.geolocation) return
    navigator.geolocation.watchPosition(
        (p) => {
            const first = !state.myPos
            state.myPos = { lat: p.coords.latitude, lng: p.coords.longitude }
            updateMyPlacemark()
            if (first) {
                if (state.view === "today") renderToday()
                if (state.view === "add") showAddLocation()
            }
        },
        () => {},
        { enableHighAccuracy: true, maximumAge: 30000, timeout: 20000 },
    )
}

function getPositionOnce() {
    return new Promise((resolve) => {
        if (!navigator.geolocation) return resolve(state.myPos)
        navigator.geolocation.getCurrentPosition(
            (p) => {
                state.myPos = { lat: p.coords.latitude, lng: p.coords.longitude }
                updateMyPlacemark()
                resolve(state.myPos)
            },
            () => resolve(state.myPos),
            { enableHighAccuracy: true, maximumAge: 10000, timeout: 15000 },
        )
    })
}

// ---------------------------------------------------------------- views

function showView(view) {
    state.view = view
    document.querySelectorAll(".view").forEach((el) => (el.hidden = el.id !== "view-" + view))
    document.querySelectorAll("#tabs button").forEach((b) => b.classList.toggle("active", b.dataset.view === view))
    renderCurrentView()
}

function renderCurrentView() {
    if (!state.today) return
    if (state.view === "map" && map) map.container.fitToViewport()
    if (state.view === "today") renderToday()
    if (state.view === "shops") renderShopList()
    if (state.view === "add") showAddLocation()
    if (state.view === "admin") renderAdmin()
}

const FILTERS = ["all", "overdue", "today", "mine", "inactive"]

function matchesFilter(shop, filter) {
    switch (filter) {
        case "overdue": return visitState(shop) === "overdue"
        case "today": return visitState(shop) === "today"
        case "mine": return state.me && shop.createdById === state.me.id
        case "inactive": return shop.status === 2
        default: return true
    }
}

function renderChips() {
    for (const [elId, key] of [["mapFilters", "mapFilter"], ["shopFilters", "listFilter"]]) {
        $(elId).innerHTML = FILTERS.map((f) =>
            `<button type="button" class="chip ${state[key] === f ? "active" : ""}" data-filter="${f}">${esc(t("filter_" + f))}</button>`).join("")
    }
}

function renderLegend() {
    $("mapLegend").innerHTML = ["overdue", "today", "planned", "inactive"]
        .map((s) => `<span><i class="dot ${s}"></i>${esc(t("legend_" + s))}</span>`).join("")
}

function shopRow(shop, extra = "") {
    const dist = distanceTo(shop)
    const st = visitState(shop)
    return `
        <div class="row" data-shop="${shop.id}">
            <i class="dot ${st}"></i>
            <div class="row-main">
                <div class="row-title">${extra}${esc(shop.name)}</div>
                <div class="row-sub">${esc(nextVisitText(shop))}${dist != null ? " · " + esc(formatDistance(dist)) : ""}</div>
                ${shop.lastComment ? `<div class="row-comment">💬 ${esc(shop.lastComment)}</div>` : ""}
            </div>
            ${shop.primaryPhone ? `<a class="icon-btn" href="tel:${esc(shop.primaryPhone)}" data-stop>📞</a>` : ""}
        </div>`
}

function renderShopList() {
    const q = state.search.trim().toLowerCase()
    const digits = q.replace(/\D/g, "")
    const order = { overdue: 0, today: 1, planned: 2, inactive: 3 }
    const list = state.shops
        .filter((s) => matchesFilter(s, state.listFilter))
        .filter((s) => !q ||
            s.name.toLowerCase().includes(q) ||
            (s.primaryContactName || "").toLowerCase().includes(q) ||
            (s.address || "").toLowerCase().includes(q) ||
            (digits.length >= 3 && (s.primaryPhone || "").replace(/\D/g, "").includes(digits)))
        .sort((a, b) => order[visitState(a)] - order[visitState(b)] || a.name.localeCompare(b.name))
    $("shopList").innerHTML = list.length
        ? list.slice(0, 300).map((s) => shopRow(s)).join("")
        : `<div class="empty">${esc(t("nothing_found"))}</div>`
}

async function renderToday() {
    const pos = state.myPos
    const qs = pos ? `?lat=${pos.lat}&lng=${pos.lng}` : ""
    try {
        const data = await api("GET", "/api/route/today" + qs)
        $("todaySubtitle").textContent = data.shops.length
            ? t("today_count", { n: data.shops.length }) + (pos ? "" : " · " + t("no_gps"))
            : ""
        const btn = $("fullRouteBtn")
        btn.hidden = !data.routeUrl
        if (data.routeUrl) btn.href = data.routeUrl
        $("todayList").innerHTML = data.shops.length
            ? data.shops.map((s, i) => shopRow(s, `<span class="num">${i + 1}</span>`)).join("")
            : `<div class="empty">${esc(t("today_empty"))}</div>`
    } catch (e) {
        if (e.message) toast(e.message, true)
    }
}

// ---------------------------------------------------------------- map

let map = null
let objectManager = null
let myPlacemark = null
let mapDataKey = "" // redraw only when shops or the filter change

const STATE_COLORS = { overdue: "#e53935", today: "#fb8c00", planned: "#2e7d32", inactive: "#9e9e9e" }

// Pin icons: a coloured drop with a white shop sign. Image icons are the fastest kind in Yandex Maps.
const ICONS = Object.fromEntries(Object.entries(STATE_COLORS).map(([state, color]) => {
    const svg = `<svg xmlns="http://www.w3.org/2000/svg" width="34" height="44" viewBox="0 0 34 44">
        <path d="M17 42c-1-1.6-15-16.6-15-25A15 15 0 0 1 32 17c0 9.4-14 24.4-15 26z" fill="${color}" stroke="#fff" stroke-width="2.5"/>
        <circle cx="17" cy="17" r="10" fill="#fff"/>
        <path d="M10.5 13.2h13l-1.2-3.2h-10.6z M11 14.6h12v1.2c0 1.2-1 2-2 2s-2-.8-2-2c0 1.2-1 2-2 2s-2-.8-2-2c0 1.2-1 2-2 2s-2-.8-2-2z M12 18.6h10v5.4h-3.4v-3.4h-3.2v3.4H12z" fill="${color}"/>
    </svg>`
    return [state, "data:image/svg+xml;charset=utf-8," + encodeURIComponent(svg)]
}))

function loadYandexMaps() {
    return new Promise((resolve, reject) => {
        const s = document.createElement("script")
        const key = state.options.yandexMapsApiKey ? `&apikey=${encodeURIComponent(state.options.yandexMapsApiKey)}` : ""
        s.src = `https://api-maps.yandex.ru/2.1/?lang=${state.lang === "uz" ? "uz_UZ" : "ru_RU"}${key}`
        s.onload = () => window.ymaps.ready(resolve)
        s.onerror = reject
        document.head.appendChild(s)
    })
}

async function initMap() {
    try {
        await loadYandexMaps()
    } catch {
        toast("Yandex Maps: " + t("error_network"), true)
        return
    }
    map = new ymaps.Map("map", { center: [41.31, 69.28], zoom: 11, controls: ["zoomControl", "geolocationControl"] }, {
        suppressMapOpenBlock: true,
        yandexMapDisablePoiInteractivity: true, // no Yandex POI popups competing with our pins
        avoidFractionalZoom: false, // smooth pinch zoom
    })
    objectManager = new ymaps.ObjectManager({
        clusterize: true,
        gridSize: 96, // bigger cells = fewer objects to draw while zooming
        clusterIconLayout: "default#pieChart", // cluster shows the share of red / orange / green shops
        clusterIconPieChartRadius: 22,
        clusterIconPieChartCoreRadius: 15,
        clusterIconPieChartStrokeWidth: 2,
        clusterDisableClickZoom: false,
        clusterHideIconOnBalloonOpen: false,
        geoObjectOpenBalloonOnClick: false,
        clusterOpenBalloonOnClick: false,
        hasHint: true,
    })
    objectManager.objects.events.add("click", (e) => openShop(e.get("objectId")))
    map.geoObjects.add(objectManager)
    updateMap(true)
    updateMyPlacemark()
}

function updateMap(fit = false) {
    if (!objectManager) return
    const shops = state.shops.filter((s) => matchesFilter(s, state.mapFilter))
    const key = state.mapFilter + "|" + state.today + "|" +
        shops.map((s) => `${s.id}:${s.latitude}:${s.longitude}:${visitState(s)}:${s.name}`).join(",")
    if (key === mapDataKey && !fit) return
    mapDataKey = key

    objectManager.removeAll()
    objectManager.add({
        type: "FeatureCollection",
        features: shops.map((s) => {
            const st = visitState(s)
            return {
                type: "Feature",
                id: s.id,
                geometry: { type: "Point", coordinates: [s.latitude, s.longitude] },
                properties: { hintContent: esc(s.name) },
                options: {
                    iconLayout: "default#image",
                    iconImageHref: ICONS[st],
                    iconImageSize: [34, 44],
                    iconImageOffset: [-17, -44],
                    iconColor: STATE_COLORS[st], // used by the cluster pie chart
                },
            }
        }),
    })
    if (fit && shops.length) {
        const b = objectManager.getBounds()
        if (b) map.setBounds(b, { checkZoomRange: true, zoomMargin: 40 })
    }
}

function updateMyPlacemark() {
    if (!map || !state.myPos) return
    const coords = [state.myPos.lat, state.myPos.lng]
    if (!myPlacemark) {
        myPlacemark = new ymaps.Placemark(coords, { hintContent: "📍" }, { preset: "islands#geolocationIcon", iconColor: "#1e88e5", zIndex: 1000 })
        map.geoObjects.add(myPlacemark)
    } else {
        myPlacemark.geometry.setCoordinates(coords)
    }
}

// ---------------------------------------------------------------- sheet (shop card, forms)

function openSheet(html) {
    $("sheetBody").innerHTML = html
    $("sheet").hidden = false
    $("sheetBackdrop").hidden = false
    $("sheet").scrollTop = 0
    if (tg) tg.BackButton.show()
}

function closeSheet() {
    $("sheet").hidden = true
    $("sheetBackdrop").hidden = true
    if (tg) tg.BackButton.hide()
}

let currentShop = null

async function openShop(id) {
    try {
        currentShop = await api("GET", `/api/shops/${id}`)
    } catch (e) {
        return toast(e.message, true)
    }
    renderShopSheet()
}

function renderShopSheet() {
    const { shop, contacts, visits } = currentShop
    const st = visitState(shop)
    const dist = distanceTo(shop)
    openSheet(`
        <div class="card-head">
            <h2>${esc(shop.name)}</h2>
            <span class="badge s${shop.status}">${esc(t("status_" + shop.status))}</span>
        </div>
        ${shop.photoUrl ? `<img class="shop-photo" src="${esc(shop.photoUrl)}" alt="" loading="lazy">` : ""}
        ${shop.address ? `<div class="muted">📍 ${esc(shop.address)}</div>` : ""}
        ${dist != null ? `<div class="muted">↔ ${esc(formatDistance(dist))}</div>` : ""}

        <div class="actions">
            <button class="btn primary" data-action="checkin">${esc(t("check_in"))}</button>
            <button class="btn" data-action="route">${esc(t("route"))}</button>
        </div>

        <div class="facts">
            <div><span>${esc(t("next_visit"))}</span><b class="state-${st}">${esc(nextVisitText(shop))}</b></div>
            <div><span>${esc(t("last_visit"))}</span><b>${shop.lastVisitAt ? esc(formatDateTime(shop.lastVisitAt)) : esc(t("never"))}</b></div>
            <div><span>${esc(t("visit_every"))}</span><b>${esc(t("every_days", { n: shop.visitEveryDays }))}</b></div>
            <div><span>${esc(t("found_by"))}</span><b>${esc(shop.createdByName || "—")}<br><small class="muted">${esc(formatDate(shop.createdAt))}</small></b></div>
        </div>

        ${shop.lastComment ? `<div class="note"><span>${esc(t("last_comment"))}</span>${esc(shop.lastComment)}</div>` : ""}
        ${shop.notes ? `<div class="note"><span>${esc(t("notes"))}</span>${esc(shop.notes)}</div>` : ""}

        <div class="section-head">
            <h3>${esc(t("contacts"))}</h3>
            <button class="btn small" data-action="add-contact">${esc(t("add_contact"))}</button>
        </div>
        ${contacts.map((c) => `
            <div class="row">
                <div class="row-main" data-action="edit-contact" data-contact="${c.id}">
                    <div class="row-title">${esc(c.name || c.phone)} ${c.isPrimary ? `<small class="tag">${esc(t("primary"))}</small>` : ""}</div>
                    <div class="row-sub">${[c.name ? c.phone : "", c.position || ""].filter(Boolean).map(esc).join(" · ")}</div>
                </div>
                <a class="icon-btn" href="tel:${esc(c.phone)}">📞</a>
            </div>`).join("")}

        <h3>${esc(t("visits"))}</h3>
        ${visits.length ? visits.map((v) => `
            <div class="visit">
                <div class="visit-head">
                    <b>${esc(t("outcome_" + v.outcome))}</b>
                    <span class="muted">${esc(formatDateTime(v.visitedAt))}</span>
                </div>
                <div class="muted">${esc(v.agentName || "")}${v.distanceM != null && v.distanceM > 200 ? " · " + esc(t("far_away", { n: v.distanceM })) : ""}</div>
                ${v.comment ? `<div>${esc(v.comment)}</div>` : ""}
                ${v.photoUrl ? `<img class="visit-photo" src="${esc(v.photoUrl)}" alt="" loading="lazy">` : ""}
            </div>`).join("") : `<div class="empty">${esc(t("no_visits"))}</div>`}

        <div class="actions">
            <button class="btn" data-action="edit-shop">${esc(t("edit"))}</button>
            ${state.me.role === "manager" ? `<button class="btn danger" data-action="delete-shop">${esc(t("delete"))}</button>` : ""}
        </div>
    `)
}

function renderCheckInForm() {
    const shop = currentShop.shop
    const nextDefault = addDays(state.today, shop.visitEveryDays)
    const outcomes = ["visited", "order", "no_one", "closed", "refused"]
    openSheet(`
        <h2>${esc(shop.name)}</h2>
        <form class="form" id="checkInForm">
            <span class="label">${esc(t("outcome"))}</span>
            <div class="chips wrap">
                ${outcomes.map((o, i) => `
                    <label class="chip radio"><input type="radio" name="outcome" value="${o}" ${i === 0 ? "checked" : ""}>${esc(t("outcome_" + o))}</label>`).join("")}
            </div>
            <label><span>${esc(t("comment"))}</span><textarea name="comment" rows="3" maxlength="2000"></textarea></label>
            <label><span>${esc(t("next_visit_date"))}</span>
                <input type="date" name="nextVisitOn" value="${nextDefault}" min="${state.today}"></label>
            <label><span>${esc(t("photo"))}</span><input type="file" name="photo" accept="image/*" capture="environment"></label>
            <button class="btn primary block" type="submit">${esc(t("save"))}</button>
        </form>`)

    $("checkInForm").addEventListener("submit", async (event) => {
        event.preventDefault()
        const form = event.target
        const btn = form.querySelector("button[type=submit]")
        btn.disabled = true
        btn.textContent = t("saving")
        try {
            const [pos, photoId] = await Promise.all([getPositionOnce(), uploadPhoto(form.photo.files[0])])
            await api("POST", `/api/shops/${shop.id}/visits`, {
                latitude: pos ? pos.lat : null,
                longitude: pos ? pos.lng : null,
                outcome: form.outcome.value,
                comment: form.comment.value,
                nextVisitOn: form.nextVisitOn.value || null,
                photoId,
            })
            haptic()
            toast(t("check_in_saved"))
            await loadShops()
            await openShop(shop.id)
            if (state.view === "today") renderToday()
        } catch (e) {
            btn.disabled = false
            btn.textContent = t("save")
            toast(e.message, true)
        }
    })
}

async function renderEditShopForm() {
    const shop = currentShop.shop
    openSheet(`
        <h2>${esc(t("edit"))}</h2>
        <form class="form" id="editShopForm">
            <label><span>${esc(t("shop_name"))}</span><input name="name" required minlength="2" maxlength="200" value="${esc(shop.name)}"></label>
            <label><span>${esc(t("address"))}</span><input name="address" maxlength="300" value="${esc(shop.address || "")}"></label>
            <label><span>${esc(t("status"))}</span><select name="status">
                ${[0, 1, 2].map((s) => `<option value="${s}" ${s === shop.status ? "selected" : ""}>${esc(t("status_" + s))}</option>`).join("")}
            </select></label>
            <label><span>${esc(t("notes"))}</span><textarea name="notes" rows="3" maxlength="2000">${esc(shop.notes || "")}</textarea></label>
            <label><span>${esc(t("visit_every"))}</span><input name="visitEveryDays" type="number" min="1" max="365" value="${shop.visitEveryDays}"></label>
            <label><span>${esc(t("next_visit_date"))}</span><input name="nextVisitOn" type="date" value="${shop.nextVisitOn || ""}"></label>
            <label class="check"><input type="checkbox" name="moveHere"> ${esc(t("use_my_location"))}</label>
            <button class="btn primary block" type="submit">${esc(t("save"))}</button>
        </form>`)

    $("editShopForm").addEventListener("submit", async (event) => {
        event.preventDefault()
        const f = event.target
        let pos = null
        if (f.moveHere.checked) {
            pos = await getPositionOnce()
            if (!pos) return toast(t("err_location"), true)
        }
        try {
            await api("PUT", `/api/shops/${shop.id}`, {
                name: f.name.value,
                address: f.address.value,
                status: Number(f.status.value),
                notes: f.notes.value,
                visitEveryDays: Number(f.visitEveryDays.value),
                nextVisitOn: f.nextVisitOn.value || null,
                latitude: pos ? pos.lat : null,
                longitude: pos ? pos.lng : null,
            })
            haptic()
            toast(t("saved"))
            await loadShops()
            await openShop(shop.id)
        } catch (e) {
            toast(e.message, true)
        }
    })
}

function renderContactForm(contact) {
    const shop = currentShop.shop
    openSheet(`
        <h2>${esc(shop.name)}</h2>
        <form class="form" id="contactForm">
            <label><span>${esc(t("contact_name"))}</span><input name="name" maxlength="100" value="${esc(contact ? contact.name || "" : "")}"></label>
            <label><span>${esc(t("contact_position"))}</span><input name="position" maxlength="100" placeholder="${esc(t("position_hint"))}" value="${esc(contact ? contact.position || "" : "")}"></label>
            <label><span>${esc(t("phone"))}</span><input name="phone" type="tel" required value="${esc(contact ? contact.phone : "")}" placeholder="90 123 45 67"></label>
            <label class="check"><input type="checkbox" name="isPrimary" ${contact && contact.isPrimary ? "checked" : ""}> ${esc(t("primary"))}</label>
            <button class="btn primary block" type="submit">${esc(t("save"))}</button>
            ${contact ? `<button class="btn danger block" type="button" id="deleteContactBtn">${esc(t("delete"))}</button>` : ""}
        </form>`)

    $("contactForm").addEventListener("submit", async (event) => {
        event.preventDefault()
        const f = event.target
        const body = { name: f.name.value, position: f.position.value, phone: f.phone.value, isPrimary: f.isPrimary.checked }
        try {
            if (contact) await api("PUT", `/api/shops/${shop.id}/contacts/${contact.id}`, body)
            else await api("POST", `/api/shops/${shop.id}/contacts`, body)
            haptic()
            await loadShops()
            await openShop(shop.id)
        } catch (e) {
            toast(e.message, true)
        }
    })
    if (contact) {
        $("deleteContactBtn").addEventListener("click", async () => {
            try {
                await api("DELETE", `/api/shops/${shop.id}/contacts/${contact.id}`)
                await loadShops()
                await openShop(shop.id)
            } catch (e) {
                toast(e.message, true)
            }
        })
    }
}

function confirmAsync(message) {
    return new Promise((resolve) => (tg && tg.showConfirm ? tg.showConfirm(message, resolve) : resolve(window.confirm(message))))
}

async function onSheetClick(event) {
    const el = event.target.closest("[data-action]")
    if (!el || !currentShop) return
    const shop = currentShop.shop
    switch (el.dataset.action) {
        case "checkin": return renderCheckInForm()
        case "route": return openLink(routeUrl(shop))
        case "edit-shop": return renderEditShopForm()
        case "add-contact": return renderContactForm(null)
        case "edit-contact":
            return renderContactForm(currentShop.contacts.find((c) => c.id === Number(el.dataset.contact)))
        case "delete-shop":
            if (!(await confirmAsync(t("delete_confirm")))) return
            try {
                await api("DELETE", `/api/admin/shops/${shop.id}`)
                closeSheet()
                await loadShops()
            } catch (e) {
                toast(e.message, true)
            }
    }
}

// ---------------------------------------------------------------- add shop

function showAddLocation() {
    const p = state.myPos
    $("addLocation").textContent = p ? t("location_set", { lat: p.lat.toFixed(5), lng: p.lng.toFixed(5) }) : t("location_unknown")
}

async function submitAddForm(event, force = false) {
    if (event) event.preventDefault()
    const f = $("addForm")
    const btn = f.querySelector("button[type=submit]")
    const pos = state.myPos || (await getPositionOnce())
    if (!pos) return toast(t("err_location"), true)

    btn.disabled = true
    btn.textContent = t("saving")
    try {
        const photoId = await uploadPhoto(f.photo.files[0])
        const res = await api("POST", "/api/shops", {
            name: f.name.value,
            latitude: pos.lat,
            longitude: pos.lng,
            address: f.address.value,
            status: Number(f.status.value),
            notes: f.notes.value,
            visitEveryDays: Number(f.visitEveryDays.value),
            photoId,
            contact: f.phone.value ? { name: f.contactName.value, position: f.contactPosition.value, phone: f.phone.value, isPrimary: true } : null,
            force,
        })
        haptic()
        toast(t("saved"))
        f.reset()
        applyLanguage()
        $("addDuplicates").hidden = true
        await loadShops()
        await openShop(res.id)
    } catch (e) {
        if (e.status === 409 && e.data && e.data.duplicates) {
            haptic("warning")
            $("addDuplicates").hidden = false
            $("addDuplicates").innerHTML = `
                <b>${esc(t("duplicates_found"))}</b>
                ${e.data.duplicates.map((s) => shopRow(s)).join("")}
                <button type="button" class="btn block" id="saveAnywayBtn">${esc(t("save_anyway"))}</button>`
            $("saveAnywayBtn").addEventListener("click", () => submitAddForm(null, true))
        } else {
            toast(e.message, true)
        }
    } finally {
        btn.disabled = false
        btn.textContent = t("save")
    }
}

// ---------------------------------------------------------------- manager

async function renderAdmin() {
    if (state.me.role !== "manager") return
    try {
        const [stats, agents] = await Promise.all([api("GET", "/api/admin/stats"), api("GET", "/api/admin/agents")])
        state.agents = agents
        $("statsTable").innerHTML = `
            <tr><th>${esc(t("stats_agent"))}</th><th>${esc(t("stats_today"))}</th><th>${esc(t("stats_week"))}</th>
                <th>${esc(t("stats_found"))}</th><th>${esc(t("stats_found_week"))}</th></tr>
            ${stats.agents.map((a) => `
                <tr><td>${esc(a.name || a.telegramId)}</td><td>${a.visitsToday}</td><td>${a.visits7Days}</td>
                    <td>${a.shopsFound}</td><td>${a.shopsFound7Days}</td></tr>`).join("")}`
        $("agentList").innerHTML = agents.map((a) => `
            <div class="row">
                <div class="row-main">
                    <div class="row-title">${esc(a.name || "—")} <small class="tag">${esc(t("role_" + a.role))}</small></div>
                    <div class="row-sub">ID ${a.telegramId}${a.phone ? " · " + esc(a.phone) : ""} · ${esc(t(a.active ? "active" : "inactive"))}</div>
                </div>
                <button class="btn small" data-toggle-agent="${a.telegramId}">${esc(t(a.active ? "disable" : "enable"))}</button>
            </div>`).join("")
    } catch (e) {
        toast(e.message, true)
    }
}

async function onAgentListClick(event) {
    const btn = event.target.closest("[data-toggle-agent]")
    if (!btn) return
    const a = state.agents.find((x) => x.telegramId === Number(btn.dataset.toggleAgent))
    try {
        await api("POST", "/api/admin/agents", { telegramId: a.telegramId, name: a.name, phone: a.phone, role: a.role, active: !a.active })
        renderAdmin()
    } catch (e) {
        toast(e.message, true)
    }
}

async function submitAgentForm(event) {
    event.preventDefault()
    const f = event.target
    try {
        await api("POST", "/api/admin/agents", {
            telegramId: Number(f.telegramId.value), name: f.name.value, phone: f.phone.value, role: f.role.value, active: true,
        })
        f.reset()
        applyLanguage()
        haptic()
        renderAdmin()
    } catch (e) {
        toast(e.message, true)
    }
}

// ---------------------------------------------------------------- start

function bindEvents() {
    $("tabs").addEventListener("click", (e) => {
        const b = e.target.closest("button[data-view]")
        if (b) showView(b.dataset.view)
    })
    $("langToggle").addEventListener("click", toggleLanguage)
    $("mapFilters").addEventListener("click", (e) => {
        const c = e.target.closest("[data-filter]")
        if (!c) return
        state.mapFilter = c.dataset.filter
        renderChips()
        updateMap(true)
    })
    $("shopFilters").addEventListener("click", (e) => {
        const c = e.target.closest("[data-filter]")
        if (!c) return
        state.listFilter = c.dataset.filter
        renderChips()
        renderShopList()
    })
    let searchTimer = null
    $("shopSearch").addEventListener("input", (e) => {
        clearTimeout(searchTimer)
        searchTimer = setTimeout(() => {
            state.search = e.target.value
            renderShopList()
        }, 150)
    })
    // Tap a row → shop card (but let the phone link work on its own).
    document.addEventListener("click", (e) => {
        if (e.target.closest("[data-stop]")) return
        const row = e.target.closest("[data-shop]")
        if (row) openShop(Number(row.dataset.shop))
    })
    $("sheetBody").addEventListener("click", onSheetClick)
    $("sheetClose").addEventListener("click", closeSheet)
    $("sheetBackdrop").addEventListener("click", closeSheet)
    if (tg) tg.BackButton.onClick(closeSheet)
    $("addForm").addEventListener("submit", submitAddForm)
    $("addLocateBtn").addEventListener("click", async () => {
        await getPositionOnce()
        showAddLocation()
    })
    $("agentForm").addEventListener("submit", submitAgentForm)
    $("agentList").addEventListener("click", onAgentListClick)
    $("logoutBtn").addEventListener("click", async () => {
        await api("POST", "/auth/logout").catch(() => {})
        window.location.reload()
    })
    // Refresh when the agent returns to the app, and every minute while it is open.
    document.addEventListener("visibilitychange", () => {
        if (!document.hidden && state.me) loadShops().catch(() => {})
    })
    setInterval(() => {
        if (!document.hidden && state.me) loadShops().catch(() => {})
    }, 60000)
}

async function start() {
    if (tg) {
        tg.ready()
        tg.expand()
        // Without this, dragging the map down in Telegram pulls the whole app down instead of moving the map.
        if (tg.disableVerticalSwipes) tg.disableVerticalSwipes()
    }
    state.lang = localStorage.getItem("lang") || (tg && tg.initDataUnsafe.user && tg.initDataUnsafe.user.language_code === "uz" ? "uz" : "ru")
    bindEvents()
    await login()
    if (state.me.language && state.me.id) state.lang = state.me.language
    $("login").hidden = true
    $("app").hidden = false
    $("adminTab").hidden = state.me.role !== "manager"
    applyLanguage()
    showView("map")
    watchPosition()
    await loadShops().catch((e) => toast(e.message, true))
    initMap()
    renderCurrentView()
}

start()
