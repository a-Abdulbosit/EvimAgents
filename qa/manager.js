const { open, toastText } = require("./harness")
const results = []
const step = async (n, fn) => { try { results.push(["PASS", n, (await fn()) || ""]) } catch (e) { results.push(["FAIL", n, (e.message || "").split("\n")[0].slice(0, 200)]) } }
;(async () => {
  const dev = process.argv[2] || "Desktop Chrome", platform = process.argv[3] || "none"
  const { browser, ctx, page } = await open({ device: dev, platform, tgId: 2001 })
  if (platform === "none") await page.evaluate(() => {}) // normal browser: password login
  await step("manager login", async () => {
    if (platform === "none") {
      await page.fill("#passwordInput", "wrong"); await page.click("#passwordForm button"); await page.waitForTimeout(600)
      const msg = await page.locator("#loginMessage").textContent()
      await page.fill("#passwordInput", "testpass"); await page.click("#passwordForm button")
      await page.waitForFunction(() => state.me, null, { timeout: 8000 })
      return "wrong password says: " + msg
    }
    await page.waitForFunction(() => state.me && state.me.role === "manager", null, { timeout: 8000 })
  })
  await step("admin tab: stats + agents", async () => {
    await page.click('#tabs [data-view="admin"]')
    await page.waitForFunction(() => document.querySelectorAll("#statsTable tr").length > 1, null, { timeout: 8000 })
    return (await page.locator("#statsTable tr").count()) + " stat rows"
  })
  await step("add agent; bad id refused", async () => {
    await page.fill('#agentForm input[name=telegramId]', "555" + Math.floor(Math.random() * 1e6))
    await page.fill('#agentForm input[name=name]', "Новый агент")
    await page.fill('#agentForm input[name=phone]', "12")
    await page.click('#agentForm button[type=submit]'); await page.waitForTimeout(700)
    const bad = await toastText(page)
    await page.fill('#agentForm input[name=phone]', "90 111 22 33")
    await page.click('#agentForm button[type=submit]')
    await page.waitForFunction(() => document.getElementById("agentList").textContent.includes("Новый агент"), null, { timeout: 8000 })
    return "bad phone: " + bad
  })
  await step("report show", async () => {
    await page.click("#reportShowBtn")
    await page.waitForSelector("#reportText:not([hidden])", { timeout: 8000 })
    return (await page.locator("#reportText").textContent()).slice(0, 60).replace(/\n/g, " ")
  })
  await step("report send (Telegram unreachable here)", async () => { await page.click("#reportSendBtn"); await page.waitForTimeout(3000); return await toastText(page) })
  await step("zone editor opens + save with 3 points", async () => {
    await page.click("#addZoneBtn")
    await page.waitForSelector("#zoneForm", { timeout: 6000 })
    await page.fill('#zoneForm input[name=name]', "Зона " + Math.random().toString(36).slice(2, 5)).catch(() => {})
    const box = await page.locator("#zoneMap").boundingBox()
    for (const [x, y] of [[0.3, 0.3], [0.7, 0.3], [0.5, 0.7]]) await page.mouse.click(box.x + box.width * x, box.y + box.height * y)
    await page.click('#zoneForm button[type=submit]')
    await page.waitForTimeout(1500)
    return (await page.locator("#zoneForm").count()) ? "form still open, toast: " + await toastText(page) : "saved"
  })
  await step("bulk select + delete shops", async () => {
    await page.evaluate(() => closeSheet())
    await page.click('#tabs [data-view="shops"]')
    await page.fill("#shopSearch", "Fault")
    await page.waitForTimeout(400)
    const before = await page.locator("#view-shops [data-shop]").count()
    await page.click("#selectBtn")
    await page.locator("#view-shops [data-select]").first().click()
    await page.click("#bulkDelete"); await page.waitForTimeout(1500)
    const after = await page.locator("#view-shops [data-shop], #view-shops [data-select]").count()
    return `rows ${before} -> ${after}`
  })
  await step("logout", async () => { await page.evaluate(() => closeSheet()); await page.click('#tabs [data-view="admin"]'); await page.click("#logoutBtn"); await page.waitForTimeout(1500); return (await page.locator("#passwordForm").isVisible()) ? "back to login" : "login form not shown" })
  console.log(`### manager on ${dev} [${platform}]`); for (const r of results) console.log(r.join(" | "))
  console.log("errors:", page.errors.filter((e) => !/401|ERR_FAILED/.test(e)).join(" | ").slice(0, 400))
  await browser.close()
})()
