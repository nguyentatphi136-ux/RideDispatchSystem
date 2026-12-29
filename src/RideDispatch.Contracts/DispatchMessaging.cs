namespace RideDispatch.Contracts;

public static class MessagingNames
{
    public const string DispatchQueue = "ridedispatch.matching.jobs";
    public const string TripEventsExchange = "ridedispatch.trip.events";
    public const string TripMatchedRoutingKey = "trip.matched";
    public const string NotificationQueue = "ridedispatch.notifications.trip-matched";
}

public sealed record CreateDispatchJobRequest(
    string UserId,
    string PickupLocation,
    string DropoffLocation,
    int Priority = 1);

public sealed record DispatchJobMessage(
    Guid TripId,
    string UserId,
    string PickupLocation,
    string DropoffLocation,
    int Priority,
    DateTimeOffset RequestedAt);

public sealed record TripMatchedEvent(
    string EventId,
    string EventType,
    string Version,
    Guid TripId,
    string UserId,
    string DriverId,
    string DriverName,
    string LicensePlate,
    int EstimatedFareVnd,
    int EtaMinutes,
    string Status,
    DateTimeOffset MatchedAt);

public sealed record TripMatchedNotification(
    Guid TripId,
    string UserId,
    string DriverId,
    string DriverName,
    string LicensePlate,
    int EstimatedFareVnd,
    int EtaMinutes,
    string Status,
    DateTimeOffset MatchedAt);

public sealed record DispatchJobAcceptedResponse(
    Guid TripId,
    string Status,
    string StatusUrl,
    string Queue);
