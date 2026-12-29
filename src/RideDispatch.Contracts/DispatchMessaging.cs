namespace RideDispatch.Contracts;

public static class MessagingNames
{
    public const string DispatchQueue = "ridedispatch.matching.jobs";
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

public sealed record DispatchJobAcceptedResponse(
    Guid TripId,
    string Status,
    string StatusUrl,
    string Queue);
