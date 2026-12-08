using System.Collections.Concurrent;
using Evim_agent_bot.Data;
using Evim_agent_bot.Models;

namespace Evim_agent_bot.Auth;

public static class Roles
{
    public const string Agent = "agent";
    public const string Manager = "manager";
}

/// <summary>Decides who may use the bot and the app: active rows in the agents table.</summary>
public sealed class AccessService
{
    private readonly AppOptions _options;
    private readonly Repository _repo;
    private readonly ConcurrentDictionary<long, (Agent? Agent, DateTime Until)> _cache = new();

    public AccessService(AppOptions options, Repository repo)
    {
        _options = options;
        _repo = repo;
    }

    /// <summary>Adds the ids from MANAGER_TELEGRAM_IDS / AGENT_TELEGRAM_IDS to the agents table.</summary>
    public async Task SeedAsync(CancellationToken ct = default)
    {
        foreach (var id in _options.ManagerIds)
            await _repo.SaveAgentAsync(id, null, null, Roles.Manager, true, ct);
        foreach (var id in _options.AgentIds.Except(_options.ManagerIds))
            if (await _repo.GetAgentAsync(id, ct) is null)
                await _repo.SaveAgentAsync(id, null, null, Roles.Agent, true, ct);
    }

    /// <returns>The active agent, or null when the user is not allowed.</returns>
    public async Task<Agent?> GetAgentAsync(long telegramUserId, CancellationToken ct = default)
    {
        if (_cache.TryGetValue(telegramUserId, out var hit) && hit.Until > DateTime.UtcNow)
            return hit.Agent;

        var agent = await _repo.GetAgentAsync(telegramUserId, ct);
        if (agent is { Active: false }) agent = null;
        if (_options.IsPreview && !_options.PreviewOnlyFor.Contains(telegramUserId)) agent = null;
        if (agent is not null && _options.ManagerIds.Contains(telegramUserId)) agent = agent with { Role = Roles.Manager };

        _cache[telegramUserId] = (agent, DateTime.UtcNow.AddMinutes(1));
        return agent;
    }

    /// <summary>Call after changing an agent so the change applies at once.</summary>
    public void Forget(long telegramUserId) => _cache.TryRemove(telegramUserId, out _);
}
