using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.SignalR.Client;
using RideDispatch.Contracts;

var tripApiUrl = (args.Length > 0
    ? args[0]
    : Environment.GetEnvironmentVariable("TRIP_API_URL") ?? "http://localhost:5050").TrimEnd('/');
var notificationApiUrl = (args.Length > 1
    ? args[1]
    : Environment.GetEnvironmentVariable("NOTIFICATION_API_URL") ?? "http://localhost:5300").TrimEnd('/');

using var tripHttp = new HttpClient { BaseAddress = new Uri(tripApiUrl) };
using var notificationHttp = new HttpClient { BaseAddress = new Uri(notificationApiUrl) };

await using var connection = new HubConnectionBuilder()
    .WithUrl($"{notificationApiUrl}/hubs/notifications")
    .WithAutomaticReconnect()
    .Build();

var matchedNotification = new TaskCompletionSource<TripMatchedNotification>(
    TaskCreationOptions.RunContinuationsAsynchronously);

connection.On<TripMatchedNotification>("TripMatched", notification =>
{
    Console.WriteLine(
        $"[SignalR] Trip {notification.TripId} -> {notification.Status} | " +
        $"Tai xe: {notification.DriverId} ({notification.DriverName}, {notification.LicensePlate}) | " +
        $"Cuoc uoc tinh: {notification.EstimatedFareVnd} VND | ETA: {notification.EtaMinutes} phut");
    matchedNotification.TrySetResult(notification);
});

await connection.StartAsync();
Console.WriteLine($"Da ket noi Notification.Api qua SignalR ({notificationApiUrl}/hubs/notifications).");

using var createResponse = await tripHttp.PostAsJsonAsync(
    "/dispatch/jobs",
    new CreateDispatchJobRequest(
        UserId: "U001",
        PickupLocation: "Dai hoc CNTT & TT (ICTU)",
        DropoffLocation: "Ben xe Thai Nguyen",
        Priority: 2));

if (createResponse.StatusCode != HttpStatusCode.Accepted)
{
    Console.WriteLine($"Khong tao duoc dispatch job: {(int)createResponse.StatusCode}");
    return;
}

var accepted = await createResponse.Content.ReadFromJsonAsync<DispatchJobAcceptedResponse>();
if (accepted is null)
{
    Console.WriteLine("Khong doc duoc phan hoi tu Trip.Api.");
    return;
}

Console.WriteLine(
    $"[REST] Trip.Api tra ve 202 Accepted: TripId={accepted.TripId} | Status={accepted.Status} | Queue={accepted.Queue}");

var tripIdText = accepted.TripId.ToString();
connection.Reconnected += async _ =>
{
    await connection.InvokeAsync("WatchTrip", tripIdText);
};

await connection.InvokeAsync("WatchTrip", tripIdText);
Console.WriteLine("Dang cho su kien trip.matched tu RabbitMQ -> Notification.Api -> SignalR...");

var notificationUrl = $"/api/trips/{tripIdText}/notifications";
var existing = await ReadNotificationAsync(notificationHttp, notificationUrl);
if (existing is not null && matchedNotification.TrySetResult(existing))
{
    Console.WriteLine(
        $"[HTTP Fallback] Da ghep tai xe {existing.DriverId} ({existing.LicensePlate}), cuoc={existing.EstimatedFareVnd} VND.");
}

var completed = await Task.WhenAny(matchedNotification.Task, Task.Delay(TimeSpan.FromSeconds(15)));
if (completed != matchedNotification.Task)
{
    var saved = await ReadNotificationAsync(notificationHttp, notificationUrl);
    if (saved is null)
    {
        Console.WriteLine("Qua thoi gian cho su kien TripMatched.");
    }
    else if (matchedNotification.TrySetResult(saved))
    {
        Console.WriteLine(
            $"[HTTP Fallback sau timeout] Da ghep tai xe {saved.DriverId} ({saved.LicensePlate}), cuoc={saved.EstimatedFareVnd} VND.");
    }
}

static async Task<TripMatchedNotification?> ReadNotificationAsync(HttpClient http, string url)
{
    using var response = await http.GetAsync(url);
    if (response.StatusCode == HttpStatusCode.NotFound)
    {
        return null;
    }

    response.EnsureSuccessStatusCode();
    return await response.Content.ReadFromJsonAsync<TripMatchedNotification>();
}
