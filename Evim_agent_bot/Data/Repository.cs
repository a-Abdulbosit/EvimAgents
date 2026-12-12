using Evim_agent_bot.Models;
using Evim_agent_bot.Services;
using Npgsql;

namespace Evim_agent_bot.Data;

/// <summary>All database access. One shared, pooled NpgsqlDataSource; plain SQL.</summary>
public sealed class Repository
{
    private readonly NpgsqlDataSource _db;

    public Repository(NpgsqlDataSource db) => _db = db;

    // Uzbekistan is UTC+5 all year (no daylight saving).
    public static DateOnly TodayInTashkent => DateOnly.FromDateTime(DateTime.UtcNow.AddHours(5));

    private static object Db(object? value) => value ?? DBNull.Value;
    private static string? Clean(string? s, int max) =>
        string.IsNullOrWhiteSpace(s) ? null : s.Trim()[..Math.Min(s.Trim().Length, max)];

    // ---------------------------------------------------------------- agents

    public async Task<Agent?> GetAgentAsync(long telegramId, CancellationToken ct = default)
    {
        await using var cmd = _db.CreateCommand("SELECT telegram_id, name, phone, role, language, active FROM agents WHERE telegram_id = @id");
        cmd.Parameters.AddWithValue("id", telegramId);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? ReadAgent(r) : null;
    }

