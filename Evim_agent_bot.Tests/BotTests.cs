using Evim_agent_bot.Auth;
using Evim_agent_bot.Bot;
using Evim_agent_bot.Data;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Telegram.Bot.Types;
using Xunit;
using static Evim_agent_bot.Tests.AppFixture;

namespace Evim_agent_bot.Tests;

/// <summary>The "send a location, answer questions, shop saved" conversation with the bot.</summary>
[Collection("api")]
public class BotTests(AppFixture app)
{
    private (TelegramBotHandler Bot, FakeBot Telegram) NewBot()
    {
        var fake = new FakeBot();
        var sp = app.Services;
        var bot = new TelegramBotHandler(fake, sp.GetRequiredService<Repository>(), sp.GetRequiredService<AccessService>(),
            sp.GetRequiredService<AppOptions>(), NullLogger<TelegramBotHandler>.Instance);
        return (bot, fake);
    }

    static int _msg;
    static Update Text(long user, string text) => Msg(user, m => m.Text = text);
    static Update Msg(long user, Action<Message> fill)
    {
        var m = new Message { Id = Interlocked.Increment(ref _msg), Chat = new Chat { Id = user }, From = new User { Id = user, FirstName = "Bot", LastName = "Tester" }, Date = DateTime.UtcNow };
        fill(m);
        return new Update { Message = m };
    }
    static Update Tap(long user, string data) => new()
    {
        CallbackQuery = new CallbackQuery { Id = "cb" + Interlocked.Increment(ref _msg), From = new User { Id = user, FirstName = "Bot" }, Data = data, ChatInstance = "x" },
    };

    static string LastText(FakeBot t) => t.Messages.Last().Text;

    async Task Walk(TelegramBotHandler bot, long user, string name, double lat, double lng)
    {
        await bot.HandleWebhookUpdateAsync(Msg(user, m => m.Location = new Location { Latitude = lat, Longitude = lng }), default);
        await bot.HandleWebhookUpdateAsync(Text(user, name), default);
        await bot.HandleWebhookUpdateAsync(Text(user, "+998 91 234 56 78"), default);
        await bot.HandleWebhookUpdateAsync(Text(user, "нет"), default);       // contact name
        await bot.HandleWebhookUpdateAsync(Text(user, "Corner shop"), default); // notes
        await bot.HandleWebhookUpdateAsync(Tap(user, "status_1"), default);
    }

    Task<long> CountShops(string name) => app.ScalarAsync<long>("SELECT count(*) FROM shops WHERE name = @n", ("n", name));

    [DbFact]
    public async Task Stranger_is_told_their_id()
    {
        var (bot, t) = NewBot();
        await bot.HandleWebhookUpdateAsync(Text(Stranger, "/start"), default);
        Assert.Contains(Stranger.ToString(), LastText(t));
    }

    [DbFact]
    public async Task Agent_adds_a_shop_by_location()
    {
        var (bot, t) = NewBot();
        await Walk(bot, Agent, "Bot shop 1", 41.401, 69.101);
        await bot.HandleWebhookUpdateAsync(Msg(Agent, m => m.Photo = [new PhotoSize { FileId = "small", Width = 90 }, new PhotoSize { FileId = "big", Width = 1280 }]), default);

        Assert.Equal(1, await CountShops("Bot shop 1"));
        Assert.Equal(1, await app.ScalarAsync<int>("SELECT status FROM shops WHERE name = 'Bot shop 1'"));
        Assert.Equal("Corner shop", await app.ScalarAsync<string>("SELECT notes FROM shops WHERE name = 'Bot shop 1'"));
        Assert.Equal("+998912345678", await app.ScalarAsync<string>(
            "SELECT c.phone FROM shop_contacts c JOIN shops s ON s.id = c.shop_id WHERE s.name = 'Bot shop 1' AND c.is_primary"));
        Assert.True(await app.ScalarAsync<bool>("SELECT photo_id IS NOT NULL FROM shops WHERE name = 'Bot shop 1'"));
        Assert.Contains(t.Sent.OfType<Telegram.Bot.Requests.GetFileRequest>(), g => g.FileId == "big"); // the largest size
        Assert.Contains("Bot shop 1", LastText(t));
    }

