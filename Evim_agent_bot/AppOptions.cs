namespace Evim_agent_bot;

/// <summary>
/// All settings come from environment variables (or user-secrets / appsettings locally).
/// Nothing secret may be written in code.
/// </summary>
public sealed class AppOptions
{
    /// <summary>EVIM_CLIENTS_DB: connection string of the main database (required).</summary>
    public string MainDb { get; init; } = "";

    /// <summary>TELEGRAM_BOT_TOKEN (required).</summary>
    public string BotToken { get; init; } = "";

    /// <summary>PUBLIC_URL: public https address of the site, used for the Telegram Mini App button.</summary>
    public string? PublicUrl { get; init; }

    /// <summary>ADMIN_PASSWORD: password for managers logging in from a browser. Empty disables password login.</summary>
    public string? AdminPassword { get; init; }

    /// <summary>AGENT_TELEGRAM_IDS: comma separated Telegram user ids added as agents at start-up (optional; managers can add agents in the app).</summary>
    public HashSet<long> AgentIds { get; init; } = new();

    /// <summary>MANAGER_TELEGRAM_IDS: comma separated Telegram user ids that are always managers.</summary>
    public HashSet<long> ManagerIds { get; init; } = new();

    /// <summary>YANDEX_MAPS_API_KEY: key for the Yandex Maps JavaScript API (optional but recommended for production).</summary>
    public string? YandexMapsApiKey { get; init; }

    /// <summary>REMINDER_HOUR: hour (Tashkent time, 0-23) for the morning "visits today" message. -1 turns it off. Default 8.</summary>
    public int ReminderHour { get; init; } = 8;

    /// <summary>REPORT_HOUR: hour (Tashkent time, 0-23) for the evening report to managers. -1 turns it off. Default 19.</summary>
    public int ReportHour { get; init; } = 19;

    /// <summary>
    /// PREVIEW_ONLY_FOR: comma separated Telegram ids. When set, this copy of the app is a private preview:
    /// only these people can log in, the bot is left alone (another app answers it) and only these
    /// people get the Mini App button in their chat with the bot. No reminders are sent.
    /// </summary>
    public HashSet<long> PreviewOnlyFor { get; init; } = new();

    public bool IsPreview => PreviewOnlyFor.Count > 0;

    /// <summary>LEGACY_SYNC: "true" copies shops and visits added in the old app (market_locations) every 10 minutes. On by default in preview mode.</summary>
    public bool LegacySync { get; init; }

    /// <summary>
    /// VISIT_PHOTO: "true" makes agents take a photo for every check-in. Off by default (switched off
    /// while photo uploads are unreliable): the agent marks the visit without a photo.
    /// </summary>
    public bool VisitPhotoRequired { get; init; }

    public static AppOptions FromConfiguration(IConfiguration config)
    {
        string? Get(string key) => string.IsNullOrWhiteSpace(config[key]) ? null : config[key]!.Trim();

        var missing = new[] { "EVIM_CLIENTS_DB", "TELEGRAM_BOT_TOKEN" }.Where(k => Get(k) is null).ToList();
        if (missing.Count > 0)
            throw new InvalidOperationException(
                "Missing required settings: " + string.Join(", ", missing) +
                ". Set them as environment variables (see README.md).");

        return new AppOptions
        {
            MainDb = Get("EVIM_CLIENTS_DB")!,
            BotToken = Get("TELEGRAM_BOT_TOKEN")!,
            PublicUrl = Get("PUBLIC_URL")?.TrimEnd('/'),
            AdminPassword = Get("ADMIN_PASSWORD"),
            AgentIds = ParseIds(Get("AGENT_TELEGRAM_IDS")),
            ManagerIds = ParseIds(Get("MANAGER_TELEGRAM_IDS")),
            YandexMapsApiKey = Get("YANDEX_MAPS_API_KEY"),
            ReminderHour = int.TryParse(Get("REMINDER_HOUR"), out var h) && h is >= -1 and <= 23 ? h : 8,
            ReportHour = int.TryParse(Get("REPORT_HOUR"), out var rh) && rh is >= -1 and <= 23 ? rh : 19,
            PreviewOnlyFor = ParseIds(Get("PREVIEW_ONLY_FOR")),
            VisitPhotoRequired = Get("VISIT_PHOTO") is { } vp && vp.Equals("true", StringComparison.OrdinalIgnoreCase),
            LegacySync = Get("LEGACY_SYNC") is { } sync ? sync.Equals("true", StringComparison.OrdinalIgnoreCase) : ParseIds(Get("PREVIEW_ONLY_FOR")).Count > 0,
        };
    }

    private static HashSet<long> ParseIds(string? raw) =>
        (raw ?? "")
            .Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(s => long.TryParse(s, out var id) ? id : 0)
            .Where(id => id != 0)
            .ToHashSet();
}
