using System.Net;
using System.Text;
using Evim_agent_bot.Auth;
using Evim_agent_bot.Data;
using Evim_agent_bot.Models;
using Evim_agent_bot.Services;
using Telegram.Bot;
using Telegram.Bot.Types.Enums;

namespace Evim_agent_bot.Bot;

/// <summary>
/// Every evening (REPORT_HOUR, Tashkent time) sends managers a report of the day: visits done,
/// due shops that were missed, new shops found and check-ins made far from the shop or without GPS.
/// In preview mode only the preview people get it. If the app was asleep at that hour (free hosting
/// sleeps when nobody uses it), the report goes out as soon as it wakes, up to the next morning.
/// </summary>
public sealed class ReportService : BackgroundService
{
    private readonly ITelegramBotClient _bot;
    private readonly Repository _repo;
    private readonly AppOptions _options;
    private readonly ILogger<ReportService> _log;

    public ReportService(ITelegramBotClient bot, Repository repo, AppOptions options, ILogger<ReportService> log)
    {
        _bot = bot;
        _repo = repo;
        _options = options;
        _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_options.ReportHour < 0) return;
        await Task.Delay(TimeSpan.FromSeconds(20), stoppingToken); // let the old-app sync run first
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        do
        {
            try
            {
                var now = DateTime.UtcNow.AddHours(5);
                var today = DateOnly.FromDateTime(now);
                // Today's report after the hour; yesterday's if it was missed and it is still morning.
                DateOnly? day = now.Hour >= _options.ReportHour ? today : now.Hour < 10 ? today.AddDays(-1) : null;
                if (day is { } d && !await _repo.IsReportSentAsync(d, stoppingToken))
                    await SendAsync(d, null, stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _log.LogWarning("Daily report failed: {Message}", ex.Message);
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>Who gets the report: the preview people, or else all active managers.</summary>
    private async Task<List<(long Id, string Lang)>> RecipientsAsync(CancellationToken ct)
    {
        var agents = await _repo.ListAgentsAsync(ct);
        string Lang(long id) => agents.FirstOrDefault(a => a.TelegramId == id)?.Language ?? "ru";
        if (_options.IsPreview) return _options.PreviewOnlyFor.Select(id => (id, Lang(id))).ToList();
        return agents.Where(a => a.Active && a.Role == Roles.Manager).Select(a => (a.TelegramId, a.Language)).ToList();
    }

    /// <summary>Sends the report for <paramref name="day"/>; to one person (the "send now" button) or to everyone.</summary>
    public async Task<int> SendAsync(DateOnly day, long? only, CancellationToken ct)
    {
        if (only is null && !await _repo.MarkReportSentAsync(day, ct)) return 0;
        if (_options.LegacySync)
        {
            try { await _repo.SyncLegacyAsync(ct); } catch (Exception ex) when (ex is not OperationCanceledException) { _log.LogWarning("Old app sync before report failed: {Message}", ex.Message); }
        }

        var recipients = only is { } one
            ? [(one, (await _repo.GetAgentAsync(one, ct))?.Language ?? "ru")]
            : await RecipientsAsync(ct);
        var sent = 0;
        foreach (var (id, lang) in recipients)
        {
            try
            {
                await _bot.SendMessage(id, await BuildAsync(_repo, day, lang, ct), parseMode: ParseMode.Html,
                    replyMarkup: TelegramBotHandler.AppButton(_options, lang), cancellationToken: ct);
                sent++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _log.LogWarning("Could not send the daily report to {Id}: {Message}", id, ex.Message);
            }
        }
        // Nobody got it (Telegram down?): try again in a minute.
        if (only is null && sent == 0 && recipients.Count > 0) await _repo.UnmarkReportSentAsync(day, ct);
        return sent;
    }

    private static readonly Dictionary<string, (string Ru, string Uz)> Texts = new()
    {
        ["title"] = ("📊 <b>Отчёт за {0}</b>", "📊 <b>{0} hisoboti</b>"),
        ["visits"] = ("✅ Визитов: <b>{0}</b>", "✅ Tashriflar: <b>{0}</b>"),
        ["old_app"] = ("старое приложение", "eski ilova"),
        ["no_visits"] = ("✅ Визитов не было.", "✅ Tashrif bo'lmadi."),
        ["far"] = ("⚠️ Далеко от магазина или без GPS: <b>{0}</b>", "⚠️ Do'kondan uzoqda yoki GPSsiz: <b>{0}</b>"),
        ["no_gps"] = ("без GPS", "GPSsiz"),
        ["missed"] = ("⏳ Пропущено (надо было посетить): <b>{0}</b>", "⏳ O'tkazib yuborilgan (borish kerak edi): <b>{0}</b>"),
        ["missed_none"] = ("⏳ Пропущенных нет 🎉", "⏳ O'tkazib yuborilgan yo'q 🎉"),
        ["new"] = ("🆕 Новых магазинов: <b>{0}</b>", "🆕 Yangi do'konlar: <b>{0}</b>"),
        ["more"] = ("… и ещё {0}", "… va yana {0}"),
        ["outcome_visited"] = ("посещён", "borildi"),
        ["outcome_order"] = ("заказ", "buyurtma"),
        ["outcome_no_one"] = ("никого нет", "hech kim yo'q"),
        ["outcome_closed"] = ("закрыто", "yopiq"),
        ["outcome_refused"] = ("отказ", "rad etdi"),
    };

    private static string T(string key, string lang, params object[] args)
    {
        var (ru, uz) = Texts[key];
        return string.Format(lang == "uz" ? uz : ru, args);
    }

    private static string H(string? s) => WebUtility.HtmlEncode(s ?? "");

    public static async Task<string> BuildAsync(Repository repo, DateOnly day, string lang, CancellationToken ct)
    {
        const int MaxLines = 10;
        var (visits, newShops) = await repo.GetDayAsync(day, ct);
        var sb = new StringBuilder();
        sb.AppendLine(T("title", lang, day.ToString("dd.MM.yyyy")));
        sb.AppendLine();

        void More(int total)
        {
            if (total > MaxLines) sb.AppendLine("   " + T("more", lang, total - MaxLines));
        }

        if (visits.Count == 0) sb.AppendLine(T("no_visits", lang));
        else
        {
            sb.AppendLine(T("visits", lang, visits.Count));
            foreach (var g in visits.GroupBy(v => v.FromOldApp ? T("old_app", lang) : v.AgentName ?? "—"))
            {
                var outcomes = string.Join(", ", g.GroupBy(v => v.Outcome).OrderByDescending(o => o.Count())
                    .Select(o => $"{(Texts.ContainsKey("outcome_" + o.Key) ? T("outcome_" + o.Key, lang) : o.Key)} {o.Count()}"));
                sb.AppendLine($"   • {H(g.Key)}: {g.Count()} ({outcomes})");
            }
        }

        // Check-ins in the new app without GPS or far from the shop (old-app visits have no GPS at all).
        var far = visits.Where(v => !v.FromOldApp && (v.DistanceM is null || v.DistanceM > Repository.FarAwayM)).ToList();
        if (far.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine(T("far", lang, far.Count));
            foreach (var v in far.Take(MaxLines))
                sb.AppendLine($"   • {H(v.ShopName)} — {H(v.AgentName)}, {(v.DistanceM is { } m ? FormatDistance(m, lang) : T("no_gps", lang))}");
            More(far.Count);
        }

        // Missed: what is still due now. Only meaningful for today's report.
        if (day == Repository.TodayInTashkent)
        {
            var (due, _) = await DayPlan.DueTodayAsync(repo, ct);
            var missed = due
                .Where(s => s.LastVisitAt is not { } at || DateOnly.FromDateTime(at.ToUniversalTime().AddHours(5)) != day)
                .OrderBy(s => DayPlan.PriorityRank(s.Priority)).ThenBy(s => s.NextVisitOn ?? DateOnly.MinValue)
                .ToList();
            sb.AppendLine();
            if (missed.Count == 0) sb.AppendLine(T("missed_none", lang));
            else
            {
                sb.AppendLine(T("missed", lang, missed.Count));
                foreach (var s in missed.Take(MaxLines)) sb.AppendLine($"   • [{s.Priority}] {H(s.Name)}");
                More(missed.Count);
            }
        }

        sb.AppendLine();
        sb.AppendLine(T("new", lang, newShops.Count));
        foreach (var s in newShops.Take(MaxLines))
            sb.AppendLine($"   • {H(s.Name)}{(s.FoundBy is { Length: > 0 } by ? " — " + H(by) : "")}");
        More(newShops.Count);

        return sb.ToString().TrimEnd();
    }

    private static string FormatDistance(int m, string lang) =>
        m >= 1000 ? $"{m / 1000.0:0.#} {(lang == "uz" ? "km" : "км")}" : $"{m} {(lang == "uz" ? "m" : "м")}";
}
