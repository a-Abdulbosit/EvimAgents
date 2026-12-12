# Evim Agents

Telegram Mini App and bot for sales agents who visit client shops.

**Agents** (inside Telegram):
- Map of all shops, coloured by visit state: red = overdue or never visited, orange = due today, green = planned, grey = not active.
- "Today": shops due today, ordered into a short route from where the agent is, with a link that opens the whole route in Yandex Maps.
- Shop card: contacts with tap-to-call, last visit, next visit date, last comment, visit history, photos, route button.
- Check-in: result (visited, order, no one there, closed, refused), comment, photo and next visit date; GPS distance from the shop is saved.
- Add a shop from the app (warns about shops within 50 m or with the same phone) or quickly from the bot by sending a location.
- Russian and Uzbek, switchable at any time. Morning reminder in the bot with the number of visits due.

**Managers**: everything above, plus visit stats per agent, adding/disabling agents, assigning shops, deleting shops.

## Settings

All settings are environment variables. Never put them in code or commit them.

| Variable | Required | What it is |
|---|---|---|
| `EVIM_CLIENTS_DB` | yes | PostgreSQL connection string of the main database |
| `TELEGRAM_BOT_TOKEN` | yes | Bot token from @BotFather |
| `PUBLIC_URL` | yes for the Mini App | Public https address, e.g. `https://evimagents.onrender.com`. The bot sets its menu button to this address and receives updates by webhook at `/telegram/webhook`. Without it the bot uses long polling (local development) |
| `MANAGER_TELEGRAM_IDS` | recommended | Comma separated Telegram user ids that are always managers |
| `ADMIN_PASSWORD` | optional | Password for managers who open the site in a normal browser. Empty turns password login off |
| `AGENT_TELEGRAM_IDS` | optional | Comma separated Telegram user ids added as agents at start-up. Managers can also add agents in the app |
| `REMINDER_HOUR` | optional | Hour (Tashkent time) of the morning reminder. Default 8, `-1` turns it off |
| `REPORT_HOUR` | optional | Hour (Tashkent time) of the evening report to managers (in preview: to `PREVIEW_ONLY_FOR`). Default 19, `-1` turns it off. If the app sleeps at that hour, the report goes out when it wakes, until 10:00 next morning |
| `PREVIEW_ONLY_FOR` | optional | Telegram ids. Makes this copy a private preview: only these people can log in, the bot is not touched (another app answers it), and only they get the Mini App button |
| `LEGACY_SYNC` | optional | `true` copies shops and visits added in the old app (`market_locations`) every 10 minutes. On by default in preview mode |
| `VISIT_PHOTO` | optional | `true` makes agents take a photo for every check-in. Off by default: the agent marks a visit without a photo |

A user who is not allowed gets their Telegram ID from the bot, so a manager can add them in the app (Manager tab).

For local development use user-secrets:

```
cd Evim_agent_bot
dotnet user-secrets set EVIM_CLIENTS_DB "Host=localhost;Database=evim;Username=...;Password=..."
dotnet user-secrets set TELEGRAM_BOT_TOKEN "..."
dotnet run
```

## Database

On start-up the app applies numbered migrations (table `schema_migrations`). The first run creates
`agents`, `shops`, `shop_contacts` and `visits` and copies everything from the old `market_locations`
table (shops, phone numbers, notes, photos, last visit). `market_locations` itself is left untouched as a backup.

## Tech

.NET 10, ASP.NET Core minimal API, Npgsql, Telegram.Bot, Yandex Maps 2.1. Plain HTML/CSS/JS front end, no build step.

The map is MapLibre GL (bundled in `wwwroot/lib`, BSD licence) with free OpenFreeMap tiles; routes open in Yandex Maps.
