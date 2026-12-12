using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.RateLimiting;
using Evim_agent_bot;
using Evim_agent_bot.Auth;
using Evim_agent_bot.Bot;
using Evim_agent_bot.Data;
using Evim_agent_bot.Models;
using Evim_agent_bot.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.HttpOverrides;
using Npgsql;
using Telegram.Bot;

var builder = WebApplication.CreateBuilder(args);

// Render (and most hosts) give the port in $PORT at run time.
if (Environment.GetEnvironmentVariable("PORT") is { Length: > 0 } port)
    builder.WebHost.UseUrls($"http://0.0.0.0:{port}");

var options = AppOptions.FromConfiguration(builder.Configuration);
builder.Services.AddSingleton(options);

builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(options.MainDb));
builder.Services.AddSingleton<Repository>();
builder.Services.AddSingleton<AccessService>();
builder.Services.AddSingleton<ITelegramBotClient>(_ => new TelegramBotClient(options.BotToken));
builder.Services.AddSingleton<TelegramBotHandler>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<TelegramBotHandler>());
builder.Services.AddHostedService<ReminderService>();
builder.Services.AddHostedService<LegacySyncService>();
builder.Services.AddSingleton<ReportService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<ReportService>());

builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase);
builder.Services.AddProblemDetails();
builder.Services.AddResponseCompression(o => o.EnableForHttps = true);

builder.Services
    .AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(o =>
    {
        o.Cookie.Name = "evim_auth";
        o.Cookie.HttpOnly = true;
        o.Cookie.SecurePolicy = CookieSecurePolicy.Always;
        // None: the app also runs inside Telegram Web, which loads it in a frame.
        o.Cookie.SameSite = SameSiteMode.None;
        o.ExpireTimeSpan = TimeSpan.FromDays(7);
        o.SlidingExpiration = true;
        // API calls get 401/403 instead of a redirect to a login page.
        o.Events.OnRedirectToLogin = ctx => { ctx.Response.StatusCode = 401; return Task.CompletedTask; };
        o.Events.OnRedirectToAccessDenied = ctx => { ctx.Response.StatusCode = 403; return Task.CompletedTask; };
        // A deactivated agent loses access at once, not when the cookie expires.
        o.Events.OnValidatePrincipal = async ctx =>
        {
            if (!long.TryParse(ctx.Principal?.FindFirstValue(ClaimTypes.NameIdentifier), out var id))
            {
                // Password login: ends when the password is changed or removed, and after 7 days at most
                // (the cookie's sliding expiry alone would keep it alive for as long as it is used).
                var issued = long.TryParse(ctx.Principal?.FindFirstValue("issued"), out var at) ? at : 0;
                if (string.IsNullOrEmpty(options.AdminPassword) ||
                    ctx.Principal?.FindFirstValue("pwd") != PasswordStamp(options.AdminPassword) ||
                    DateTimeOffset.UtcNow.ToUnixTimeSeconds() - issued > (long)TimeSpan.FromDays(7).TotalSeconds)
                {
                    ctx.RejectPrincipal();
                    await ctx.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
                }
                return;
            }
            var agent = await ctx.HttpContext.RequestServices.GetRequiredService<AccessService>().GetAgentAsync(id);
            if (agent is null || agent.Role != ctx.Principal!.FindFirstValue(ClaimTypes.Role))
            {
                ctx.RejectPrincipal();
                await ctx.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            }
        };
    });
builder.Services.AddAuthorizationBuilder()
    .AddPolicy(Roles.Manager, p => p.RequireRole(Roles.Manager));

builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = 429;
    o.AddPolicy("login", ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1) }));
});

builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    o.KnownIPNetworks.Clear();
    o.KnownProxies.Clear();
});

var app = builder.Build();

await Migrations.RunAsync(app.Services.GetRequiredService<NpgsqlDataSource>(), app.Logger);
await app.Services.GetRequiredService<AccessService>().SeedAsync();

app.UseForwardedHeaders();
app.UseExceptionHandler();
app.UseResponseCompression();
app.UseDefaultFiles();
app.UseStaticFiles(new StaticFileOptions
{
    // App files: always check for a newer version so a deploy shows up at once.
    // lib/ holds pinned third-party files (the map library): cache them for a year.
    OnPrepareResponse = ctx => ctx.Context.Response.Headers.CacheControl =
        ctx.Context.Request.Path.StartsWithSegments("/lib") ? "public, max-age=31536000, immutable" : "no-cache",
});
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

