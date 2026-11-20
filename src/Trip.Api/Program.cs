var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();

// Dữ liệu mẫu lưu tạm trong RAM (sẽ thay bằng Database ở các chương sau)
var passengers = new List<PassengerDto>
{
    new("U001", "Nguyen Van A"),
    new("U002", "Tran Thi B")
};

var drivers = new List<DriverDto>
{
    new("D001", "Tai xe Minh", "20A-123.45", true),
    new("D002", "Tai xe Hung", "20A-678.90", true),
    new("D003", "Tai xe Tuan", "20A-999.99", false)
};

var trips = new List<TripDto>();

var validStatuses = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
{
    "Requested", "Matched", "InProgress", "Completed", "Cancelled"
};

// Health check
app.MapGet("/", () => Results.Ok(new
{
    service = "Trip.Api",
    status = "running"
}));

// 1. GET /drivers/available - Lấy danh sách tài xế khả dụng
app.MapGet("/drivers/available", () =>
{
    var available = drivers.Where(d => d.IsAvailable).ToList();
    return Results.Ok(available);
});

// 2. POST /trips - Tạo yêu cầu chuyến xe mới
app.MapPost("/trips", (CreateTripRequest request) =>
{
    if (string.IsNullOrWhiteSpace(request.UserId) ||
        string.IsNullOrWhiteSpace(request.PickupLocation) ||
        string.IsNullOrWhiteSpace(request.DropoffLocation))
    {
        return Results.BadRequest(new ApiError(
            "INVALID_TRIP_REQUEST",
            "Thieu ma hanh khach, diem di hoac diem den."));
    }

    var userExists = passengers.Any(p => p.Id == request.UserId.Trim());
    if (!userExists)
    {
        return Results.NotFound(new ApiError(
            "USER_NOT_FOUND",
            "Khong tim thay hanh khach."));
    }

    var trip = new TripDto(
        Id: Guid.NewGuid(),
        UserId: request.UserId.Trim(),
        DriverId: null,
        PickupLocation: request.PickupLocation.Trim(),
        DropoffLocation: request.DropoffLocation.Trim(),
        Status: "Requested",
        CreatedAt: DateTimeOffset.UtcNow);

    trips.Add(trip);

    // Sau này tại đây sẽ đẩy message vào RabbitMQ để Matching Worker xử lý
    return Results.Created($"/trips/{trip.Id}", trip);
});

// 3. GET /trips/{id} - Tra cứu chi tiết một chuyến xe
app.MapGet("/trips/{id:guid}", (Guid id) =>
{
    var trip = trips.FirstOrDefault(t => t.Id == id);
    return trip is null
        ? Results.NotFound(new ApiError("TRIP_NOT_FOUND", "Khong tim thay chuyen xe."))
        : Results.Ok(trip);
});

// 4. GET /users/{userId}/trips - Tra cứu lịch sử chuyến xe của hành khách
app.MapGet("/users/{userId}/trips", (string userId) =>
{
    var userExists = passengers.Any(p => p.Id == userId);
    if (!userExists)
    {
        return Results.NotFound(new ApiError("USER_NOT_FOUND", "Khong tim thay hanh khach."));
    }

    var userTrips = trips
        .Where(t => t.UserId == userId)
        .OrderByDescending(t => t.CreatedAt)
        .ToList();

    return Results.Ok(userTrips);
});

// 5. PATCH /trips/{id}/status - Cập nhật trạng thái chuyến xe
app.MapPatch("/trips/{id:guid}/status", (Guid id, UpdateTripStatusRequest request) =>
{
    var tripIndex = trips.FindIndex(t => t.Id == id);
    if (tripIndex < 0)
    {
        return Results.NotFound(new ApiError("TRIP_NOT_FOUND", "Khong tim thay chuyen xe."));
    }

    if (string.IsNullOrWhiteSpace(request.Status) || !validStatuses.Contains(request.Status.Trim()))
    {
        return Results.BadRequest(new ApiError(
            "INVALID_STATUS",
            "Trang thai phai la: Requested, Matched, InProgress, Completed hoac Cancelled."));
    }

    var currentTrip = trips[tripIndex];
    var newStatus = validStatuses.First(s => s.Equals(request.Status.Trim(), StringComparison.OrdinalIgnoreCase));
    var assignedDriverId = currentTrip.DriverId;

    // Quy tắc ghép tài xế đơn giản khi chuyển sang Matched
    if (newStatus == "Matched" && assignedDriverId is null)
    {
        var driverIndex = string.IsNullOrWhiteSpace(request.DriverId)
            ? drivers.FindIndex(d => d.IsAvailable) // Tự chọn tài xế rảnh đầu tiên
            : drivers.FindIndex(d => d.Id == request.DriverId.Trim() && d.IsAvailable);

        if (driverIndex < 0)
        {
            return Results.BadRequest(new ApiError(
                "NO_DRIVER_AVAILABLE",
                "Hien khong co tai xe kha dung."));
        }

        var selectedDriver = drivers[driverIndex];
        drivers[driverIndex] = selectedDriver with { IsAvailable = false };
        assignedDriverId = selectedDriver.Id;
    }

    // Giải phóng tài xế khi chuyến kết thúc hoặc bị hủy
    if ((newStatus == "Completed" || newStatus == "Cancelled") && assignedDriverId is not null)
    {
        var driverIndex = drivers.FindIndex(d => d.Id == assignedDriverId);
        if (driverIndex >= 0)
        {
            drivers[driverIndex] = drivers[driverIndex] with { IsAvailable = true };
        }
    }

    var updatedTrip = currentTrip with
    {
        Status = newStatus,
        DriverId = assignedDriverId
    };

    trips[tripIndex] = updatedTrip;

    // Sau này tại đây sẽ phát sự kiện sang Notification Service (SignalR)
    return Results.Ok(updatedTrip);
});

app.Run();

// Khai báo các DTO
record PassengerDto(string Id, string FullName);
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