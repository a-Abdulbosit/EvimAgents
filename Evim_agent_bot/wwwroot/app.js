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
    addPhoto: null, // File picked in the add-shop form
    visitPhoto: null, // File taken for the check-in being filled in
    addPos: null, // place picked on the map for a new shop
    selecting: false, // manager: choosing shops to delete
    selected: new Set(),
    zones: [], // day zones: { id, name, weekday, polygon: [[lng, lat], ...] }
    prio: "", // filter: "" | "A" | "B" | "C"
    zone: "", // filter: "" | zone id | "none" (outside all zones)
    sort: "urgency", // list order: urgency | distance | name | priority
    queueCount: 0, // check-ins saved on the phone, waiting for internet
    offline: false, // last request to the server failed for lack of network
}

// Small line icons (stroke uses currentColor).
const IC = {
    check: '<svg class="ic" viewBox="0 0 24 24"><path d="m5 12 5 5 9-10"/></svg>',
    route: '<svg class="ic" viewBox="0 0 24 24"><path d="M12 2 4 21l8-4 8 4z"/></svg>',
    phone: '<svg class="ic" viewBox="0 0 24 24"><path d="M5 4h4l2 5-2.5 1.5a11 11 0 0 0 5 5L15 13l5 2v4a2 2 0 0 1-2 2A16 16 0 0 1 3 6a2 2 0 0 1 2-2z"/></svg>',
    edit: '<svg class="ic" viewBox="0 0 24 24"><path d="M4 20h4L19 9l-4-4L4 16z"/><path d="m14 6 4 4"/></svg>',
    trash: '<svg class="ic" viewBox="0 0 24 24"><path d="M4 7h16M9 7V4h6v3M6 7l1 13h10l1-13"/></svg>',
    pin: '<svg class="ic" viewBox="0 0 24 24"><path d="M12 21s-7-6.5-7-12a7 7 0 0 1 14 0c0 5.5-7 12-7 12z"/><circle cx="12" cy="9" r="2.5"/></svg>',
    camera: '<svg class="ic" viewBox="0 0 24 24"><path d="M4 8h3l2-3h6l2 3h3v11H4z"/><circle cx="12" cy="13" r="3.5"/></svg>',
    plus: '<svg class="ic" viewBox="0 0 24 24"><path d="M12 5v14M5 12h14"/></svg>',
    shop: '<svg class="ic" viewBox="0 0 24 24"><path d="M4 9 5.5 4h13L20 9"/><path d="M4 9c0 1.7 1.3 3 3 3s2.7-1.3 2.7-3c0 1.7 1.2 3 2.3 3s2.3-1.3 2.3-3c0 1.7 1.3 3 2.7 3s3-1.3 3-3"/><path d="M5 12v8h14v-8"/></svg>',
    clock: '<svg class="ic" viewBox="0 0 24 24"><circle cx="12" cy="12" r="9"/><path d="M12 7v5l3 2"/></svg>',
    eye_off: '<svg class="ic" viewBox="0 0 24 24"><circle cx="12" cy="12" r="9"/><path d="m6 6 12 12"/></svg>',
    flag: '<svg class="ic" viewBox="0 0 24 24"><path d="M5 21V4h11l-1.5 4L16 12H5"/></svg>',
    funnel: '<svg class="ic" viewBox="0 0 24 24"><path d="M4 5h16l-6 7.5V19l-4 1v-7.5z"/></svg>',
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

// timeoutMs: give up on a hanging request (weak mobile internet) and treat it as "no network".
async function api(method, url, body, timeoutMs) {
    const init = { method, headers: {} }
    if (timeoutMs) {
        const ctrl = new AbortController()
        setTimeout(() => ctrl.abort(), timeoutMs)
        init.signal = ctrl.signal
    }
    if (body instanceof FormData) init.body = body
    else if (body !== undefined) {
        init.headers["Content-Type"] = "application/json"
        init.body = JSON.stringify(body)
    }
    let res
    try {
        res = await fetch(url, init)
    } catch {
        setOffline(true)
        throw { status: 0, message: t("error_network") }
    }
    setOffline(false)
    if (res.status === 401 && state.me) {
        window.location.reload() // session ended: log in again
        throw { status: 401 }
    }
    const text = await res.text().catch(() => "")
    let data = null
    try {
        data = text ? JSON.parse(text) : null
    } catch {
        // Not JSON: an error page from the web server (e.g. 502 while the app restarts).
        if (res.ok) throw { status: res.status, message: t("error") }
    }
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

function uuid() {
    if (crypto.randomUUID) return crypto.randomUUID()
    return "10000000-1000-4000-8000-100000000000".replace(/[018]/g, (c) =>
        (c ^ (crypto.getRandomValues(new Uint8Array(1))[0] & (15 >> (c / 4)))).toString(16))
}

const prioBadge = (shop) => `<span class="prio p${shop.priority}">${shop.priority}</span>`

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
    return d.toLocaleString("ru-RU", {
        day: "2-digit", month: "2-digit", year: "numeric", hour: "2-digit", minute: "2-digit", timeZone: "Asia/Tashkent",
    })
}

// Date (yyyy-mm-dd) in Tashkent (UTC+5, no daylight saving) of a UTC timestamp.
function tashkentDate(iso) {
    if (!iso) return null
    const d = new Date(iso.endsWith("Z") || iso.includes("+") ? iso : iso + "Z")
    return new Date(d.getTime() + 5 * 3600000).toISOString().slice(0, 10)
}

function visitedToday(shop) {
    return tashkentDate(shop.lastVisitAt) === state.today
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
    document.querySelectorAll("[data-i18n-placeholder]").forEach((el) => {
        el.placeholder = t(el.dataset.i18nPlaceholder)
        if (!el.closest("label")) el.setAttribute("aria-label", el.placeholder) // no visible label: screen readers read this
    })
    document.querySelectorAll("[data-i18n-label]").forEach((el) => el.setAttribute("aria-label", t(el.dataset.i18nLabel)))
    $("langToggle").textContent = state.lang === "ru" ? "UZ" : "RU"
    $("topbarTitle").textContent = state.me && state.me.name ? t("hello", { name: state.me.name }) : t("app_title")

    const statusSelect = document.querySelector("#addForm select[name=status]")
    statusSelect.innerHTML = [0, 1, 2].map((s) => `<option value="${s}">${esc(t("status_" + s))}</option>`).join("")
    const everySelect = document.querySelector("#addForm select[name=visitEveryDays]")
    everySelect.innerHTML = [7, 14, 21, 30, 60].map((n) =>
        `<option value="${n}" ${n === 14 ? "selected" : ""}>${esc(t("every_days", { n }))}</option>`).join("")
    document.querySelector("#addForm select[name=priority]").innerHTML = ["A", "B", "C"].map((p) =>
        `<option value="${p}" ${p === "B" ? "selected" : ""}>${esc(t("prio_" + p))}</option>`).join("")
    document.querySelector("#agentForm select[name=role]").innerHTML =
        `<option value="agent">${esc(t("role_agent"))}</option><option value="manager">${esc(t("role_manager"))}</option>`

    renderChips()
    renderFilterRow()
    renderSyncPill()
    renderLegend()
    if (state.today) updateMapPill()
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
    await loginOnline()
    try { localStorage.setItem("cache_me", JSON.stringify(state.me)) } catch { /* storage full */ }
}

async function loginOnline() {
    state.options = await api("GET", "/auth/options").catch(() => state.options)

    // No internet: open with the saved user and data; the server checks access again when online.
    const offlineMe = () => {
        const me = JSON.parse(localStorage.getItem("cache_me") || "null")
        const tgId = tg && tg.initDataUnsafe.user ? tg.initDataUnsafe.user.id : null
        return me && (!tg || me.id === tgId) ? me : null
    }

    const tgUserId = tg && tg.initDataUnsafe.user ? tg.initDataUnsafe.user.id : null
    try {
        const me = await api("GET", "/api/me")
        // In Telegram the session must belong to the account that opened the app (one phone, two accounts).
        if (!tg || me.id === tgUserId) {
            state.me = me
            return
        }
    } catch (e) {
        if (e.status === 0 && offlineMe()) {
            state.me = offlineMe()
            return
        }
    }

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
    let data
    try {
        data = await api("GET", "/api/shops")
        try { localStorage.setItem("cache_shops", JSON.stringify(data)) } catch { /* storage full */ }
    } catch (e) {
        // No internet: keep what we have, or show the copy saved last time.
        if (e.status !== 0) throw e
        if (state.shops.length) return
        const cached = JSON.parse(localStorage.getItem("cache_shops") || "null")
        if (!cached) throw e
        data = { ...cached, today: [cached.today, tashkentDate(new Date().toISOString())].sort()[1] }
        toast(t("offline_data"))
    }
    state.today = data.today
    state.shops = data.shops
    await applyQueuedVisits()
    markShopZones()
    updateMap()
    updateMapPill()
    if (state.view === "shops") renderShopList()
    if (state.view === "today") renderSummary()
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
            { enableHighAccuracy: true, maximumAge: 10000, timeout: 10000 },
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
    if (state.view === "map" && map) map.resize()
    if (state.view === "today") renderToday()
    if (state.view === "shops") renderShopList()
    if (state.view === "add") showAddLocation()
    if (state.view === "admin") renderAdmin()
}

const FILTERS = ["all", "overdue", "today", "visited", "never", "inactive"]

function matchesFilter(shop, filter) {
    switch (filter) {
        case "overdue": return visitState(shop) === "overdue"
        case "today": return visitState(shop) === "today"
        case "due": return ["overdue", "today"].includes(visitState(shop))
        case "visited": return visitedToday(shop)
        case "never": return !shop.lastVisitAt && shop.status !== 2
        case "inactive": return shop.status === 2
        default: return true
    }
}

// ---------------------------------------------------------------- priority / district filters

// Which zones (districts) each shop is in: for the district filter and search.
function markShopZones() {
    for (const s of state.shops)
        s._zones = state.zones.filter((z) => pointInPolygon(s.latitude, s.longitude, z.polygon)).map((z) => z.id)
}

// Priority and district apply to both the list and the map.
function matchesExtra(shop) {
    if (state.prio && shop.priority !== state.prio) return false
    if (state.zone === "none") return !(shop._zones || []).length
    if (state.zone) return (shop._zones || []).includes(Number(state.zone))
    return true
}

const filtersOn = () => !!(state.prio || state.zone)

function filterOptions() {
    return {
        prio: [["", t("f_prio_all")], ...["A", "B", "C"].map((p) => [p, t("prio_" + p)])],
        zone: [["", t("f_zone_all")], ...state.zones.map((z) => [String(z.id), z.name]), ...(state.zones.length ? [["none", t("f_zone_none")]] : [])],
        sort: ["urgency", "distance", "priority", "name"].map((s) => [s, t("sort_" + s)]),
    }
}

function renderFilterRow() {
    const o = filterOptions()
    const names = { prio: "priority", zone: "district", sort: "sort" }
    const sel = (name, list) => `<select data-f="${name}" aria-label="${esc(t(names[name]))}" class="${name !== "sort" && state[name] ? "on" : ""}">${list.map(([v, label]) =>
        `<option value="${esc(v)}" ${String(state[name]) === v ? "selected" : ""}>${esc(label)}</option>`).join("")}</select>`
    $("shopFilterRow").innerHTML = sel("prio", o.prio) + (state.zones.length ? sel("zone", o.zone) : "") + sel("sort", o.sort)
    const btn = document.querySelector(".map-filter-btn")
    if (btn) btn.classList.toggle("on", filtersOn())
}

function setFilter(name, value) {
    state[name] = value
    if (name === "zone" && value && value !== "none" && !state.zones.some((z) => String(z.id) === value)) state.zone = ""
    renderFilterRow()
    renderShopList()
    updateMap(true)
}

// Map: the funnel button opens the same filters in a sheet.
function openMapFilters() {
    const o = filterOptions()
    const group = (name, list) => `<div class="filter-group"><span class="label">${esc(t(name === "prio" ? "priority" : "district"))}</span>
        <div class="chips wrap">${list.map(([v, label]) =>
            `<button type="button" class="chip ${String(state[name]) === v ? "active" : ""}" data-mf="${name}" data-v="${esc(v)}">${esc(label)}</button>`).join("")}</div></div>`
    const count = () => state.shops.filter((s) => matchesFilter(s, state.mapFilter) && matchesExtra(s)).length
    openSheet(`<h2>${esc(t("filters"))}</h2>${group("prio", o.prio)}${state.zones.length ? group("zone", o.zone) : ""}
        <div class="actions"><button class="btn" type="button" id="mfReset">${esc(t("filter_reset"))}</button>
        <button class="btn primary" type="button" id="mfDone">${esc(t("show_n", { n: count() }))}</button></div>`)
    $("sheetBody").querySelectorAll("[data-mf]").forEach((b) => b.addEventListener("click", () => {
        setFilter(b.dataset.mf, b.dataset.v)
        openMapFilters()
    }))
    $("mfReset").addEventListener("click", () => {
        state.prio = ""
        setFilter("zone", "")
        openMapFilters()
    })
    $("mfDone").addEventListener("click", closeSheet)
}

function filterButton() {
    const div = document.createElement("div")
    div.className = "maplibregl-ctrl maplibregl-ctrl-group"
    div.innerHTML = `<button type="button" class="locate-btn filter-btn map-filter-btn ${filtersOn() ? "on" : ""}" aria-label="${esc(t("filters"))}">${IC.funnel}</button>`
    div.firstElementChild.addEventListener("click", openMapFilters)
    return { onAdd: () => div, onRemove: () => div.remove() }
}

function renderChips() {
    for (const [elId, key] of [["mapFilters", "mapFilter"], ["shopFilters", "listFilter"]]) {
        $(elId).innerHTML = FILTERS.map((f) =>
            `<button type="button" class="chip ${state[key] === f ? "active" : ""}" data-filter="${f}">${esc(t("filter_" + f))}</button>`).join("")
    }
}

function counts() {
    let visited = 0, left = 0, never = 0, inactive = 0
    for (const s of state.shops) {
        if (visitedToday(s)) visited++
        const st = visitState(s)
        if (st === "inactive") inactive++
        else if (st === "overdue" || st === "today") left++
        if (!s.lastVisitAt && s.status !== 2) never++
    }
    return { visited, left, never, inactive, total: state.shops.length }
}

// Agent's day at a glance; a tap opens the matching list.
function renderSummary() {
    const c = counts()
    const card = (key, filter, n, cls, icon) =>
        `<button type="button" class="sum-card ${cls}" data-sum-filter="${filter}">
            <span class="sum-ic">${icon}</span><b>${n}</b><span>${esc(t(key))}</span></button>`
    $("summary").innerHTML =
        card("sum_visited", "visited", c.visited, "green", IC.check) +
        card("sum_left", "due", c.left, "orange", IC.clock) +
        card("sum_never", "never", c.never, "red", IC.flag) +
        card("sum_inactive", "inactive", c.inactive, "gray", IC.eye_off) +
        `<div class="sum-total muted">${esc(t("sum_total", { n: c.total }))}</div>`
}

function updateMapPill() {
    const c = counts()
    $("mapPill").hidden = !state.today
    $("mapPill").innerHTML = `${IC.check}<span>${esc(t("map_today", { done: c.visited, left: c.left }))}</span>`
}

function renderLegend() {
    $("mapLegend").innerHTML = ["overdue", "today", "planned", "inactive"]
        .map((s) => `<span><i class="dot ${s}"></i>${esc(t("legend_" + s))}</span>`).join("") +
        `<span class="muted">${esc(t("legend_cluster"))}</span>`
}

function shopRow(shop, extra = "") {
    const dist = distanceTo(shop)
    const st = visitState(shop)
    return `
        <div class="row ${state.selecting && state.selected.has(shop.id) ? "selected" : ""}" ${state.selecting && !extra ? `data-select="${shop.id}"` : `data-shop="${shop.id}"`}>
            ${state.selecting && !extra ? `<span class="check-box">${IC.check}</span>` : ""}
            <span class="avatar ${st}">${visitedToday(shop) ? IC.check : IC.shop}</span>
            <div class="row-main" role="button" tabindex="0" ${state.selecting && !extra ? `aria-pressed="${state.selected.has(shop.id)}"` : ""}>
                <div class="row-title">${extra}${prioBadge(shop)}${esc(shop.name)}</div>
                <div class="row-sub">${esc(nextVisitText(shop))}${dist != null ? " · " + esc(formatDistance(dist)) : ""}</div>
                ${shop.lastComment ? `<div class="row-comment">💬 ${esc(shop.lastComment)}</div>` : ""}
            </div>
            ${shop.primaryPhone ? `<a class="icon-btn" href="tel:${esc(shop.primaryPhone)}" data-stop aria-label="${esc(t("call_to", { phone: shop.primaryPhone }))}">${IC.phone}</a>` : ""}
        </div>`
}

function renderShopList() {
    const q = state.search.trim().toLowerCase()
    const digits = q.replace(/\D/g, "")
    const order = { overdue: 0, today: 1, planned: 2, inactive: 3 }
    const prioRank = { A: 0, B: 1, C: 2 }
    // Search by district too: typing "Чиланзар" finds the shops inside that zone.
    const zoneHits = q.length >= 3 ? state.zones.filter((z) => z.name.toLowerCase().includes(q)).map((z) => z.id) : []
    const byName = (a, b) => a.name.localeCompare(b.name)
    const byUrgency = (a, b) => order[visitState(a)] - order[visitState(b)]
    const dist = (s) => distanceTo(s) ?? Infinity
    const sorts = {
        urgency: (a, b) => byUrgency(a, b) || prioRank[a.priority] - prioRank[b.priority] || byName(a, b),
        priority: (a, b) => prioRank[a.priority] - prioRank[b.priority] || byUrgency(a, b) || byName(a, b),
        distance: (a, b) => dist(a) - dist(b) || byName(a, b),
        name: byName,
    }
    const list = state.shops
        .filter((s) => matchesFilter(s, state.listFilter) && matchesExtra(s))
        .filter((s) => !q ||
            s.name.toLowerCase().includes(q) ||
            (s.primaryContactName || "").toLowerCase().includes(q) ||
            (s.address || "").toLowerCase().includes(q) ||
            (s._zones || []).some((id) => zoneHits.includes(id)) ||
            (digits.length >= 3 && (s.primaryPhone || "").replace(/\D/g, "").includes(digits)))
        .sort(sorts[state.sort] || sorts.urgency)
    $("shopList").innerHTML = list.length
        ? list.slice(0, 300).map((s) => shopRow(s)).join("") +
            (list.length > 300 ? `<div class="empty">${esc(t("shown_of", { n: 300, total: list.length }))}</div>` : "")
        : `<div class="empty">${esc(t("nothing_found"))}</div>`
    state.visibleList = list.slice(0, 300)
    renderBulkBar()
}

// ---------------------------------------------------------------- manager: delete several shops

function renderBulkBar() {
    $("selectBtn").hidden = !(state.me && state.me.role === "manager") || state.selecting
    $("bulkBar").hidden = !state.selecting
    $("bulkDelete").textContent = t("delete_selected", { n: state.selected.size })
    $("bulkDelete").disabled = state.selected.size === 0
}

function setSelecting(on) {
    state.selecting = on
    state.selected.clear()
    renderShopList()
}

async function deleteSelected() {
    const shops = state.shops.filter((s) => state.selected.has(s.id))
    if (!shops.length) return
    const short = (n) => (n.length > 30 ? n.slice(0, 29) + "…" : n)
    const names = shops.slice(0, 5).map((s) => "• " + short(s.name)).join("\n") + (shops.length > 5 ? `\n… +${shops.length - 5}` : "")
    if (!(await confirmAsync(t("delete_many_confirm", { n: shops.length }) + "\n\n" + names))) return
    try {
        const res = await api("POST", "/api/admin/shops/delete", { ids: shops.map((s) => s.id) })
        haptic()
        toast(t("deleted_n", { n: res.deleted }))
        state.selecting = false
        state.selected.clear()
        await loadShops()
        renderShopList()
    } catch (e) {
        toast(e.message, true)
    }
}

let todaySeq = 0
async function renderToday() {
    renderSummary()
    const pos = state.myPos
    const qs = pos ? `?lat=${pos.lat}&lng=${pos.lng}` : ""
    const seq = ++todaySeq
    try {
        const data = await api("GET", "/api/route/today" + qs)
        if (seq !== todaySeq) return // a newer request is on its way
        const zoneText = data.zones && data.zones.length ? t("today_zone", { names: data.zones.join(", ") }) + " · " : ""
        $("todaySubtitle").textContent = zoneText + (data.shops.length
            ? (data.zones && data.zones.length
                ? t("today_count", { n: data.totalDue })
                : t("today_count_of", { n: data.shops.length, total: data.totalDue })) + (pos ? "" : " · " + t("no_gps"))
            : "")
        const btn = $("fullRouteBtn")
        btn.hidden = !data.routeUrl
        if (data.routeUrl) btn.href = data.routeUrl
        $("todayList").innerHTML = data.shops.length
            ? data.shops.map((s, i) => shopRow(s, `<span class="num">${i + 1}</span>`)).join("")
            : `<div class="empty">${esc(t("today_empty"))}</div>`
    } catch (e) {
        if (seq !== todaySeq) return
        if (e.status === 0 && state.shops.length) return renderTodayOffline()
        if (e.message) toast(e.message, true)
    }
}

// No internet: the same idea from the saved list (due shops, important and near first).
function renderTodayOffline() {
    const w = { A: 0.5, B: 1, C: 1.5 }
    const due = state.shops.filter((s) => ["overdue", "today"].includes(visitState(s)))
    const list = due
        .map((s) => ({ s, d: (distanceTo(s) ?? 0) * w[s.priority] + (state.myPos ? 0 : { A: 0, B: 1, C: 2 }[s.priority]) }))
        .sort((a, b) => a.d - b.d).slice(0, 15).map((x) => x.s)
    $("todaySubtitle").textContent = t("offline_data")
    $("fullRouteBtn").hidden = true
    $("todayList").innerHTML = list.length
        ? list.map((s, i) => shopRow(s, `<span class="num">${i + 1}</span>`)).join("")
        : `<div class="empty">${esc(t("today_empty"))}</div>`
}

// ---------------------------------------------------------------- map
// MapLibre GL draws the map on the phone's GPU, so pinch zoom and panning stay smooth.
// Tiles: OpenFreeMap (free, no key). Routes still open in Yandex Maps.

const MAP_STYLE = "https://tiles.openfreemap.org/styles/liberty"
const TASHKENT = [69.28, 41.31] // [lng, lat]

let map = null
let mapDataKey = "" // redraw only when shops or the filter change

const STATE_COLORS = { overdue: "#e53935", today: "#fb8c00", planned: "#2e7d32", inactive: "#9e9e9e" }

// Pin: a coloured drop with a white shop sign; drawn at 2x for sharp phone screens.
function pinSvg(color) {
    return `<svg xmlns="http://www.w3.org/2000/svg" width="68" height="88" viewBox="0 0 34 44">
        <path d="M17 42c-1-1.6-15-16.6-15-25A15 15 0 0 1 32 17c0 9.4-14 24.4-15 26z" fill="${color}" stroke="#fff" stroke-width="2.5"/>
        <circle cx="17" cy="17" r="10" fill="#fff"/>
        <path d="M10.5 13.2h13l-1.2-3.2h-10.6z M11 14.6h12v1.2c0 1.2-1 2-2 2s-2-.8-2-2c0 1.2-1 2-2 2s-2-.8-2-2c0 1.2-1 2-2 2s-2-.8-2-2z M12 18.6h10v5.4h-3.4v-3.4h-3.2v3.4H12z" fill="${color}"/>
    </svg>`
}

function loadImage(svg) {
    return new Promise((resolve, reject) => {
        const img = new Image(68, 88)
        img.onload = () => resolve(img)
        img.onerror = reject
        img.src = "data:image/svg+xml;charset=utf-8," + encodeURIComponent(svg)
    })
}

async function addPinImages(m) {
    await Promise.all(Object.entries(STATE_COLORS).map(async ([st, color]) => {
        if (!m.hasImage("pin-" + st)) m.addImage("pin-" + st, await loadImage(pinSvg(color)), { pixelRatio: 2 })
    }))
}

function newMap(container, options = {}) {
    const m = new maplibregl.Map({
        container,
        style: MAP_STYLE,
        center: TASHKENT,
        zoom: 11,
        attributionControl: { compact: true },
        dragRotate: false,
        pitchWithRotate: false,
        touchPitch: false,
        renderWorldCopies: false,
        fadeDuration: 0,
        ...options,
    })
    m.touchZoomRotate.disableRotation()
    return m
}

// "Where am I": Telegram's own location service when the app runs in Telegram (works where the
// browser API is blocked), otherwise the browser.
function locateOnce() {
    return new Promise((resolve) => {
        const lm = tg && tg.LocationManager
        const viaBrowser = () => getPositionOnce().then(resolve)
        if (!lm || !lm.init) return viaBrowser()
        const ask = () => {
            if (!lm.isLocationAvailable) return viaBrowser()
            lm.getLocation((loc) => {
                if (!loc) {
                    if (lm.isAccessRequested && !lm.isAccessGranted) toast(t("err_location_access"), true)
                    return viaBrowser()
                }
                state.myPos = { lat: loc.latitude, lng: loc.longitude }
                updateMyPlacemark()
                resolve(state.myPos)
            })
        }
        if (lm.isInited) ask()
        else lm.init(ask)
    })
}

function locateButton(onClick) {
    const div = document.createElement("div")
    div.className = "maplibregl-ctrl maplibregl-ctrl-group"
    div.innerHTML = `<button type="button" class="locate-btn" title="${esc(t("where_am_i"))}">
        <svg class="ic" viewBox="0 0 24 24"><circle cx="12" cy="12" r="4"/><path d="M12 2v3M12 19v3M2 12h3M19 12h3"/></svg></button>`
    div.firstElementChild.addEventListener("click", async (e) => {
        const btn = e.currentTarget
        btn.classList.add("busy")
        const pos = await locateOnce()
        btn.classList.remove("busy")
        if (pos) onClick(pos)
        else toast(t("err_location"), true)
    })
    return { onAdd: () => div, onRemove: () => div.remove() }
}

// ---------------------------------------------------------------- day zones

const ZONE_COLORS = { 1: "#3b82f6", 2: "#8b5cf6", 3: "#10b981", 4: "#f59e0b", 5: "#ef4444", 6: "#06b6d4", 7: "#64748b" }
const zoneColor = (z) => ZONE_COLORS[z.weekday] || "#94a3b8"
const weekdayName = (d) => (d ? t("wd_" + d) : t("wd_none"))

function zonesGeoJson(zones) {
    return {
        type: "FeatureCollection",
        features: zones.filter((z) => z.polygon.length >= 3).map((z) => ({
            type: "Feature",
            geometry: { type: "Polygon", coordinates: [[...z.polygon, z.polygon[0]]] },
            properties: { id: z.id, color: zoneColor(z), label: `${z.name} · ${weekdayName(z.weekday)}` },
        })),
    }
}

function addZoneLayers(m, before) {
    m.addSource("zones", { type: "geojson", data: zonesGeoJson(state.zones) })
    m.addLayer({ id: "zones-fill", type: "fill", source: "zones", paint: { "fill-color": ["get", "color"], "fill-opacity": 0.08 } }, before)
    m.addLayer({ id: "zones-line", type: "line", source: "zones", paint: { "line-color": ["get", "color"], "line-width": 2, "line-dasharray": [2, 1.5] } }, before)
    m.addLayer({
        id: "zones-label", type: "symbol", source: "zones",
        layout: { "text-field": ["get", "label"], "text-font": ["Noto Sans Bold"], "text-size": 12 },
        paint: { "text-color": ["get", "color"], "text-halo-color": "#ffffff", "text-halo-width": 1.5 },
    }, before)
}

async function loadZones() {
    try {
        state.zones = await api("GET", "/api/zones")
        try { localStorage.setItem("cache_zones", JSON.stringify(state.zones)) } catch { /* storage full */ }
    } catch {
        if (!state.zones.length) state.zones = JSON.parse(localStorage.getItem("cache_zones") || "[]")
    }
    markShopZones()
    renderFilterRow()
    if (map && map.getSource("zones")) map.getSource("zones").setData(zonesGeoJson(state.zones))
}

function pointInPolygon(lat, lng, poly) {
    let inside = false
    for (let i = 0, j = poly.length - 1; i < poly.length; j = i++) {
        const [xi, yi] = poly[i], [xj, yj] = poly[j]
        if ((yi > lat) !== (yj > lat) && lng < ((xj - xi) * (lat - yi)) / (yj - yi) + xi) inside = !inside
    }
    return inside
}

function renderZoneList() {
    $("zoneList").innerHTML = state.zones.length ? state.zones.map((z) => {
        const inside = state.shops.filter((s) => pointInPolygon(s.latitude, s.longitude, z.polygon))
        const due = inside.filter((s) => ["overdue", "today"].includes(visitState(s))).length
        return `<div class="row" data-zone="${z.id}">
            <span class="avatar" style="background:${zoneColor(z)}">${IC.flag}</span>
            <div class="row-main">
                <div class="row-title">${esc(z.name)}</div>
                <div class="row-sub">${esc(weekdayName(z.weekday))} · ${esc(t("zone_counts", { n: inside.length, due }))}</div>
            </div>
            ${IC.edit}
        </div>`
    }).join("") : `<div class="empty">${esc(t("zones_empty"))}</div>`
}

// Draw a zone: tap the map to add corners; name it and pick the weekday.
function openZoneEditor(zone) {
    const points = zone ? zone.polygon.map((p) => [...p]) : []
    openSheet(`
        <h2>${esc(zone ? zone.name : t("zone_new"))}</h2>
        <form class="form" id="zoneForm">
            <label><span>${esc(t("name"))}</span><input name="name" required maxlength="100" value="${esc(zone ? zone.name : "")}" placeholder="${esc(t("zone_name_hint"))}"></label>
            <label><span>${esc(t("zone_day"))}</span><select name="weekday">
                ${["", 1, 2, 3, 4, 5, 6, 7].map((d) => `<option value="${d}" ${zone && (zone.weekday || "") === d ? "selected" : ""}>${esc(weekdayName(d))}</option>`).join("")}
            </select></label>
            <div class="muted">${esc(t("zone_draw_hint"))}</div>
            <div class="pick-wrap"><div id="zoneMap"></div></div>
            <div class="actions">
                <button class="btn" type="button" id="zoneUndo">${esc(t("zone_undo"))}</button>
                <button class="btn" type="button" id="zoneClear">${esc(t("zone_clear"))}</button>
            </div>
            <button class="btn primary block big" type="submit">${IC.check}${esc(t("save"))}</button>
            ${zone ? `<button class="btn danger block" type="button" id="zoneDelete">${IC.trash}${esc(t("delete"))}</button>` : ""}
        </form>`)

    const center = points.length ? points[0] : state.myPos ? [state.myPos.lng, state.myPos.lat] : TASHKENT
    const zm = newMap("zoneMap", { center, zoom: points.length ? 12 : 11 })
    zm.addControl(new maplibregl.NavigationControl({ showCompass: false }), "top-right")
    const draw = () => {
        if (!zm.getSource("draft")) return
        const ring = points.length >= 3 ? [[...points, points[0]]] : []
        zm.getSource("draft").setData({
            type: "FeatureCollection",
            features: [
                ...(ring.length ? [{ type: "Feature", geometry: { type: "Polygon", coordinates: ring }, properties: {} }] : []),
                ...(points.length >= 2 ? [{ type: "Feature", geometry: { type: "LineString", coordinates: points.length >= 3 ? [...points, points[0]] : points }, properties: {} }] : []),
                ...points.map((p) => ({ type: "Feature", geometry: { type: "Point", coordinates: p }, properties: {} })),
            ],
        })
    }
    zm.on("load", () => {
        // other zones and all shops, so the manager sees what falls inside
        addZoneLayers(zm)
        zm.getSource("zones").setData(zonesGeoJson(state.zones.filter((z) => !zone || z.id !== zone.id)))
        zm.addSource("shops", { type: "geojson", data: { type: "FeatureCollection", features: state.shops.map((s) => ({
            type: "Feature", geometry: { type: "Point", coordinates: [s.longitude, s.latitude] }, properties: { color: STATE_COLORS[visitState(s)] } })) } })
        zm.addLayer({ id: "shops", type: "circle", source: "shops", paint: { "circle-radius": 4, "circle-color": ["get", "color"], "circle-stroke-width": 1, "circle-stroke-color": "#fff" } })
        zm.addSource("draft", { type: "geojson", data: { type: "FeatureCollection", features: [] } })
        zm.addLayer({ id: "draft-fill", type: "fill", source: "draft", filter: ["==", "$type", "Polygon"], paint: { "fill-color": "#2563eb", "fill-opacity": 0.15 } })
        zm.addLayer({ id: "draft-line", type: "line", source: "draft", filter: ["==", "$type", "LineString"], paint: { "line-color": "#2563eb", "line-width": 2.5 } })
        zm.addLayer({ id: "draft-pts", type: "circle", source: "draft", filter: ["==", "$type", "Point"], paint: { "circle-radius": 6, "circle-color": "#fff", "circle-stroke-width": 3, "circle-stroke-color": "#2563eb" } })
        draw()
        if (points.length) {
            const b = new maplibregl.LngLatBounds()
            points.forEach((p) => b.extend(p))
            zm.fitBounds(b, { padding: 30, duration: 0 })
        }
    })
    zm.on("click", (e) => {
        points.push([e.lngLat.lng, e.lngLat.lat])
        haptic("success")
        draw()
    })
    const cleanup = () => {
        sheetClosers.delete(cleanup)
        zm.remove()
    }
    sheetClosers.add(cleanup)

    $("zoneUndo").addEventListener("click", () => { points.pop(); draw() })
    $("zoneClear").addEventListener("click", () => { points.length = 0; draw() })
    $("zoneForm").addEventListener("submit", async (event) => {
        event.preventDefault()
        if (points.length < 3) return toast(t("err_polygon"), true)
        const f = event.target
        const body = { name: f.name.value, weekday: f.weekday.value ? Number(f.weekday.value) : null, polygon: points }
        try {
            if (zone) await api("PUT", `/api/admin/zones/${zone.id}`, body)
            else await api("POST", "/api/admin/zones", body)
            haptic()
            toast(t("saved"))
            closeSheet()
            await loadZones()
            renderZoneList()
        } catch (e) {
            toast(e.message, true)
        }
    })
    if (zone) {
        $("zoneDelete").addEventListener("click", async () => {
            if (!(await confirmAsync(t("zone_delete_confirm", { name: zone.name })))) return
            try {
                await api("DELETE", `/api/admin/zones/${zone.id}`)
                closeSheet()
                await loadZones()
                renderZoneList()
            } catch (e) {
                toast(e.message, true)
            }
        })
    }
}

// "?" button: shows what the pin colours mean (the legend no longer takes space under the map).
function legendButton() {
    const div = document.createElement("div")
    div.className = "maplibregl-ctrl maplibregl-ctrl-group"
    div.innerHTML = `<button type="button" class="locate-btn legend-btn" aria-label="${esc(t("legend_title"))}">?</button>`
    div.firstElementChild.addEventListener("click", () => ($("mapLegend").hidden = !$("mapLegend").hidden))
    return { onAdd: () => div, onRemove: () => div.remove() }
}

async function initMap() {
    if (!window.maplibregl) {
        toast(t("map_failed"), true)
        return
    }
    map = newMap("map")
    // The map style comes from the internet: say so if it cannot load instead of showing an empty grey area.
    let mapErrorShown = false
    map.on("error", () => {
        if (mapErrorShown || map.isStyleLoaded()) return
        mapErrorShown = true
        toast(t("map_failed"), true)
    })
    map.addControl(new maplibregl.NavigationControl({ showCompass: false }), "top-right")
    map.addControl(locateButton((pos) => map.easeTo({ center: [pos.lng, pos.lat], zoom: Math.max(map.getZoom(), 15), duration: 600 })), "top-right")
    map.addControl(filterButton(), "top-right")
    map.addControl(legendButton(), "top-right")
    map.on("load", async () => {
        await addPinImages(map)
        map.addSource("shops", {
            type: "geojson",
            data: { type: "FeatureCollection", features: [] },
            cluster: true,
            clusterRadius: 44,
            clusterMaxZoom: 14,
            // Per cluster: how many shops of each state, so the circle can show the most urgent colour.
            clusterProperties: {
                overdue: ["+", ["case", ["==", ["get", "st"], "overdue"], 1, 0]],
                today: ["+", ["case", ["==", ["get", "st"], "today"], 1, 0]],
                planned: ["+", ["case", ["==", ["get", "st"], "planned"], 1, 0]],
            },
        })
        map.addLayer({
            id: "clusters", type: "circle", source: "shops", filter: ["has", "point_count"],
            paint: {
                "circle-color": ["case",
                    [">", ["get", "overdue"], 0], STATE_COLORS.overdue,
                    [">", ["get", "today"], 0], STATE_COLORS.today,
                    [">", ["get", "planned"], 0], STATE_COLORS.planned,
                    STATE_COLORS.inactive],
                "circle-radius": ["step", ["get", "point_count"], 16, 10, 20, 50, 25, 200, 30],
                "circle-stroke-width": 3,
                "circle-stroke-color": "#ffffff",
            },
        })
        map.addLayer({
            id: "cluster-count", type: "symbol", source: "shops", filter: ["has", "point_count"],
            layout: { "text-field": ["get", "point_count_abbreviated"], "text-size": 13, "text-font": ["Noto Sans Bold"], "text-allow-overlap": true },
            paint: { "text-color": "#ffffff" },
        })
        map.addLayer({
            id: "pins", type: "symbol", source: "shops", filter: ["!", ["has", "point_count"]],
            layout: {
                "icon-image": ["concat", "pin-", ["get", "st"]],
                "icon-anchor": "bottom",
                "icon-allow-overlap": true,
                "symbol-sort-key": ["match", ["get", "st"], "overdue", 3, "today", 2, "planned", 1, 0],
                "text-field": ["step", ["zoom"], "", 15, ["get", "name"]],
                "text-font": ["Noto Sans Regular"],
                "text-size": 12,
                "text-anchor": "top",
                "text-offset": [0, 0.2],
                "text-optional": true,
            },
            paint: { "text-color": "#1f2937", "text-halo-color": "#ffffff", "text-halo-width": 1.5 },
        })
        addZoneLayers(map, "clusters")
        map.addSource("me", { type: "geojson", data: { type: "FeatureCollection", features: [] } })
        map.addLayer({ id: "me-halo", type: "circle", source: "me", paint: { "circle-radius": 16, "circle-color": "#1e88e5", "circle-opacity": 0.18 } })
        // ring around the shop opened with "Show on map"
        map.addSource("focus", { type: "geojson", data: { type: "FeatureCollection", features: [] } })
        map.addLayer({ id: "focus", type: "circle", source: "focus", paint: {
            "circle-radius": 26, "circle-color": "#2563eb", "circle-opacity": 0.15,
            "circle-stroke-width": 3, "circle-stroke-color": "#2563eb", "circle-translate": [0, -20] } }, "pins")
        map.addLayer({ id: "me", type: "circle", source: "me", paint: { "circle-radius": 7, "circle-color": "#1e88e5", "circle-stroke-width": 3, "circle-stroke-color": "#ffffff" } })

        map.on("click", "pins", (e) => openShop(e.features[0].properties.id))
        map.on("click", "clusters", async (e) => {
            const f = e.features[0]
            const zoom = await map.getSource("shops").getClusterExpansionZoom(f.properties.cluster_id)
            map.easeTo({ center: f.geometry.coordinates, zoom, duration: 500 })
        })
        for (const layer of ["pins", "clusters"]) {
            map.on("mouseenter", layer, () => (map.getCanvas().style.cursor = "pointer"))
            map.on("mouseleave", layer, () => (map.getCanvas().style.cursor = ""))
        }
        updateMap("first")
        updateMyPlacemark()
    })
}

function updateMap(fit = false) {
    if (!map || !map.getSource("shops")) return
    const shops = state.shops.filter((s) => matchesFilter(s, state.mapFilter) && matchesExtra(s))
    const key = state.mapFilter + "|" + state.prio + "|" + state.zone + "|" + state.today + "|" +
        shops.map((s) => `${s.id}:${s.latitude}:${s.longitude}:${visitState(s)}:${s.name}`).join(",")
    if (key === mapDataKey && !fit) return
    mapDataKey = key

    map.getSource("shops").setData({
        type: "FeatureCollection",
        features: shops.map((s) => ({
            type: "Feature",
            geometry: { type: "Point", coordinates: [s.longitude, s.latitude] },
            properties: { id: s.id, st: visitState(s), name: s.name },
        })),
    })
    if (fit && shops.length) fitNear(shops, fit === "first")
}

// Show the matching shops near you, not the whole country: if some are already on screen, stay;
// otherwise zoom to the ~15 nearest to you (or to the middle of the map).
function fitNear(shops, first) {
    const view = map.getBounds()
    if (!first && shops.some((s) => view.contains([s.longitude, s.latitude]))) return
    const c = state.myPos || { lat: map.getCenter().lat, lng: map.getCenter().lng }
    const near = shops
        .map((s) => ({ s, d: distanceM(c.lat, c.lng, s.latitude, s.longitude) }))
        .sort((a, b) => a.d - b.d)
        .slice(0, 15)
        .map((x) => x.s)
    const b = new maplibregl.LngLatBounds()
    near.forEach((s) => b.extend([s.longitude, s.latitude]))
    if (state.myPos && near.length < 3) b.extend([state.myPos.lng, state.myPos.lat])
    map.fitBounds(b, { padding: 60, maxZoom: 15, duration: first ? 0 : 500 })
}

// From a shop card: go to the map and fly to the shop, with a ring around its pin.
function showOnMap(shop) {
    closeSheet()
    if (!matchesFilter(shop, state.mapFilter) || !matchesExtra(shop)) {
        state.mapFilter = "all"
        state.prio = ""
        state.zone = ""
        renderChips()
        renderFilterRow()
        updateMap()
    }
    showView("map")
    if (!map) return
    const go = () => {
        map.resize()
        if (map.getSource("focus"))
            map.getSource("focus").setData({ type: "Point", coordinates: [shop.longitude, shop.latitude] })
        map.flyTo({ center: [shop.longitude, shop.latitude], zoom: Math.max(map.getZoom(), 17), duration: 900 })
    }
    if (map.loaded()) go()
    else map.once("idle", go)
}

function updateMyPlacemark() {
    state.myPosAt = Date.now() // called each time myPos changes
    if (!map || !state.myPos || !map.getSource("me")) return
    map.getSource("me").setData({ type: "Point", coordinates: [state.myPos.lng, state.myPos.lat] })
}

// Pick a place: drag the map under the centre pin, or jump to where you stand. Resolves {lat, lng} or null.
function pickLocation(title, start) {
    return new Promise((resolve) => {
        openSheet(`
            <h2>${esc(title)}</h2>
            <div class="muted">${esc(t("pick_hint"))}</div>
            <div class="pick-wrap"><div id="pickMap"></div><div class="pick-pin">${IC.pin}</div></div>
            <div class="actions">
                <button class="btn big" type="button" id="pickHere">${IC.pin}${esc(t("where_am_i"))}</button>
                <button class="btn primary big" type="button" id="pickSave">${IC.check}${esc(t("save_place"))}</button>
            </div>`)
        const center = start ? [start.lng, start.lat] : state.myPos ? [state.myPos.lng, state.myPos.lat] : TASHKENT
        const pm = newMap("pickMap", { center, zoom: start || state.myPos ? 17 : 12 })
        pm.addControl(new maplibregl.NavigationControl({ showCompass: false }), "top-right")
        let done = false
        const finish = (value) => {
            if (done) return
            done = true
            sheetClosers.delete(onClose)
            pm.remove()
            resolve(value)
        }
        const onClose = () => finish(null)
        sheetClosers.add(onClose)
        $("pickHere").addEventListener("click", async () => {
            const pos = await locateOnce()
            if (pos) pm.easeTo({ center: [pos.lng, pos.lat], zoom: 17, duration: 500 })
            else toast(t("err_location"), true)
        })
        $("pickSave").addEventListener("click", () => {
            const c = pm.getCenter()
            finish({ lat: c.lat, lng: c.lng })
        })
    })
}

// ---------------------------------------------------------------- sheet (shop card, forms)

// Called when the sheet closes or gets new content (the place picker frees its map this way).
const sheetClosers = new Set()
function runSheetClosers() {
    for (const fn of [...sheetClosers]) fn()
}

function autoGrow(el) {
    el.style.height = "auto"
    el.style.height = Math.min(el.scrollHeight + 2, 320) + "px"
}

let sheetReturnFocus = null
function openSheet(html) {
    runSheetClosers()
    if ($("sheet").hidden) sheetReturnFocus = document.activeElement
    $("sheetBody").innerHTML = html
    $("sheetBody").querySelectorAll("textarea").forEach(autoGrow)
    $("sheet").hidden = false
    $("sheetBackdrop").hidden = false
    document.body.classList.add("sheet-open") // iPhone: the page behind must not scroll
    $("sheet").scrollTop = 0
    const title = $("sheetBody").querySelector("h2")
    if (title) {
        title.id = "sheetTitle"
        $("sheet").setAttribute("aria-labelledby", "sheetTitle")
    }
    $("sheet").focus({ preventScroll: true }) // screen readers start reading the card, not the page behind
    if (tg) tg.BackButton.show()
}

function closeSheet() {
    if (cameraCancel) return cameraCancel() // Back closes the camera first
    runSheetClosers()
    $("sheet").hidden = true
    $("sheetBackdrop").hidden = true
    document.body.classList.remove("sheet-open")
    if (tg) tg.BackButton.hide()
    if (sheetReturnFocus && document.contains(sheetReturnFocus)) sheetReturnFocus.focus({ preventScroll: true })
    sheetReturnFocus = null
}

let currentShop = null

let openShopSeq = 0
async function openShop(id) {
    const seq = ++openShopSeq
    try {
        const data = await api("GET", `/api/shops/${id}`, undefined, 15000)
        if (seq !== openShopSeq) return // another shop was tapped meanwhile
        currentShop = data
    } catch (e) {
        if (seq !== openShopSeq) return
        // No internet: open the card from the saved list so the agent can still check in.
        const shop = e.status === 0 && state.shops.find((s) => s.id === Number(id))
        if (!shop) return toast(e.message, true)
        currentShop = {
            shop,
            contacts: shop.primaryPhone ? [{ id: 0, name: shop.primaryContactName, phone: shop.primaryPhone, isPrimary: true }] : [],
            visits: [],
            offline: true,
        }
    }
    renderShopSheet()
}

// Visit proof: was the agent at the shop? Far (> 200 m), no GPS, or sent later from the phone's queue.
function visitFlags(v) {
    const f = []
    if (v.agentId != null) {
        if (v.distanceM == null) f.push(`<span class="flag far">${esc(t("flag_no_gps"))}</span>`)
        else if (v.distanceM > 200) f.push(`<span class="flag far">⚠️ ${esc(t("flag_far", { d: formatDistance(v.distanceM) }))}</span>`)
        else f.push(`<span class="flag ok">📍 ${esc(t("flag_near", { d: formatDistance(v.distanceM) }))}</span>`)
    }
    if (v.offline) f.push(`<span class="flag late">${esc(t("flag_late"))}</span>`)
    return f.join("")
}

function renderShopSheet() {
    const { shop, contacts, visits } = currentShop
    const st = visitState(shop)
    const dist = distanceTo(shop)
    openSheet(`
        <div class="card-head">
            <h2>${prioBadge(shop)}${esc(shop.name)}</h2>
            <span class="badge s${shop.status}">${esc(t("status_" + shop.status))}</span>
        </div>
        ${currentShop.offline ? `<div class="offline-note">${esc(t("offline_card"))}</div>` : ""}
        ${shop.photoUrl ? `<img class="shop-photo" src="${esc(shop.photoUrl)}" alt="" loading="lazy">` : ""}
        ${shop.address || dist != null ? `<div class="meta">${IC.pin}<span>${[shop.address, dist != null ? formatDistance(dist) : ""].filter(Boolean).map(esc).join(" · ")}</span></div>` : ""}

        <div class="actions">
            <button class="btn primary big" data-action="checkin">${visitPhotoOn() ? IC.camera : IC.check}${esc(t("check_in"))}</button>
            <button class="btn big" data-action="route">${IC.route}${esc(t("route"))}</button>
        </div>
        <button class="btn block" data-action="show-on-map">${IC.pin}${esc(t("show_on_map"))}</button>

        <div class="facts">
            <div><span>${esc(t("next_visit"))}</span><b class="state-${st}">${esc(nextVisitText(shop))}</b></div>
            <div><span>${esc(t("last_visit"))}</span><b>${shop.lastVisitAt ? esc(formatDateTime(shop.lastVisitAt)) : esc(t("never"))}</b></div>
            <div><span>${esc(t("visit_every"))}</span><b>${esc(t("every_days", { n: shop.visitEveryDays }))}</b></div>
            <div><span>${esc(t("priority"))}</span><b>${esc(t("prio_" + shop.priority))}</b></div>
            ${state.me.role === "manager" ? `<div><span>${esc(t("found_by"))}</span><b>${esc(shop.createdByName || "—")}<br><small class="muted">${esc(formatDate(shop.createdAt))}</small></b></div>` : ""}
        </div>

        ${shop.lastComment ? `<div class="note"><span>${esc(t("last_comment"))}</span>${esc(shop.lastComment)}</div>` : ""}
        ${shop.notes ? `<div class="note"><span>${esc(t("notes"))}</span>${esc(shop.notes)}</div>` : ""}

        <div class="section-head">
            <h3>${esc(t("contacts"))}</h3>
            <button class="btn small" data-action="add-contact" ${currentShop.offline ? "hidden" : ""}>${IC.plus}${esc(t("add_contact").replace("+ ", ""))}</button>
        </div>
        ${contacts.map((c) => `
            <div class="row">
                <div class="row-main" data-action="edit-contact" data-contact="${c.id}" role="button" tabindex="0">
                    <div class="row-title">${esc(c.name || c.phone)} ${c.isPrimary ? `<small class="tag">${esc(t("primary"))}</small>` : ""}</div>
                    <div class="row-sub">${[c.name ? c.phone : "", c.position || ""].filter(Boolean).map(esc).join(" · ")}</div>
                </div>
                <a class="icon-btn" href="tel:${esc(c.phone)}" aria-label="${esc(t("call_to", { phone: c.phone }))}">${IC.phone}</a>
            </div>`).join("")}

        <h3>${esc(t("visits"))}</h3>
        ${visits.length ? visits.map((v) => `
            <div class="visit">
                <div class="visit-head">
                    <b>${esc(t("outcome_" + v.outcome))}</b>
                    <span class="muted">${esc(formatDateTime(v.visitedAt))}</span>
                </div>
                <div class="muted">${esc(v.agentName || "")}</div>
                <div>${visitFlags(v)}</div>
                ${v.comment ? `<div>${esc(v.comment)}</div>` : ""}
                ${v.photoUrl ? `<img class="visit-photo" src="${esc(v.photoUrl)}" alt="" loading="lazy">` : ""}
            </div>`).join("") : `<div class="empty">${esc(t("no_visits"))}</div>`}

        <div class="actions" ${currentShop.offline ? "hidden" : ""}>
            <button class="btn" data-action="edit-shop">${IC.edit}${esc(t("edit"))}</button>
            ${state.me.role === "manager" ? `<button class="btn danger" data-action="delete-shop">${IC.trash}${esc(t("delete"))}</button>` : ""}
        </div>
        <div id="prevPlace"></div>
    `)
    if (state.me.role === "manager") showPreviousPlace(shop)
}

// ---------------------------------------------------------------- in-app camera
// Telegram on Android ignores the "camera" hint of a file field and shows its gallery, so there we
// open the camera ourselves. Telegram on iPhone is the other way round: its web view refuses the
// in-app camera even when Telegram is allowed the camera in iOS settings, but the file field with
// the "camera" hint opens the real camera. So iPhones always use the file field.

let cameraCancel = null
let cameraStarting = false // a tap is already opening the camera: further taps are ignored

const isIOS = (tg && tg.platform === "ios") ||
    /iPad|iPhone|iPod/.test(navigator.userAgent) ||
    (navigator.platform === "MacIntel" && navigator.maxTouchPoints > 1)

// ---------------------------------------------------------------- photo-step log
// Failures in the photo step happen on the phone and never reach the server by themselves.
// Each step is reported (no picture content), so a manager can see what happened on a real phone.
const photoLogBuffer = []
let photoLogSession = ""
let photoLogTimer = null

function photoLog(kind, detail) {
    if (!photoLogSession) photoLogSession = uuid().slice(0, 8)
    photoLogBuffer.push({ kind, detail: detail == null ? null : String(detail), at: new Date().toISOString(), session: photoLogSession })
    if (photoLogBuffer.length > 200) photoLogBuffer.splice(0, photoLogBuffer.length - 200)
    clearTimeout(photoLogTimer)
    photoLogTimer = setTimeout(flushPhotoLog, 1500)
}

async function flushPhotoLog() {
    if (!photoLogBuffer.length || !state.me) return
    const events = photoLogBuffer.splice(0, 50)
    try {
        const res = await fetch("/api/client-log", {
            method: "POST", headers: { "Content-Type": "application/json" },
            body: JSON.stringify({ events }), keepalive: true,
        })
        if (!res.ok && res.status >= 500) throw new Error(String(res.status))
    } catch {
        photoLogBuffer.unshift(...events) // no internet: send with the next one
        return
    }
    if (photoLogBuffer.length) flushPhotoLog()
}

const deviceInfo = () => `${tg ? "tg-" + tg.platform + " " + (tg.version || "") : "browser"} ${innerWidth}x${innerHeight}`

// Must run inside the tap that asked for the photo: iPhones ignore a file picker opened later.
// The field is put into the page while the camera is open: a field that is not in the page can be
// thrown away by the phone while its camera app is on screen, and then the picture never comes back.
let pickerInput = null
function pickFile(capture) {
    if (pickerInput) pickerInput.remove()
    return new Promise((resolve) => {
        const input = document.createElement("input")
        pickerInput = input
        input.type = "file"
        input.accept = "image/*"
        input.style.cssText = "position:fixed;left:-9999px;top:0;width:1px;height:1px;opacity:0"
        if (capture) input.setAttribute("capture", "environment")
        let done = false
        const finish = (file) => {
            if (done) return
            done = true
            input.remove()
            if (pickerInput === input) pickerInput = null
            resolve(file)
        }
        input.addEventListener("change", () => {
            const file = input.files[0] || null
            photoLog(file ? "picker_file" : "picker_empty", file ? `${file.type || "?"} ${file.size}` : null)
            finish(file)
        })
        input.addEventListener("cancel", () => {
            photoLog("picker_cancel")
            finish(null)
        })
        document.body.appendChild(input)
        photoLog("picker_open", deviceInfo())
        input.click()
    })
}

async function openStream() {
    try {
        return await navigator.mediaDevices.getUserMedia({
            video: { facingMode: { ideal: "environment" }, width: { ideal: 1920 }, height: { ideal: 1080 } },
            audio: false,
        })
    } catch (err) {
        // Some cameras reject the size hints; try once more with no hints.
        if (err && (err.name === "OverconstrainedError" || err.name === "NotFoundError"))
            return navigator.mediaDevices.getUserMedia({ video: true, audio: false })
        throw err
    }
}

// Only a refusal is about permissions; anything else is not the phone settings' fault.
function cameraErrorText(err) {
    const name = err && err.name
    if (name === "NotAllowedError" || name === "SecurityError" || name === "PermissionDeniedError") return t("camera_denied")
    if (name === "NotReadableError" || name === "TrackStartError" || name === "AbortError") return t("camera_busy")
    if (name === "Timeout") return t("camera_slow")
    return t("camera_failed")
}

const CAMERA_OPEN_TIMEOUT_MS = 10000 // a permission question nobody answers, or a camera that hangs
const CAMERA_FRAMES_TIMEOUT_MS = 6000 // camera "opened" but shows no picture

async function takePhoto() {
    if (isIOS || !navigator.mediaDevices || !navigator.mediaDevices.getUserMedia) return pickFile(true)
    // A second tap while the camera opens used to open a second camera that was never closed:
    // the phone's camera then stayed busy and the next tries failed.
    if (cameraStarting || cameraCancel) {
        photoLog("camera_extra_tap")
        return null
    }
    cameraStarting = true
    photoLog("camera_open", deviceInfo())
    const el = $("camera")
    const video = $("cameraVideo")
    const shot = $("cameraShot")
    // Show the camera screen at once, so the agent sees the tap worked while the camera starts.
    video.hidden = false
    shot.hidden = false
    shot.disabled = true
    $("cameraFallback").hidden = true
    $("cameraStatus").textContent = t("camera_starting")
    $("cameraStatus").hidden = false
    el.hidden = false
    if (tg) tg.BackButton.show()

    let closedWhileStarting = false
    cameraCancel = () => {
        closedWhileStarting = true
        cameraStarting = false
        cameraCancel = null
        el.hidden = true
        if (tg && $("sheet").hidden) tg.BackButton.hide()
        photoLog("camera_closed_while_starting")
    }
    $("cameraClose").onclick = () => cameraCancel && cameraCancel()

    const started = Date.now()
    const opening = openStream()
    let stream
    try {
        stream = await Promise.race([
            opening,
            new Promise((_, reject) => setTimeout(() => reject(Object.assign(new Error("timeout"), { name: "Timeout" })), CAMERA_OPEN_TIMEOUT_MS)),
        ])
    } catch (err) {
        // A camera that opens after we gave up must be closed again, or it stays busy.
        opening.then((s) => s.getTracks().forEach((tr) => tr.stop())).catch(() => {})
        cameraStarting = false
        photoLog("camera_open_error", `${(err && err.name) || "?"} ${Date.now() - started}ms`)
        if (closedWhileStarting) return null
        cameraCancel = null
        return cameraFallback(cameraErrorText(err))
    }
    cameraStarting = false
    if (closedWhileStarting) {
        stream.getTracks().forEach((tr) => tr.stop())
        return null
    }
    photoLog("camera_open_ok", `${Date.now() - started}ms`)
    video.srcObject = stream
    // Not awaited: with a camera that gives no picture, play() never finishes and the app would hang here.
    video.play().catch(() => {})

    return new Promise((resolve) => {
        let framesTimer = null
        const cleanup = () => {
            clearTimeout(framesTimer)
            stream.getTracks().forEach((tr) => tr.stop())
            video.srcObject = null
            video.onloadeddata = null
            el.hidden = true
            cameraCancel = null
            shot.onclick = null
            $("cameraClose").onclick = null
            if (tg && $("sheet").hidden) tg.BackButton.hide()
        }
        const stop = (result) => {
            cleanup()
            resolve(result)
        }
        // The shutter works only once the camera shows a picture (a tap before that used to do nothing).
        const ready = () => video.videoWidth > 0 && video.videoHeight > 0
        const markReady = () => {
            if (!ready()) return false
            shot.disabled = false
            $("cameraStatus").hidden = true
            clearTimeout(framesTimer)
            return true
        }
        if (!markReady()) {
            video.onloadeddata = markReady
            const poll = setInterval(() => markReady() && clearInterval(poll), 200)
            framesTimer = setTimeout(() => {
                clearInterval(poll)
                if (ready()) return
                photoLog("camera_no_picture", `${CAMERA_FRAMES_TIMEOUT_MS}ms`)
                cleanup()
                // The phone camera button takes over this same request.
                cameraFallback(t("camera_failed")).then(resolve)
            }, CAMERA_FRAMES_TIMEOUT_MS)
        }
        cameraCancel = () => {
            photoLog("camera_closed")
            stop(null)
        }
        $("cameraClose").onclick = () => cameraCancel()
        shot.onclick = () => {
            if (!ready()) return
            const w = video.videoWidth, h = video.videoHeight
            const scale = Math.min(1, 1600 / Math.max(w, h))
            const canvas = document.createElement("canvas")
            canvas.width = Math.round(w * scale)
            canvas.height = Math.round(h * scale)
            canvas.getContext("2d").drawImage(video, 0, 0, canvas.width, canvas.height)
            haptic("success")
            shot.disabled = true
            canvasToJpeg(canvas, 0.85).then((blob) => {
                photoLog("camera_shot", `${canvas.width}x${canvas.height} ${blob.size}`)
                stop(blob)
            }, () => {
                photoLog("camera_encode_failed", `${canvas.width}x${canvas.height}`)
                stop(null)
                toast(t("photo_failed"), true)
            })
        }
    })
}

// canvas.toBlob gives null when the phone is short of memory: try the other way once before giving up.
function canvasToJpeg(canvas, quality) {
    return new Promise((resolve, reject) => {
        canvas.toBlob((blob) => {
            if (blob && blob.size) return resolve(blob)
            try {
                const url = canvas.toDataURL("image/jpeg", quality)
                const bin = atob(url.split(",")[1] || "")
                if (bin.length < 100) return reject(new Error("empty"))
                const bytes = new Uint8Array(bin.length)
                for (let i = 0; i < bin.length; i++) bytes[i] = bin.charCodeAt(i)
                resolve(new Blob([bytes], { type: "image/jpeg" }))
            } catch (err) {
                reject(err)
            }
        }, "image/jpeg", quality)
    })
}

// The in-app camera did not start. The first tap is used up by then, so the phone's own camera
// is offered behind a button: a file picker opened without a fresh tap is ignored.
function cameraFallback(message) {
    const el = $("camera")
    $("cameraVideo").hidden = true
    $("cameraShot").hidden = true
    $("cameraStatus").hidden = true
    $("cameraFallbackText").textContent = message
    $("cameraFallback").hidden = false
    el.hidden = false
    if (tg) tg.BackButton.show()

    return new Promise((resolve) => {
        const stop = (result) => {
            el.hidden = true
            cameraCancel = null
            $("cameraPick").onclick = null
            $("cameraClose").onclick = null
            if (tg && $("sheet").hidden) tg.BackButton.hide()
            resolve(result)
        }
        cameraCancel = () => stop(null)
        $("cameraClose").onclick = () => stop(null)
        $("cameraPick").onclick = () => pickFile(true).then(stop)
    })
}

// The visit photo is off unless the server turns it on (VISIT_PHOTO=true): then a tap goes straight to the form.
const visitPhotoOn = () => !!(state.me && state.me.visitPhotoRequired)

// Step 1 of a visit: take the photo on the spot.
async function startCheckIn() {
    const shop = currentShop
    if (!visitPhotoOn()) {
        state.visitPhoto = null
        return renderCheckInForm()
    }
    photoLog("checkin_tap", shop && shop.shop ? `shop ${shop.shop.id}` : null)
    let photo = await takePhoto()
    if (!photo) return
    if (currentShop !== shop) return photoLog("photo_dropped", "another shop was opened")
    // A picture from the phone's own camera app (iPhone: 4000 px, several MB) is shrunk like the in-app camera's.
    if (photo instanceof File) {
        const original = photo
        photo = await resizeImage(photo, 1600).catch((err) => {
            photoLog("resize_failed", `${original.type || "?"} ${original.size} ${(err && err.type) || err || ""}`)
            return original
        })
        photoLog("photo_ready", `${photo.size}`)
    }
    if (currentShop !== shop) return photoLog("photo_dropped", "another shop was opened")
    state.visitPhoto = photo
    renderCheckInForm()
}

// Step 2: photo is there; pick the result, add a comment, save.
function renderCheckInForm() {
    const shop = currentShop.shop
    const previewUrl = state.visitPhoto ? URL.createObjectURL(state.visitPhoto) : null
    const nextDefault = addDays(state.today, shop.visitEveryDays)
    const outcomes = ["visited", "order", "no_one", "closed", "refused"]
    openSheet(`
        <h2>${esc(shop.name)}</h2>
        <form class="form" id="checkInForm">
            ${previewUrl ? `
            <span class="label">${esc(t("visit_photo"))}</span>
            <div class="visit-shot">
                <img src="${previewUrl}" alt="">
                <button type="button" class="btn small" id="retakeBtn">${IC.camera}${esc(t("retake"))}</button>
            </div>` : ""}
            <span class="label">${esc(t("outcome"))}</span>
            <div class="chips wrap">
                ${outcomes.map((o, i) => `
                    <label class="chip radio"><input type="radio" name="outcome" value="${o}" ${i === 0 ? "checked" : ""}>${esc(t("outcome_" + o))}</label>`).join("")}
            </div>
            <label><span>${esc(t("comment"))}</span><textarea name="comment" rows="3" maxlength="2000"></textarea></label>
            <label><span>${esc(t("next_visit_date"))}</span>
                <input type="date" name="nextVisitOn" value="${nextDefault}" min="${state.today}"></label>
            <button class="btn primary block big" type="submit">${IC.check}${esc(t("save"))}</button>
        </form>`)
    // after openSheet, which runs the previous sheet's closers
    if (previewUrl) {
        sheetClosers.add(function freePreview() {
            sheetClosers.delete(freePreview)
            URL.revokeObjectURL(previewUrl)
        })
        $("retakeBtn").addEventListener("click", startCheckIn)
    }

    $("checkInForm").addEventListener("submit", async (event) => {
        event.preventDefault()
        const form = event.target
        const btn = form.querySelector("button[type=submit]")
        btn.disabled = true
        btn.textContent = t("saving")
        // A fresh fix from the running GPS watch is used at once (waiting for a new one can take long).
        const pos = state.myPos && Date.now() - (state.myPosAt || 0) < 60000 ? state.myPos : await getPositionOnce()

        // Visit proof: warn before saving a check-in made away from the shop or without GPS.
        const d = pos ? distanceM(pos.lat, pos.lng, shop.latitude, shop.longitude) : null
        if (d == null || d > 200) {
            haptic("warning")
            const ok = await confirmAsync(d == null ? t("proof_no_gps") : t("proof_far", { d: formatDistance(d) }))
            if (!ok) {
                btn.disabled = false
                btn.textContent = t("save")
                return
            }
        }

        const item = {
            clientId: uuid(),
            shopId: shop.id,
            shopName: shop.name,
            photo: state.visitPhoto,
            body: {
                latitude: pos ? pos.lat : null,
                longitude: pos ? pos.lng : null,
                outcome: form.outcome.value,
                comment: form.comment.value,
                nextVisitOn: form.nextVisitOn.value || null,
                visitedAt: new Date().toISOString(),
            },
        }
        try {
            await sendVisit(item)
            if (item.photo) photoLog("visit_saved", `shop ${shop.id}`)
            haptic()
            state.visitPhoto = null
            toast(t("check_in_saved"))
            await loadShops()
            await openShop(shop.id)
            if (state.view === "today") renderToday()
        } catch (e) {
            if (e.status === 0 || [502, 503, 504].includes(e.status)) {
                // Weak or no internet, or the server is restarting: keep it on the phone and send it later.
                item.queued = true
                await queueAdd(item)
                haptic()
                state.visitPhoto = null
                await applyQueuedVisits()
                renderSyncPill()
                updateMap()
                updateMapPill()
                toast(t("saved_offline"))
                currentShop = { ...currentShop, shop: state.shops.find((s) => s.id === shop.id) || shop }
                renderShopSheet()
                if (state.view === "today") renderToday()
                return
            }
            if (item.photo) photoLog("visit_error", `${e.status} ${(e.data && e.data.error) || ""}`)
            btn.disabled = false
            btn.textContent = t("save")
            toast(e.message, true)
        }
    })
}

// ---------------------------------------------------------------- offline check-ins
// A check-in made without internet waits in the phone (IndexedDB, with its photo) and is sent as
// soon as the internet is back. The server saves each one once (clientId) with its real time.

const QUEUE_DB = "evim-offline"
let queueDbPromise = null

function queueDb() {
    if (!window.indexedDB) return Promise.reject(new Error("no IndexedDB"))
    queueDbPromise = queueDbPromise || new Promise((resolve, reject) => {
        const req = indexedDB.open(QUEUE_DB, 1)
        req.onupgradeneeded = () => req.result.createObjectStore("visits", { keyPath: "clientId" })
        req.onsuccess = () => resolve(req.result)
        req.onerror = () => reject(req.error)
    })
    return queueDbPromise
}

async function queueTx(mode, fn) {
    const db = await queueDb()
    return new Promise((resolve, reject) => {
        const tx = db.transaction("visits", mode)
        const result = fn(tx.objectStore("visits"))
        tx.oncomplete = () => resolve(result && "result" in result ? result.result : undefined)
        tx.onerror = () => reject(tx.error)
    })
}

const queueAdd = (item) => queueTx("readwrite", (s) => s.put(item)).then(refreshQueueCount)
const queueAll = () => queueTx("readonly", (s) => s.getAll()).catch(() => [])
const queueDelete = (id) => queueTx("readwrite", (s) => s.delete(id))

async function refreshQueueCount() {
    state.queueCount = (await queueAll()).length
    renderSyncPill()
}

// Upload the photo, then the visit. Short timeouts: on weak internet it is better to queue than to hang.
async function sendVisit(item) {
    const blob = item.photo instanceof Blob ? item.photo : null
    let photoId = item.photoId
    if (!photoId && blob) {
        const fd = new FormData()
        fd.append("file", blob, "photo.jpg")
        const started = Date.now()
        try {
            photoId = (await api("POST", "/api/photos", fd, 45000)).id
        } catch (e) {
            photoLog("upload_error", `${e.status} ${blob.size} ${Date.now() - started}ms ${item.queued ? "queued" : ""}`)
            throw e
        }
        photoLog("upload_ok", `${blob.size} ${Date.now() - started}ms ${item.queued ? "queued" : ""}`)
        item.photoId = photoId // a retry does not upload the photo again
    }
    // Only a queued check-in sends its time; a check-in sent right away is timed by the server.
    const body = { ...item.body, photoId, clientId: item.clientId }
    if (!item.queued) delete body.visitedAt
    return api("POST", `/api/shops/${item.shopId}/visits`, body, 20000)
}

// Show queued check-ins in the lists and on the map as already done.
async function applyQueuedVisits() {
    const items = await queueAll()
    state.queueCount = items.length
    for (const it of items) {
        const s = state.shops.find((x) => x.id === it.shopId)
        if (!s || (s.lastVisitAt && s.lastVisitAt >= it.body.visitedAt)) continue
        s.lastVisitAt = it.body.visitedAt
        if (it.body.nextVisitOn) s.nextVisitOn = it.body.nextVisitOn
        if (it.body.comment) s.lastComment = it.body.comment
    }
    renderSyncPill()
}

let flushing = false
async function flushQueue() {
    if (flushing || !state.me) return
    const items = await queueAll()
    state.queueCount = items.length
    if (!items.length) return renderSyncPill()
    flushing = true
    renderSyncPill()
    let sent = 0
    try {
        for (const it of items.sort((a, b) => a.body.visitedAt.localeCompare(b.body.visitedAt))) {
            try {
                await sendVisit(it)
                await queueDelete(it.clientId)
                sent++
            } catch (e) {
                if (e.status === 0 || e.status === 401 || e.status >= 500 || e.status === 429 || e.status === undefined) {
                    if (it.photoId) await queueTx("readwrite", (s) => s.put(it)) // keep the uploaded photo id
                    break // still offline: try again later
                }
                // The server will never take this one (e.g. older than 3 days): drop it and say so.
                await queueDelete(it.clientId)
                toast(t("queue_failed", { name: it.shopName, error: e.message }), true)
            }
        }
    } finally {
        flushing = false
        await refreshQueueCount()
    }
    if (sent) {
        toast(t("queue_sent", { n: sent }))
        await loadShops().catch(() => {})
        if (state.view === "today") renderToday()
    }
}

function setOffline(on) {
    if (state.offline === on) return
    state.offline = on
    renderSyncPill()
    if (!on) setTimeout(flushQueue, 500)
}

function renderSyncPill() {
    const pill = $("syncPill")
    if (!pill) return
    pill.hidden = !state.queueCount && !state.offline
    pill.classList.toggle("offline", !state.queueCount)
    pill.textContent = state.queueCount ? (flushing ? t("queue_sending") : t("queue_n", { n: state.queueCount })) : "📴 " + t("offline")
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
            <label><span>${esc(t("priority"))}</span><select name="priority">
                ${["A", "B", "C"].map((p) => `<option value="${p}" ${p === shop.priority ? "selected" : ""}>${esc(t("prio_" + p))}</option>`).join("")}
            </select><small class="muted">${esc(t("prio_hint"))}</small></label>
            <label><span>${esc(t("visit_every"))}</span><select name="visitEveryDays">
                ${[...new Set([7, 14, 21, 30, 60, shop.visitEveryDays])].sort((a, b) => a - b).map((n) =>
                    `<option value="${n}" ${n === shop.visitEveryDays ? "selected" : ""}>${esc(t("every_days", { n }))}</option>`).join("")}
            </select></label>
            <label><span>${esc(t("next_visit_date"))}</span><input name="nextVisitOn" type="date" value="${shop.nextVisitOn || ""}"></label>
            <button class="btn block" type="button" id="changePlaceBtn">${IC.pin}${esc(t("change_place"))}</button>
            <button class="btn primary block" type="submit">${esc(t("save"))}</button>
        </form>`)

    $("editShopForm").addEventListener("submit", async (event) => {
        event.preventDefault()
        const f = event.target
        try {
            await api("PUT", `/api/shops/${shop.id}`, {
                name: f.name.value,
                address: f.address.value,
                status: Number(f.status.value),
                notes: f.notes.value,
                visitEveryDays: Number(f.visitEveryDays.value),
                nextVisitOn: f.nextVisitOn.value || null,
                priority: f.priority.value,
            })
            haptic()
            toast(t("saved"))
            await loadShops()
            await openShop(shop.id)
        } catch (e) {
            toast(e.message, true)
        }
    })
    $("changePlaceBtn").addEventListener("click", () => changeShopPlace(shop))
    linkPriorityToInterval($("editShopForm"))
}

// Save a new place for the shop, keeping everything else as it is.
async function moveShop(shop, pos) {
    await api("PUT", `/api/shops/${shop.id}`, {
        name: shop.name,
        address: shop.address,
        status: shop.status,
        notes: shop.notes,
        visitEveryDays: shop.visitEveryDays,
        nextVisitOn: shop.nextVisitOn,
        priority: shop.priority,
        latitude: pos.lat,
        longitude: pos.lng,
    })
    haptic()
    toast(t("saved"))
    await loadShops()
    await openShop(shop.id)
}

async function changeShopPlace(shop) {
    const pos = await pickLocation(t("change_place"), { lat: shop.latitude, lng: shop.longitude })
    if (!pos) return openShop(shop.id)
    try {
        await moveShop(shop, pos)
    } catch (e) {
        toast(e.message, true)
    }
}

// Manager: offer to undo the last move of the shop.
async function showPreviousPlace(shop) {
    let prev
    try {
        prev = await api("GET", `/api/admin/shops/${shop.id}/previous-location`)
    } catch {
        return
    }
    const slot = $("prevPlace")
    if (!prev || !slot || !currentShop || currentShop.shop.id !== shop.id) return
    const dist = distanceM(prev.latitude, prev.longitude, shop.latitude, shop.longitude)
    slot.innerHTML = `<button class="btn block" type="button" id="restorePlaceBtn">${IC.route}${esc(t("restore_place", { d: formatDistance(dist) }))}</button>`
    $("restorePlaceBtn").addEventListener("click", async () => {
        if (!(await confirmAsync(t("restore_confirm", { d: formatDistance(dist) })))) return
        try {
            await moveShop(shop, { lat: prev.latitude, lng: prev.longitude })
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
    return new Promise((resolve) => {
        if (tg && tg.showConfirm) {
            // Telegram refuses a popup text over 256 characters (and old Telegram apps have no popups).
            const text = message.length > 256 ? message.slice(0, 254) + "…" : message
            try {
                return tg.showConfirm(text, (ok) => resolve(!!ok))
            } catch { /* fall back to the browser's dialog */ }
        }
        resolve(window.confirm(message))
    })
}

async function onSheetClick(event) {
    const el = event.target.closest("[data-action]")
    if (!el || !currentShop) return
    const shop = currentShop.shop
    switch (el.dataset.action) {
        case "checkin": return startCheckIn()
        case "route": return openLink(routeUrl(shop))
        case "show-on-map": return showOnMap(shop)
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
    const p = state.addPos || state.myPos
    $("addLocation").textContent = p ? t("location_set", { lat: p.lat.toFixed(5), lng: p.lng.toFixed(5) }) : t("location_unknown")
}

async function submitAddForm(event, force = false) {
    if (event) event.preventDefault()
    const f = $("addForm")
    const btn = f.querySelector("button[type=submit]")
    const pos = state.addPos || state.myPos || (await getPositionOnce())
    if (!pos) return toast(t("err_location"), true)

    btn.disabled = true
    btn.textContent = t("saving")
    try {
        const photoId = await uploadPhoto(state.addPhoto)
        const res = await api("POST", "/api/shops", {
            name: f.name.value,
            latitude: pos.lat,
            longitude: pos.lng,
            address: f.address.value,
            status: Number(f.status.value),
            notes: f.notes.value,
            visitEveryDays: Number(f.visitEveryDays.value),
            priority: f.priority.value,
            photoId,
            contact: f.phone.value ? { name: f.contactName.value, position: f.contactPosition.value, phone: f.phone.value, isPrimary: true } : null,
            force,
        })
        haptic()
        toast(t("saved"))
        f.reset()
        setAddPhoto(null)
        state.addPos = null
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

// Picking a priority suggests its visit interval: A every 7 days, B 14, C 30.
const PRIO_DAYS = { A: 7, B: 14, C: 30 }
function linkPriorityToInterval(form) {
    form.priority.addEventListener("change", () => {
        const n = PRIO_DAYS[form.priority.value]
        if (![...form.visitEveryDays.options].some((o) => Number(o.value) === n))
            form.visitEveryDays.add(new Option(t("every_days", { n }), n))
        form.visitEveryDays.value = String(n)
    })
}

function setAddPhoto(file) {
    state.addPhoto = file
    const img = $("addPhotoPreview")
    if (img.src) URL.revokeObjectURL(img.src)
    img.hidden = !file
    if (file) img.src = URL.createObjectURL(file)
    else img.removeAttribute("src")
}

// ---------------------------------------------------------------- manager

async function renderAdmin() {
    if (state.me.role !== "manager") return
    try {
        const [stats, agents] = await Promise.all([api("GET", "/api/admin/stats"), api("GET", "/api/admin/agents"), loadZones()])
        state.agents = agents
        renderZoneList()
        $("statsTable").innerHTML = `
            <tr><th>${esc(t("stats_agent"))}</th><th>${esc(t("stats_today"))}</th><th>${esc(t("stats_far"))}</th><th>${esc(t("stats_week"))}</th>
                <th>${esc(t("stats_found"))}</th><th>${esc(t("stats_found_week"))}</th></tr>
            ${stats.agents.map((a) => `
                <tr><td>${esc(a.name || a.telegramId)}</td><td>${a.visitsToday}</td><td class="${a.farToday ? "state-overdue" : ""}">${a.farToday}</td><td>${a.visits7Days}</td>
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
        $("mapLegend").hidden = true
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
        const pick = e.target.closest("[data-select]")
        if (pick) {
            const id = Number(pick.dataset.select)
            if (state.selected.has(id)) state.selected.delete(id)
            else state.selected.add(id)
            pick.classList.toggle("selected")
            pick.querySelector(".row-main").setAttribute("aria-pressed", String(state.selected.has(id)))
            renderBulkBar()
            return
        }
        const row = e.target.closest("[data-shop]")
        if (row) openShop(Number(row.dataset.shop))
    })
    $("sheetBody").addEventListener("click", onSheetClick)
    // Text boxes grow with their text instead of showing a resize handle.
    document.addEventListener("input", (e) => {
        if (e.target.tagName === "TEXTAREA") autoGrow(e.target)
    })
    $("sheetClose").addEventListener("click", closeSheet)
    // Keyboard: Escape closes the card; Enter or Space on a row opens it (rows are role="button").
    document.addEventListener("keydown", (e) => {
        if (e.key === "Escape" && (!$("sheet").hidden || cameraCancel)) return closeSheet()
        if ((e.key === "Enter" || e.key === " ") && e.target.matches && e.target.matches('[role="button"]:not(button)')) {
            e.preventDefault()
            e.target.click()
        }
    })
    $("sheetBackdrop").addEventListener("click", closeSheet)
    // iPhone: a swipe on the dimmed area would scroll the list behind the card.
    $("sheetBackdrop").addEventListener("touchmove", (e) => e.preventDefault(), { passive: false })
    if (tg) tg.BackButton.onClick(closeSheet)
    // iPhone: the on-screen keyboard covers the bottom of the page but not the layout, so a card
    // fixed to the bottom would hide the field being typed in. Lift the card above the keyboard.
    if (window.visualViewport) {
        const vv = window.visualViewport
        const lift = () => document.documentElement.style.setProperty("--kb",
            Math.max(0, Math.round(window.innerHeight - vv.height - vv.offsetTop)) + "px")
        vv.addEventListener("resize", lift)
        vv.addEventListener("scroll", lift)
    }
    $("sheet").addEventListener("focusin", (e) => {
        if (!e.target.matches("input, textarea, select")) return
        setTimeout(() => e.target.scrollIntoView({ block: "center", behavior: "smooth" }), 300)
    })
    $("addForm").addEventListener("submit", submitAddForm)
    document.querySelectorAll("[data-photo-input]").forEach((input) =>
        input.addEventListener("change", (e) => e.target.files[0] && setAddPhoto(e.target.files[0])))
    $("addZoneBtn").addEventListener("click", () => openZoneEditor(null))
    $("zoneList").addEventListener("click", (e) => {
        const row = e.target.closest("[data-zone]")
        if (row) openZoneEditor(state.zones.find((z) => z.id === Number(row.dataset.zone)))
    })
    $("addCameraBtn").addEventListener("click", async () => {
        const photo = await takePhoto()
        if (photo) setAddPhoto(photo)
    })
    $("summary").addEventListener("click", (e) => {
        const c = e.target.closest("[data-sum-filter]")
        if (!c) return
        state.listFilter = c.dataset.sumFilter
        renderChips()
        showView("shops")
    })
    $("mapPill").addEventListener("click", () => showView("today"))
    $("addLocateBtn").addEventListener("click", async () => {
        state.addPos = null
        if (!(await locateOnce())) toast(t("err_location"), true)
        showAddLocation()
    })
    $("addPickBtn").addEventListener("click", async () => {
        const pos = await pickLocation(t("pick_on_map"), state.addPos || state.myPos)
        if (pos) state.addPos = pos
        closeSheet()
        showAddLocation()
    })
    $("selectBtn").addEventListener("click", () => setSelecting(true))
    $("bulkCancel").addEventListener("click", () => setSelecting(false))
    $("bulkDelete").addEventListener("click", deleteSelected)
    $("agentForm").addEventListener("submit", submitAgentForm)
    $("shopFilterRow").addEventListener("change", (e) => {
        if (e.target.dataset.f) setFilter(e.target.dataset.f, e.target.value)
    })
    linkPriorityToInterval($("addForm"))
    $("syncPill").addEventListener("click", flushQueue)
    window.addEventListener("online", () => setTimeout(async () => {
        await flushQueue()
        loadShops().catch(() => {})
    }, 1000))
    $("reportShowBtn").addEventListener("click", async () => {
        try {
            const res = await api("GET", "/api/admin/report")
            // The report is Telegram HTML (<b>…</b>): show it as plain text here.
            const tmp = document.createElement("div")
            tmp.innerHTML = res.text.replace(/<(?!\/?b>)[^>]*>/g, "")
            $("reportText").textContent = tmp.textContent
            $("reportText").hidden = false
        } catch (e) {
            toast(e.message, true)
        }
    })
    $("reportSendBtn").addEventListener("click", async () => {
        try {
            await api("POST", "/api/admin/report/send")
            haptic()
            toast(t("report_sent"))
        } catch (e) {
            toast(e.message, true)
        }
    })
    $("agentList").addEventListener("click", onAgentListClick)
    $("logoutBtn").addEventListener("click", async () => {
        await api("POST", "/auth/logout").catch(() => {})
        window.location.reload()
    })
    // Refresh when the agent returns to the app, and every minute while it is open.
    document.addEventListener("visibilitychange", () => {
        if (!document.hidden && state.me) loadShops().catch(() => {})
    })
    setInterval(async () => {
        if (document.hidden || !state.me) return
        await flushQueue()
        loadShops().catch(() => {})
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
    await refreshQueueCount().catch(() => {})
    await loadShops().catch((e) => toast(e.message, true))
    flushQueue()
    // Keeps the app files on the phone so it opens without internet.
    if ("serviceWorker" in navigator) navigator.serviceWorker.register("/sw.js").catch(() => {})
    await loadZones()
    initMap()
    renderCurrentView()
}

start()