    [DbFact]
    public async Task Photo_sent_as_a_file_is_taken()
    {
        var (bot, _) = NewBot();
        await Walk(bot, Agent, "Bot shop file", 41.402, 69.102);
        await bot.HandleWebhookUpdateAsync(Msg(Agent, m => m.Document = new Document { FileId = "doc", MimeType = "image/jpeg", FileSize = 2_000_000 }), default);
        Assert.Equal(1, await CountShops("Bot shop file"));
    }

    [DbFact]
    public async Task Other_files_are_not_taken_as_the_photo()
    {
        var (bot, t) = NewBot();
        await Walk(bot, Agent, "Bot shop pdf", 41.403, 69.103);
        await bot.HandleWebhookUpdateAsync(Msg(Agent, m => m.Document = new Document { FileId = "pdf", MimeType = "application/pdf" }), default);
        Assert.Equal(0, await CountShops("Bot shop pdf"));
        await bot.HandleWebhookUpdateAsync(Text(Agent, "нет"), default); // no photo
        Assert.Equal(1, await CountShops("Bot shop pdf"));
    }

    [DbFact]
    public async Task Album_of_photos_saves_the_shop_once()
    {
        var (bot, _) = NewBot();
        await Walk(bot, Agent, "Bot shop album", 41.404, 69.104);
        var photo = () => Msg(Agent, m => m.Photo = [new PhotoSize { FileId = "p" + Guid.NewGuid() }]);
        await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => bot.HandleWebhookUpdateAsync(photo(), default)));
        Assert.Equal(1, await CountShops("Bot shop album"));
    }

    [DbFact]
    public async Task Cancel_drops_the_draft()
    {
        var (bot, t) = NewBot();
        await bot.HandleWebhookUpdateAsync(Msg(Agent2, m => m.Location = new Location { Latitude = 41.405, Longitude = 69.105 }), default);
        await bot.HandleWebhookUpdateAsync(Text(Agent2, "/cancel"), default);
        await bot.HandleWebhookUpdateAsync(Text(Agent2, "Bot shop cancelled"), default);
        Assert.Equal(0, await CountShops("Bot shop cancelled"));
        await bot.HandleWebhookUpdateAsync(Text(Agent2, "/cancel"), default);
        Assert.Equal(BotText.Get("nothing_to_cancel", "ru"), LastText(t));
    }

    [DbFact]
    public async Task Wrong_answers_are_asked_again()
    {
        var (bot, t) = NewBot();
        await bot.HandleWebhookUpdateAsync(Msg(Agent2, m => m.Location = new Location { Latitude = 41.406, Longitude = 69.106 }), default);
        await bot.HandleWebhookUpdateAsync(Text(Agent2, "X"), default);
        Assert.Equal(BotText.Get("name_invalid", "ru"), LastText(t));
        await bot.HandleWebhookUpdateAsync(Text(Agent2, "Bot shop retry"), default);
        await bot.HandleWebhookUpdateAsync(Text(Agent2, "12345"), default);
        Assert.Equal(BotText.Get("phone_invalid", "ru"), LastText(t));
        await bot.HandleWebhookUpdateAsync(Text(Agent2, "/cancel"), default);
    }

    [DbFact]
    public async Task Shared_contact_skips_the_name_question()
    {
        var (bot, t) = NewBot();
        await bot.HandleWebhookUpdateAsync(Msg(Agent2, m => m.Location = new Location { Latitude = 41.407, Longitude = 69.107 }), default);
        await bot.HandleWebhookUpdateAsync(Text(Agent2, "Bot shop contact"), default);
        await bot.HandleWebhookUpdateAsync(Msg(Agent2, m => m.Contact = new Contact { PhoneNumber = "998935556677", FirstName = "Dilshod" }), default);
        Assert.Equal(BotText.Get("ask_notes", "ru"), LastText(t));
        await bot.HandleWebhookUpdateAsync(Text(Agent2, "/cancel"), default);
    }

    [DbFact]
    public async Task Language_button_switches_language()
    {
        var (bot, t) = NewBot();
        await bot.HandleWebhookUpdateAsync(Tap(Agent2, "lang_uz"), default);
        Assert.Equal("uz", await app.ScalarAsync<string>("SELECT language FROM agents WHERE telegram_id = @id", ("id", Agent2)));
        await bot.HandleWebhookUpdateAsync(Tap(Agent2, "lang_ru"), default);
    }
}
