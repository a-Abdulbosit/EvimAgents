using Npgsql;

namespace Evim_agent_bot.Data;

/// <summary>
/// Versioned schema changes. Each step runs once, inside a transaction, and is recorded in schema_migrations.
/// Old data is copied, never deleted: the legacy market_locations table stays as it is.
/// </summary>
public static class Migrations
{
    private static readonly (int Version, string Name, string Sql)[] Steps =
    {
        (1, "legacy tables", @"
            CREATE TABLE IF NOT EXISTS market_locations (
                id BIGSERIAL PRIMARY KEY, telegram_user_id BIGINT NOT NULL, agent_name TEXT NOT NULL DEFAULT '',
                market_number TEXT NOT NULL DEFAULT '', market_name TEXT NOT NULL DEFAULT '', notes TEXT NULL,
                latitude DOUBLE PRECISION NOT NULL, longitude DOUBLE PRECISION NOT NULL,
                created_at TIMESTAMP NOT NULL DEFAULT (now() at time zone 'utc'), status INTEGER NOT NULL DEFAULT 0,
                client_id BIGINT NULL, total_usd NUMERIC(14,2) NULL, visited_at TIMESTAMP NULL, photo_url TEXT NULL);
            CREATE TABLE IF NOT EXISTS photos (id UUID PRIMARY KEY, file_name TEXT NOT NULL, content BYTEA NOT NULL);"),

        (2, "agents, shops, contacts, visits", @"
            CREATE TABLE agents (
                telegram_id BIGINT PRIMARY KEY,
                name        TEXT        NOT NULL DEFAULT '',
                phone       TEXT        NULL,
                role        TEXT        NOT NULL DEFAULT 'agent' CHECK (role IN ('agent','manager')),
                language    TEXT        NOT NULL DEFAULT 'ru' CHECK (language IN ('ru','uz')),
                active      BOOLEAN     NOT NULL DEFAULT TRUE,
                created_at  TIMESTAMPTZ NOT NULL DEFAULT now());

            CREATE TABLE shops (
                id               BIGSERIAL PRIMARY KEY,
                name             TEXT        NOT NULL,
                latitude         DOUBLE PRECISION NOT NULL,
                longitude        DOUBLE PRECISION NOT NULL,
                address          TEXT        NULL,
                status           INTEGER     NOT NULL DEFAULT 0,  -- 0 new, 1 active, 2 not active
                notes            TEXT        NULL,                 -- permanent info about the shop
                photo_id         UUID        NULL REFERENCES photos(id) ON DELETE SET NULL,
                created_by       BIGINT      NULL REFERENCES agents(telegram_id),
                assigned_agent   BIGINT      NULL REFERENCES agents(telegram_id),
                visit_every_days INTEGER     NOT NULL DEFAULT 14 CHECK (visit_every_days BETWEEN 1 AND 365),
                next_visit_on    DATE        NULL,
                last_visit_at    TIMESTAMPTZ NULL,
                last_comment     TEXT        NULL,
                created_at       TIMESTAMPTZ NOT NULL DEFAULT now(),
                updated_at       TIMESTAMPTZ NOT NULL DEFAULT now());
            CREATE INDEX ix_shops_next_visit ON shops (next_visit_on);
            CREATE INDEX ix_shops_assigned ON shops (assigned_agent);

            CREATE TABLE shop_contacts (
                id         BIGSERIAL PRIMARY KEY,
                shop_id    BIGINT  NOT NULL REFERENCES shops(id) ON DELETE CASCADE,
                name       TEXT    NULL,
                position   TEXT    NULL,   -- owner, seller, ...
                phone      TEXT    NOT NULL,
                is_primary BOOLEAN NOT NULL DEFAULT FALSE,
                created_at TIMESTAMPTZ NOT NULL DEFAULT now());
            CREATE INDEX ix_shop_contacts_shop ON shop_contacts (shop_id);
            CREATE INDEX ix_shop_contacts_phone ON shop_contacts (phone);

            CREATE TABLE visits (
                id         BIGSERIAL PRIMARY KEY,
                shop_id    BIGINT  NOT NULL REFERENCES shops(id) ON DELETE CASCADE,
                agent_id   BIGINT  NULL REFERENCES agents(telegram_id),
                visited_at TIMESTAMPTZ NOT NULL DEFAULT now(),
                latitude   DOUBLE PRECISION NULL,
                longitude  DOUBLE PRECISION NULL,
                distance_m INTEGER NULL,   -- how far the agent was from the shop when checking in
                outcome    TEXT    NOT NULL DEFAULT 'visited',
                comment    TEXT    NULL,
                photo_id   UUID    NULL REFERENCES photos(id) ON DELETE SET NULL);
            CREATE INDEX ix_visits_shop ON visits (shop_id, visited_at DESC);
            CREATE INDEX ix_visits_agent ON visits (agent_id, visited_at DESC);

            ALTER TABLE photos ADD COLUMN IF NOT EXISTS created_at TIMESTAMPTZ NOT NULL DEFAULT now();"),

        (3, "copy data from market_locations", @"
            INSERT INTO agents (telegram_id, name)
            SELECT DISTINCT ON (telegram_user_id) telegram_user_id, agent_name
            FROM market_locations ORDER BY telegram_user_id, created_at DESC
            ON CONFLICT DO NOTHING;

            INSERT INTO shops (id, name, latitude, longitude, status, notes, photo_id, created_by, assigned_agent,
                               last_visit_at, next_visit_on, created_at, updated_at)
            SELECT m.id, coalesce(nullif(m.market_name, ''), 'Магазин ' || m.id), m.latitude, m.longitude, m.status, m.notes,
                   p.id, m.telegram_user_id, m.telegram_user_id,
                   m.visited_at AT TIME ZONE 'UTC',
                   CASE WHEN m.visited_at IS NULL THEN NULL ELSE (m.visited_at + interval '14 days')::date END,
                   m.created_at AT TIME ZONE 'UTC', now()
            FROM market_locations m
            LEFT JOIN photos p ON m.photo_url = '/photos/' || p.id::text;

            SELECT setval(pg_get_serial_sequence('shops', 'id'), greatest((SELECT max(id) FROM shops), 1));

            -- Phone numbers were typed in many formats (""901234567"", ""+998+99890..."" etc.): keep the last 9 digits.
            INSERT INTO shop_contacts (shop_id, phone, is_primary)
            SELECT id, '+998' || right(regexp_replace(market_number, '\D', '', 'g'), 9), TRUE
            FROM market_locations WHERE length(regexp_replace(market_number, '\D', '', 'g')) >= 9;

            INSERT INTO visits (shop_id, agent_id, visited_at, outcome)
            SELECT id, NULL, visited_at AT TIME ZONE 'UTC', 'visited' FROM market_locations WHERE visited_at IS NOT NULL;"),

        // December 2026: one field agent (5613276197) and the owner as manager (1333252980). Others are turned off,
        // not deleted, so their visits and found shops keep their names and a manager can turn them back on.
        (4, "keep only the current agent", @"
            INSERT INTO agents (telegram_id, role) VALUES (5613276197, 'agent')
            ON CONFLICT (telegram_id) DO UPDATE SET active = TRUE;
            UPDATE agents SET active = FALSE WHERE telegram_id NOT IN (5613276197, 1333252980);"),

        (5, "shop location log", @"
            CREATE TABLE shop_location_log (
                id         BIGSERIAL PRIMARY KEY,
                shop_id    BIGINT NOT NULL REFERENCES shops(id) ON DELETE CASCADE,
                old_lat    DOUBLE PRECISION NOT NULL,
                old_lng    DOUBLE PRECISION NOT NULL,
                new_lat    DOUBLE PRECISION NOT NULL,
                new_lng    DOUBLE PRECISION NOT NULL,
                changed_by BIGINT NULL REFERENCES agents(telegram_id),
                changed_at TIMESTAMPTZ NOT NULL DEFAULT now());
            CREATE INDEX ix_shop_location_log_shop ON shop_location_log (shop_id, id DESC);"),

        // Which rows of the old app's table are already in shops. Old-app ids can clash with new shop ids,
        // so rows copied later get new ids; deleted shops keep their row here and are not copied again.
        (6, "legacy import map", @"
            CREATE TABLE legacy_import (
                market_id BIGINT PRIMARY KEY,
                shop_id   BIGINT NULL REFERENCES shops(id) ON DELETE SET NULL,
                last_visited_at TIMESTAMP NULL);
            INSERT INTO legacy_import (market_id, shop_id, last_visited_at)
            SELECT m.id, s.id, m.visited_at
            FROM market_locations m
            LEFT JOIN shops s ON s.id = m.id
            WHERE m.created_at AT TIME ZONE 'UTC' <= (SELECT applied_at FROM schema_migrations WHERE version = 3);"),

        // Day zones: a manager draws an area on the map and gives it a weekday (1 = Monday ... 7 = Sunday).
        // On that day "Today" lists the due shops inside the zone.
        (7, "day zones", @"
            CREATE TABLE zones (
                id         BIGSERIAL PRIMARY KEY,
                name       TEXT    NOT NULL,
                weekday    INTEGER NULL CHECK (weekday BETWEEN 1 AND 7),
                polygon    JSONB   NOT NULL,   -- [[lng, lat], ...]
                created_at TIMESTAMPTZ NOT NULL DEFAULT now());"),

        // Shop priority (A = most important, visited most often), offline check-ins sent later
        // (client_id makes a re-sent visit count once) and the day each evening report went out.
        (8, "priority, offline visits, daily report", @"
            ALTER TABLE shops ADD COLUMN priority CHAR(1) NOT NULL DEFAULT 'B' CHECK (priority IN ('A', 'B', 'C'));
            ALTER TABLE visits ADD COLUMN client_id UUID NULL UNIQUE;
            ALTER TABLE visits ADD COLUMN received_at TIMESTAMPTZ NOT NULL DEFAULT now();
            CREATE TABLE report_sent (
                day     DATE PRIMARY KEY,
                sent_at TIMESTAMPTZ NOT NULL DEFAULT now());"),

        // Step 8 gave every visit that already existed received_at = the time of the migration, so all
        // older visits looked "sent later" in the shop card. Those rows got exactly the migration's
        // transaction time (the same value as applied_at of step 8): give them their own visit time.
        (9, "fix received_at of old visits", @"
            UPDATE visits SET received_at = visited_at
            WHERE received_at = (SELECT applied_at FROM schema_migrations WHERE version = 8)
              AND client_id IS NULL;"),

        // What happened on the phone during the photo step (camera opened, picture returned, upload...).
        // Failures there never reach the server otherwise, so they could not be seen in any log.
        (10, "client events", @"
            CREATE TABLE client_events (
                id         BIGSERIAL PRIMARY KEY,
                at         TIMESTAMPTZ NOT NULL DEFAULT now(),
                agent_id   BIGINT      NULL,
                session    TEXT        NOT NULL DEFAULT '',
                kind       TEXT        NOT NULL,
                detail     TEXT        NULL,
                user_agent TEXT        NULL);
            CREATE INDEX client_events_at ON client_events (at);"),
    };

    public static async Task RunAsync(NpgsqlDataSource db, ILogger log, CancellationToken ct = default)
    {
        await using var conn = await db.OpenConnectionAsync(ct);

        // Only one app instance migrates at a time; the lock is released when the connection closes.
        await using (var lockCmd = new NpgsqlCommand("SELECT pg_advisory_lock(727001)", conn))
            await lockCmd.ExecuteNonQueryAsync(ct);

        await using (var cmd = new NpgsqlCommand(
            "CREATE TABLE IF NOT EXISTS schema_migrations (version INT PRIMARY KEY, name TEXT NOT NULL, applied_at TIMESTAMPTZ NOT NULL DEFAULT now())", conn))
            await cmd.ExecuteNonQueryAsync(ct);

        var applied = new HashSet<int>();
        await using (var cmd = new NpgsqlCommand("SELECT version FROM schema_migrations", conn))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct)) applied.Add(r.GetInt32(0));

        foreach (var (version, name, sql) in Steps.Where(s => !applied.Contains(s.Version)))
        {
            await using var tx = await conn.BeginTransactionAsync(ct);
            await using (var cmd = new NpgsqlCommand(sql, conn, tx)) await cmd.ExecuteNonQueryAsync(ct);
            await using (var cmd = new NpgsqlCommand("INSERT INTO schema_migrations (version, name) VALUES (@v, @n)", conn, tx))
            {
                cmd.Parameters.AddWithValue("v", version);
                cmd.Parameters.AddWithValue("n", name);
                await cmd.ExecuteNonQueryAsync(ct);
            }
            await tx.CommitAsync(ct);
            log.LogInformation("Applied database migration {Version}: {Name}", version, name);
        }
    }
}
