using System.Collections.Concurrent;
using System.Net;
using Evim_agent_bot.Auth;
using Evim_agent_bot.Data;
using Evim_agent_bot.Models;
using Evim_agent_bot.Services;
using Telegram.Bot;
using Telegram.Bot.Polling;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;
using Telegram.Bot.Types.ReplyMarkups;

namespace Evim_agent_bot.Bot;

/// <summary>
/// Telegram bot. Main work happens in the Mini App; the bot gives the app button,
/// a quick "send location → add shop" flow, language choice and access messages.
/// </summary>
public sealed class TelegramBotHandler : BackgroundService
{
    private enum Step { Name, Phone, ContactName, Notes, Status, Photo }

    private sealed class Draft
    {
        public required CreateShopRequest Shop { get; set; }
        public string? Phone { get; set; }
        public string? ContactName { get; set; }
        public Step Step { get; set; } = Step.Name;
        public DateTime TouchedAt { get; set; } = DateTime.UtcNow;
    }

    private static readonly TimeSpan DraftLifetime = TimeSpan.FromMinutes(30);

    private readonly ITelegramBotClient _bot;
    private readonly Repository _repo;
    private readonly AccessService _access;
    private readonly AppOptions _options;
    private readonly ILogger<TelegramBotHandler> _log;
    private readonly ConcurrentDictionary<long, Draft> _drafts = new();

    public TelegramBotHandler(ITelegramBotClient bot, Repository repo, AccessService access,
        AppOptions options, ILogger<TelegramBotHandler> log)
    {
        _bot = bot;
        _repo = repo;
        _access = access;
        _options = options;
        _log = log;
    }

    public static string? MiniAppUrl(AppOptions options) =>
        options.PublicUrl is { } url && url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? url + "/" : null;

    public static InlineKeyboardMarkup? AppButton(AppOptions options, string lang) =>
        MiniAppUrl(options) is { } url
            ? new InlineKeyboardMarkup(InlineKeyboardButton.WithWebApp(BotText.Get("open_app", lang), new WebAppInfo { Url = url }))
            : null;

    /// <summary>
    /// Private preview: another app answers the bot, so we neither poll nor set a webhook. We only give
    /// the preview people a Mini App button in their own chat with the bot.
    /// </summary>
    private async Task StartPreviewAsync(CancellationToken ct)
    {
        if (MiniAppUrl(_options) is not { } appUrl)
        {
            _log.LogWarning("Preview mode needs PUBLIC_URL for the Mini App button");
            return;
        }
        foreach (var chatId in _options.PreviewOnlyFor)
        {
            try
            {
                await _bot.SetChatMenuButton(chatId,
                    new MenuButtonWebApp { Text = "Evim (new)", WebApp = new WebAppInfo { Url = appUrl } },
                    cancellationToken: ct);
                _log.LogInformation("Preview: Mini App button set for chat {ChatId}", chatId);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _log.LogWarning("Preview: could not set the button for chat {ChatId}: {Message}", chatId, ex.Message);
            }
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_options.IsPreview)
        {
            await StartPreviewAsync(stoppingToken);
            return;
        }

        if (MiniAppUrl(_options) is { } appUrl)
        {
            try
            {
                await _bot.SetChatMenuButton(
                    menuButton: new MenuButtonWebApp { Text = BotText.Get("menu_button", "ru"), WebApp = new WebAppInfo { Url = appUrl } },
                    cancellationToken: stoppingToken);
                await _bot.SetMyCommands(new[]
                {
                    new BotCommand { Command = "start", Description = "Меню / Menyu" },
                    new BotCommand { Command = "lang", Description = "Язык / Til" },
                    new BotCommand { Command = "cancel", Description = "Отменить / Bekor qilish" },
                }, cancellationToken: stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _log.LogWarning("Could not set the bot menu: {Message}", ex.Message);
            }

            // A preview copy gives its people their own menu button (to the preview). Take it back,
            // so everyone's button opens this app.
            try
            {
                foreach (var agent in await _repo.ListAgentsAsync(stoppingToken))
                {
                    if (!agent.Active) continue;
                    try { await _bot.SetChatMenuButton(agent.TelegramId, new MenuButtonDefault(), stoppingToken); }
                    catch (Exception ex) when (ex is not OperationCanceledException) { _log.LogDebug("Menu reset for {Id}: {Message}", agent.TelegramId, ex.Message); }
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _log.LogWarning("Could not reset chat menu buttons: {Message}", ex.Message);
            }
        }

        if (MiniAppUrl(_options) is { } baseUrl)
        {
            // (preview copies never get here: they must not take the bot's updates away from the main app)
            // Webhook mode: Telegram calls us, which also wakes the service if the host put it to sleep.
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await _bot.SetWebhook(baseUrl + "telegram/webhook",
                        allowedUpdates: [UpdateType.Message, UpdateType.CallbackQuery],
                        secretToken: WebhookSecret(_options.BotToken),
                        cancellationToken: stoppingToken);
                    _log.LogInformation("Telegram bot started (webhook)");
                    return;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _log.LogWarning("Could not set the Telegram webhook, retrying in 30 s: {Message}", ex.Message);
                    await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken);
                }
            }
            return;
        }

