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
    string? PrimaryContactName,
    string Priority = "B");

public static class Priorities
{
    public static readonly HashSet<string> All = new() { "A", "B", "C" };

    /// <summary>How often a shop of this priority is visited by default, in days.</summary>
    public static int DefaultEveryDays(string? p) => p switch { "A" => 7, "C" => 30, _ => 14 };
}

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
    string? PhotoUrl,
    bool Offline = false);

public sealed record ShopDetails(ShopSummary Shop, IReadOnlyList<Contact> Contacts, IReadOnlyList<Visit> Visits);

public sealed record AgentStats(long TelegramId, string Name, int VisitsToday, int Visits7Days, int ShopsFound, int ShopsFound7Days, int FarToday = 0);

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
    bool Force,
    string? Priority = null);

public sealed record UpdateShopRequest(
    string? Name,
    string? Address,
    int Status,
    string? Notes,
    int VisitEveryDays,
    DateOnly? NextVisitOn,
    double? Latitude,
    double? Longitude,
    string? Priority = null);

/// <summary>
/// A check-in. VisitedAt and ClientId are sent by check-ins saved on the phone without internet
/// and sent later: the visit keeps its real time, and a visit sent twice is saved once.
/// </summary>
public sealed record CreateVisitRequest(
    double? Latitude,
    double? Longitude,
    string? Outcome,
    string? Comment,
    Guid? PhotoId,
    DateOnly? NextVisitOn,
    DateTime? VisitedAt = null,
    Guid? ClientId = null);

public sealed record SaveAgentRequest(long TelegramId, string? Name, string? Phone, string? Role, bool Active);

public sealed record LanguageRequest(string? Language);

public sealed record DeleteShopsRequest(long[]? Ids);

/// <summary>An area of the city visited on one weekday. Polygon points are [lng, lat].</summary>
public sealed record Zone(long Id, string Name, int? Weekday, double[][] Polygon);

public sealed record SaveZoneRequest(string? Name, int? Weekday, double[][]? Polygon);

public sealed record PreviousLocation(double Latitude, double Longitude, DateTime ChangedAt, string Source);

/// <summary>One step of the photo flow on the phone, e.g. "camera_open_error" with "NotReadableError".</summary>
public sealed record ClientEvent(DateTime At, string Session, string Kind, string? Detail);

public sealed record ClientEventInput(string? Kind, string? Detail, DateTimeOffset? At, string? Session);

public sealed record ClientLogRequest(List<ClientEventInput>? Events);
