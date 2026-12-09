using Evim_agent_bot.Data;
using Evim_agent_bot.Services;
using Telegram.Bot;
using Telegram.Bot.Types.Enums;

namespace Evim_agent_bot.Bot;

/// <summary>Every morning (REMINDER_HOUR, Tashkent time) tells each agent how many shops are due today.</summary>
public sealed class ReminderService : BackgroundService
{
    private readonly ITelegramBotClient _bot;
    private readonly Repository _repo;
    private readonly AppOptions _options;
    private readonly ILogger<ReminderService> _log;
    private DateOnly _lastSent = Repository.TodayInTashkent;

    public ReminderService(ITelegramBotClient bot, Repository repo, AppOptions options, ILogger<ReminderService> log)
    {
        _bot = bot;
        _repo = repo;
        _options = options;
        _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_options.ReminderHour < 0 || _options.IsPreview) return;

        // If the app starts before the reminder hour, today's reminder is still sent.
        if (DateTime.UtcNow.AddHours(5).Hour < _options.ReminderHour) _lastSent = _lastSent.AddDays(-1);

        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            var now = DateTime.UtcNow.AddHours(5);
            var today = DateOnly.FromDateTime(now);
            if (today == _lastSent || now.Hour != _options.ReminderHour) continue;
            _lastSent = today;

            try
            {
                // The same count as the "Today" screen: due shops in today's zones (or in Tashkent).
                var (dueShops, _) = await DayPlan.DueTodayAsync(_repo, stoppingToken);
                var due = dueShops.Count;
                if (due == 0) continue;
                foreach (var agent in (await _repo.ListAgentsAsync(stoppingToken)).Where(a => a.Active))
                {
                    try
                    {
                        await _bot.SendMessage(agent.TelegramId, BotText.Get("reminder", agent.Language, due),
                            parseMode: ParseMode.Html, replyMarkup: TelegramBotHandler.AppButton(_options, agent.Language),
                            cancellationToken: stoppingToken);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        // The agent may have blocked the bot or never started it.
                        _log.LogInformation("Reminder not delivered to {AgentId}: {Message}", agent.TelegramId, ex.Message);
                    }
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _log.LogError(ex, "Morning reminders failed");
            }
        }
    }
}
