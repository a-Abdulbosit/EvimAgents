using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Evim_agent_bot.Data;
using Xunit;
using static Evim_agent_bot.Tests.AppFixture;

namespace Evim_agent_bot.Tests;

[Collection("api")]
public class ApiTests(AppFixture app)
{
    static readonly DateOnly Today = Repository.TodayInTashkent;
    static int _n;
    // Each new test shop stands ~300 m from the last one, inside Tashkent, so they are never duplicates.
    static (double Lat, double Lng) NextPlace() { var i = Interlocked.Increment(ref _n); return (41.20 + (i % 40) * 0.004, 69.15 + (i / 40) * 0.004); }

    static async Task<JsonElement> Json(HttpResponseMessage res)
    {
        var text = await res.Content.ReadAsStringAsync();
        return text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone();
    }

    static async Task<string?> ErrorCode(HttpResponseMessage res)
    {
        var j = await Json(res);
        return j.ValueKind == JsonValueKind.Object && j.TryGetProperty("error", out var e) ? e.GetString() : null;
    }

    async Task<long> CreateShop(HttpClient http, string name = "Shop", string? priority = null, string? phone = null, (double, double)? at = null)
    {
        var (lat, lng) = at ?? NextPlace();
        var res = await http.PostAsJsonAsync("/api/shops", new
        {
            name, latitude = lat, longitude = lng, status = 0, priority,
            contact = phone is null ? null : new { phone, isPrimary = true },
        });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        return (await Json(res)).GetProperty("id").GetInt64();
    }

    static async Task<Guid> UploadPhoto(HttpClient http)
    {
        var bytes = new byte[64]; bytes[0] = 0xFF; bytes[1] = 0xD8; bytes[2] = 0xFF;
        var form = new MultipartFormDataContent { { new ByteArrayContent(bytes) { Headers = { ContentType = new MediaTypeHeaderValue("image/jpeg") } }, "file", "p.jpg" } };
        var res = await http.PostAsync("/api/photos", form);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        return (await Json(res)).GetProperty("id").GetGuid();
    }

    static async Task<JsonElement> GetShop(HttpClient http, long id) => await Json(await http.GetAsync($"/api/shops/{id}"));

    // ------------------------------------------------------------------ login and access

    [DbFact]
    public async Task Api_needs_login() =>
        Assert.Equal(HttpStatusCode.Unauthorized, (await app.Client().GetAsync("/api/shops")).StatusCode);

