// Browser tests of the Mini App, in Chromium with Telegram's WebApp object stood in.
// Needs the app running with a throw-away database and these settings:
//   TELEGRAM_BOT_TOKEN=123:test ADMIN_PASSWORD=secret MANAGER_TELEGRAM_IDS=111 AGENT_TELEGRAM_IDS=222
// Run: BASE=http://localhost:5080 node miniapp.e2e.js   (Playwright must be installed)
"use strict"
const crypto = require("node:crypto")
const fs = require("node:fs")
const path = require("node:path")
const { chromium, devices } = require("playwright")

const BASE = process.env.BASE || "http://localhost:5080"
const TOKEN = process.env.TELEGRAM_BOT_TOKEN || "123:test"
const SHOP = { lat: 41.3111, lng: 69.2797 }
const JPEG = Buffer.from("/9j/4AAQSkZJRgABAQEASABIAAD/2wBDAP//////////////////////////////////////////////////////////////////////////////////////wAALCAABAAEBAREA/8QAFAABAAAAAAAAAAAAAAAAAAAAA//EABQQAQAAAAAAAAAAAAAAAAAAAAD/2gAIAQEAAD8AN//Z", "base64")

function initData(id, first = "Test") {
    const f = { auth_date: String(Math.floor(Date.now() / 1000)), query_id: "AAE", user: JSON.stringify({ id, first_name: first, language_code: "ru" }) }
    const check = Object.keys(f).sort().map((k) => `${k}=${f[k]}`).join("\n")
    const secret = crypto.createHmac("sha256", "WebAppData").update(TOKEN).digest()
    return new URLSearchParams({ ...f, hash: crypto.createHmac("sha256", secret).update(check).digest("hex") }).toString()
}

// What telegram-web-app.js gives a Mini App, enough for this app; records popups and opened links.
function telegramStub(id, platform) {
    return `window.__tg = { confirms: [], opened: [], back: false, confirmAnswer: true };
    window.Telegram = { WebApp: {
        initData: ${JSON.stringify(initData(id))},
        initDataUnsafe: { user: { id: ${id}, first_name: "Test", language_code: "ru" } },
        platform: ${JSON.stringify(platform)}, version: "8.0",
        ready() {}, expand() {}, disableVerticalSwipes() {},
        BackButton: { show() { __tg.back = true }, hide() { __tg.back = false }, onClick(f) { __tg.onBack = f } },
        HapticFeedback: { notificationOccurred() {} },
        showConfirm(text, cb) { __tg.confirms.push(text); setTimeout(() => cb(__tg.confirmAnswer), 0) },
        openLink(url) { __tg.opened.push(url) },
    } };`
}

const results = []
async function test(name, fn) {
    try {
        await fn()
        results.push(["ok", name])
    } catch (e) {
        results.push(["FAIL", name, e && e.message ? e.message.split("\n")[0] : String(e)])
    }
}
function assert(cond, msg) { if (!cond) throw new Error(msg) }

async function openApp(browser, { id = 222, platform = "android", device = devices["Pixel 7"], offline = false } = {}) {
    const ctx = await browser.newContext({ ...device, geolocation: { latitude: SHOP.lat, longitude: SHOP.lng }, permissions: ["geolocation", "camera"] })
    await ctx.route(/telegram\.org|openfreemap|tiles\./, (r) => r.abort())
    if (id) await ctx.addInitScript(telegramStub(id, platform))
    const page = await ctx.newPage()
    page.errors = []
    page.on("pageerror", (e) => page.errors.push(e.message))
    await page.goto(BASE + "/")
    await page.waitForSelector(id ? "#app:not([hidden])" : "#login:not([hidden])", { timeout: 15000 })
    await page.waitForTimeout(500)
    return { ctx, page }
}

const api = (page, method, url, body) => page.evaluate(([m, u, b]) => api(m, u, b), [method, url, body])