        // Local development without a public https address: long polling.
        try { await _bot.DeleteWebhook(cancellationToken: stoppingToken); }
        catch (Exception ex) when (ex is not OperationCanceledException) { _log.LogWarning("DeleteWebhook failed: {Message}", ex.Message); }
        _log.LogInformation("Telegram bot started (polling)");
        await _bot.ReceiveAsync(
            HandleUpdateAsync,
            HandleErrorAsync,
            new ReceiverOptions { AllowedUpdates = [UpdateType.Message, UpdateType.CallbackQuery] },
            stoppingToken);
    }

    /// <summary>Secret Telegram sends back in the X-Telegram-Bot-Api-Secret-Token header, derived from the bot token.</summary>
    public static string WebhookSecret(string botToken) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("evim-webhook:" + botToken)))[..48];

    /// <summary>Entry point for webhook updates.</summary>
    public Task HandleWebhookUpdateAsync(Update update, CancellationToken ct) => HandleUpdateAsync(_bot, update, ct);

    private async Task HandleUpdateAsync(ITelegramBotClient bot, Update update, CancellationToken ct)
    {
        try
        {
            if (update.CallbackQuery is { } query)
                await HandleCallbackQueryAsync(query, ct);
            else if (update.Message is { From: not null } msg)
                await HandleMessageAsync(msg, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogError(ex, "Error while handling update {UpdateId}", update.Id);
        }
    }

    private async Task HandleMessageAsync(Message msg, CancellationToken ct)
    {
        var chatId = msg.Chat.Id;
        var userId = msg.From!.Id;
        RemoveExpiredDrafts();

        var agent = await _access.GetAgentAsync(userId, ct);
        if (agent is null)
        {
            var guessLang = msg.From.LanguageCode == "uz" ? "uz" : "ru";
            await _bot.SendMessage(chatId, BotText.Get("no_access", guessLang, userId), parseMode: ParseMode.Html, cancellationToken: ct);
            return;
        }

        var lang = agent.Language;
        var telegramName = $"{msg.From.FirstName} {msg.From.LastName}".Trim();
        if (string.IsNullOrEmpty(agent.Name) && telegramName.Length > 0)
        {
            await _repo.FillAgentNameAsync(userId, telegramName, ct);
            _access.Forget(userId);
        }

        var text = msg.Text?.Trim() ?? "";

        switch (text)
        {
            case "/start" or "/help":
                _drafts.TryRemove(userId, out _);
                await _bot.SendMessage(chatId,
                    BotText.Get("welcome", lang, WebUtility.HtmlEncode(agent.Name.Length > 0 ? agent.Name : telegramName)),
                    parseMode: ParseMode.Html, replyMarkup: AppButton(_options, lang), cancellationToken: ct);
                return;

            case "/lang":
                await _bot.SendMessage(chatId, BotText.Get("choose_lang", lang),
                    replyMarkup: new InlineKeyboardMarkup(new[]
                    {
                        InlineKeyboardButton.WithCallbackData("🇷🇺 Русский", "lang_ru"),
                        InlineKeyboardButton.WithCallbackData("🇺🇿 O'zbekcha", "lang_uz"),
                    }),
                    cancellationToken: ct);
                return;

            case "/cancel":
                var had = _drafts.TryRemove(userId, out _);
                await _bot.SendMessage(chatId, BotText.Get(had ? "cancelled" : "nothing_to_cancel", lang), cancellationToken: ct);
                return;
        }

        if (msg.Location is { } loc)
        {
            _drafts[userId] = new Draft
            {
                Shop = new CreateShopRequest(null, loc.Latitude, loc.Longitude, null, (int)ShopStatus.New, null, null, null, null, false)
            };
            await _bot.SendMessage(chatId, BotText.Get("location_received", lang), parseMode: ParseMode.Html, cancellationToken: ct);

            var nearby = await _repo.FindDuplicatesAsync(loc.Latitude, loc.Longitude, null, 50, ct);
            if (nearby.Count > 0)
                await _bot.SendMessage(chatId, BotText.Get("nearby_warning", lang, string.Join(", ", nearby.Select(s => s.Name))),
                    cancellationToken: ct);
            return;
        }

        if (!_drafts.TryGetValue(userId, out var draft))
        {
            await _bot.SendMessage(chatId,
                BotText.Get("welcome", lang, WebUtility.HtmlEncode(agent.Name.Length > 0 ? agent.Name : telegramName)),
                parseMode: ParseMode.Html, replyMarkup: AppButton(_options, lang), cancellationToken: ct);
            return;
        }

        draft.TouchedAt = DateTime.UtcNow;
        switch (draft.Step)
        {
            case Step.Name:
                if (text.Length is < 2 or > 200)
                {
                    await _bot.SendMessage(chatId, BotText.Get("name_invalid", lang), cancellationToken: ct);
                    return;
                }
                draft.Shop = draft.Shop with { Name = text };
                draft.Step = Step.Phone;
                await _bot.SendMessage(chatId, BotText.Get("ask_phone", lang), parseMode: ParseMode.Html, cancellationToken: ct);
                break;

            case Step.Phone:
                var phone = PhoneNumber.NormalizeUz(msg.Contact?.PhoneNumber ?? text);
                if (phone is null)
                {
                    await _bot.SendMessage(chatId, BotText.Get("phone_invalid", lang), cancellationToken: ct);
                    return;
                }
                draft.Phone = phone;
                draft.ContactName = msg.Contact is { } c ? $"{c.FirstName} {c.LastName}".Trim() : null;
                if (draft.ContactName is { Length: > 0 })
                {
                    draft.Step = Step.Notes;
                    await _bot.SendMessage(chatId, BotText.Get("ask_notes", lang), parseMode: ParseMode.Html, cancellationToken: ct);
                }
                else
                {
                    draft.Step = Step.ContactName;
                    await _bot.SendMessage(chatId, BotText.Get("ask_contact_name", lang), cancellationToken: ct);
                }
                break;

            case Step.ContactName:
                if (text.Length == 0) return;
                draft.ContactName = BotText.SkipWords.Contains(text) ? null : text;
                draft.Step = Step.Notes;
                await _bot.SendMessage(chatId, BotText.Get("ask_notes", lang), parseMode: ParseMode.Html, cancellationToken: ct);
                break;

            case Step.Notes:
                if (text.Length == 0) return;
                draft.Shop = draft.Shop with { Notes = BotText.SkipWords.Contains(text) ? null : text };
                draft.Step = Step.Status;
                await _bot.SendMessage(chatId, BotText.Get("ask_status", lang), parseMode: ParseMode.Html,
                    replyMarkup: new InlineKeyboardMarkup(new[]
                    {
                        InlineKeyboardButton.WithCallbackData(BotText.Get("status_0", lang), "status_0"),
                        InlineKeyboardButton.WithCallbackData(BotText.Get("status_1", lang), "status_1"),
                        InlineKeyboardButton.WithCallbackData(BotText.Get("status_2", lang), "status_2"),
                    }),
                    cancellationToken: ct);
                break;

            case Step.Status:
                await _bot.SendMessage(chatId, BotText.Get("status_hint", lang), cancellationToken: ct);
                break;

            case Step.Photo:
                if (msg.Photo is not { Length: > 0 } && !BotText.SkipWords.Contains(text))
                {
                    await _bot.SendMessage(chatId, BotText.Get("ask_photo", lang), cancellationToken: ct);
                    return;
                }
                // An album sends several photos at once and the webhook handles them in parallel:
                // only the first one takes the draft, so the shop is saved once.
                if (!_drafts.TryRemove(new KeyValuePair<long, Draft>(userId, draft))) return;
                if (msg.Photo is { Length: > 0 } photos)
                {
                    try
                    {
                        var file = await _bot.GetFile(photos[^1].FileId, ct);
                        using var ms = new MemoryStream();
                        await _bot.DownloadFile(file.FilePath!, ms, ct);
                        draft.Shop = draft.Shop with { PhotoId = await _repo.SavePhotoAsync(ms.ToArray(), ct) };
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        _log.LogWarning("Could not download the shop photo from {UserId}: {Message}", userId, ex.Message);
                        _drafts.TryAdd(userId, draft);
                        await _bot.SendMessage(chatId, BotText.Get("save_error", lang), cancellationToken: ct);
                        return;
                    }
                }
                await SaveDraftAsync(chatId, userId, lang, draft, ct);
                break;
        }
    }

    private async Task HandleCallbackQueryAsync(CallbackQuery query, CancellationToken ct)
    {
        var userId = query.From.Id;
        var chatId = query.Message?.Chat.Id ?? userId;
        await _bot.AnswerCallbackQuery(query.Id, cancellationToken: ct);

        var agent = await _access.GetAgentAsync(userId, ct);
        if (agent is null || query.Data is not { } data) return;

        if (data is "lang_ru" or "lang_uz")
        {
            var newLang = data[5..];
            await _repo.SetLanguageAsync(userId, newLang, ct);
            _access.Forget(userId);
            await _bot.SendMessage(chatId, BotText.Get("lang_set", newLang), replyMarkup: AppButton(_options, newLang), cancellationToken: ct);
            return;
        }

        if (!_drafts.TryGetValue(userId, out var draft) || draft.Step != Step.Status) return;
        if (!data.StartsWith("status_") || !int.TryParse(data["status_".Length..], out var status) ||
            !Enum.IsDefined(typeof(ShopStatus), status))
            return;

        draft.Shop = draft.Shop with { Status = status };
        draft.Step = Step.Photo;
        draft.TouchedAt = DateTime.UtcNow;
        await _bot.SendMessage(chatId, BotText.Get("ask_photo", agent.Language), cancellationToken: ct);
    }

    private async Task SaveDraftAsync(long chatId, long userId, string lang, Draft draft, CancellationToken ct)
    {
        var req = draft.Shop with { Contact = new ContactInput(draft.ContactName, null, draft.Phone, true) };
        try
        {
            await _repo.CreateShopAsync(req, userId, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogError(ex, "Could not save shop for user {UserId}", userId);
            _drafts.TryAdd(userId, draft); // let the agent try again
            await _bot.SendMessage(chatId, BotText.Get("save_error", lang), cancellationToken: ct);
            return;
        }

        var next = Repository.TodayInTashkent.AddDays(req.VisitEveryDays ?? 14).ToString("dd.MM.yyyy");
        await _bot.SendMessage(chatId,
            BotText.Get("saved", lang, req.Name!, draft.Phone ?? "—", $"{req.Latitude:F6}, {req.Longitude:F6}",
                BotText.Get($"status_{req.Status}", lang), next),
            replyMarkup: AppButton(_options, lang), cancellationToken: ct);
    }

    private void RemoveExpiredDrafts()
    {
        var cutoff = DateTime.UtcNow - DraftLifetime;
        foreach (var (id, d) in _drafts)
            if (d.TouchedAt < cutoff) _drafts.TryRemove(id, out _);
    }

    private async Task HandleErrorAsync(ITelegramBotClient bot, Exception ex, CancellationToken ct)
    {
        _log.LogWarning("Telegram polling error: {Message}", ex.Message);
        // Wait before polling again so a network problem does not flood the log or the API.
        try { await Task.Delay(TimeSpan.FromSeconds(5), ct); } catch (OperationCanceledException) { }
    }
}
