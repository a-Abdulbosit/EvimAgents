using Evim_agent_bot.Data;

namespace Evim_agent_bot.Services;

/// <summary>While agents still use the old app, copies their new shops and visits every 10 minutes (LEGACY_SYNC).</summary>
public sealed class LegacySyncService : BackgroundService
{
    private readonly Repository _repo;
    private readonly AppOptions _options;
    private readonly ILogger<LegacySyncService> _log;

    public LegacySyncService(Repository repo, AppOptions options, ILogger<LegacySyncService> log)
    {
        _repo = repo;
        _options = options;
        _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.LegacySync) return;
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(10));
        do
        {
            try
            {
                var (shops, visits) = await _repo.SyncLegacyAsync(stoppingToken);
                if (shops + visits > 0) _log.LogInformation("Old app sync: {Shops} new shops, {Visits} new visits", shops, visits);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _log.LogWarning("Old app sync failed: {Message}", ex.Message);
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
