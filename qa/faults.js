// Photo step under failure conditions phones really hit. Each case: what does the agent see?
const { open, toastText } = require("./harness")
const PHOTO = process.env.PHOTO || "/home/user/qa/shelf_busy.jpg"
const cases = {
  // Android (in-app camera)
  "android: camera permission refused": { platform: "android", gum: "deny" },
  "android: camera busy (another app)": { platform: "android", gum: "busy" },
  "android: permission prompt never answers": { platform: "android", gum: "hang" },
  "android: camera opens but no frames yet": { platform: "android", gum: "noframes" },
  "android: camera opens slowly (3 s)": { platform: "android", gum: "slow" },
  "android: photo encode fails (toBlob null)": { platform: "android", gum: "ok", toBlobNull: true },
  // iPhone (phone camera via file field)
  "ios: photo returned normally": { platform: "ios" },
  "ios: agent cancels camera": { platform: "ios", cancel: true },
  "ios: photo cannot be decoded for resize": { platform: "ios", badImage: true },
  // network / server
  "upload: slow 3G (50 KB/s)": { platform: "ios", slow: 50 },
  "upload: server 500": { platform: "ios", serverStatus: 500 },
  "upload: server 502 HTML (restart)": { platform: "ios", serverStatus: 502 },
  "upload: connection drops": { platform: "ios", abortUpload: true },
}
const gumScript = (mode) => `
  (() => {
    const real = navigator.mediaDevices && navigator.mediaDevices.getUserMedia.bind(navigator.mediaDevices)
    const err = (n) => Object.assign(new Error(n), { name: n })
    window.__gumCalls = 0
    navigator.mediaDevices.getUserMedia = async (c) => {
      window.__gumCalls++
      if (${JSON.stringify(mode)} === "deny") throw err("NotAllowedError")
      if (${JSON.stringify(mode)} === "busy") throw err("NotReadableError")
      if (${JSON.stringify(mode)} === "hang") return new Promise(() => {})
      if (${JSON.stringify(mode)} === "slow") await new Promise(r => setTimeout(r, 3000))
      const s = await real(c)
      if (${JSON.stringify(mode)} === "noframes") {
        const c2 = document.createElement("canvas"); c2.width = 0; c2.height = 0
        return c2.captureStream(0) // a stream with no picture
      }
      return s
    }
  })();`