app.MapGet("/healthz", () => Results.Ok("ok"));

// The old app's files and endpoints. A phone that still has the old page in its cache calls these:
// tell the browser to drop its cached copy, and send the old script to the new app.
foreach (var path in new[] { "/script.js", "/admin.html", "/locations.json", "/sync", "/sync/{phone}", "/update-notes", "/mark-visited" })
{
    app.Map(path, (HttpContext http) =>
    {
        http.Response.Headers["Clear-Site-Data"] = "\"cache\"";
        http.Response.Headers.CacheControl = "no-store";
        return path == "/script.js"
            ? Results.Text("location.replace('/?v=' + Date.now())", "text/javascript")
            : path == "/admin.html" ? Results.Redirect("/") : Results.StatusCode(410);
    });
}

// Telegram sends bot updates here when PUBLIC_URL is set (webhook mode).
var webhookSecret = TelegramBotHandler.WebhookSecret(options.BotToken);
app.MapPost("/telegram/webhook", async (HttpContext http, TelegramBotHandler bot) =>
{
    var given = http.Request.Headers["X-Telegram-Bot-Api-Secret-Token"].ToString();
    if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(given), Encoding.UTF8.GetBytes(webhookSecret)))
        return Results.Unauthorized();

    var update = await JsonSerializer.DeserializeAsync<Telegram.Bot.Types.Update>(http.Request.Body, Telegram.Bot.JsonBotAPI.Options, http.RequestAborted);
    if (update is not null) await bot.HandleWebhookUpdateAsync(update, http.RequestAborted);
    return Results.Ok();
});

// =====================================================================================
// Login
// =====================================================================================

// Inside Telegram: the Mini App sends its signed initData.
app.MapPost("/auth/telegram", async (TelegramLoginRequest req, AccessService access, Repository repo, HttpContext http) =>
{
    var user = TelegramInitData.Validate(req.InitData, options.BotToken, TimeSpan.FromHours(24));
    if (user is null) return Results.Unauthorized();

    var agent = await access.GetAgentAsync(user.Id, http.RequestAborted);
    if (agent is null) return Results.Json(new { error = "no_access", telegramId = user.Id }, statusCode: 403);

    if (string.IsNullOrEmpty(agent.Name) && user.DisplayName.Length > 0)
    {
        await repo.FillAgentNameAsync(user.Id, user.DisplayName, http.RequestAborted);
        agent = agent with { Name = user.DisplayName };
        access.Forget(user.Id);
    }

    await SignInAsync(http, user.Id.ToString(), agent.Name, agent.Role);
    return Results.Ok(MeResponse(agent.TelegramId, agent.Name, agent.Role, agent.Language));
});

// Managers in a normal browser.
app.MapPost("/auth/password", async (PasswordLoginRequest req, HttpContext http) =>
{
    if (string.IsNullOrEmpty(options.AdminPassword)) return Results.NotFound();
    var ok = CryptographicOperations.FixedTimeEquals(
        SHA256.HashData(Encoding.UTF8.GetBytes(req.Password ?? "")),
        SHA256.HashData(Encoding.UTF8.GetBytes(options.AdminPassword)));
    if (!ok) return Results.Unauthorized();

    await SignInAsync(http, "admin", "Менеджер", Roles.Manager,
        new Claim("pwd", PasswordStamp(options.AdminPassword)),
        new Claim("issued", DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString()));
    return Results.Ok(MeResponse(null, "Менеджер", Roles.Manager, "ru"));
}).RequireRateLimiting("login");

app.MapGet("/auth/options", () => Results.Ok(new
{
    passwordLogin = !string.IsNullOrEmpty(options.AdminPassword),
    yandexMapsApiKey = options.YandexMapsApiKey,
}));

app.MapPost("/auth/logout", async (HttpContext http) =>
{
    await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    return Results.Ok();
});

// =====================================================================================
// API for agents and managers
// =====================================================================================

var api = app.MapGroup("/api").RequireAuthorization();

api.MapGet("/me", async (ClaimsPrincipal user, Repository repo, HttpContext http) =>
{
    var id = AgentId(user);
    var agent = id is null ? null : await repo.GetAgentAsync(id.Value, http.RequestAborted);
    return Results.Ok(MeResponse(id, user.Identity?.Name ?? "", user.FindFirstValue(ClaimTypes.Role)!, agent?.Language ?? "ru"));
});

