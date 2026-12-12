const { open } = require("./harness")
;(async () => {
  const { browser, page } = await open({ device: "Galaxy S24", platform: "android" })
  await page.evaluate(() => {
    const real = navigator.mediaDevices.getUserMedia.bind(navigator.mediaDevices)
    window.__tracks = []
    navigator.mediaDevices.getUserMedia = async (c) => { await new Promise(r => setTimeout(r, 2500)); const s = await real(c); window.__tracks.push(...s.getTracks()); return s }
  })
  await page.waitForTimeout(2000)
  const id = await page.evaluate(async () => (await (await fetch("/api/shops", { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ name: "Multi " + Math.random(), latitude: 41.311, longitude: 69.279, status: 0, force: true }) })).json()).id)
  await page.evaluate((id) => openShop(id), id)
  await page.waitForSelector('[data-action="checkin"]')
  for (let i = 0; i < 3; i++) { await page.click('[data-action="checkin"]', { force: true }); await page.waitForTimeout(500) }
  await page.waitForTimeout(3500)
  const live = () => page.evaluate(() => window.__tracks.filter(t => t.readyState === "live").length)
  console.log("camera opened by 3 taps, live camera tracks:", await live())
  await page.click("#cameraShot"); await page.waitForTimeout(1500)
  console.log("after one shutter tap: form open", await page.locator("#checkInForm").count() > 0, "| camera overlay", await page.locator("#camera").isVisible(), "| live tracks", await live())
  await browser.close()
})()
