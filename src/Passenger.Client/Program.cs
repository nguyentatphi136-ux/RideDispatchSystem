using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.SignalR.Client;

var apiBaseUrl = (args.Length > 0 ? args[0] : Environment.GetEnvironmentVariable("TRIP_API_URL") ?? "http://localhost:5050").TrimEnd('/');

using var http = new HttpClient { BaseAddress = new Uri(apiBaseUrl) };

// 1. Thiết lập kết nối SignalR kèm tự động kết nối lại
await using var connection = new HubConnectionBuilder()
    .WithUrl($"{apiBaseUrl}/hubs/trips")
    .WithAutomaticReconnect()
    .Build();

var completedSignal = new TaskCompletionSource();

// 2. Đăng ký lắng nghe sự kiện cập nhật trạng thái chuyến xe
connection.On<TripStatusMessage>("TripStatusChanged", message =>
{
    Console.WriteLine(
        $"[SignalR] Chuyen {message.TripId} -> {message.Status} | Tai xe: {message.DriverId ?? "Chua co"} luc {message.UpdatedAt:HH:mm:ss}");

    if (message.Status is "Completed" or "Cancelled")
    {
        completedSignal.TrySetResult();
    }
});

// 3. Theo dõi vòng đời kết nối
connection.Reconnecting += _ =>
{
    Console.WriteLine("[Lifecycle] Mat ket noi SignalR, dang thu ket noi lai...");
    return Task.CompletedTask;
};

connection.Closed += _ =>
{
    Console.WriteLine("[Lifecycle] Ket noi SignalR da dong.");
    return Task.CompletedTask;
};

await connection.StartAsync();
Console.WriteLine($"Da ket noi SignalR toi {apiBaseUrl}/hubs/trips.\n");

// 4. Gọi REST API tạo yêu cầu chuyến xe
var createRequest = new CreateTripRequest(
    UserId: "U001",
    PickupLocation: "Dai hoc CNTT & TT (ICTU)",
    DropoffLocation: "Ben xe Thai Nguyen");

var createResponse = await http.PostAsJsonAsync("/trips", createRequest);
if (createResponse.StatusCode != HttpStatusCode.Created)
{
    await PrintApiErrorAsync(createResponse);
    return;
}

var createdTrip = await createResponse.Content.ReadFromJsonAsync<TripDto>();
if (createdTrip is null)
{
    Console.WriteLine("Khong doc duoc phan hoi tao chuyen.");
    return;
}

Console.WriteLine($"[REST] Da tao chuyen: {createdTrip.Id}");
Console.WriteLine($"[REST] Trang thai ban dau: {createdTrip.Status}");

// 5. Tham gia nhóm SignalR của chuyến xe vừa tạo
await connection.InvokeAsync("WatchTrip", createdTrip.Id.ToString());
Console.WriteLine("Dang cho thong bao dieu phoi theo thoi gian thuc...\n");

// 6. Chờ đến khi nhận trạng thái Completed (tối đa 15 giây)
var finished = await Task.WhenAny(completedSignal.Task, Task.Delay(TimeSpan.FromSeconds(15)));
if (finished != completedSignal.Task)
{
    Console.WriteLine("Qua thoi gian cho thong bao Completed.");
}

// 7. Gọi lại REST API để xác nhận trạng thái cuối cùng
var latestTrip = await http.GetFromJsonAsync<TripDto>($"/trips/{createdTrip.Id}");
Console.WriteLine($"\n[REST] Xac nhan trang thai cuoi: {latestTrip?.Status} | Tai xe: {latestTrip?.DriverId}");

static async Task PrintApiErrorAsync(HttpResponseMessage response)
{
    var error = await response.Content.ReadFromJsonAsync<ApiError>();
    Console.WriteLine($"Loi {(int)response.StatusCode} [{error?.Code}]: {error?.Message}");
}

record CreateTripRequest(string UserId, string PickupLocation, string DropoffLocation);
record TripDto(
    Guid Id,
    string UserId,
    string? DriverId,
    string PickupLocation,
    string DropoffLocation,
    string Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);
record TripStatusMessage(
    Guid TripId,
    string? DriverId,
    string Status,
    DateTimeOffset UpdatedAt);
record ApiError(string Code, string Message);