api.MapPut("/me/language", async (LanguageRequest req, ClaimsPrincipal user, Repository repo, AccessService access, HttpContext http) =>
{
    if (req.Language is not ("ru" or "uz")) return Results.BadRequest(new { error = "language" });
    if (AgentId(user) is { } id)
    {
        await repo.SetLanguageAsync(id, req.Language, http.RequestAborted);
        access.Forget(id);
    }
    return Results.Ok();
});

// All shops, for the map and the list.
api.MapGet("/shops", async (ClaimsPrincipal user, Repository repo, HttpContext http) =>
{
    http.Response.Headers.CacheControl = "no-store";
    var shops = await repo.ListShopsAsync(http.RequestAborted);
    return Results.Ok(new { today = Repository.TodayInTashkent, shops = ForViewer(shops, user) });
});

api.MapGet("/shops/{id:long}", async (long id, ClaimsPrincipal user, Repository repo, HttpContext http) =>
    await repo.GetShopAsync(id, http.RequestAborted) is { } shop
        ? Results.Ok(shop with { Shop = ForViewer([shop.Shop], user)[0] })
        : Results.NotFound());

api.MapPost("/shops", async (CreateShopRequest req, ClaimsPrincipal user, Repository repo, HttpContext http) =>
{
    if (req.Name is not { } name || name.Trim().Length is < 2 or > 200) return Error("name");
    if (!ValidCoords(req.Latitude, req.Longitude)) return Error("location");
    if (!Enum.IsDefined(typeof(ShopStatus), req.Status)) return Error("status");
    if (req.Contact?.Phone is { Length: > 0 } p && PhoneNumber.NormalizeUz(p) is null) return Error("phone");
    if (req.Priority is { } prio && !Priorities.All.Contains(prio)) return Error("priority");
    if (req.PhotoId is { } shopPhoto && !await repo.PhotoExistsAsync(shopPhoto, http.RequestAborted)) return Error("photo");

    if (!req.Force)
    {
        var duplicates = await repo.FindDuplicatesAsync(req.Latitude, req.Longitude, req.Contact?.Phone, 50, http.RequestAborted);
        if (duplicates.Count > 0) return Results.Conflict(new { error = "duplicates", duplicates = ForViewer(duplicates, user) });
    }

    var id = await repo.CreateShopAsync(req, AgentId(user), http.RequestAborted);
    return Results.Ok(new { id });
});

api.MapPut("/shops/{id:long}", async (long id, UpdateShopRequest req, ClaimsPrincipal user, Repository repo, HttpContext http) =>
{
    if (req.Name is not { } name || name.Trim().Length is < 2 or > 200) return Error("name");
    if (!Enum.IsDefined(typeof(ShopStatus), req.Status)) return Error("status");
    if (req.VisitEveryDays is < 1 or > 365) return Error("visit_every_days");
    if (req.Latitude is { } lat && req.Longitude is { } lng && !ValidCoords(lat, lng)) return Error("location");
    if (req.Priority is { } prio && !Priorities.All.Contains(prio)) return Error("priority");

    return await repo.UpdateShopAsync(id, req, AgentId(user), http.RequestAborted)
        ? Results.Ok()
        : Results.NotFound();
});

api.MapPost("/shops/{id:long}/contacts", (long id, ContactInput req, Repository repo, HttpContext http) =>
    SaveContact(id, null, req, repo, http));

api.MapPut("/shops/{id:long}/contacts/{contactId:long}", (long id, long contactId, ContactInput req, Repository repo, HttpContext http) =>
    SaveContact(id, contactId, req, repo, http));

api.MapDelete("/shops/{id:long}/contacts/{contactId:long}", async (long id, long contactId, Repository repo, HttpContext http) =>
    await repo.DeleteContactAsync(id, contactId, http.RequestAborted) ? Results.Ok() : Results.NotFound());

