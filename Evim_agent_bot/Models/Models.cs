namespace Evim_agent_bot.Models;

public enum ShopStatus
{
    New = 0,
    Active = 1,
    NotActive = 2
}

public static class VisitOutcomes
{
    public const string Visited = "visited";
    public const string Order = "order";
    public const string NoOne = "no_one";
    public const string Closed = "closed";
    public const string Refused = "refused";

    public static readonly HashSet<string> All = new() { Visited, Order, NoOne, Closed, Refused };
}

public sealed record Agent(long TelegramId, string Name, string? Phone, string Role, string Language, bool Active);

/// <summary>One row on the map and in lists.</summary>
public sealed record ShopSummary(
    long Id,
    string Name,
    double Latitude,
    double Longitude,
    string? Address,
    int Status,
    string? Notes,
    string? PhotoUrl,
    long? CreatedById,
    string? CreatedByName,
    DateTime CreatedAt,
    int VisitEveryDays,
    DateOnly? NextVisitOn,
    DateTime? LastVisitAt,
    string? LastComment,
    string? PrimaryPhone,
    string? PrimaryContactName);

public sealed record Contact(long Id, long ShopId, string? Name, string? Position, string Phone, bool IsPrimary);

public sealed record Visit(
    long Id,
    long ShopId,
    long? AgentId,
    string? AgentName,
    DateTime VisitedAt,
    int? DistanceM,
    string Outcome,
    string? Comment,
    string? PhotoUrl);

public sealed record ShopDetails(ShopSummary Shop, IReadOnlyList<Contact> Contacts, IReadOnlyList<Visit> Visits);

public sealed record AgentStats(long TelegramId, string Name, int VisitsToday, int Visits7Days, int ShopsFound, int ShopsFound7Days);

// ---------- Requests ----------

public sealed record ContactInput(string? Name, string? Position, string? Phone, bool IsPrimary);

public sealed record CreateShopRequest(
    string? Name,
    double Latitude,
    double Longitude,
    string? Address,
    int Status,
    string? Notes,
    int? VisitEveryDays,
    Guid? PhotoId,
    ContactInput? Contact,
    bool Force);

public sealed record UpdateShopRequest(
    string? Name,
    string? Address,
    int Status,
    string? Notes,
    int VisitEveryDays,
    DateOnly? NextVisitOn,
    double? Latitude,
    double? Longitude);

public sealed record CreateVisitRequest(
    double? Latitude,
    double? Longitude,
    string? Outcome,
    string? Comment,
    Guid? PhotoId,
    DateOnly? NextVisitOn);

public sealed record SaveAgentRequest(long TelegramId, string? Name, string? Phone, string? Role, bool Active);

public sealed record LanguageRequest(string? Language);

public sealed record DeleteShopsRequest(long[]? Ids);

/// <summary>An area of the city visited on one weekday. Polygon points are [lng, lat].</summary>
public sealed record Zone(long Id, string Name, int? Weekday, double[][] Polygon);

public sealed record SaveZoneRequest(string? Name, int? Weekday, double[][]? Polygon);

public sealed record PreviousLocation(double Latitude, double Longitude, DateTime ChangedAt, string Source);