    public async Task<List<Agent>> ListAgentsAsync(CancellationToken ct = default)
    {
        var list = new List<Agent>();
        await using var cmd = _db.CreateCommand("SELECT telegram_id, name, phone, role, language, active FROM agents ORDER BY active DESC, name");
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) list.Add(ReadAgent(r));
        return list;
    }

    private static Agent ReadAgent(NpgsqlDataReader r) => new(
        r.GetInt64(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2), r.GetString(3), r.GetString(4), r.GetBoolean(5));

    /// <summary>Creates or updates an agent (manager screen, or MANAGER_TELEGRAM_IDS at start-up).</summary>
    public async Task SaveAgentAsync(long telegramId, string? name, string? phone, string role, bool active, CancellationToken ct = default)
    {
        await using var cmd = _db.CreateCommand(@"
            INSERT INTO agents (telegram_id, name, phone, role, active) VALUES (@id, coalesce(@name, ''), @phone, @role, @active)
            ON CONFLICT (telegram_id) DO UPDATE SET
                name = coalesce(@name, agents.name), phone = coalesce(@phone, agents.phone), role = @role, active = @active");
        cmd.Parameters.AddWithValue("id", telegramId);
        cmd.Parameters.AddWithValue("name", Db(Clean(name, 100)));
        cmd.Parameters.AddWithValue("phone", Db(PhoneNumber.NormalizeUz(phone)));
        cmd.Parameters.AddWithValue("role", role);
        cmd.Parameters.AddWithValue("active", active);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <summary>Keeps the agent's name in step with Telegram when it is empty.</summary>
    public async Task FillAgentNameAsync(long telegramId, string name, CancellationToken ct = default)
    {
        await using var cmd = _db.CreateCommand("UPDATE agents SET name = @name WHERE telegram_id = @id AND name = ''");
        cmd.Parameters.AddWithValue("id", telegramId);
        cmd.Parameters.AddWithValue("name", name);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task SetLanguageAsync(long telegramId, string language, CancellationToken ct = default)
    {
        await using var cmd = _db.CreateCommand("UPDATE agents SET language = @lang WHERE telegram_id = @id");
        cmd.Parameters.AddWithValue("id", telegramId);
        cmd.Parameters.AddWithValue("lang", language);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    // ---------------------------------------------------------------- shops

    private const string ShopSelect = @"
        SELECT s.id, s.name, s.latitude, s.longitude, s.address, s.status, s.notes, s.photo_id,
               s.created_by, a.name, s.created_at, s.visit_every_days, s.next_visit_on, s.last_visit_at, s.last_comment,
               c.phone, c.name, s.priority
        FROM shops s
        LEFT JOIN agents a ON a.telegram_id = s.created_by
        LEFT JOIN LATERAL (
            SELECT phone, name FROM shop_contacts WHERE shop_id = s.id ORDER BY is_primary DESC, id LIMIT 1
        ) c ON TRUE";

    private static ShopSummary ReadShop(NpgsqlDataReader r) => new(
        Id: r.GetInt64(0),
        Name: r.GetString(1),
        Latitude: r.GetDouble(2),
        Longitude: r.GetDouble(3),
        Address: r.IsDBNull(4) ? null : r.GetString(4),
        Status: r.GetInt32(5),
        Notes: r.IsDBNull(6) ? null : r.GetString(6),
        PhotoUrl: r.IsDBNull(7) ? null : $"/photos/{r.GetGuid(7)}",
        CreatedById: r.IsDBNull(8) ? null : r.GetInt64(8),
        CreatedByName: r.IsDBNull(9) ? null : r.GetString(9),
        CreatedAt: r.GetDateTime(10),
        VisitEveryDays: r.GetInt32(11),
        NextVisitOn: r.IsDBNull(12) ? null : r.GetFieldValue<DateOnly>(12),
        LastVisitAt: r.IsDBNull(13) ? null : r.GetDateTime(13),
        LastComment: r.IsDBNull(14) ? null : r.GetString(14),
        PrimaryPhone: r.IsDBNull(15) ? null : r.GetString(15),
        PrimaryContactName: r.IsDBNull(16) ? null : r.GetString(16),
        Priority: r.GetString(17));

    public async Task<List<ShopSummary>> ListShopsAsync(CancellationToken ct = default)
    {
        var list = new List<ShopSummary>();
        await using var cmd = _db.CreateCommand(ShopSelect + " ORDER BY s.name");
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) list.Add(ReadShop(r));
        return list;
    }

    /// <summary>Shops to visit today: due or overdue (or never planned) and not marked "not active".</summary>
    public async Task<List<ShopSummary>> ListDueShopsAsync(CancellationToken ct = default)
    {
        var list = new List<ShopSummary>();
        await using var cmd = _db.CreateCommand(ShopSelect + @"
            WHERE s.status <> 2
              AND (s.next_visit_on IS NULL OR s.next_visit_on <= @today)");
        cmd.Parameters.AddWithValue("today", TodayInTashkent);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) list.Add(ReadShop(r));
        return list;
    }

    public async Task<ShopDetails?> GetShopAsync(long id, CancellationToken ct = default)
    {
        ShopSummary shop;
        await using (var cmd = _db.CreateCommand(ShopSelect + " WHERE s.id = @id"))
        {
            cmd.Parameters.AddWithValue("id", id);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct)) return null;
            shop = ReadShop(r);
        }

        var contacts = await ListContactsAsync(id, ct);

        var visits = new List<Visit>();
        await using (var cmd = _db.CreateCommand(@"
            SELECT v.id, v.shop_id, v.agent_id, a.name, v.visited_at, v.distance_m, v.outcome, v.comment, v.photo_id,
                   v.received_at - v.visited_at > interval '10 minutes'
            FROM visits v LEFT JOIN agents a ON a.telegram_id = v.agent_id
            WHERE v.shop_id = @id ORDER BY v.visited_at DESC LIMIT 20"))
        {
            cmd.Parameters.AddWithValue("id", id);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
                visits.Add(new Visit(r.GetInt64(0), r.GetInt64(1), r.IsDBNull(2) ? null : r.GetInt64(2),
                    r.IsDBNull(3) ? null : r.GetString(3), r.GetDateTime(4), r.IsDBNull(5) ? null : r.GetInt32(5),
                    r.GetString(6), r.IsDBNull(7) ? null : r.GetString(7), r.IsDBNull(8) ? null : $"/photos/{r.GetGuid(8)}",
                    r.GetBoolean(9)));
        }

        return new ShopDetails(shop, contacts, visits);
    }

    /// <summary>Shops closer than <paramref name="meters"/> or with the same phone number.</summary>
    public async Task<List<ShopSummary>> FindDuplicatesAsync(double lat, double lng, string? phone, int meters = 50, CancellationToken ct = default)
    {
        var list = new List<ShopSummary>();
        await using var cmd = _db.CreateCommand(ShopSelect + @"
            WHERE 6371000 * 2 * asin(sqrt(
                    power(sin(radians(s.latitude - @lat) / 2), 2) +
                    cos(radians(@lat)) * cos(radians(s.latitude)) * power(sin(radians(s.longitude - @lng) / 2), 2))) < @meters
               OR (@last9::text IS NOT NULL AND EXISTS (
                    SELECT 1 FROM shop_contacts x WHERE x.shop_id = s.id
                    AND right(regexp_replace(x.phone, '\D', '', 'g'), 9) = @last9))
            LIMIT 5");
        cmd.Parameters.AddWithValue("lat", lat);
        cmd.Parameters.AddWithValue("lng", lng);
        cmd.Parameters.AddWithValue("meters", (double)meters);
        cmd.Parameters.Add(new NpgsqlParameter("last9", NpgsqlTypes.NpgsqlDbType.Text) { Value = Db(PhoneNumber.Last9Digits(phone)) });
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) list.Add(ReadShop(r));
        return list;
    }

    public async Task<long> CreateShopAsync(CreateShopRequest req, long? createdBy, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        long id;
        await using (var cmd = new NpgsqlCommand(@"
            INSERT INTO shops (name, latitude, longitude, address, status, notes, photo_id, created_by, visit_every_days, next_visit_on, priority)
            VALUES (@name, @lat, @lng, @address, @status, @notes, @photo, @by, @every, @next, @prio)
            RETURNING id", conn, tx))
        {
            var prio = req.Priority ?? "B";
            var every = Math.Clamp(req.VisitEveryDays ?? Priorities.DefaultEveryDays(prio), 1, 365);
            cmd.Parameters.AddWithValue("prio", prio);
            cmd.Parameters.AddWithValue("name", Clean(req.Name, 200)!);
            cmd.Parameters.AddWithValue("lat", req.Latitude);
            cmd.Parameters.AddWithValue("lng", req.Longitude);
            cmd.Parameters.AddWithValue("address", Db(Clean(req.Address, 300)));
            cmd.Parameters.AddWithValue("status", req.Status);
            cmd.Parameters.AddWithValue("notes", Db(Clean(req.Notes, 2000)));
            cmd.Parameters.AddWithValue("photo", Db(req.PhotoId));
            cmd.Parameters.Add(new NpgsqlParameter("by", NpgsqlTypes.NpgsqlDbType.Bigint) { Value = Db(createdBy) });
            cmd.Parameters.AddWithValue("every", every);
            cmd.Parameters.AddWithValue("next", TodayInTashkent.AddDays(every));
            id = (long)(await cmd.ExecuteScalarAsync(ct))!;
        }

        if (req.Contact is { } c && PhoneNumber.NormalizeUz(c.Phone) is { } phone)
        {
            await using var cmd = new NpgsqlCommand(
                "INSERT INTO shop_contacts (shop_id, name, position, phone, is_primary) VALUES (@shop, @name, @pos, @phone, TRUE)", conn, tx);
            cmd.Parameters.AddWithValue("shop", id);
            cmd.Parameters.AddWithValue("name", Db(Clean(c.Name, 100)));
            cmd.Parameters.AddWithValue("pos", Db(Clean(c.Position, 100)));
            cmd.Parameters.AddWithValue("phone", phone);
            await cmd.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
        return id;
    }

    public async Task<bool> UpdateShopAsync(long id, UpdateShopRequest req, long? changedBy, CancellationToken ct = default)
    {
        // A move is written to shop_location_log so it can be undone. All parts of one statement
        // see the row as it was before the update, so "old" holds the previous place.
        await using var cmd = _db.CreateCommand(@"
            WITH old AS (SELECT latitude, longitude FROM shops WHERE id = @id),
            upd AS (
                UPDATE shops SET
                    name = @name, address = @address, status = @status, notes = @notes,
                    visit_every_days = @every, next_visit_on = @next, priority = coalesce(@prio, priority),
                    latitude = coalesce(@lat, latitude), longitude = coalesce(@lng, longitude),
                    updated_at = now()
                WHERE id = @id
                RETURNING latitude, longitude),
            log AS (
                INSERT INTO shop_location_log (shop_id, old_lat, old_lng, new_lat, new_lng, changed_by)
                SELECT @id, old.latitude, old.longitude, upd.latitude, upd.longitude,
                       (SELECT telegram_id FROM agents WHERE telegram_id = @by)
                FROM old, upd
                WHERE old.latitude <> upd.latitude OR old.longitude <> upd.longitude)
            SELECT count(*) FROM upd");
        cmd.Parameters.Add(new NpgsqlParameter("by", NpgsqlTypes.NpgsqlDbType.Bigint) { Value = Db(changedBy) });
        cmd.Parameters.AddWithValue("id", id);
        cmd.Parameters.AddWithValue("name", Clean(req.Name, 200)!);
        cmd.Parameters.AddWithValue("address", Db(Clean(req.Address, 300)));
        cmd.Parameters.AddWithValue("status", req.Status);
        cmd.Parameters.AddWithValue("notes", Db(Clean(req.Notes, 2000)));
        cmd.Parameters.AddWithValue("every", Math.Clamp(req.VisitEveryDays, 1, 365));
        cmd.Parameters.Add(new NpgsqlParameter("next", NpgsqlTypes.NpgsqlDbType.Date) { Value = Db(req.NextVisitOn) });
        cmd.Parameters.Add(new NpgsqlParameter("lat", NpgsqlTypes.NpgsqlDbType.Double) { Value = Db(req.Latitude) });
        cmd.Parameters.Add(new NpgsqlParameter("lng", NpgsqlTypes.NpgsqlDbType.Double) { Value = Db(req.Longitude) });
        cmd.Parameters.Add(new NpgsqlParameter("prio", NpgsqlTypes.NpgsqlDbType.Char) { Value = Db(req.Priority) });
        return (long)(await cmd.ExecuteScalarAsync(ct))! > 0;
    }

    public async Task<PreviousLocation?> GetPreviousLocationAsync(long id, CancellationToken ct = default)
    {
        // 1) the last logged move; 2) for shops copied from the old bot, the place it saved
        //    (market_locations is never changed), if the shop is not there any more.
        await using var cmd = _db.CreateCommand(@"
            (SELECT old_lat, old_lng, changed_at, 'log' FROM shop_location_log WHERE shop_id = @id ORDER BY id DESC LIMIT 1)
            UNION ALL
            (SELECT m.latitude, m.longitude, s.created_at, 'original'
             FROM market_locations m JOIN shops s ON s.id = m.id AND s.created_at = m.created_at AT TIME ZONE 'UTC'
             WHERE m.id = @id AND (m.latitude <> s.latitude OR m.longitude <> s.longitude)
               AND NOT EXISTS (SELECT 1 FROM shop_location_log WHERE shop_id = @id))
            LIMIT 1");
        cmd.Parameters.AddWithValue("id", id);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct)) return null;
        return new PreviousLocation(r.GetDouble(0), r.GetDouble(1), r.GetDateTime(2), r.GetString(3));
    }

    public async Task<int> DeleteShopsAsync(long[] ids, CancellationToken ct = default)
    {
        await using var cmd = _db.CreateCommand("DELETE FROM shops WHERE id = ANY(@ids)");
        cmd.Parameters.AddWithValue("ids", ids);
        return await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<bool> DeleteShopAsync(long id, CancellationToken ct = default)
    {
        await using var cmd = _db.CreateCommand("DELETE FROM shops WHERE id = @id");
        cmd.Parameters.AddWithValue("id", id);
        return await cmd.ExecuteNonQueryAsync(ct) > 0;
    }

    // ---------------------------------------------------------------- contacts

    public async Task<List<Contact>> ListContactsAsync(long shopId, CancellationToken ct = default)
    {
        var list = new List<Contact>();
        await using var cmd = _db.CreateCommand(
            "SELECT id, shop_id, name, position, phone, is_primary FROM shop_contacts WHERE shop_id = @id ORDER BY is_primary DESC, id");
        cmd.Parameters.AddWithValue("id", shopId);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            list.Add(new Contact(r.GetInt64(0), r.GetInt64(1), r.IsDBNull(2) ? null : r.GetString(2),
                r.IsDBNull(3) ? null : r.GetString(3), r.GetString(4), r.GetBoolean(5)));
        return list;
    }

    /// <summary>Adds (contactId null) or updates a contact. Returns the contact id, or null if not found.</summary>
    public async Task<long?> SaveContactAsync(long shopId, long? contactId, ContactInput input, string phone, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        // The first contact of a shop is always primary; only one primary per shop.
        bool primary = input.IsPrimary;
        await using (var cnt = new NpgsqlCommand("SELECT count(*) FROM shop_contacts WHERE shop_id = @shop AND id <> coalesce(@cid, 0)", conn, tx))
        {
            cnt.Parameters.AddWithValue("shop", shopId);
            cnt.Parameters.Add(new NpgsqlParameter("cid", NpgsqlTypes.NpgsqlDbType.Bigint) { Value = Db(contactId) });
            if ((long)(await cnt.ExecuteScalarAsync(ct))! == 0) primary = true;
        }
        if (primary)
        {
            await using var clear = new NpgsqlCommand("UPDATE shop_contacts SET is_primary = FALSE WHERE shop_id = @shop", conn, tx);
            clear.Parameters.AddWithValue("shop", shopId);
            await clear.ExecuteNonQueryAsync(ct);
        }

        await using var cmd = new NpgsqlCommand(contactId is null
            ? "INSERT INTO shop_contacts (shop_id, name, position, phone, is_primary) VALUES (@shop, @name, @pos, @phone, @primary) RETURNING id"
            : "UPDATE shop_contacts SET name = @name, position = @pos, phone = @phone, is_primary = @primary WHERE id = @cid AND shop_id = @shop RETURNING id",
            conn, tx);
        cmd.Parameters.AddWithValue("shop", shopId);
        cmd.Parameters.Add(new NpgsqlParameter("cid", NpgsqlTypes.NpgsqlDbType.Bigint) { Value = Db(contactId) });
        cmd.Parameters.AddWithValue("name", Db(Clean(input.Name, 100)));
        cmd.Parameters.AddWithValue("pos", Db(Clean(input.Position, 100)));
        cmd.Parameters.AddWithValue("phone", phone);
        cmd.Parameters.AddWithValue("primary", primary);
        object? result;
        try { result = await cmd.ExecuteScalarAsync(ct); }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ForeignKeyViolation) { return null; } // no such shop
        if (result is null) return null;

        await tx.CommitAsync(ct);
        return (long)result;
    }

    public async Task<bool> DeleteContactAsync(long shopId, long contactId, CancellationToken ct = default)
    {
        await using var cmd = _db.CreateCommand("DELETE FROM shop_contacts WHERE id = @cid AND shop_id = @shop");
        cmd.Parameters.AddWithValue("cid", contactId);
        cmd.Parameters.AddWithValue("shop", shopId);
        return await cmd.ExecuteNonQueryAsync(ct) > 0;
    }

    // ---------------------------------------------------------------- visits

    /// <summary>
    /// Records a visit and updates the shop: last visit time, last comment, next visit date
    /// (the one given, or today + the shop's visit interval).
    /// </summary>
    public async Task<long?> AddVisitAsync(long shopId, long? agentId, CreateVisitRequest req, string outcome, int? distanceM, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        int every;
        await using (var cmd = new NpgsqlCommand("SELECT visit_every_days FROM shops WHERE id = @id FOR UPDATE", conn, tx))
        {
            cmd.Parameters.AddWithValue("id", shopId);
            if (await cmd.ExecuteScalarAsync(ct) is not int e) return null;
            every = e;
        }

        // The same check-in sent again (a phone retrying after a bad connection): keep the first one.
        if (req.ClientId is { } clientId)
        {
            await using var cmd = new NpgsqlCommand("SELECT id FROM visits WHERE client_id = @cid", conn, tx);
            cmd.Parameters.AddWithValue("cid", clientId);
            if (await cmd.ExecuteScalarAsync(ct) is long existing) return existing;
        }

        var visitedAt = req.VisitedAt?.ToUniversalTime() ?? DateTime.UtcNow;
        var visitDay = DateOnly.FromDateTime(visitedAt.AddHours(5));
        var comment = Clean(req.Comment, 2000);
        long visitId;
        await using (var cmd = new NpgsqlCommand(@"
            INSERT INTO visits (shop_id, agent_id, latitude, longitude, distance_m, outcome, comment, photo_id, visited_at, client_id)
            VALUES (@shop, @agent, @lat, @lng, @dist, @outcome, @comment, @photo, @at, @cid) RETURNING id", conn, tx))
        {
            cmd.Parameters.AddWithValue("at", visitedAt);
            cmd.Parameters.Add(new NpgsqlParameter("cid", NpgsqlTypes.NpgsqlDbType.Uuid) { Value = Db(req.ClientId) });
            cmd.Parameters.AddWithValue("shop", shopId);
            cmd.Parameters.Add(new NpgsqlParameter("agent", NpgsqlTypes.NpgsqlDbType.Bigint) { Value = Db(agentId) });
            cmd.Parameters.Add(new NpgsqlParameter("lat", NpgsqlTypes.NpgsqlDbType.Double) { Value = Db(req.Latitude) });
            cmd.Parameters.Add(new NpgsqlParameter("lng", NpgsqlTypes.NpgsqlDbType.Double) { Value = Db(req.Longitude) });
            cmd.Parameters.Add(new NpgsqlParameter("dist", NpgsqlTypes.NpgsqlDbType.Integer) { Value = Db(distanceM) });
            cmd.Parameters.AddWithValue("outcome", outcome);
            cmd.Parameters.AddWithValue("comment", Db(comment));
            cmd.Parameters.Add(new NpgsqlParameter("photo", NpgsqlTypes.NpgsqlDbType.Uuid) { Value = Db(req.PhotoId) });
            visitId = (long)(await cmd.ExecuteScalarAsync(ct))!;
        }

        // A check-in sent late must not undo a newer one: the shop only moves forward.
        await using (var cmd = new NpgsqlCommand(@"
            UPDATE shops SET last_visit_at = @at, last_comment = coalesce(@comment, last_comment),
                             next_visit_on = @next, updated_at = now()
            WHERE id = @id AND (last_visit_at IS NULL OR last_visit_at <= @at)", conn, tx))
        {
            cmd.Parameters.AddWithValue("id", shopId);
            cmd.Parameters.AddWithValue("at", visitedAt);
            cmd.Parameters.AddWithValue("comment", Db(comment));
            cmd.Parameters.AddWithValue("next", req.NextVisitOn ?? visitDay.AddDays(every));
            await cmd.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
        return visitId;
    }

    // ---------------------------------------------------------------- reports

    /// <summary>A check-in further than this from the shop, or without GPS, is flagged.</summary>
    public const int FarAwayM = 200;

    public sealed record DayVisit(string ShopName, string Priority, string? AgentName, bool FromOldApp, string Outcome, int? DistanceM);
    public sealed record DayShop(string Name, string? FoundBy);

    /// <summary>Everything done on one day (Tashkent time): visits and new shops.</summary>
    public async Task<(List<DayVisit> Visits, List<DayShop> NewShops)> GetDayAsync(DateOnly day, CancellationToken ct = default)
    {
        var visits = new List<DayVisit>();
        await using (var cmd = _db.CreateCommand(@"
            SELECT s.name, s.priority, a.name, v.agent_id IS NULL, v.outcome, v.distance_m
            FROM visits v JOIN shops s ON s.id = v.shop_id LEFT JOIN agents a ON a.telegram_id = v.agent_id
            WHERE (v.visited_at AT TIME ZONE 'Asia/Tashkent')::date = @day
            ORDER BY v.visited_at"))
        {
            cmd.Parameters.AddWithValue("day", day);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
                visits.Add(new DayVisit(r.GetString(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2), r.GetBoolean(3),
                    r.GetString(4), r.IsDBNull(5) ? null : r.GetInt32(5)));
        }

        var shops = new List<DayShop>();
        await using (var cmd = _db.CreateCommand(@"
            SELECT s.name, a.name FROM shops s LEFT JOIN agents a ON a.telegram_id = s.created_by
            WHERE (s.created_at AT TIME ZONE 'Asia/Tashkent')::date = @day ORDER BY s.created_at"))
        {
            cmd.Parameters.AddWithValue("day", day);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct)) shops.Add(new DayShop(r.GetString(0), r.IsDBNull(1) ? null : r.GetString(1)));
        }
        return (visits, shops);
    }

    /// <summary>Marks the day's report as sent. False if it was sent already (or by another copy of the app).</summary>
    public async Task<bool> MarkReportSentAsync(DateOnly day, CancellationToken ct = default)
    {
        await using var cmd = _db.CreateCommand("INSERT INTO report_sent (day) VALUES (@day) ON CONFLICT DO NOTHING");
        cmd.Parameters.AddWithValue("day", day);
        return await cmd.ExecuteNonQueryAsync(ct) > 0;
    }

    public async Task UnmarkReportSentAsync(DateOnly day, CancellationToken ct = default)
    {
        await using var cmd = _db.CreateCommand("DELETE FROM report_sent WHERE day = @day");
        cmd.Parameters.AddWithValue("day", day);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<bool> IsReportSentAsync(DateOnly day, CancellationToken ct = default)
    {
        await using var cmd = _db.CreateCommand("SELECT EXISTS (SELECT 1 FROM report_sent WHERE day = @day)");
        cmd.Parameters.AddWithValue("day", day);
        return (bool)(await cmd.ExecuteScalarAsync(ct))!;
    }

    public async Task<List<AgentStats>> GetAgentStatsAsync(CancellationToken ct = default)
    {
        var list = new List<AgentStats>();
        await using var cmd = _db.CreateCommand(@"
            SELECT a.telegram_id, a.name,
                   (SELECT count(*) FROM visits v WHERE v.agent_id = a.telegram_id AND (v.visited_at AT TIME ZONE 'Asia/Tashkent')::date = @today),
                   (SELECT count(*) FROM visits v WHERE v.agent_id = a.telegram_id AND v.visited_at >= now() - interval '7 days'),
                   (SELECT count(*) FROM shops s WHERE s.created_by = a.telegram_id),
                   (SELECT count(*) FROM shops s WHERE s.created_by = a.telegram_id AND s.created_at >= now() - interval '7 days'),
                   (SELECT count(*) FROM visits v WHERE v.agent_id = a.telegram_id AND (v.visited_at AT TIME ZONE 'Asia/Tashkent')::date = @today
                      AND (v.distance_m IS NULL OR v.distance_m > @far))
            FROM agents a WHERE a.active ORDER BY a.name");
        cmd.Parameters.AddWithValue("far", FarAwayM);
        cmd.Parameters.AddWithValue("today", TodayInTashkent);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            list.Add(new AgentStats(r.GetInt64(0), r.GetString(1), (int)r.GetInt64(2), (int)r.GetInt64(3), (int)r.GetInt64(4), (int)r.GetInt64(5), (int)r.GetInt64(6)));
        return list;
    }

    // ---------------------------------------------------------------- photos

    public async Task<Guid> SavePhotoAsync(byte[] content, CancellationToken ct = default)
    {
        var id = Guid.NewGuid();
        await using var cmd = _db.CreateCommand("INSERT INTO photos (id, file_name, content) VALUES (@id, @file_name, @content)");
        cmd.Parameters.AddWithValue("id", id);
        cmd.Parameters.AddWithValue("file_name", $"{id}.jpg");
        cmd.Parameters.AddWithValue("content", content);
        await cmd.ExecuteNonQueryAsync(ct);
        return id;
    }

    public async Task<bool> PhotoExistsAsync(Guid id, CancellationToken ct = default)
    {
        await using var cmd = _db.CreateCommand("SELECT EXISTS (SELECT 1 FROM photos WHERE id = @id)");
        cmd.Parameters.AddWithValue("id", id);
        return (bool)(await cmd.ExecuteScalarAsync(ct))!;
    }

    public async Task<byte[]?> GetPhotoAsync(Guid id, CancellationToken ct = default)
    {
        await using var cmd = _db.CreateCommand("SELECT content FROM photos WHERE id = @id");
        cmd.Parameters.AddWithValue("id", id);
        return await cmd.ExecuteScalarAsync(ct) as byte[];
    }

    // ---------------------------------------------------------------- photo-step events from phones

    public async Task AddClientEventsAsync(long? agentId, string? userAgent, IReadOnlyList<ClientEvent> events, CancellationToken ct = default)
    {
        await using var batch = _db.CreateBatch();
        foreach (var e in events)
        {
            var cmd = new NpgsqlBatchCommand(
                "INSERT INTO client_events (at, agent_id, session, kind, detail, user_agent) VALUES (@at, @agent, @session, @kind, @detail, @ua)");
            cmd.Parameters.AddWithValue("at", e.At);
            cmd.Parameters.AddWithValue("agent", Db(agentId));
            cmd.Parameters.AddWithValue("session", e.Session);
            cmd.Parameters.AddWithValue("kind", e.Kind);
            cmd.Parameters.AddWithValue("detail", Db(e.Detail));
            cmd.Parameters.AddWithValue("ua", Db(userAgent));
            batch.BatchCommands.Add(cmd);
        }
        // Keep 60 days.
        batch.BatchCommands.Add(new NpgsqlBatchCommand("DELETE FROM client_events WHERE at < now() - interval '60 days'"));
        await batch.ExecuteNonQueryAsync(ct);
    }

    public async Task<List<object>> ListClientEventsAsync(long? agentId, int limit, CancellationToken ct = default)
    {
        await using var cmd = _db.CreateCommand(@"
            SELECT e.at, e.agent_id, COALESCE(a.name, ''), e.session, e.kind, e.detail, e.user_agent
            FROM client_events e LEFT JOIN agents a ON a.telegram_id = e.agent_id
            WHERE @agent::bigint IS NULL OR e.agent_id = @agent
            ORDER BY e.at DESC, e.id DESC LIMIT @limit");
        cmd.Parameters.Add(new NpgsqlParameter("agent", NpgsqlTypes.NpgsqlDbType.Bigint) { Value = Db(agentId) });
        cmd.Parameters.AddWithValue("limit", limit);
        var list = new List<object>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            list.Add(new
            {
                at = r.GetDateTime(0),
                agentId = r.IsDBNull(1) ? (long?)null : r.GetInt64(1),
                agentName = r.GetString(2),
                session = r.GetString(3),
                kind = r.GetString(4),
                detail = r.IsDBNull(5) ? null : r.GetString(5),
                userAgent = r.IsDBNull(6) ? null : r.GetString(6),
            });
        return list;
    }

    // ---------------------------------------------------------------- day zones

    public async Task<List<Zone>> ListZonesAsync(CancellationToken ct = default)
    {
        var list = new List<Zone>();
        await using var cmd = _db.CreateCommand("SELECT id, name, weekday, polygon::text FROM zones ORDER BY coalesce(weekday, 8), name");
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            list.Add(new Zone(r.GetInt64(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetInt32(2),
                System.Text.Json.JsonSerializer.Deserialize<double[][]>(r.GetString(3))!));
        return list;
    }

    /// <returns>The zone id, or null when updating a zone that does not exist.</returns>
    public async Task<long?> SaveZoneAsync(long? id, string name, int? weekday, double[][] polygon, CancellationToken ct = default)
    {
        await using var cmd = _db.CreateCommand(id is null
            ? "INSERT INTO zones (name, weekday, polygon) VALUES (@name, @day, @poly::jsonb) RETURNING id"
            : "UPDATE zones SET name = @name, weekday = @day, polygon = @poly::jsonb WHERE id = @id RETURNING id");
        cmd.Parameters.AddWithValue("name", name);
        cmd.Parameters.Add(new NpgsqlParameter("day", NpgsqlTypes.NpgsqlDbType.Integer) { Value = Db(weekday) });
        cmd.Parameters.AddWithValue("poly", System.Text.Json.JsonSerializer.Serialize(polygon));
        if (id is not null) cmd.Parameters.AddWithValue("id", id.Value);
        return await cmd.ExecuteScalarAsync(ct) is long newId ? newId : null;
    }

    public async Task<bool> DeleteZoneAsync(long id, CancellationToken ct = default)
    {
        await using var cmd = _db.CreateCommand("DELETE FROM zones WHERE id = @id");
        cmd.Parameters.AddWithValue("id", id);
        return await cmd.ExecuteNonQueryAsync(ct) > 0;
    }

    // ---------------------------------------------------------------- old app (market_locations)

    /// <summary>
    /// Copies what agents added or visited in the old app since the last run: new rows become shops
    /// (with their phone, photo and visit), and a newer visited_at on a known row becomes a visit.
    /// Agents first seen here are added switched off.
    /// </summary>
    public async Task<(int Shops, int Visits)> SyncLegacyAsync(CancellationToken ct = default)
    {
        await using var conn = await _db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        async Task<int> Exec(string sql)
        {
            await using var cmd = new NpgsqlCommand(sql, conn, tx);
            var result = await cmd.ExecuteScalarAsync(ct);
            return result is long n ? (int)n : 0;
        }

        // Only one copy of the app syncs at a time.
        await Exec("SELECT pg_advisory_xact_lock(7316002)");

        await Exec(@"
            CREATE TEMP TABLE legacy_new ON COMMIT DROP AS
            SELECT m.*, nextval(pg_get_serial_sequence('shops', 'id')) AS new_id
            FROM market_locations m
            WHERE NOT EXISTS (SELECT 1 FROM legacy_import l WHERE l.market_id = m.id)
            ORDER BY m.id");

        await Exec(@"
            INSERT INTO agents (telegram_id, name, active)
            SELECT DISTINCT ON (telegram_user_id) telegram_user_id, agent_name, FALSE
            FROM legacy_new ORDER BY telegram_user_id, created_at DESC
            ON CONFLICT DO NOTHING");

        var shops = await Exec(@"
            WITH ins AS (
                INSERT INTO shops (id, name, latitude, longitude, status, notes, photo_id, created_by,
                                   last_visit_at, next_visit_on, created_at, updated_at)
                SELECT n.new_id, coalesce(nullif(n.market_name, ''), 'Магазин ' || n.new_id), n.latitude, n.longitude,
                       CASE WHEN n.status BETWEEN 0 AND 2 THEN n.status ELSE 0 END, n.notes, p.id, n.telegram_user_id,
                       n.visited_at AT TIME ZONE 'UTC',
                       CASE WHEN n.visited_at IS NULL THEN NULL ELSE (n.visited_at + interval '5 hours')::date + 14 END,
                       n.created_at AT TIME ZONE 'UTC', now()
                FROM legacy_new n
                LEFT JOIN photos p ON n.photo_url = '/photos/' || p.id::text
                RETURNING 1)
            SELECT count(*) FROM ins");

        await Exec(@"
            INSERT INTO shop_contacts (shop_id, phone, is_primary)
            SELECT new_id, '+998' || right(regexp_replace(market_number, '\D', '', 'g'), 9), TRUE
            FROM legacy_new WHERE length(regexp_replace(market_number, '\D', '', 'g')) >= 9");

        await Exec(@"
            INSERT INTO visits (shop_id, agent_id, visited_at, outcome)
            SELECT new_id, NULL, visited_at AT TIME ZONE 'UTC', 'visited' FROM legacy_new WHERE visited_at IS NOT NULL");

        await Exec(@"
            INSERT INTO legacy_import (market_id, shop_id, last_visited_at)
            SELECT id, new_id, visited_at FROM legacy_new");

        var visits = await Exec(@"
            WITH v AS (
                SELECT l.market_id, l.shop_id, m.visited_at
                FROM legacy_import l JOIN market_locations m ON m.id = l.market_id
                WHERE m.visited_at IS NOT NULL AND (l.last_visited_at IS NULL OR m.visited_at > l.last_visited_at)),
            mark AS (
                UPDATE legacy_import l SET last_visited_at = v.visited_at FROM v WHERE l.market_id = v.market_id),
            ins AS (
                INSERT INTO visits (shop_id, agent_id, visited_at, outcome)
                SELECT shop_id, NULL, visited_at AT TIME ZONE 'UTC', 'visited' FROM v WHERE shop_id IS NOT NULL
                RETURNING shop_id, visited_at),
            upd AS (
                UPDATE shops s SET
                    last_visit_at = ins.visited_at,
                    next_visit_on = (ins.visited_at AT TIME ZONE 'Asia/Tashkent')::date + s.visit_every_days,
                    updated_at = now()
                FROM ins
                WHERE s.id = ins.shop_id AND (s.last_visit_at IS NULL OR ins.visited_at > s.last_visit_at))
            SELECT count(*) FROM ins");

        await tx.CommitAsync(ct);
        return (shops, visits);
    }
}