async function run(name, c) {
  const { browser, ctx, page } = await open({ device: c.platform === "ios" ? "iPhone 15" : "Galaxy S24", platform: c.platform })
  if (c.gum) await page.evaluate(gumScript(c.gum))
  if (c.toBlobNull) await page.evaluate(() => { HTMLCanvasElement.prototype.toBlob = function (cb) { setTimeout(() => cb(null), 10) } })
  if (c.badImage) await page.evaluate(() => { const I = window.Image; window.Image = function () { const i = new I(); setTimeout(() => i.onerror && i.onerror(new Event("error")), 50); Object.defineProperty(i, "src", { set() {}, get() { return "" } }); return i } })
  if (c.serverStatus) await ctx.route("**/api/photos", (r) => r.fulfill({ status: c.serverStatus, contentType: c.serverStatus === 502 ? "text/html" : "application/json", body: c.serverStatus === 502 ? "<html>502 Bad Gateway</html>" : "{}" }))
  if (c.abortUpload) await ctx.route("**/api/photos", (r) => r.abort("connectionreset"))
  if (c.slow) await ctx.route("**/api/photos", async (r) => { const len = (r.request().postDataBuffer() || []).length; await new Promise((ok) => setTimeout(ok, len / c.slow)); r.continue() })
  await page.waitForTimeout(2000)
  const id = await page.evaluate(async () => (await (await fetch("/api/shops", { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ name: "Fault " + Math.random(), latitude: 41.311, longitude: 69.279, status: 0, force: true }) })).json()).id)
  await page.evaluate((id) => openShop(id), id)
  await page.waitForSelector('[data-action="checkin"]')
  const seen = []
  const fc = page.waitForEvent("filechooser", { timeout: 4000 }).catch(() => null)
  await page.click('[data-action="checkin"]')
  if (c.platform === "ios") {
    const ch = await fc
    if (ch) { if (c.cancel) await ch.element().evaluate((e) => e.dispatchEvent(new Event("cancel"))); else await ch.setFiles(PHOTO) }
  } else {
    await page.waitForTimeout(c.gum === "hang" ? 11000 : c.gum === "noframes" ? 1000 : c.gum === "slow" ? 1500 : 1000)
    seen.push("status text: " + ((await page.locator("#cameraStatus").isVisible().catch(() => false)) ? await page.locator("#cameraStatus").textContent() : "(none)"))
    seen.push("camera overlay visible: " + await page.locator("#camera").isVisible())
    seen.push("fallback panel: " + await page.locator("#cameraFallback").isVisible() + " " + (await page.locator("#cameraFallbackText").textContent()))
    if (await page.locator("#cameraShot").isVisible()) {
      await page.click("#cameraShot", { force: true, timeout: 2000 }).catch(() => {}) // tap at once, like an agent in a hurry
      await page.waitForTimeout(800)
      seen.push("after quick shutter tap, form open: " + (await page.locator("#checkInForm").count() > 0) + ", camera still open: " + await page.locator("#camera").isVisible())
      if (await page.locator("#camera").isVisible()) {
        await page.waitForTimeout(c.gum === "noframes" ? 6500 : 2500)
        seen.push("later: fallback panel " + await page.locator("#cameraFallback").isVisible() + " " + (await page.locator("#cameraFallbackText").textContent()))
        await page.click("#cameraShot", { timeout: 2000 }).catch(() => {}); await page.waitForTimeout(800)
      }
    }
  }
  await page.waitForTimeout(1500)
  const formOpen = await page.locator("#checkInForm").count() > 0
  seen.push("check-in form open: " + formOpen + " | toast: " + ((await page.locator("#toast").isVisible()) ? await toastText(page) : "(none)"))
  if (formOpen) {
    seen.push("photo bytes: " + await page.evaluate(() => state.visitPhoto && state.visitPhoto.size))
    const t0 = Date.now()
    await page.click('#checkInForm button[type=submit]')
    await page.waitForFunction(() => !document.querySelector("#checkInForm") || !document.querySelector("#checkInForm button[type=submit]").disabled, null, { timeout: 70000 }).catch(() => seen.push("still saving after 70 s"))
    seen.push(`after save (${Math.round((Date.now() - t0) / 1000)} s): form open ${await page.locator("#checkInForm").count() > 0} | toast: ${(await page.locator("#toast").isVisible()) ? await toastText(page) : "(none)"} | queue ${await page.evaluate(() => state.queueCount)}`)
  }
  if (c.platform === "android" && await page.locator("#cameraPick").isVisible()) {
    const fc2 = page.waitForEvent("filechooser", { timeout: 3000 }).catch(() => null)
    await page.click("#cameraPick")
    const ch2 = await fc2
    if (ch2) { await ch2.setFiles(PHOTO); await page.waitForTimeout(1500); seen.push("phone camera button -> form open: " + (await page.locator("#checkInForm").count() > 0)) }
  }
  await page.waitForTimeout(1800)
  const ev = await page.evaluate(() => typeof photoLogBuffer === "undefined" ? null : null)
  const gum = await page.evaluate(() => window.__gumCalls)
  if (gum !== undefined) seen.push("getUserMedia calls: " + gum)
  await browser.close()
  return seen
}
;(async () => {
  const only = process.argv[2]
  for (const [name, c] of Object.entries(cases)) {
    if (only && !name.includes(only)) continue
    try { console.log("\n## " + name + "\n  " + (await run(name, c)).join("\n  ")) } catch (e) { console.log("\n## " + name + "\n  HARNESS ERROR " + e.message.split("\n")[0]) }
  }
})()