// Check-in: records a visit with GPS, outcome and comment, and plans the next visit.
api.MapPost("/shops/{id:long}/visits", async (long id, CreateVisitRequest req, ClaimsPrincipal user, Repository repo, HttpContext http) =>
{
    var outcome = req.Outcome ?? VisitOutcomes.Visited;
    if (!VisitOutcomes.All.Contains(outcome)) return Error("outcome");
    // Photo proof is switched off unless VISIT_PHOTO=true. A photo that is sent is still checked.
    if (options.VisitPhotoRequired && req.PhotoId is null) return Error("photo_required"); // proof the agent was really there
    if (req.PhotoId is { } photoId && !await repo.PhotoExistsAsync(photoId, http.RequestAborted)) return Error("photo");
    if (req.Comment is { Length: > 2000 }) return Error("comment");
    // A check-in saved without internet comes later with its real time: accepted for 3 days.
    // A phone clock running fast must not put a visit in the future.
    if (req.VisitedAt is { } at && at.ToUniversalTime() < DateTime.UtcNow.AddDays(-3)) return Error("visited_at");
    if (req.VisitedAt is { } at2 && at2.ToUniversalTime() > DateTime.UtcNow) req = req with { VisitedAt = DateTime.UtcNow };
    var earliestNext = Repository.TodayInTashkent.AddDays(req.VisitedAt is null ? 0 : -3);
    if (req.NextVisitOn is { } next && (next < earliestNext || next > Repository.TodayInTashkent.AddDays(365)))
        return Error("next_visit_on");

    int? distance = null;
    if (req.Latitude is { } lat && req.Longitude is { } lng)
    {
        if (!ValidCoords(lat, lng)) return Error("location");
        if (await repo.GetShopAsync(id, http.RequestAborted) is not { } shop) return Results.NotFound();
        distance = (int)Math.Round(Geo.DistanceM(lat, lng, shop.Shop.Latitude, shop.Shop.Longitude));
    }

    var visitId = await repo.AddVisitAsync(id, AgentId(user), req, outcome, distance, http.RequestAborted);
    return visitId is null
        ? Results.NotFound()
        : Results.Ok(new { id = visitId, distanceM = distance, far = distance is null or > Repository.FarAwayM });
});

// Today's route: shops due today or overdue, in a short driving order from where the agent is now.
api.MapGet("/route/today", async (double? lat, double? lng, ClaimsPrincipal user, Repository repo, HttpContext http) =>
{
    // A day's work. If zones are set for today's weekday: the due shops inside them (up to 30).
    // Otherwise: due shops in Tashkent, at most 15, the ones nearest to the agent.
    // Priority A shops count as twice as near, C as further, so important clients come first.
    var (due, todayZones) = await DayPlan.DueTodayAsync(repo, http.RequestAborted);
    var perDay = todayZones.Count > 0 ? 30 : 15;

    List<ShopSummary> ordered;
    string? routeUrl = null;
    if (lat is { } la && lng is { } ln && ValidCoords(la, ln))
    {
        var nearest = due.OrderBy(s => Geo.DistanceM(la, ln, s.Latitude, s.Longitude) * DayPlan.PriorityWeight(s.Priority)).Take(perDay);
        ordered = Geo.NearestNeighbourOrder(nearest, la, ln);
        if (ordered.Count > 0) routeUrl = Geo.YandexRouteUrl(la, ln, ordered);
    }
    else
    {
        ordered = due.OrderBy(s => DayPlan.PriorityRank(s.Priority)).ThenBy(s => s.NextVisitOn ?? DateOnly.MinValue).Take(perDay).ToList();
    }

    return Results.Ok(new
    {
        today = Repository.TodayInTashkent,
        shops = ForViewer(ordered, user),
        totalDue = due.Count,
        zones = todayZones.Select(z => z.Name),
        routeUrl,
    });
});

api.MapGet("/zones", async (Repository repo, HttpContext http) => Results.Ok(await repo.ListZonesAsync(http.RequestAborted)));

api.MapPost("/photos", async (IFormFile file, Repository repo, HttpContext http) =>
{
    if (file.Length is 0 or > 8 * 1024 * 1024) return Error("photo_size");
    using var ms = new MemoryStream();
    await file.CopyToAsync(ms, http.RequestAborted);
    var bytes = ms.ToArray();
    if (ImageType(bytes) is null) return Error("photo_type");
    var id = await repo.SavePhotoAsync(bytes, http.RequestAborted);
    return Results.Ok(new { id, url = $"/photos/{id}" });
}).DisableAntiforgery();

