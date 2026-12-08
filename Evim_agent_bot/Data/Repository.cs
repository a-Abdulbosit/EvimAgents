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
               s.assigned_agent, a.name, s.visit_every_days, s.next_visit_on, s.last_visit_at, s.last_comment,
               c.phone, c.name
        FROM shops s
        LEFT JOIN agents a ON a.telegram_id = s.assigned_agent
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
        AssignedAgentId: r.IsDBNull(8) ? null : r.GetInt64(8),
        AssignedAgentName: r.IsDBNull(9) ? null : r.GetString(9),
        VisitEveryDays: r.GetInt32(10),
        NextVisitOn: r.IsDBNull(11) ? null : r.GetFieldValue<DateOnly>(11),
        LastVisitAt: r.IsDBNull(12) ? null : r.GetDateTime(12),
        LastComment: r.IsDBNull(13) ? null : r.GetString(13),
        PrimaryPhone: r.IsDBNull(14) ? null : r.GetString(14),
        PrimaryContactName: r.IsDBNull(15) ? null : r.GetString(15));

    public async Task<List<ShopSummary>> ListShopsAsync(CancellationToken ct = default)
    {
        var list = new List<ShopSummary>();
        await using var cmd = _db.CreateCommand(ShopSelect + " ORDER BY s.name");
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) list.Add(ReadShop(r));
        return list;
    }

    /// <summary>
    /// Shops to visit today: due or overdue (or never planned), not marked "not active",
    /// assigned to this agent or to nobody. agentId null = all shops (manager).
    /// </summary>
    public async Task<List<ShopSummary>> ListDueShopsAsync(long? agentId, CancellationToken ct = default)
    {
        var list = new List<ShopSummary>();
        await using var cmd = _db.CreateCommand(ShopSelect + @"
            WHERE s.status <> 2
              AND (s.next_visit_on IS NULL OR s.next_visit_on <= @today)
              AND (@agent::bigint IS NULL OR s.assigned_agent = @agent OR s.assigned_agent IS NULL)");
        cmd.Parameters.AddWithValue("today", TodayInTashkent);
        cmd.Parameters.Add(new NpgsqlParameter("agent", NpgsqlTypes.NpgsqlDbType.Bigint) { Value = Db(agentId) });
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
            SELECT v.id, v.shop_id, v.agent_id, a.name, v.visited_at, v.distance_m, v.outcome, v.comment, v.photo_id
            FROM visits v LEFT JOIN agents a ON a.telegram_id = v.agent_id
            WHERE v.shop_id = @id ORDER BY v.visited_at DESC LIMIT 20"))
        {
            cmd.Parameters.AddWithValue("id", id);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
                visits.Add(new Visit(r.GetInt64(0), r.GetInt64(1), r.IsDBNull(2) ? null : r.GetInt64(2),
                    r.IsDBNull(3) ? null : r.GetString(3), r.GetDateTime(4), r.IsDBNull(5) ? null : r.GetInt32(5),
                    r.GetString(6), r.IsDBNull(7) ? null : r.GetString(7), r.IsDBNull(8) ? null : $"/photos/{r.GetGuid(8)}"));
        }

        await using (var cmd = _db.CreateCommand(
            "SELECT s.created_at, a.name FROM shops s LEFT JOIN agents a ON a.telegram_id = s.created_by WHERE s.id = @id"))
        {
            cmd.Parameters.AddWithValue("id", id);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            await r.ReadAsync(ct);
            return new ShopDetails(shop, contacts, visits, r.GetDateTime(0), r.IsDBNull(1) ? null : r.GetString(1));
        }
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
            INSERT INTO shops (name, latitude, longitude, address, status, notes, photo_id, created_by, assigned_agent, visit_every_days, next_visit_on)
            VALUES (@name, @lat, @lng, @address, @status, @notes, @photo, @by, @by, @every, @next)
            RETURNING id", conn, tx))
        {
            var every = Math.Clamp(req.VisitEveryDays ?? 14, 1, 365);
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

    /// <summary>Agents may not move a shop to another agent; managers can (canAssign).</summary>
    public async Task<bool> UpdateShopAsync(long id, UpdateShopRequest req, bool canAssign, CancellationToken ct = default)
    {
        await using var cmd = _db.CreateCommand($@"
            UPDATE shops SET
                name = @name, address = @address, status = @status, notes = @notes,
                visit_every_days = @every, next_visit_on = @next,
                latitude = coalesce(@lat, latitude), longitude = coalesce(@lng, longitude),
                {(canAssign ? "assigned_agent = @assigned," : "")}
                updated_at = now()
            WHERE id = @id");
        cmd.Parameters.AddWithValue("id", id);
        cmd.Parameters.AddWithValue("name", Clean(req.Name, 200)!);
        cmd.Parameters.AddWithValue("address", Db(Clean(req.Address, 300)));
        cmd.Parameters.AddWithValue("status", req.Status);
        cmd.Parameters.AddWithValue("notes", Db(Clean(req.Notes, 2000)));
        cmd.Parameters.AddWithValue("every", Math.Clamp(req.VisitEveryDays, 1, 365));
        cmd.Parameters.Add(new NpgsqlParameter("next", NpgsqlTypes.NpgsqlDbType.Date) { Value = Db(req.NextVisitOn) });
        cmd.Parameters.Add(new NpgsqlParameter("lat", NpgsqlTypes.NpgsqlDbType.Double) { Value = Db(req.Latitude) });
        cmd.Parameters.Add(new NpgsqlParameter("lng", NpgsqlTypes.NpgsqlDbType.Double) { Value = Db(req.Longitude) });
        if (canAssign)
            cmd.Parameters.Add(new NpgsqlParameter("assigned", NpgsqlTypes.NpgsqlDbType.Bigint) { Value = Db(req.AssignedAgentId) });
        return await cmd.ExecuteNonQueryAsync(ct) > 0;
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
        var result = await cmd.ExecuteScalarAsync(ct);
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

        var comment = Clean(req.Comment, 2000);
        long visitId;
        await using (var cmd = new NpgsqlCommand(@"
            INSERT INTO visits (shop_id, agent_id, latitude, longitude, distance_m, outcome, comment, photo_id)
            VALUES (@shop, @agent, @lat, @lng, @dist, @outcome, @comment, @photo) RETURNING id", conn, tx))
        {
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

        await using (var cmd = new NpgsqlCommand(@"
            UPDATE shops SET last_visit_at = now(), last_comment = coalesce(@comment, last_comment),
                             next_visit_on = @next, updated_at = now()
            WHERE id = @id", conn, tx))
        {
            cmd.Parameters.AddWithValue("id", shopId);
            cmd.Parameters.AddWithValue("comment", Db(comment));
            cmd.Parameters.AddWithValue("next", req.NextVisitOn ?? TodayInTashkent.AddDays(every));
            await cmd.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
        return visitId;
    }

    // ---------------------------------------------------------------- reports

    public async Task<List<AgentStats>> GetAgentStatsAsync(CancellationToken ct = default)
    {
        var list = new List<AgentStats>();
        await using var cmd = _db.CreateCommand(@"
            SELECT a.telegram_id, a.name,
                   (SELECT count(*) FROM visits v WHERE v.agent_id = a.telegram_id AND (v.visited_at AT TIME ZONE 'Asia/Tashkent')::date = @today),
                   (SELECT count(*) FROM visits v WHERE v.agent_id = a.telegram_id AND v.visited_at >= now() - interval '7 days'),
                   (SELECT count(*) FROM shops s WHERE s.assigned_agent = a.telegram_id),
                   (SELECT count(*) FROM shops s WHERE s.assigned_agent = a.telegram_id AND s.status <> 2 AND s.next_visit_on < @today)
            FROM agents a WHERE a.active ORDER BY a.name");
        cmd.Parameters.AddWithValue("today", TodayInTashkent);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            list.Add(new AgentStats(r.GetInt64(0), r.GetString(1), (int)r.GetInt64(2), (int)r.GetInt64(3), (int)r.GetInt64(4), (int)r.GetInt64(5)));
        return list;
    }

    /// <summary>Active agents with how many shops are due for them today (for morning reminders).</summary>
    public async Task<List<(Agent Agent, int Due)>> GetDueCountsAsync(CancellationToken ct = default)
    {
        var list = new List<(Agent, int)>();
        await using var cmd = _db.CreateCommand(@"
            SELECT a.telegram_id, a.name, a.phone, a.role, a.language, a.active,
                   (SELECT count(*) FROM shops s WHERE s.status <> 2 AND s.assigned_agent = a.telegram_id
                      AND (s.next_visit_on IS NULL OR s.next_visit_on <= @today))
            FROM agents a WHERE a.active");
        cmd.Parameters.AddWithValue("today", TodayInTashkent);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) list.Add((ReadAgent(r), (int)r.GetInt64(6)));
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

    public async Task<byte[]?> GetPhotoAsync(Guid id, CancellationToken ct = default)
    {
        await using var cmd = _db.CreateCommand("SELECT content FROM photos WHERE id = @id");
        cmd.Parameters.AddWithValue("id", id);
        return await cmd.ExecuteScalarAsync(ct) as byte[];
    }
}
