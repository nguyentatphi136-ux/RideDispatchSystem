using System.Collections.Concurrent;
using RideDispatch.Contracts;

/// <summary>
/// Kho lưu tạm thông báo kết quả ghép tài xế để hỗ trợ đọc lại qua HTTP.
/// </summary>
public sealed class NotificationStore
{
    private readonly ConcurrentDictionary<Guid, TripMatchedNotification> _items = new();

    public TripMatchedNotification Save(TripMatchedEvent matchedEvent)
    {
        var notification = new TripMatchedNotification(
            matchedEvent.TripId,
            matchedEvent.UserId,
            matchedEvent.DriverId,
            matchedEvent.DriverName,
            matchedEvent.LicensePlate,
            matchedEvent.EstimatedFareVnd,
            matchedEvent.EtaMinutes,
            matchedEvent.Status,
            matchedEvent.MatchedAt);

        _items[matchedEvent.TripId] = notification;
        return notification;
    }

    public TripMatchedNotification? Get(Guid tripId) =>
        _items.GetValueOrDefault(tripId);
}