// The phone reports each step of the photo flow, so a failure on the phone shows up somewhere.
api.MapPost("/client-log", async (ClientLogRequest req, ClaimsPrincipal user, Repository repo, HttpContext http, ILogger<Program> log) =>
{
    var now = DateTime.UtcNow;
    var events = (req.Events ?? new())
        .Where(e => e.Kind is { Length: > 0 and <= 40 })
        .Take(50)
        .Select(e => new ClientEvent(
            // A phone clock can be wrong: keep its time only when it is within a day of the server's.
            e.At is { } at && Math.Abs((at.UtcDateTime - now).TotalHours) < 24 ? at.UtcDateTime : now,
            e.Session is { Length: > 0 } s ? s[..Math.Min(s.Length, 40)] : "",
            e.Kind!,
            e.Detail is { Length: > 0 } d ? d[..Math.Min(d.Length, 500)] : null))
        .ToList();
    if (events.Count == 0) return Results.Ok();
    var ua = http.Request.Headers.UserAgent.ToString();
    await repo.AddClientEventsAsync(AgentId(user), ua.Length > 300 ? ua[..300] : ua, events, http.RequestAborted);
    foreach (var e in events)
        log.LogInformation("photo-step agent={Agent} session={Session} {Kind} {Detail}", AgentId(user), e.Session, e.Kind, e.Detail);
    return Results.Ok();
});

app.MapGet("/photos/{id:guid}", async (Guid id, Repository repo, HttpContext http) =>
{
    var bytes = await repo.GetPhotoAsync(id, http.RequestAborted);
    if (bytes is null) return Results.NotFound();
    http.Response.Headers.CacheControl = "private, max-age=2592000, immutable";
    return Results.File(bytes, ImageType(bytes) ?? "image/jpeg");
}).RequireAuthorization();

// =====================================================================================
// Manager only
// =====================================================================================

var admin = app.MapGroup("/api/admin").RequireAuthorization(Roles.Manager);

admin.MapGet("/agents", async (Repository repo, HttpContext http) => Results.Ok(await repo.ListAgentsAsync(http.RequestAborted)));

admin.MapPost("/agents", async (SaveAgentRequest req, Repository repo, AccessService access, HttpContext http) =>
{
    if (req.TelegramId <= 0) return Error("telegram_id");
    var role = req.Role is Roles.Manager ? Roles.Manager : Roles.Agent;
    if (req.Phone is { Length: > 0 } && PhoneNumber.NormalizeUz(req.Phone) is null) return Error("phone");
    await repo.SaveAgentAsync(req.TelegramId, req.Name, req.Phone, role, req.Active, http.RequestAborted);
    access.Forget(req.TelegramId);
    return Results.Ok();
});

admin.MapGet("/client-log", async (long? agent, int? limit, Repository repo, HttpContext http) =>
    Results.Ok(await repo.ListClientEventsAsync(agent, Math.Clamp(limit ?? 300, 1, 2000), http.RequestAborted)));

admin.MapGet("/stats", async (Repository repo, HttpContext http) =>
    Results.Ok(new { today = Repository.TodayInTashkent, agents = await repo.GetAgentStatsAsync(http.RequestAborted) }));

// The evening report: see it now, or have the bot send it to me now.
admin.MapGet("/report", async (ClaimsPrincipal user, Repository repo, HttpContext http) =>
{
    var lang = AgentId(user) is { } id ? (await repo.GetAgentAsync(id, http.RequestAborted))?.Language ?? "ru" : "ru";
    return Results.Ok(new { text = await ReportService.BuildAsync(repo, Repository.TodayInTashkent, lang, http.RequestAborted) });
});
admin.MapPost("/report/send", async (ClaimsPrincipal user, ReportService reports, HttpContext http) =>
{
    if (AgentId(user) is not { } id) return Error("telegram_only");
    var sent = await reports.SendAsync(Repository.TodayInTashkent, id, http.RequestAborted);
    return sent > 0 ? Results.Ok() : Results.Problem("telegram", statusCode: 502);
});

admin.MapDelete("/shops/{id:long}", async (long id, Repository repo, HttpContext http) =>
    await repo.DeleteShopAsync(id, http.RequestAborted) ? Results.Ok() : Results.NotFound());

