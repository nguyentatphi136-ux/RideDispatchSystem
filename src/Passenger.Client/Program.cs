using System.Net;
using System.Net.Http.Json;

var apiBaseUrl = args.Length > 0 ? args[0] : "http://localhost:5050";
using var http = new HttpClient { BaseAddress = new Uri(apiBaseUrl) };

// Bước 1: Xem danh sách tài xế khả dụng
var availableDrivers = await http.GetFromJsonAsync<List<DriverDto>>("/drivers/available");
Console.WriteLine("=== 1. Tai xe kha dung ===");
foreach (var d in availableDrivers ?? [])
{
    Console.WriteLine($"- [{d.Id}] {d.FullName} ({d.LicensePlate})");
}

// Bước 2: Hành khách U001 tạo yêu cầu đặt xe
Console.WriteLine("\n=== 2. Dat chuyen xe moi ===");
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
Console.WriteLine($"Da tao chuyen: {createdTrip?.Id} | Trang thai: {createdTrip?.Status}");

// Bước 3: Tra cứu chi tiết chuyến xe vừa tạo
Console.WriteLine("\n=== 3. Tra cuu chi tiet chuyen ===");
var detail = await http.GetFromJsonAsync<TripDto>($"/trips/{createdTrip?.Id}");
Console.WriteLine($"Chuyen {detail?.Id}: {detail?.PickupLocation} -> {detail?.DropoffLocation}");

// Bước 4: Cập nhật trạng thái sang Matched (tự động gán tài xế khả dụng)
Console.WriteLine("\n=== 4. Cap nhat trang thai Matched ===");
var patchResponse = await http.PatchAsJsonAsync(
    $"/trips/{createdTrip?.Id}/status",
    new UpdateTripStatusRequest("Matched"));

if (patchResponse.IsSuccessStatusCode)
{
    var matchedTrip = await patchResponse.Content.ReadFromJsonAsync<TripDto>();
    Console.WriteLine($"Trang thai moi: {matchedTrip?.Status} | Tai xe duoc gan: {matchedTrip?.DriverId}");
}
else
{
    await PrintApiErrorAsync(patchResponse);
}

// Bước 5: Tra cứu lịch sử chuyến xe của hành khách U001
Console.WriteLine("\n=== 5. Lich su chuyen cua U001 ===");
var history = await http.GetFromJsonAsync<List<TripDto>>("/users/U001/trips");
foreach (var t in history ?? [])
{
    Console.WriteLine($"- {t.Id} | {t.Status} | Tai xe: {t.DriverId ?? "Chua co"}");
}

// Bước 6: Cố tình gửi yêu cầu sai để kiểm tra xử lý lỗi 400 Bad Request
Console.WriteLine("\n=== 6. Thu gui yeu cau loi (400 BadRequest) ===");
var invalidResponse = await http.PostAsJsonAsync(
    "/trips",
    new CreateTripRequest("U001", "", ""));
Console.WriteLine($"Ma trang thai: {(int)invalidResponse.StatusCode} {invalidResponse.StatusCode}");
await PrintApiErrorAsync(invalidResponse);

static async Task PrintApiErrorAsync(HttpResponseMessage response)
{
    var error = await response.Content.ReadFromJsonAsync<ApiError>();
    Console.WriteLine($"Loi [{error?.Code}]: {error?.Message}");
}

record DriverDto(string Id, string FullName, string LicensePlate, bool IsAvailable);
record CreateTripRequest(string UserId, string PickupLocation, string DropoffLocation);
record UpdateTripStatusRequest(string Status, string? DriverId = null);
record TripDto(
    Guid Id,
    string UserId,
    string? DriverId,
    string PickupLocation,
    string DropoffLocation,
    string Status,
    DateTimeOffset CreatedAt);
record ApiError(string Code, string Message);