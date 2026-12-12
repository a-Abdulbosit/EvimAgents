# Emulated phone tests (Playwright)

Hands-on tests that tap through the Mini App in emulated iPhones and Samsungs, with a fake Telegram
(`harness.js` signs initData with the test bot token) and a fake camera.
They are not a real iPhone or real Telegram: see the pull request for what they can and cannot show.

1. Run the app locally against Postgres with `VISIT_PHOTO=true`, `TELEGRAM_BOT_TOKEN=123456:TESTTOKENtesttokenTESTTOKENtesttoken`,
   `AGENT_TELEGRAM_IDS=1001`, `MANAGER_TELEGRAM_IDS=2001`, `ADMIN_PASSWORD=testpass`, on port 5080.
2. `node proxy.js` (stands in for nginx on port 5081).
3. `PHOTO=/path/to/a/phone-photo.jpg node flows.js "iPhone 16 Pro" ios` — every agent flow on one phone.
   `bash matrix.sh` runs 20 phones. `node faults.js` runs the photo step under camera and network failures.
   `node multitap.js` taps "check in" three times while the camera starts. `node manager.js` covers the manager screens.
