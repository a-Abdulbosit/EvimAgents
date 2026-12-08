using Evim_agent_bot.Data;
using Evim_agent_bot.Models;

namespace Evim_agent_bot.Services;

/// <summary>Which shops make up today's work: used by the "Today" route and by the evening report.</summary>
public static class DayPlan
{
    public static int IsoWeekday(DateOnly day) => day.DayOfWeek == DayOfWeek.Sunday ? 7 : (int)day.DayOfWeek;

    /// <summary>
    /// Due shops for today. If zones are set for today's weekday: the due shops inside them.
    /// Otherwise: due shops in Tashkent.
    /// </summary>
    public static async Task<(List<ShopSummary> Due, List<Zone> Zones)> DueTodayAsync(Repository repo, CancellationToken ct)
    {
        var weekday = IsoWeekday(Repository.TodayInTashkent);
        var zones = (await repo.ListZonesAsync(ct)).Where(z => z.Weekday == weekday).ToList();
        var due = (await repo.ListDueShopsAsync(ct))
            .Where(s => zones.Count > 0
                ? zones.Any(z => Geo.InPolygon(s.Latitude, s.Longitude, z.Polygon))
                : Geo.InTashkent(s.Latitude, s.Longitude))
            .ToList();
        return (due, zones);
    }

    /// <summary>Priority A shops count as nearer, C as further: important clients come first in the day.</summary>
    public static double PriorityWeight(string priority) => priority switch { "A" => 0.5, "C" => 1.5, _ => 1.0 };

    public static int PriorityRank(string priority) => priority switch { "A" => 0, "C" => 2, _ => 1 };
}