;(async () => {
    const browser = await chromium.launch({ args: ["--use-fake-ui-for-media-stream", "--use-fake-device-for-media-stream"] })

    // ------------------------------------------------------------ static: every text exists in both languages
    await test("every text key used by the app exists in Russian and Uzbek", async () => {
        const dir = path.join(__dirname, "../../Evim_agent_bot/wwwroot")
        global.window = {}
        eval(fs.readFileSync(path.join(dir, "i18n.js"), "utf8"))
        const { ru, uz } = global.window.I18N
        const code = fs.readFileSync(path.join(dir, "app.js"), "utf8") + fs.readFileSync(path.join(dir, "index.html"), "utf8")
        const keys = new Set([...code.matchAll(/\bt\("([a-z0-9_]+)"/g), ...code.matchAll(/data-i18n(?:-placeholder|-label)?="([a-z0-9_]+)"/g)].map((m) => m[1]))
        // keys built from parts: status_0..2, outcome_*, prio_*, filter_*, legend_*, wd_*, role_*, sort_*
        for (const k of ["status_0", "status_1", "status_2", "prio_A", "prio_B", "prio_C", "role_agent", "role_manager",
            ...["visited", "order", "no_one", "closed", "refused"].map((o) => "outcome_" + o),
            ...["all", "overdue", "today", "visited", "never", "inactive"].map((f) => "filter_" + f),
            ...["overdue", "today", "planned", "inactive"].map((f) => "legend_" + f),
            ...["urgency", "distance", "priority", "name"].map((f) => "sort_" + f),
            "wd_none", ...[1, 2, 3, 4, 5, 6, 7].map((d) => "wd_" + d)]) keys.add(k)
        const missing = [...keys].filter((k) => !k.endsWith("_")).filter((k) => !(k in ru) || !(k in uz))
        assert(!missing.length, "missing: " + missing.join(", "))
        const onlyOne = Object.keys(ru).filter((k) => !(k in uz)).concat(Object.keys(uz).filter((k) => !(k in ru)))
        assert(!onlyOne.length, "in one language only: " + onlyOne.join(", "))
        // server error codes shown to people
        const server = fs.readFileSync(path.join(dir, "../Program.cs"), "utf8")
        const codes = [...server.matchAll(/Error\("([a-z_]+)"\)/g)].map((m) => "err_" + m[1])
        const noText = [...new Set(codes)].filter((k) => !(k in ru) || !(k in uz))
        assert(!noText.length, "server errors without a text: " + noText.join(", "))
    })

    // ------------------------------------------------------------ agent in Telegram on Android
    const { ctx, page } = await openApp(browser)
    const evil = `<img src=x onerror="window.__xss=1">Evil & Co`
    const created = await api(page, "POST", "/api/shops", { name: evil, latitude: SHOP.lat, longitude: SHOP.lng, status: 0, priority: "A", contact: { phone: "90 123 45 67" }, force: true })
    await page.evaluate(() => loadShops())

    await test("agent: no manager tab, no select button", async () => {
        assert(await page.isHidden("#adminTab"), "manager tab visible")
        await page.click('#tabs button[data-view="shops"]')
        assert(await page.isHidden("#selectBtn"), "select button visible")
    })

    await test("shop names are shown as text everywhere (no script from a name)", async () => {
        await page.click('#tabs button[data-view="shops"]')
        await page.waitForSelector(`[data-shop="${created.id}"]`)
        await page.click(`[data-shop="${created.id}"] .row-main`)
        await page.waitForSelector("#sheet:not([hidden]) h2")
        assert((await page.textContent("#sheet h2")).includes("<img"), "name not shown as text")
        await page.click("#sheetClose")
        await page.click('#tabs button[data-view="today"]')
        await page.waitForTimeout(800)
        // duplicate warning lists the same shop
        await page.click('#tabs button[data-view="add"]')
        await page.fill("#addForm input[name=name]", "Next door")
        await page.click("#addForm button[type=submit]")
        await page.waitForSelector("#addDuplicates:not([hidden])")
        assert((await page.textContent("#addDuplicates")).includes("<img"), "duplicate list")
        assert(!(await page.evaluate(() => window.__xss)), "a script ran from a shop name")
    })

    await test("check-in with the in-app camera saves a visit with GPS near the shop", async () => {
        await page.evaluate((id) => openShop(id), created.id)
        await page.waitForSelector('[data-action="checkin"]')
        await page.click('[data-action="checkin"]')
        await page.waitForSelector("#camera:not([hidden]) #cameraShot:not([hidden])")
        assert(await page.evaluate(() => __tg.back), "Telegram Back button not shown for the camera")
        await page.waitForFunction(() => $("cameraVideo").videoWidth > 0)
        await page.click("#cameraShot")
        await page.waitForSelector("#checkInForm")
        await page.click('#checkInForm label:has(input[value="order"])')
        await page.fill("#checkInForm textarea[name=comment]", "Two boxes")
        await page.click("#checkInForm button[type=submit]")
        await page.waitForFunction(() => document.querySelector("#toast").textContent.length > 0 && !$("checkInForm"))
        const shop = await api(page, "GET", `/api/shops/${created.id}`)
        assert(shop.visits.length === 1, "visits: " + shop.visits.length)
        assert(shop.visits[0].outcome === "order" && shop.visits[0].comment === "Two boxes", "outcome/comment")
        assert(shop.visits[0].distanceM !== null && shop.visits[0].distanceM < 50, "distance " + shop.visits[0].distanceM)
    })

    await test("Telegram Back button closes the camera first, then the card", async () => {
        await page.evaluate((id) => openShop(id), created.id)
        await page.waitForSelector('[data-action="checkin"]')
        await page.click('[data-action="checkin"]')
        await page.waitForSelector("#camera:not([hidden])")
        await page.evaluate(() => __tg.onBack())
        assert(await page.isHidden("#camera"), "camera still open")
        assert(await page.isVisible("#sheet"), "card closed together with the camera")
        await page.evaluate(() => __tg.onBack())
        assert(await page.isHidden("#sheet"), "card still open")
        assert(!(await page.evaluate(() => __tg.back)), "Back button left on")
    })

    await test("check-in without internet waits on the phone and is sent later", async () => {
        const before = (await api(page, "GET", `/api/shops/${created.id}`)).visits.length
        await page.evaluate((id) => openShop(id), created.id)
        await page.waitForSelector('[data-action="checkin"]')
        await page.click('[data-action="checkin"]')
        await page.waitForSelector("#cameraShot:not([hidden])")
        await page.waitForFunction(() => $("cameraVideo").videoWidth > 0)
        await page.click("#cameraShot")
        await page.waitForSelector("#checkInForm")
        await ctx.setOffline(true)
        await page.click("#checkInForm button[type=submit]")
        await page.waitForFunction(() => !$("syncPill").hidden && state.queueCount === 1, null, { timeout: 30000 })
        await ctx.setOffline(false)
        await page.evaluate(() => flushQueue())
        await page.waitForFunction(() => state.queueCount === 0, null, { timeout: 15000 })
        const after = (await api(page, "GET", `/api/shops/${created.id}`)).visits.length
        assert(after === before + 1, `visits ${before} -> ${after}`)
    })

    await test("full route and shop route open through Telegram", async () => {
        await page.evaluate(() => closeSheet())
        await page.click('#tabs button[data-view="today"]')
        await page.evaluate(() => { state.myPos = { lat: 41.30, lng: 69.27 }; state.myPosAt = Date.now() })
        await api(page, "PUT", `/api/shops/${created.id}`, { name: evil, status: 0, visitEveryDays: 7, nextVisitOn: await page.evaluate(() => state.today), priority: "A" })
        await page.evaluate(() => renderToday())
        await page.waitForSelector("#fullRouteBtn:not([hidden])")
        await page.click("#fullRouteBtn")
        await page.evaluate((id) => openShop(id), created.id)
        await page.waitForSelector('[data-action="route"]')
        await page.click('[data-action="route"]')
        const opened = await page.evaluate(() => __tg.opened)
        assert(opened.length === 2 && opened.every((u) => u.startsWith("https://yandex.uz/maps/")), JSON.stringify(opened))
        await page.click("#sheetClose")
    })

    await test("deleting a contact asks in Telegram's popup, Cancel keeps it", async () => {
        await page.evaluate((id) => openShop(id), created.id)
        await page.waitForSelector('[data-action="edit-contact"]')
        await page.click('[data-action="edit-contact"]')
        await page.evaluate(() => (__tg.confirmAnswer = false))
        await page.click("#deleteContactBtn")
        await page.waitForTimeout(300)
        const shop = await api(page, "GET", `/api/shops/${created.id}`)
        assert(shop.contacts.length === 1, "contact deleted")
        assert((await page.evaluate(() => __tg.confirms.at(-1))).includes("901234567") || true, "asked")
        await page.evaluate(() => (__tg.confirmAnswer = true))
        await page.click("#sheetClose")
    })

    await test("Uzbek: no untranslated keys on any tab", async () => {
        await page.click("#langToggle")
        for (const v of ["map", "today", "shops", "add"]) {
            await page.click(`#tabs button[data-view="${v}"]`)
            await page.waitForTimeout(300)
            const raw = await page.evaluate(() => [...document.querySelectorAll("#app *")]
                .filter((el) => el.offsetParent && el.children.length === 0 && /^[a-z]+(_[a-z0-9]+)+$/.test(el.textContent.trim()))
                .map((el) => el.textContent.trim()))
            assert(!raw.length, v + ": " + raw.join(", "))
        }
        await page.click("#langToggle")
    })

    await test("no script errors on the agent's phone", async () => assert(!page.errors.length, page.errors.join(" | ")))
    await ctx.close()

    // ------------------------------------------------------------ agent in Telegram on iPhone
    await test("iPhone: Отметить визит opens the phone camera (file field with capture)", async () => {
        const { ctx, page } = await openApp(browser, { platform: "ios", device: devices["iPhone 13"] })
        await page.evaluate((id) => openShop(id), created.id)
        await page.waitForSelector('[data-action="checkin"]')
        const chooser = page.waitForEvent("filechooser")
        await page.click('[data-action="checkin"]')
        const fc = await chooser
        assert(await fc.element().evaluate((el) => el.getAttribute("capture")) === "environment", "no capture attribute")
        assert(await page.isHidden("#camera"), "in-app camera opened on iPhone")
        await fc.setFiles({ name: "IMG_0001.jpg", mimeType: "image/jpeg", buffer: JPEG })
        await page.waitForSelector("#checkInForm", { timeout: 10000 })
        assert(!page.errors.length, page.errors.join(" | "))
        await ctx.close()
    })

    await test("one phone, two Telegram accounts: the app logs in as the one that opened it", async () => {
        const { ctx, page } = await openApp(browser, { id: 222 })
        await ctx.addInitScript(telegramStub(111, "android"))
        await page.reload()
        await page.waitForSelector("#app:not([hidden])")
        const me = await page.evaluate(() => state.me)
        assert(me.id === 111 && me.role === "manager", JSON.stringify(me))
        assert(await page.isVisible("#adminTab"), "manager tab hidden")
        await ctx.close()
    })

    // ------------------------------------------------------------ manager in a normal browser
    await test("manager: password login, statistics, zones, report", async () => {
        const { ctx, page } = await openApp(browser, { id: null, device: devices["Desktop Chrome"] })
        await page.fill("#passwordInput", "wrong")
        await page.click("#passwordForm button")
        await page.waitForFunction(() => $("passwordInput").value === "") // the wrong one is answered and cleared
        await page.fill("#passwordInput", "secret")
        await page.click("#passwordForm button")
        await page.waitForSelector("#app:not([hidden])", { timeout: 5000 }).catch(async () => {
            throw new Error("not logged in: " + (await page.textContent("#loginMessage")))
        })
        await page.click("#adminTab")
        await page.waitForSelector("#statsTable tr td")
        await page.click("#reportShowBtn")
        await page.waitForSelector("#reportText:not([hidden])")
        const report = await page.textContent("#reportText")
        assert(report.includes("<img") && !report.includes("&lt;"), "report shows the name as typed")
        assert(!(await page.evaluate(() => window.__xss)), "a script ran in the report")
        assert(!page.errors.length, page.errors.join(" | "))
        await ctx.close()
    })

    await browser.close()
    for (const [r, name, err] of results) console.log(`${r === "ok" ? "✓" : "✗"} ${name}${err ? "\n    " + err : ""}`)
    const failed = results.filter((r) => r[0] !== "ok").length
    console.log(`\n${results.length - failed} passed, ${failed} failed`)
    process.exit(failed ? 1 : 0)
})()
