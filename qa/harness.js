const crypto = require("crypto")
const { chromium, devices } = require("playwright")
const TOKEN = "123456:TESTTOKENtesttokenTESTTOKENtesttoken"
const BASE = process.env.BASE || "http://localhost:5081"

function initData(id, first = "Agent") {
  const user = JSON.stringify({ id, first_name: first, language_code: "ru" })
  const fields = { auth_date: String(Math.floor(Date.now() / 1000)), query_id: "AAA", user }
  const dcs = Object.keys(fields).sort().map((k) => `${k}=${fields[k]}`).join("\n")
  const secret = crypto.createHmac("sha256", "WebAppData").update(TOKEN).digest()
  const hash = crypto.createHmac("sha256", secret).update(dcs).digest("hex")
  return new URLSearchParams({ ...fields, hash }).toString()
}

// Stand-in for telegram-web-app.js (telegram.org is not reachable here).
function tgStub(id, platform, confirmAnswer = true) {
  const data = initData(id)
  return `
  (function(){
    const noop = () => {}
    const q = new URLSearchParams(${JSON.stringify(data)})
    window.__tgCalls = []
    const btn = { show: noop, hide: noop, onClick: noop, offClick: noop, setText: noop, enable: noop, disable: noop, isVisible:false }
    window.Telegram = { WebApp: {
      initData: ${JSON.stringify(data)},
      initDataUnsafe: { user: JSON.parse(q.get("user")), auth_date: q.get("auth_date") },
      platform: ${JSON.stringify(platform)}, version: "8.0", colorScheme: "light", themeParams: {},
      ready: noop, expand: noop, close: noop, disableVerticalSwipes: noop, enableClosingConfirmation: noop,
      onEvent: noop, offEvent: noop, setHeaderColor: noop, setBackgroundColor: noop,
      openLink: (u) => window.__tgCalls.push(["openLink", u]), openTelegramLink: (u) => window.__tgCalls.push(["openTelegramLink", u]),
      showAlert: (m, cb) => { window.__tgCalls.push(["alert", m]); cb && cb() },
      showConfirm: (m, cb) => { window.__tgCalls.push(["confirm", m]); setTimeout(() => cb(window.__confirmAnswer ?? ${confirmAnswer}), 10) },
      showPopup: (p, cb) => { window.__tgCalls.push(["popup", p]); cb && cb("ok") },
      BackButton: btn, MainButton: btn, SecondaryButton: btn,
      HapticFeedback: { impactOccurred: noop, notificationOccurred: noop, selectionChanged: noop },
      CloudStorage: {}, isVersionAtLeast: () => true,
    } }
  })();`
}

async function open({ device, platform, tgId = 1001, geo = { latitude: 41.311, longitude: 69.279 }, headless = true, browser }) {
  const own = !browser
  browser = browser || await chromium.launch({ headless, args: ["--use-fake-device-for-media-stream", "--use-fake-ui-for-media-stream"] })
  const dev = typeof device === "string" ? devices[device] : device
  const ctx = await browser.newContext({ ...dev, deviceScaleFactor: 1, geolocation: geo, permissions: ["geolocation", "camera"], serviceWorkers: "block" })
  await ctx.route(/^https?:\/\/(?!localhost)/, (r) => r.abort()) // map tiles etc. are not reachable here
  await ctx.route("https://telegram.org/**", (r) => r.fulfill({ contentType: "text/javascript", body: platform === "none" ? "" : tgStub(tgId, platform) }))
  const page = await ctx.newPage()
  page.errors = []
  page.on("pageerror", (e) => page.errors.push("pageerror: " + e.message))
  page.on("console", (m) => { if (m.type() === "error") page.errors.push("console: " + m.text()) })
  page.on("dialog", (d) => { page.errors.push("dialog: " + d.message()); d.accept() })
  await page.goto(BASE + "/")
  return { browser, ctx, page, own }
}

const toastText = (page) => page.locator("#toast").textContent().catch(() => "")
module.exports = { open, initData, BASE, toastText, devices }
