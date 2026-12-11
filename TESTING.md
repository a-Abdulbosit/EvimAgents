# Tests

| Kind | Where | What it covers | Needs |
| --- | --- | --- | --- |
| Unit | `Evim_agent_bot.Tests/UnitTests.cs` | Uzbek phone numbers, distances and zones, route links (also on a Russian-language server), weekdays and priorities, Telegram login signature (forged, old, broken data), bot texts | nothing |
| API | `Evim_agent_bot.Tests/ApiTests.cs` | The app in memory against a real PostgreSQL: login and access (stranger, switched-off agent, agent vs manager, manager locking themselves out), shops (checks, duplicates by place and phone, priorities, moves and undo, delete), contacts (one primary), visits (photo proof, GPS distance, next date, offline check-ins with their time, retries saved once even in parallel, late check-ins, phone clock ahead, Tashkent midnight), Today route and zones, statistics, report escaping, password rate limit, old-app copy | `EVIM_TEST_DB` |
| Bot | `Evim_agent_bot.Tests/BotTests.cs` | "Send a location → shop saved" conversation with a stand-in Telegram: photo, photo sent as a file, other files, albums (saved once), /cancel, wrong answers, shared contact, language buttons | `EVIM_TEST_DB` |
| Browser | `Evim_agent_bot.Tests/e2e/miniapp.e2e.js` | The Mini App in Chromium with Telegram's WebApp object stood in: in-app camera check-in with GPS, Telegram Back over the camera, offline check-in queue, links opened through Telegram, delete popups, iPhone camera path, two accounts on one phone, shop names never run as code, every text in both languages (and every server error has a text), manager login, statistics and report | a running app, Playwright |

## Run

Unit tests only:

    dotnet test Evim_agent_bot.Tests

With the API and bot tests: a throw-away database whose name contains `test` (it is wiped first):

    createdb evim_test
    EVIM_TEST_DB="Host=localhost;Username=postgres;Password=...;Database=evim_test" dotnet test Evim_agent_bot.Tests

GitHub runs both on every pull request (`.github/workflows/tests.yml`).

Browser tests: start the app on a fresh database with

    EVIM_CLIENTS_DB=... TELEGRAM_BOT_TOKEN=123:test ADMIN_PASSWORD=secret MANAGER_TELEGRAM_IDS=111 AGENT_TELEGRAM_IDS=222 \
    REMINDER_HOUR=-1 REPORT_HOUR=-1 ASPNETCORE_URLS=http://localhost:5080 dotnet run --project Evim_agent_bot

then `BASE=http://localhost:5080 node Evim_agent_bot.Tests/e2e/miniapp.e2e.js` (with `npm i playwright`).
The password is tried a few times: wait a minute between runs (10 tries a minute).

## Not covered by automatic tests (check by hand on a phone after a deploy)

- Telegram's own webviews: the iPhone camera, Telegram's location permission, `tel:` links, the keyboard over the check-in comment.
- Morning reminder and evening report timing (hosted services on the clock).
- Map tiles and gestures (the map style comes from the internet).