// Delete several shops at once (clearing test entries). The app asks the manager to confirm the names first.
admin.MapPost("/shops/delete", async (DeleteShopsRequest req, Repository repo, HttpContext http) =>
{
    var ids = (req.Ids ?? []).Distinct().ToArray();
    if (ids.Length is 0 or > 500) return Error("ids");
    return Results.Ok(new { deleted = await repo.DeleteShopsAsync(ids, http.RequestAborted) });
});

// Where the shop stood before its last move: the last logged move, or for old shops the place
// saved by the old bot. Lets a manager undo a move made by mistake.
admin.MapPost("/zones", (SaveZoneRequest req, Repository repo, HttpContext http) => SaveZone(null, req, repo, http));
admin.MapPut("/zones/{id:long}", (long id, SaveZoneRequest req, Repository repo, HttpContext http) => SaveZone(id, req, repo, http));
admin.MapDelete("/zones/{id:long}", async (long id, Repository repo, HttpContext http) =>
    await repo.DeleteZoneAsync(id, http.RequestAborted) ? Results.Ok() : Results.NotFound());

admin.MapGet("/shops/{id:long}/previous-location", async (long id, Repository repo, HttpContext http) =>
    await repo.GetPreviousLocationAsync(id, http.RequestAborted) is { } loc ? Results.Ok(loc) : Results.NoContent());

app.Run();

// =====================================================================================
// Helpers
// =====================================================================================

static long? AgentId(ClaimsPrincipal user) =>
    long.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;

// Who found a shop is for managers only; agents don't see it.
static List<ShopSummary> ForViewer(IEnumerable<ShopSummary> shops, ClaimsPrincipal user) =>
    user.IsInRole(Roles.Manager)
        ? shops.ToList()
        : shops.Select(s => s with { CreatedById = null, CreatedByName = null }).ToList();

object MeResponse(long? id, string name, string role, string language) =>
    new { id, name, role, language, visitPhotoRequired = options.VisitPhotoRequired };

// Fingerprint of the admin password kept in the (encrypted) cookie: a changed password ends old sessions.
static string PasswordStamp(string password) =>
    Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("evim-admin-session:" + password)))[..32];

static IResult Error(string code) => Results.BadRequest(new { error = code });

static async Task<IResult> SaveZone(long? id, SaveZoneRequest req, Repository repo, HttpContext http)
{
    if (req.Name is not { } name || name.Trim().Length is < 1 or > 100) return Error("name");
    if (req.Weekday is < 1 or > 7) return Error("weekday");
    if (req.Polygon is not { Length: >= 3 and <= 200 } poly || poly.Any(p => p is not { Length: 2 } || !ValidCoords(p[1], p[0])))
        return Error("polygon");
    var saved = await repo.SaveZoneAsync(id, name.Trim(), req.Weekday, poly, http.RequestAborted);
    return saved is null ? Results.NotFound() : Results.Ok(new { id = saved });
}

static bool ValidCoords(double lat, double lng) => lat is >= -90 and <= 90 && lng is >= -180 and <= 180 && !(lat == 0 && lng == 0);

static string? ImageType(byte[] b) =>
    b.Length > 12 && b[0] == 0xFF && b[1] == 0xD8 ? "image/jpeg" :
    b.Length > 12 && b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47 ? "image/png" :
    b.Length > 12 && b[0] == 'R' && b[1] == 'I' && b[2] == 'F' && b[3] == 'F' && b[8] == 'W' && b[9] == 'E' && b[10] == 'B' && b[11] == 'P' ? "image/webp" :
    null;

static async Task<IResult> SaveContact(long shopId, long? contactId, ContactInput req, Repository repo, HttpContext http)
{
    if (PhoneNumber.NormalizeUz(req.Phone) is not { } phone) return Error("phone");
    var id = await repo.SaveContactAsync(shopId, contactId, req, phone, http.RequestAborted);
    return id is null ? Results.NotFound() : Results.Ok(new { id });
}

static Task SignInAsync(HttpContext http, string id, string name, string role, params Claim[] extra)
{
    var identity = new ClaimsIdentity(new[]
    {
        new Claim(ClaimTypes.NameIdentifier, id),
        new Claim(ClaimTypes.Name, name),
        new Claim(ClaimTypes.Role, role),
    }.Concat(extra), CookieAuthenticationDefaults.AuthenticationScheme);
    return http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity));
}

public record TelegramLoginRequest(string? InitData);
public record PasswordLoginRequest(string? Password);
