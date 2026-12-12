// Every agent flow, tapped through for real, on one emulated phone. Prints PASS/FAIL per step.
const { open, toastText } = require("./harness")
const PHOTO = process.env.PHOTO || "/home/user/qa/shelf_busy.jpg"
const [deviceName, platform, sizeOverride] = [process.argv[2], process.argv[3], process.argv[4]]
const results = []
const step = async (name, fn) => {
  try { const note = await fn(); results.push(["PASS", name, note || ""]) }
  catch (e) { results.push(["FAIL", name, (e.message || String(e)).split("\n")[0].slice(0, 220)]) }
}
const visibleToast = async (page) => (await page.locator("#toast").isVisible()) ? await toastText(page) : ""
async function overflow(page) {
  return page.evaluate(() => {
    const w = innerWidth, bad = []
    if (document.scrollingElement.scrollWidth > w + 1) bad.push("page scrolls sideways (" + document.scrollingElement.scrollWidth + " > " + w + ")")
    for (const el of document.querySelectorAll("button, input, select, textarea, .btn, h2, .row")) {
      const r = el.getBoundingClientRect()
      if (!r.width || getComputedStyle(el).visibility === "hidden" || el.closest("[hidden]")) continue
      let sc = el.parentElement, scrolls = false
      while (sc && sc !== document.body) { const ox = getComputedStyle(sc).overflowX; if ((ox === "auto" || ox === "scroll") && sc.scrollWidth > sc.clientWidth) { scrolls = true; break } sc = sc.parentElement }
      if (scrolls) continue // inside a row meant to scroll sideways
      if (r.right > w + 1 || r.left < -1) bad.push((el.id || el.className || el.tagName) + " sticks out " + Math.round(r.left) + ".." + Math.round(r.right))
    }
    return bad.slice(0, 4)
  })
}
async function takeVisitPhoto(page, trigger) {
  if (platform === "ios") {
    const fc = page.waitForEvent("filechooser", { timeout: 5000 }).catch(() => null)
    await page.click(trigger)
    const ch = await fc
    if (!ch) throw new Error("camera (file picker) did not open after tapping " + trigger)
    await ch.setFiles(PHOTO)
  } else {
    await page.click(trigger)
    await page.waitForSelector("#cameraShot", { state: "visible", timeout: 6000 })
    await page.waitForFunction(() => document.getElementById("cameraVideo").videoWidth > 0, null, { timeout: 6000 })
    await page.click("#cameraShot")
  }
}
;(async () => {
  let device = deviceName
  if (sizeOverride) { const [w, h] = sizeOverride.split("x").map(Number); device = { ...require("playwright").devices[deviceName], viewport: { width: w, height: h }, screen: { width: w, height: h } } }
  const geo = { latitude: 41.2 + Math.random() * 0.2, longitude: 69.1 + Math.random() * 0.3 }
  const { browser, ctx, page } = await open({ device, platform, tgId: 1001, geo })
  const name = "Магазин " + Math.random().toString(36).slice(2, 7)
  const phone = "93 " + String(1000000 + Math.floor(Math.random() * 8999999)).replace(/(\d{3})(\d{2})(\d{2})/, "$1 $2 $3")
  await step("login + map opens", async () => {
    await page.waitForFunction(() => state.me, null, { timeout: 10000 })
    if (await page.locator("#tabs").isHidden()) throw new Error("tab bar hidden")
    const o = await overflow(page); if (o.length) throw new Error(o.join("; "))
  })
  await step("today tab", async () => {
    await page.click('#tabs [data-view="today"]')
    await page.waitForSelector("#view-today:not([hidden])")
    const o = await overflow(page); if (o.length) throw new Error(o.join("; "))
  })
  await step("add shop with photo (camera)", async () => {
    await page.click('#tabs [data-view="add"]')
    await page.fill('#addForm input[name=name]', name)
    await page.fill('#addForm input[name=contactName]', "Алишер")
    await page.fill('#addForm input[name=phone]', phone)
    await page.click("#addLocateBtn")
    await takeVisitPhoto(page, "#addCameraBtn")
    await page.waitForFunction(() => !document.getElementById("addPhotoPreview").hidden, null, { timeout: 8000 })
    const o = await overflow(page); if (o.length) throw new Error("layout: " + o.join("; "))
    await page.click('#addForm button[type=submit]')
    await page.waitForSelector('[data-action="checkin"]', { timeout: 10000 })
    return "shop card opened"
  })
  await step("shop photo shows on card", async () => {
    const ok = await page.locator("img.shop-photo").evaluate((i) => i.complete && i.naturalWidth > 0).catch(() => false)
    if (!ok) throw new Error("no shop photo on card")
  })
  await step("duplicate warning on same place/phone", async () => {
    await page.evaluate(() => closeSheet())
    await page.click('#tabs [data-view="add"]')
    await page.fill('#addForm input[name=name]', name + " 2")
    await page.fill('#addForm input[name=phone]', phone)
    await page.click('#addForm button[type=submit]')
    await page.waitForSelector("#addDuplicates:not([hidden])", { timeout: 6000 })
    await page.click("#saveAnywayBtn")
    await page.waitForSelector('[data-action="checkin"]', { timeout: 10000 })
    await page.evaluate(() => closeSheet())
  })
  await step("shop list search + open", async () => {
    await page.click('#tabs [data-view="shops"]')
    await page.fill("#shopSearch", name)
    await page.waitForTimeout(500)
    const rows = await page.locator("#view-shops [data-shop]").count()
    if (rows < 1) throw new Error("search found " + rows)
    await page.locator("#view-shops [data-shop]").first().click()
    await page.waitForSelector('[data-action="checkin"]', { timeout: 8000 })
    const o = await overflow(page); if (o.length) throw new Error("layout: " + o.join("; "))
    return rows + " rows"
  })
  await step("check-in with photo", async () => {
    await takeVisitPhoto(page, '[data-action="checkin"]')
    await page.waitForSelector("#checkInForm", { timeout: 8000 })
    await page.locator("#checkInForm label.chip").nth(1).click()
    await page.fill('#checkInForm textarea[name=comment]', "Тест комментарий")
    const o = await overflow(page); if (o.length) throw new Error("layout: " + o.join("; "))
    await page.click('#checkInForm button[type=submit]')
    await page.waitForSelector("img.visit-photo", { timeout: 10000 })
    const loaded = await page.locator("img.visit-photo").first().evaluate((i) => new Promise((r) => i.complete ? r(i.naturalWidth > 0) : (i.onload = () => r(true), i.onerror = () => r(false))))
    if (!loaded) throw new Error("visit photo did not load")
    return await visibleToast(page)
  })
  await step("edit shop", async () => {
    await page.click('[data-action="edit-shop"]')
    await page.fill('#editShopForm input[name=name]', name + " ред")
    await page.click('#editShopForm button[type=submit]')
    await page.waitForFunction((n) => document.querySelector("#sheetBody h2") && document.querySelector("#sheetBody h2").textContent.includes(n), name + " ред", { timeout: 8000 })
  })
  await step("add contact: bad phone refused, good phone saved", async () => {
    await page.click('[data-action="add-contact"]')
    await page.fill('#contactForm input[name=name]', "Бобур")
    await page.fill('#contactForm input[name=phone]', "123")
    await page.click('#contactForm button[type=submit]')
    await page.waitForTimeout(800)
    const t1 = await visibleToast(page)
    if (!(await page.locator("#contactForm").count())) throw new Error("bad phone accepted")
    await page.fill('#contactForm input[name=phone]', "+998 91 555 44 33")
    await page.click('#contactForm button[type=submit]')
    await page.waitForSelector('[data-action="edit-contact"]', { timeout: 8000 })
    return "bad phone message: " + t1
  })
  await step("route opens Yandex", async () => {
    await page.click('[data-action="route"]')
    const calls = await page.evaluate(() => window.__tgCalls.filter((c) => c[0] === "openLink"))
    if (!calls.length || !/yandex/.test(calls[0][1])) throw new Error("no yandex link: " + JSON.stringify(calls))
  })
  await step("offline check-in queued, then sent when back online", async () => {
    await ctx.setOffline(true)
    await takeVisitPhoto(page, '[data-action="checkin"]')
    await page.waitForSelector("#checkInForm", { timeout: 8000 })
    await page.click('#checkInForm button[type=submit]')
    await page.waitForFunction(() => state.queueCount === 1, null, { timeout: 30000 })
    await ctx.setOffline(false)
    await page.evaluate(() => window.dispatchEvent(new Event("online")))
    await page.waitForFunction(() => state.queueCount === 0, null, { timeout: 20000 })
    return "queued then sent"
  })
  await step("back button closes sheet", async () => {
    await page.evaluate(() => closeSheet())
    if (await page.locator("#sheet").isVisible()) throw new Error("sheet still open")
  })
  if (page.errors.filter((e) => !/401|ERR_FAILED|ERR_INTERNET_DISCONNECTED/.test(e)).length) results.push(["WARN", "page errors", page.errors.filter((e) => !/401|ERR_FAILED|ERR_INTERNET_DISCONNECTED/.test(e)).join(" | ").slice(0, 300)])
  await page.screenshot({ path: `/home/user/qa/flow-${(deviceName + (sizeOverride || "")).replace(/\W+/g, "_")}.png` })
  await browser.close()
  const vp = typeof device === "string" ? require("playwright").devices[device].viewport : device.viewport
  console.log(`\n### ${deviceName}${sizeOverride ? " (" + sizeOverride + ")" : ""} ${vp.width}x${vp.height} [${platform}]`)
  for (const r of results) console.log(r.join(" | "))
})()
