using Microsoft.AspNetCore.SignalR;

public sealed class TripNotificationHub : Hub
{
    public Task WatchTrip(string tripId)
    {
        return Groups.AddToGroupAsync(
            Context.ConnectionId,
            NotificationGroups.ForTrip(tripId));
    }
}

public static class NotificationGroups
{
    public static string ForTrip(Guid tripId) => ForTrip(tripId.ToString());
    public static string ForTrip(string tripId) => $"trip:{tripId}";
}