    [DbFact]
    public async Task Stranger_gets_no_access_and_their_id()
    {
        var res = await app.Client().PostAsJsonAsync("/auth/telegram", new
        {
            initData = TelegramInitDataTests.Sign(TelegramInitDataTests.Token, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), $$"""{"id":{{Stranger}},"first_name":"X"}"""),
        });
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        Assert.Equal(Stranger, (await Json(res)).GetProperty("telegramId").GetInt64());
    }

    [DbFact]
    public async Task Forged_login_is_refused()
    {
        var res = await app.Client().PostAsJsonAsync("/auth/telegram", new
        {
            initData = TelegramInitDataTests.Sign("999:wrong", DateTimeOffset.UtcNow.ToUnixTimeSeconds(), $$"""{"id":{{Manager}},"first_name":"X"}"""),
        });
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
    }

    [DbFact]
    public async Task Agent_cannot_use_manager_pages()
    {
        var agent = await app.LoginAs(Agent);
        Assert.Equal(HttpStatusCode.Forbidden, (await agent.GetAsync("/api/admin/agents")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await agent.PostAsJsonAsync("/api/admin/agents", new { telegramId = Agent, role = "manager", active = true })).StatusCode);
        var id = await CreateShop(agent);
        Assert.Equal(HttpStatusCode.Forbidden, (await agent.DeleteAsync($"/api/admin/shops/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await agent.PostAsJsonAsync("/api/admin/shops/delete", new { ids = new[] { id } })).StatusCode);
    }

    [DbFact]
    public async Task Agent_does_not_see_who_found_a_shop_manager_does()
    {
        var agent = await app.LoginAs(Agent, "Ali");
        var id = await CreateShop(agent);
        var other = await app.LoginAs(Agent2);
        Assert.Equal(JsonValueKind.Null, (await GetShop(other, id)).GetProperty("shop").GetProperty("createdById").ValueKind);
        var manager = await app.LoginAs(Manager);
        Assert.Equal(Agent, (await GetShop(manager, id)).GetProperty("shop").GetProperty("createdById").GetInt64());
    }

    [DbFact]
    public async Task Switched_off_agent_loses_access_at_once()
    {
        var manager = await app.LoginAs(Manager);
        Assert.Equal(HttpStatusCode.OK, (await manager.PostAsJsonAsync("/api/admin/agents", new { telegramId = 444, role = "agent", active = true })).StatusCode);
        var agent = await app.LoginAs(444);
        Assert.Equal(HttpStatusCode.OK, (await agent.GetAsync("/api/shops")).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await manager.PostAsJsonAsync("/api/admin/agents", new { telegramId = 444, role = "agent", active = false })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await agent.GetAsync("/api/shops")).StatusCode);
    }

    [DbFact]
    public async Task Agent_made_manager_gets_manager_pages_after_logging_in_again()
    {
        var manager = await app.LoginAs(Manager);
        await manager.PostAsJsonAsync("/api/admin/agents", new { telegramId = 555, role = "agent", active = true });
        var agent = await app.LoginAs(555);
        await manager.PostAsJsonAsync("/api/admin/agents", new { telegramId = 555, role = "manager", active = true });
        // The old session had the agent role: it ends, and a new login gives the manager role.
        Assert.Equal(HttpStatusCode.Unauthorized, (await agent.GetAsync("/api/shops")).StatusCode);
        var again = await app.LoginAs(555);
        Assert.Equal(HttpStatusCode.OK, (await again.GetAsync("/api/admin/agents")).StatusCode);
    }

    [DbFact]
    public async Task Manager_cannot_lock_themselves_out()
    {
        var manager = await app.LoginAs(Manager);
        var res = await manager.PostAsJsonAsync("/api/admin/agents", new { telegramId = Manager, role = "manager", active = false });
        Assert.Equal("self", await ErrorCode(res));
    }

    [DbFact]
    public async Task New_agent_with_bad_id_or_phone_is_refused()
    {
        var manager = await app.LoginAs(Manager);
        Assert.Equal("telegram_id", await ErrorCode(await manager.PostAsJsonAsync("/api/admin/agents", new { telegramId = 0, active = true })));
        Assert.Equal("phone", await ErrorCode(await manager.PostAsJsonAsync("/api/admin/agents", new { telegramId = 777, phone = "123", active = true })));
    }

    [DbFact]
    public async Task Telegram_name_fills_an_empty_agent_name()
    {
        var manager = await app.LoginAs(Manager);
        await manager.PostAsJsonAsync("/api/admin/agents", new { telegramId = 666, role = "agent", active = true }); // no name
        await app.LoginAs(666, "Bobur");
        Assert.Equal("Bobur", await app.ScalarAsync<string>("SELECT name FROM agents WHERE telegram_id = 666"));
        await app.LoginAs(666, "Other"); // a name that is set is kept
        Assert.Equal("Bobur", await app.ScalarAsync<string>("SELECT name FROM agents WHERE telegram_id = 666"));
    }

    [DbFact]
    public async Task Language_is_saved()
    {
        var agent = await app.LoginAs(Agent);
        Assert.Equal("language", await ErrorCode(await agent.PutAsJsonAsync("/api/me/language", new { language = "en" })));
        Assert.Equal(HttpStatusCode.OK, (await agent.PutAsJsonAsync("/api/me/language", new { language = "uz" })).StatusCode);
        Assert.Equal("uz", (await Json(await agent.GetAsync("/api/me"))).GetProperty("language").GetString());
        await agent.PutAsJsonAsync("/api/me/language", new { language = "ru" });
    }

    [DbFact]
    public async Task Webhook_needs_the_secret() =>
        Assert.Equal(HttpStatusCode.Unauthorized, (await app.Client().PostAsJsonAsync("/telegram/webhook", new { update_id = 1 })).StatusCode);

    [DbFact]
    public async Task Old_app_addresses_send_phones_to_the_new_app()
    {
        var http = app.Client();
        var js = await http.GetAsync("/script.js");
        Assert.Contains("location.replace", await js.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Gone, (await http.GetAsync("/locations.json")).StatusCode);
    }

    [DbFact]
    public async Task Photos_need_login()
    {
        var id = await UploadPhoto(await app.LoginAs(Agent));
        Assert.Equal(HttpStatusCode.Unauthorized, (await app.Client().GetAsync($"/photos/{id}")).StatusCode);
    }

    [DbFact]
    public async Task Only_pictures_are_taken()
    {
        var agent = await app.LoginAs(Agent);
        var form = new MultipartFormDataContent { { new ByteArrayContent("<html>not a photo</html>"u8.ToArray()), "file", "x.jpg" } };
        Assert.Equal("photo_type", await ErrorCode(await agent.PostAsync("/api/photos", form)));
        var big = new MultipartFormDataContent { { new ByteArrayContent(new byte[9 * 1024 * 1024]), "file", "x.jpg" } };
        Assert.Equal("photo_size", await ErrorCode(await agent.PostAsync("/api/photos", big)));
    }

    // ------------------------------------------------------------------ shops

    [DbFact]
    public async Task Shop_checks_its_fields()
    {
        var agent = await app.LoginAs(Agent);
        async Task<string?> Try(object body) => await ErrorCode(await agent.PostAsJsonAsync("/api/shops", body));
        var (lat, lng) = NextPlace();
        Assert.Equal("name", await Try(new { name = "A", latitude = lat, longitude = lng, status = 0 }));
        Assert.Equal("location", await Try(new { name = "Zero", latitude = 0, longitude = 0, status = 0 }));
        Assert.Equal("location", await Try(new { name = "Far", latitude = 95, longitude = 69, status = 0 }));
        Assert.Equal("status", await Try(new { name = "Status", latitude = lat, longitude = lng, status = 7 }));
        Assert.Equal("priority", await Try(new { name = "Prio", latitude = lat, longitude = lng, status = 0, priority = "Z" }));
        Assert.Equal("phone", await Try(new { name = "Phone", latitude = lat, longitude = lng, status = 0, contact = new { phone = "12" } }));
        Assert.Equal("photo", await Try(new { name = "Photo", latitude = lat, longitude = lng, status = 0, photoId = Guid.NewGuid() }));
    }

    [DbFact]
    public async Task Priority_sets_the_first_visit()
    {
        var agent = await app.LoginAs(Agent);
        var a = (await GetShop(agent, await CreateShop(agent, "Prio A", "A"))).GetProperty("shop");
        Assert.Equal(7, a.GetProperty("visitEveryDays").GetInt32());
        Assert.Equal(Today.AddDays(7).ToString("yyyy-MM-dd"), a.GetProperty("nextVisitOn").GetString());
        var c = (await GetShop(agent, await CreateShop(agent, "Prio C", "C"))).GetProperty("shop");
        Assert.Equal(30, c.GetProperty("visitEveryDays").GetInt32());
    }

    [DbFact]
    public async Task Same_place_or_same_phone_is_a_possible_duplicate()
    {
        var agent = await app.LoginAs(Agent);
        var place = NextPlace();
        var first = await CreateShop(agent, "Dup 1", phone: "93 111 22 33", at: place);

        // 20 m away
        var near = await agent.PostAsJsonAsync("/api/shops", new { name = "Dup 2", latitude = place.Lat + 0.00018, longitude = place.Lng, status = 0 });
        Assert.Equal(HttpStatusCode.Conflict, near.StatusCode);
        Assert.Contains((await Json(near)).GetProperty("duplicates").EnumerateArray(), d => d.GetProperty("id").GetInt64() == first);

        // far away, but the same number written differently
        var other = NextPlace();
        var samePhone = await agent.PostAsJsonAsync("/api/shops", new { name = "Dup 3", latitude = other.Lat, longitude = other.Lng, status = 0, contact = new { phone = "+998931112233" } });
        Assert.Equal(HttpStatusCode.Conflict, samePhone.StatusCode);

        // "Save anyway"
        var forced = await agent.PostAsJsonAsync("/api/shops", new { name = "Dup 2", latitude = place.Lat + 0.00018, longitude = place.Lng, status = 0, force = true });
        Assert.Equal(HttpStatusCode.OK, forced.StatusCode);
    }

    [DbFact]
    public async Task Moving_a_shop_can_be_undone()
    {
        var agent = await app.LoginAs(Agent);
        var place = NextPlace();
        var id = await CreateShop(agent, "Mover", at: place);
        var manager = await app.LoginAs(Manager);
        Assert.Equal(HttpStatusCode.NoContent, (await manager.GetAsync($"/api/admin/shops/{id}/previous-location")).StatusCode);

        var res = await agent.PutAsJsonAsync($"/api/shops/{id}", new { name = "Mover", status = 0, visitEveryDays = 14, latitude = place.Lat + 0.01, longitude = place.Lng });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var prev = await Json(await manager.GetAsync($"/api/admin/shops/{id}/previous-location"));
        Assert.Equal(place.Lat, prev.GetProperty("latitude").GetDouble(), 6);

        // Saving without a move adds nothing to the log.
        await agent.PutAsJsonAsync($"/api/shops/{id}", new { name = "Mover 2", status = 0, visitEveryDays = 14 });
        Assert.Equal(1L, await app.ScalarAsync<long>("SELECT count(*) FROM shop_location_log WHERE shop_id = @id", ("id", id)));
    }

    [DbFact]
    public async Task Edit_checks_its_fields_and_keeps_the_planned_date()
    {
        var agent = await app.LoginAs(Agent);
        var id = await CreateShop(agent, "Editable");
        Assert.Equal("visit_every_days", await ErrorCode(await agent.PutAsJsonAsync($"/api/shops/{id}", new { name = "Editable", status = 0, visitEveryDays = 0 })));
        Assert.Equal("priority", await ErrorCode(await agent.PutAsJsonAsync($"/api/shops/{id}", new { name = "Editable", status = 0, visitEveryDays = 14, priority = "D" })));
        Assert.Equal(HttpStatusCode.NotFound, (await agent.PutAsJsonAsync("/api/shops/999999", new { name = "Nobody", status = 0, visitEveryDays = 14 })).StatusCode);

        var planned = (await GetShop(agent, id)).GetProperty("shop").GetProperty("nextVisitOn").GetString();
        await agent.PutAsJsonAsync($"/api/shops/{id}", new { name = "Editable", status = 0, visitEveryDays = 14, nextVisitOn = (string?)null });
        Assert.Equal(planned, (await GetShop(agent, id)).GetProperty("shop").GetProperty("nextVisitOn").GetString());
    }

    [DbFact]
    public async Task Manager_deletes_shops_with_their_history()
    {
        var agent = await app.LoginAs(Agent);
        var id = await CreateShop(agent, "To delete", phone: "90 555 66 77");
        await agent.PostAsJsonAsync($"/api/shops/{id}/visits", new { photoId = await UploadPhoto(agent) });
        var manager = await app.LoginAs(Manager);
        Assert.Equal("ids", await ErrorCode(await manager.PostAsJsonAsync("/api/admin/shops/delete", new { ids = Array.Empty<long>() })));
        Assert.Equal("ids", await ErrorCode(await manager.PostAsJsonAsync("/api/admin/shops/delete", new { ids = Enumerable.Range(1, 501).ToArray() })));
        var res = await Json(await manager.PostAsJsonAsync("/api/admin/shops/delete", new { ids = new[] { id, id, 999999 } }));
        Assert.Equal(1, res.GetProperty("deleted").GetInt32());
        Assert.Equal(0L, await app.ScalarAsync<long>("SELECT count(*) FROM visits WHERE shop_id = @id", ("id", id)));
    }

    // ------------------------------------------------------------------ contacts

    [DbFact]
    public async Task One_primary_contact_per_shop()
    {
        var agent = await app.LoginAs(Agent);
        var id = await CreateShop(agent, "Contacts");
        var first = (await Json(await agent.PostAsJsonAsync($"/api/shops/{id}/contacts", new { phone = "90 100 00 01", isPrimary = false }))).GetProperty("id").GetInt64();
        var second = (await Json(await agent.PostAsJsonAsync($"/api/shops/{id}/contacts", new { phone = "90 100 00 02", isPrimary = true }))).GetProperty("id").GetInt64();
        var contacts = (await GetShop(agent, id)).GetProperty("contacts").EnumerateArray().ToList();
        Assert.Single(contacts, c => c.GetProperty("isPrimary").GetBoolean());
        Assert.Equal(second, contacts.Single(c => c.GetProperty("isPrimary").GetBoolean()).GetProperty("id").GetInt64());
        Assert.Equal("+998901000002", (await GetShop(agent, id)).GetProperty("shop").GetProperty("primaryPhone").GetString());

        // Deleting the primary contact: the one left becomes primary.
        Assert.Equal(HttpStatusCode.OK, (await agent.DeleteAsync($"/api/shops/{id}/contacts/{second}")).StatusCode);
        var left = (await GetShop(agent, id)).GetProperty("contacts").EnumerateArray().Single();
        Assert.Equal(first, left.GetProperty("id").GetInt64());
        Assert.True(left.GetProperty("isPrimary").GetBoolean());
    }

    [DbFact]
    public async Task Contact_of_another_shop_cannot_be_changed()
    {
        var agent = await app.LoginAs(Agent);
        var a = await CreateShop(agent, "Shop A", phone: "90 200 00 01");
        var b = await CreateShop(agent, "Shop B");
        var contactOfA = (await GetShop(agent, a)).GetProperty("contacts")[0].GetProperty("id").GetInt64();
        Assert.Equal(HttpStatusCode.NotFound, (await agent.PutAsJsonAsync($"/api/shops/{b}/contacts/{contactOfA}", new { phone = "90 200 00 09" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await agent.DeleteAsync($"/api/shops/{b}/contacts/{contactOfA}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await agent.PostAsJsonAsync("/api/shops/999999/contacts", new { phone = "90 200 00 09" })).StatusCode);
        Assert.Equal("phone", await ErrorCode(await agent.PostAsJsonAsync($"/api/shops/{b}/contacts", new { phone = "" })));
        // Shop A still has its primary contact.
        Assert.True((await GetShop(agent, a)).GetProperty("contacts")[0].GetProperty("isPrimary").GetBoolean());
    }

    // ------------------------------------------------------------------ visits

    [DbFact]
    public async Task Visit_needs_a_photo_taken_now()
    {
        var agent = await app.LoginAs(Agent);
        var id = await CreateShop(agent, "Photo proof");
        Assert.Equal("photo_required", await ErrorCode(await agent.PostAsJsonAsync($"/api/shops/{id}/visits", new { outcome = "visited" })));
        Assert.Equal("photo", await ErrorCode(await agent.PostAsJsonAsync($"/api/shops/{id}/visits", new { photoId = Guid.NewGuid() })));
        Assert.Equal("outcome", await ErrorCode(await agent.PostAsJsonAsync($"/api/shops/{id}/visits", new { photoId = await UploadPhoto(agent), outcome = "party" })));
        Assert.Equal(HttpStatusCode.NotFound, (await agent.PostAsJsonAsync("/api/shops/999999/visits", new { photoId = await UploadPhoto(agent) })).StatusCode);
    }

    [DbFact]
    public async Task Visit_plans_the_next_one_and_measures_the_distance()
    {
        var agent = await app.LoginAs(Agent);
        var place = NextPlace();
        var id = await CreateShop(agent, "Visited", "A", at: place);

        var near = await Json(await agent.PostAsJsonAsync($"/api/shops/{id}/visits", new
        {
            photoId = await UploadPhoto(agent), latitude = place.Lat + 0.0005, longitude = place.Lng, outcome = "order", comment = "  10 boxes  ",
        }));
        Assert.InRange(near.GetProperty("distanceM").GetInt32(), 50, 60);
        Assert.False(near.GetProperty("far").GetBoolean());

        var shop = await GetShop(agent, id);
        Assert.Equal(Today.AddDays(7).ToString("yyyy-MM-dd"), shop.GetProperty("shop").GetProperty("nextVisitOn").GetString());
        Assert.Equal("10 boxes", shop.GetProperty("shop").GetProperty("lastComment").GetString());
        var visit = shop.GetProperty("visits")[0];
        Assert.Equal("order", visit.GetProperty("outcome").GetString());
        Assert.False(visit.GetProperty("offline").GetBoolean());

        var far = await Json(await agent.PostAsJsonAsync($"/api/shops/{id}/visits", new
        {
            photoId = await UploadPhoto(agent), latitude = place.Lat + 0.01, longitude = place.Lng, nextVisitOn = Today.AddDays(3).ToString("yyyy-MM-dd"),
        }));
        Assert.True(far.GetProperty("far").GetBoolean());
        Assert.Equal(Today.AddDays(3).ToString("yyyy-MM-dd"), (await GetShop(agent, id)).GetProperty("shop").GetProperty("nextVisitOn").GetString());
        // An empty comment keeps the last real one.
        Assert.Equal("10 boxes", (await GetShop(agent, id)).GetProperty("shop").GetProperty("lastComment").GetString());

        var noGps = await Json(await agent.PostAsJsonAsync($"/api/shops/{id}/visits", new { photoId = await UploadPhoto(agent) }));
        Assert.True(noGps.GetProperty("far").GetBoolean());
        Assert.Equal(JsonValueKind.Null, noGps.GetProperty("distanceM").ValueKind);
    }

    [DbFact]
    public async Task Next_visit_date_must_be_sensible()
    {
        var agent = await app.LoginAs(Agent);
        var id = await CreateShop(agent, "Dates");
        var photo = await UploadPhoto(agent);
        Assert.Equal("next_visit_on", await ErrorCode(await agent.PostAsJsonAsync($"/api/shops/{id}/visits", new { photoId = photo, nextVisitOn = Today.AddDays(-1).ToString("yyyy-MM-dd") })));
        Assert.Equal("next_visit_on", await ErrorCode(await agent.PostAsJsonAsync($"/api/shops/{id}/visits", new { photoId = photo, nextVisitOn = Today.AddDays(400).ToString("yyyy-MM-dd") })));
        Assert.Equal("comment", await ErrorCode(await agent.PostAsJsonAsync($"/api/shops/{id}/visits", new { photoId = photo, comment = new string('x', 2001) })));
    }

    [DbFact]
    public async Task Check_in_sent_twice_is_saved_once()
    {
        var agent = await app.LoginAs(Agent);
        var id = await CreateShop(agent, "Retry");
        var body = new { photoId = await UploadPhoto(agent), clientId = Guid.NewGuid() };
        var a = (await Json(await agent.PostAsJsonAsync($"/api/shops/{id}/visits", body))).GetProperty("id").GetInt64();
        var b = (await Json(await agent.PostAsJsonAsync($"/api/shops/{id}/visits", body))).GetProperty("id").GetInt64();
        Assert.Equal(a, b);
        Assert.Equal(1L, await app.ScalarAsync<long>("SELECT count(*) FROM visits WHERE shop_id = @id", ("id", id)));
    }

    [DbFact]
    public async Task Same_check_in_sent_twice_at_the_same_moment_is_saved_once()
    {
        var agent = await app.LoginAs(Agent);
        var id = await CreateShop(agent, "Parallel retry");
        var body = new { photoId = await UploadPhoto(agent), clientId = Guid.NewGuid() };
        var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => agent.PostAsJsonAsync($"/api/shops/{id}/visits", body)));
        Assert.All(results, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        Assert.Equal(1L, await app.ScalarAsync<long>("SELECT count(*) FROM visits WHERE shop_id = @id", ("id", id)));
    }

    [DbFact]
    public async Task Check_in_saved_offline_keeps_its_time()
    {
        var agent = await app.LoginAs(Agent);
        var id = await CreateShop(agent, "Offline", "B");
        var twoDaysAgo = DateTime.UtcNow.AddDays(-2);
        var res = await agent.PostAsJsonAsync($"/api/shops/{id}/visits", new { photoId = await UploadPhoto(agent), visitedAt = twoDaysAgo, clientId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var shop = await GetShop(agent, id);
        var visitDay = DateOnly.FromDateTime(twoDaysAgo.AddHours(5));
        Assert.Equal(visitDay.AddDays(14).ToString("yyyy-MM-dd"), shop.GetProperty("shop").GetProperty("nextVisitOn").GetString());
        Assert.True(shop.GetProperty("visits")[0].GetProperty("offline").GetBoolean());

        // Older than 3 days: refused (the phone drops it and says so).
        Assert.Equal("visited_at", await ErrorCode(await agent.PostAsJsonAsync($"/api/shops/{id}/visits",
            new { photoId = await UploadPhoto(agent), visitedAt = DateTime.UtcNow.AddDays(-4) })));
    }

    [DbFact]
    public async Task Late_check_in_does_not_undo_a_newer_one()
    {
        var agent = await app.LoginAs(Agent);
        var id = await CreateShop(agent, "Order of visits");
        await agent.PostAsJsonAsync($"/api/shops/{id}/visits", new { photoId = await UploadPhoto(agent), comment = "new" });
        var after = (await GetShop(agent, id)).GetProperty("shop");
        await agent.PostAsJsonAsync($"/api/shops/{id}/visits", new { photoId = await UploadPhoto(agent), comment = "old", visitedAt = DateTime.UtcNow.AddDays(-1), clientId = Guid.NewGuid() });
        var shop = await GetShop(agent, id);
        Assert.Equal("new", shop.GetProperty("shop").GetProperty("lastComment").GetString());
        Assert.Equal(after.GetProperty("nextVisitOn").GetString(), shop.GetProperty("shop").GetProperty("nextVisitOn").GetString());
        Assert.Equal(2, shop.GetProperty("visits").GetArrayLength());
    }

    [DbFact]
    public async Task Phone_clock_running_fast_does_not_put_a_visit_in_the_future()
    {
        var agent = await app.LoginAs(Agent);
        var id = await CreateShop(agent, "Fast clock");
        await agent.PostAsJsonAsync($"/api/shops/{id}/visits", new { photoId = await UploadPhoto(agent), visitedAt = DateTime.UtcNow.AddHours(3), clientId = Guid.NewGuid() });
        var at = (await GetShop(agent, id)).GetProperty("visits")[0].GetProperty("visitedAt").GetDateTime().ToUniversalTime();
        Assert.True(at <= DateTime.UtcNow.AddSeconds(5));
    }

    [DbFact]
    public async Task Visit_just_before_midnight_in_Tashkent_counts_for_that_day()
    {
        // 23:50 Tashkent yesterday = 18:50 UTC yesterday. Its "day" is yesterday, not today (UTC date differs at 19:00-24:00 UTC).
        var agent = await app.LoginAs(Agent);
        var id = await CreateShop(agent, "Midnight", "B");
        var midnightTashkentUtc = Today.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddHours(-5);
        var lateYesterday = midnightTashkentUtc.AddMinutes(-10);
        await agent.PostAsJsonAsync($"/api/shops/{id}/visits", new { photoId = await UploadPhoto(agent), visitedAt = lateYesterday, clientId = Guid.NewGuid() });
        Assert.Equal(Today.AddDays(-1).AddDays(14).ToString("yyyy-MM-dd"),
            (await GetShop(agent, id)).GetProperty("shop").GetProperty("nextVisitOn").GetString());

        var manager = await app.LoginAs(Manager);
        var report = (await Json(await manager.GetAsync("/api/admin/report"))).GetProperty("text").GetString()!;
        Assert.DoesNotContain("Midnight", report.Split("⚠️").Skip(1).FirstOrDefault() ?? ""); // not in today's far list
    }

    // ------------------------------------------------------------------ today, zones, report

    [DbFact]
    public async Task Today_lists_due_shops_important_first()
    {
        await app.ExecAsync("DELETE FROM zones");
        var agent = await app.LoginAs(Agent);
        var a = await CreateShop(agent, "Due A", "A");
        var c = await CreateShop(agent, "Due C", "C");
        var notDue = await CreateShop(agent, "Not due");
        var inactive = await CreateShop(agent, "Due inactive");
        var outside = await CreateShop(agent, "Due Samarkand", at: (39.65, 66.96));
        await app.ExecAsync("UPDATE shops SET next_visit_on = @d WHERE id = ANY(@ids)", ("d", Today.AddDays(-3)), ("ids", new[] { a, c, inactive, outside }));
        await app.ExecAsync("UPDATE shops SET status = 2 WHERE id = @id", ("id", inactive));

        var data = await Json(await agent.GetAsync("/api/route/today"));
        var ids = data.GetProperty("shops").EnumerateArray().Select(s => s.GetProperty("id").GetInt64()).ToList();
        Assert.Contains(a, ids);
        Assert.Contains(c, ids);
        Assert.DoesNotContain(notDue, ids);
        Assert.DoesNotContain(inactive, ids);
        Assert.DoesNotContain(outside, ids);
        Assert.True(ids.IndexOf(a) < ids.IndexOf(c));

        var withGps = await Json(await agent.GetAsync("/api/route/today?lat=41.3&lng=69.28"));
        Assert.StartsWith("https://yandex.uz/maps/", withGps.GetProperty("routeUrl").GetString());
        Assert.True(withGps.GetProperty("shops").GetArrayLength() <= 15);
    }

    [DbFact]
    public async Task Todays_zone_limits_the_route()
    {
        var manager = await app.LoginAs(Manager);
        var inZone = await CreateShop(manager, "In zone", at: (41.402, 69.402));
        var outZone = await CreateShop(manager, "Out of zone", at: (41.25, 69.15));
        await app.ExecAsync("UPDATE shops SET next_visit_on = @d WHERE id = ANY(@ids)", ("d", Today), ("ids", new[] { inZone, outZone }));

        var weekday = DayPlanWeekday(Today);
        double[][] square = [[69.40, 41.40], [69.41, 41.40], [69.41, 41.41], [69.40, 41.41]];
        Assert.Equal("polygon", await ErrorCode(await manager.PostAsJsonAsync("/api/admin/zones", new { name = "Bad", weekday, polygon = square.Take(2) })));
        Assert.Equal("weekday", await ErrorCode(await manager.PostAsJsonAsync("/api/admin/zones", new { name = "Bad", weekday = 8, polygon = square })));
        var zone = await Json(await manager.PostAsJsonAsync("/api/admin/zones", new { name = "Test zone", weekday, polygon = square }));
        try
        {
            var data = await Json(await manager.GetAsync("/api/route/today"));
            var ids = data.GetProperty("shops").EnumerateArray().Select(s => s.GetProperty("id").GetInt64()).ToList();
            Assert.Contains(inZone, ids);
            Assert.DoesNotContain(outZone, ids);
            Assert.Contains("Test zone", data.GetProperty("zones").EnumerateArray().Select(z => z.GetString()));
        }
        finally
        {
            await manager.DeleteAsync($"/api/admin/zones/{zone.GetProperty("id").GetInt64()}");
        }
    }

    static int DayPlanWeekday(DateOnly d) => Evim_agent_bot.Services.DayPlan.IsoWeekday(d);

    [DbFact]
    public async Task Stats_count_todays_visits_and_far_ones()
    {
        var agent = await app.LoginAs(Agent2, "Stats agent");
        var place = NextPlace();
        var id = await CreateShop(agent, "Stats shop", at: place);
        var manager = await app.LoginAs(Manager);
        int Count(JsonElement s, string field) => s.GetProperty("agents").EnumerateArray().Single(a => a.GetProperty("telegramId").GetInt64() == Agent2).GetProperty(field).GetInt32();
        var before = await Json(await manager.GetAsync("/api/admin/stats"));

        await agent.PostAsJsonAsync($"/api/shops/{id}/visits", new { photoId = await UploadPhoto(agent), latitude = place.Lat, longitude = place.Lng });
        await agent.PostAsJsonAsync($"/api/shops/{id}/visits", new { photoId = await UploadPhoto(agent) });

        var after = await Json(await manager.GetAsync("/api/admin/stats"));
        Assert.Equal(Count(before, "visitsToday") + 2, Count(after, "visitsToday"));
        Assert.Equal(Count(before, "farToday") + 1, Count(after, "farToday"));
    }

    [DbFact]
    public async Task Report_escapes_shop_names()
    {
        var agent = await app.LoginAs(Agent);
        await CreateShop(agent, "<b>Evil</b> & Co");
        var manager = await app.LoginAs(Manager);
        var text = (await Json(await manager.GetAsync("/api/admin/report"))).GetProperty("text").GetString()!;
        Assert.Contains("&lt;b&gt;Evil&lt;/b&gt; &amp; Co", text);
        Assert.DoesNotContain("<b>Evil</b>", text);
    }

    [DbFact]
    public async Task Password_login_is_limited_to_10_tries_a_minute()
    {
        var http = app.Client();
        var codes = new List<HttpStatusCode>();
        for (var i = 0; i < 11; i++)
            codes.Add((await http.PostAsJsonAsync("/auth/password", new { password = i == 0 ? Password : "wrong" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, codes[0]);
        Assert.Equal(HttpStatusCode.Unauthorized, codes[1]);
        Assert.Equal((HttpStatusCode)429, codes[10]);
    }

    // ------------------------------------------------------------------ old app copy

    [DbFact]
    public async Task Old_app_rows_are_copied_once_and_new_visits_follow()
    {
        await app.ExecAsync(@"INSERT INTO market_locations (telegram_user_id, agent_name, market_number, market_name, latitude, longitude, created_at)
                              VALUES (8888, 'Old agent', '+998 (90) 777-66-55', 'Legacy shop', 41.33, 69.33, now() at time zone 'utc')");
        var repo = (Repository)app.Services.GetService(typeof(Repository))!;
        var (shops, _) = await repo.SyncLegacyAsync();
        Assert.Equal(1, shops);
        Assert.Equal((0, 0), await repo.SyncLegacyAsync());
        Assert.Equal("+998907776655", await app.ScalarAsync<string>(
            "SELECT c.phone FROM shop_contacts c JOIN shops s ON s.id = c.shop_id WHERE s.name = 'Legacy shop'"));
        Assert.False(await app.ScalarAsync<bool>("SELECT active FROM agents WHERE telegram_id = 8888"));

        await app.ExecAsync("UPDATE market_locations SET visited_at = now() at time zone 'utc' WHERE market_name = 'Legacy shop'");
        Assert.Equal((0, 1), await repo.SyncLegacyAsync());
        Assert.Equal((0, 0), await repo.SyncLegacyAsync());
    }
}
