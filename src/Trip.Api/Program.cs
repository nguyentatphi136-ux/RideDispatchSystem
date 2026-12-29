using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.AspNetCore.SignalR;
using RideDispatch.Contracts;
using RideDispatch.Grpc;

var builder = WebApplication.CreateBuilder(args);

// Đăng ký dịch vụ SignalR
builder.Services.AddSignalR();

// Đăng ký publisher RabbitMQ dùng kết nối dài hạn
builder.Services.AddSingleton<RabbitMqDispatchPublisher>();

// Đăng ký kênh và client gRPC nội bộ tới Dispatch.GrpcService
var dispatchGrpcUrl = Environment.GetEnvironmentVariable("DISPATCH_GRPC_URL")
    ?? builder.Configuration["Grpc:DispatchServiceUrl"]
    ?? "http://localhost:5101";

builder.Services.AddSingleton(_ => GrpcChannel.ForAddress(dispatchGrpcUrl));
builder.Services.AddSingleton(provider =>
    new DispatchService.DispatchServiceClient(provider.GetRequiredService<GrpcChannel>()));

var app = builder.Build();

// Dữ liệu mẫu lưu tạm trong RAM (sẽ thay bằng Database ở các chương sau)
var dataLock = new object();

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

var seedNow = DateTimeOffset.UtcNow;
var trips = new List<TripDto>
{
    new(
        Id: Guid.Parse("11111111-1111-1111-1111-111111111111"),
        UserId: "U001",
        DriverId: "D001",
        PickupLocation: "Cho Thai Nguyen",
        DropoffLocation: "Benh vien Trung uong Thai Nguyen",
        Status: "Completed",
        CreatedAt: seedNow.AddMinutes(-35),
        UpdatedAt: seedNow.AddMinutes(-15)),
    new(
        Id: Guid.Parse("22222222-2222-2222-2222-222222222222"),
        UserId: "U002",
        DriverId: "D003",
        PickupLocation: "Ga Thai Nguyen",
        DropoffLocation: "Dai hoc Su pham Thai Nguyen",
        Status: "InProgress",
        CreatedAt: seedNow.AddMinutes(-10),
        UpdatedAt: seedNow.AddMinutes(-5))
};

var validStatuses = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
{
    "Requested", "Processing", "Matched", "InProgress", "Completed", "Cancelled"
};

// Health check
app.MapGet("/", () => Results.Ok(new
{
    service = "Trip.Api",
    status = "running",
    graphqlEndpoint = "/graphql",
    dispatchEstimateEndpoint = "/dispatch/estimate",
    dispatchJobsEndpoint = "/dispatch/jobs"
}));

// 1. GET /drivers/available
app.MapGet("/drivers/available", () =>
{
    lock (dataLock)
    {
        var available = drivers.Where(d => d.IsAvailable).ToList();
        return Results.Ok(available);
    }
});

// 2. POST /trips - Tạo chuyến mới và kích hoạt luồng điều phối gọi gRPC nội bộ
app.MapPost("/trips", (
    CreateTripRequest request,
    DispatchService.DispatchServiceClient dispatchClient,
    IHubContext<TripHub> hubContext,
    ILogger<Program> logger) =>
{
    if (string.IsNullOrWhiteSpace(request.UserId) ||
        string.IsNullOrWhiteSpace(request.PickupLocation) ||
        string.IsNullOrWhiteSpace(request.DropoffLocation))
    {
        return Results.BadRequest(new ApiError(
            "INVALID_TRIP_REQUEST",
            "Thieu ma hanh khach, diem di hoac diem den."));
    }

    TripDto trip;
    lock (dataLock)
    {
        var userExists = passengers.Any(p => p.Id == request.UserId.Trim());
        if (!userExists)
        {
            return Results.NotFound(new ApiError("USER_NOT_FOUND", "Khong tim thay hanh khach."));
        }

        var now = DateTimeOffset.UtcNow;
        trip = new TripDto(
            Id: Guid.NewGuid(),
            UserId: request.UserId.Trim(),
            DriverId: null,
            PickupLocation: request.PickupLocation.Trim(),
            DropoffLocation: request.DropoffLocation.Trim(),
            Status: "Requested",
            CreatedAt: now,
            UpdatedAt: now);

        trips.Add(trip);
    }

    logger.LogInformation("Created trip {TripId} for user {UserId} with status Requested", trip.Id, trip.UserId);

    // Kích hoạt điều phối nền gọi Dispatch.GrpcService để ghép tài xế qua gRPC
    _ = SimulateDispatchAsync(trip.Id, trips, drivers, dataLock, dispatchClient, hubContext, logger);

    return Results.Created($"/trips/{trip.Id}", trip);
});

// 3. GET /trips/{id}
app.MapGet("/trips/{id:guid}", (Guid id) =>
{
    lock (dataLock)
    {
        var trip = trips.FirstOrDefault(t => t.Id == id);
        return trip is null
            ? Results.NotFound(new ApiError("TRIP_NOT_FOUND", "Khong tim thay chuyen xe."))
            : Results.Ok(trip);
    }
});

// 4. GET /users/{userId}/trips
app.MapGet("/users/{userId}/trips", (string userId) =>
{
    lock (dataLock)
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
    }
});

// 5. PATCH /trips/{id}/status - Cập nhật trạng thái thủ công và đẩy SignalR
app.MapPatch("/trips/{id:guid}/status", async (
    Guid id,
    UpdateTripStatusRequest request,
    IHubContext<TripHub> hubContext,
    ILogger<Program> logger) =>
{
    if (string.IsNullOrWhiteSpace(request.Status) || !validStatuses.Contains(request.Status.Trim()))
    {
        return Results.BadRequest(new ApiError(
            "INVALID_STATUS",
            "Trang thai phai la: Requested, Matched, InProgress, Completed hoac Cancelled."));
    }

    var newStatus = validStatuses.First(s => s.Equals(request.Status.Trim(), StringComparison.OrdinalIgnoreCase));
    var (updatedTrip, error) = TryUpdateTripStatus(id, newStatus, request.DriverId, trips, drivers, dataLock);

    if (error is not null)
    {
        return error.Code == "TRIP_NOT_FOUND"
            ? Results.NotFound(error)
            : Results.BadRequest(error);
    }

    logger.LogInformation("Trip {TripId} status updated to {Status} (Driver: {DriverId})",
        updatedTrip!.Id, updatedTrip.Status, updatedTrip.DriverId ?? "None");

    await NotifyTripStatusChangedAsync(updatedTrip, hubContext);
    return Results.Ok(updatedTrip);
});

// 6. POST /graphql - Điểm cuối GraphQL chọn trường linh hoạt cho máy khách
app.MapPost("/graphql", (GraphqlRequest request) =>
{
    GraphqlResponse response;
    lock (dataLock)
    {
        response = TripGraphqlExecutor.Execute(request.Query, trips, passengers, drivers);
    }

    return response.HasErrors
        ? Results.BadRequest(response)
        : Results.Ok(response);
});

// 7. POST /dispatch/estimate - REST biên ngoài gọi đồng bộ sang Dispatch.GrpcService (gRPC nội bộ)
app.MapPost("/dispatch/estimate", async (
    EstimateTripHttpRequest request,
    DispatchService.DispatchServiceClient dispatchClient,
    HttpContext httpContext,
    ILogger<Program> logger) =>
{
    try
    {
        var reply = await dispatchClient.EstimateTripAsync(
            new EstimateTripRequest
            {
                PickupLocation = request.PickupLocation ?? string.Empty,
                DropoffLocation = request.DropoffLocation ?? string.Empty
            },
            deadline: DateTime.UtcNow.AddSeconds(5),
            cancellationToken: httpContext.RequestAborted);

        return Results.Ok(new EstimateTripHttpResponse(
            reply.DistanceKm,
            reply.EstimatedFareVnd,
            reply.EtaMinutes,
            reply.Estimator));
    }
    catch (RpcException ex) when (ex.StatusCode == StatusCode.InvalidArgument)
    {
        return Results.BadRequest(new ApiError("INVALID_ESTIMATE_REQUEST", ex.Status.Detail));
    }
    catch (RpcException ex)
    {
        logger.LogError(ex, "gRPC EstimateTrip failed with status {StatusCode}", ex.StatusCode);
        return Results.Json(
            new ApiError("GRPC_DISPATCH_UNAVAILABLE", $"Loi goi dich vu gRPC ({ex.StatusCode}): {ex.Status.Detail}"),
            statusCode: StatusCodes.Status503ServiceUnavailable);
    }
});

// 8. POST /dispatch/jobs - Đưa công việc ghép tài xế vào hàng đợi RabbitMQ và trả về 202 Accepted
app.MapPost("/dispatch/jobs", async (
    CreateDispatchJobRequest request,
    RabbitMqDispatchPublisher publisher,
    ILogger<Program> logger,
    CancellationToken cancellationToken) =>
{
    if (string.IsNullOrWhiteSpace(request.UserId) ||
        string.IsNullOrWhiteSpace(request.PickupLocation) ||
        string.IsNullOrWhiteSpace(request.DropoffLocation))
    {
        return Results.BadRequest(new ApiError(
            "INVALID_DISPATCH_JOB",
            "Thieu ma hanh khach, diem don hoac diem den."));
    }

    TripDto trip;
    lock (dataLock)
    {
        var userExists = passengers.Any(p => p.Id == request.UserId.Trim());
        if (!userExists)
        {
            return Results.NotFound(new ApiError("USER_NOT_FOUND", "Khong tim thay hanh khach."));
        }

        var now = DateTimeOffset.UtcNow;
        trip = new TripDto(
            Id: Guid.NewGuid(),
            UserId: request.UserId.Trim(),
            DriverId: null,
            PickupLocation: request.PickupLocation.Trim(),
            DropoffLocation: request.DropoffLocation.Trim(),
            Status: "Processing",
            CreatedAt: now,
            UpdatedAt: now);

        trips.Add(trip);
    }

    var job = new DispatchJobMessage(
        TripId: trip.Id,
        UserId: trip.UserId,
        PickupLocation: trip.PickupLocation,
        DropoffLocation: trip.DropoffLocation,
        Priority: request.Priority <= 0 ? 1 : request.Priority,
        RequestedAt: trip.CreatedAt);

    try
    {
        await publisher.PublishAsync(job, cancellationToken);
    }
    catch (Exception ex)
    {
        lock (dataLock)
        {
            trips.RemoveAll(t => t.Id == trip.Id);
        }

        logger.LogError(ex, "Failed to publish dispatch job for Trip {TripId} to RabbitMQ", trip.Id);
        return Results.Json(
            new ApiError("RABBITMQ_UNAVAILABLE", "Khong the ket noi RabbitMQ de dua job vao hang doi."),
            statusCode: StatusCodes.Status503ServiceUnavailable);
    }

    logger.LogInformation(
        "Queued dispatch job for Trip {TripId} (Priority={Priority}) to {Queue}",
        trip.Id, job.Priority, MessagingNames.DispatchQueue);

    var statusUrl = $"/trips/{trip.Id}";
    return Results.Accepted(
        statusUrl,
        new DispatchJobAcceptedResponse(trip.Id, "Processing", statusUrl, MessagingNames.DispatchQueue));
});

// Ánh xạ SignalR Hub
app.MapHub<TripHub>("/hubs/trips");

app.Run();

// --- CÁC HÀM HỖ TRỢ MÔ PHỎNG ĐIỀU PHỐI VÀ ĐẨY SIGNALR ---

static async Task SimulateDispatchAsync(
    Guid tripId,
    List<TripDto> trips,
    List<DriverDto> drivers,
    object dataLock,
    DispatchService.DispatchServiceClient dispatchClient,
    IHubContext<TripHub> hubContext,
    ILogger logger)
{
    // Đợi 1.5s để client kịp gọi WatchTrip và mô phỏng thời gian tìm tài xế
    await Task.Delay(TimeSpan.FromSeconds(1.5));

    MatchDriverRequest? matchRequest;
    lock (dataLock)
    {
        var currentTrip = trips.FirstOrDefault(t => t.Id == tripId);
        if (currentTrip is null || currentTrip.Status != "Requested")
        {
            return;
        }

        matchRequest = new MatchDriverRequest
        {
            TripId = currentTrip.Id.ToString(),
            UserId = currentTrip.UserId,
            PickupLocation = currentTrip.PickupLocation,
            DropoffLocation = currentTrip.DropoffLocation
        };

        foreach (var driver in drivers.Where(d => d.IsAvailable))
        {
            matchRequest.AvailableDrivers.Add(new AvailableDriverInfo
            {
                DriverId = driver.Id,
                FullName = driver.FullName,
                LicensePlate = driver.LicensePlate
            });
        }
    }

    MatchDriverReply matchReply;
    try
    {
        matchReply = await dispatchClient.MatchDriverAsync(
            matchRequest,
            deadline: DateTime.UtcNow.AddSeconds(5));

        logger.LogInformation(
            "gRPC {Dispatcher} matched Trip {TripId} -> Driver {DriverId} ({Plate}), Fare={Fare} VND, ETA={Eta} min",
            matchReply.Dispatcher, tripId, matchReply.DriverId, matchReply.LicensePlate,
            matchReply.EstimatedFareVnd, matchReply.EtaMinutes);
    }
    catch (RpcException ex)
    {
        logger.LogWarning(ex,
            "gRPC MatchDriver failed for Trip {TripId} ({StatusCode}: {Detail}). Cancelling trip.",
            tripId, ex.StatusCode, ex.Status.Detail);
        await UpdateAndNotifyAsync(tripId, "Cancelled", null, trips, drivers, dataLock, hubContext, logger);
        return;
    }

    await UpdateAndNotifyAsync(tripId, "Matched", matchReply.DriverId, trips, drivers, dataLock, hubContext, logger);

    // Đợi 2s mô phỏng tài xế đón khách và bắt đầu chuyến
    await Task.Delay(TimeSpan.FromSeconds(2));
    await UpdateAndNotifyAsync(tripId, "InProgress", null, trips, drivers, dataLock, hubContext, logger);

    // Đợi 2s mô phỏng hoàn thành chuyến
    await Task.Delay(TimeSpan.FromSeconds(2));
    await UpdateAndNotifyAsync(tripId, "Completed", null, trips, drivers, dataLock, hubContext, logger);
}

static async Task UpdateAndNotifyAsync(
    Guid tripId,
    string status,
    string? requestedDriverId,
    List<TripDto> trips,
    List<DriverDto> drivers,
    object dataLock,
    IHubContext<TripHub> hubContext,
    ILogger logger)
{
    var (updatedTrip, error) = TryUpdateTripStatus(tripId, status, requestedDriverId, trips, drivers, dataLock);
    if (error is not null || updatedTrip is null)
    {
        logger.LogWarning("Skip status update {Status} for trip {TripId}: {Reason}", status, tripId, error?.Message);
        return;
    }

    logger.LogInformation("Pushing SignalR update: Trip {TripId} -> {Status} (Driver: {DriverId})",
        updatedTrip.Id, updatedTrip.Status, updatedTrip.DriverId ?? "None");

    await NotifyTripStatusChangedAsync(updatedTrip, hubContext);
}

static (TripDto? Trip, ApiError? Error) TryUpdateTripStatus(
    Guid tripId,
    string newStatus,
    string? requestedDriverId,
    List<TripDto> trips,
    List<DriverDto> drivers,
    object dataLock)
{
    lock (dataLock)
    {
        var tripIndex = trips.FindIndex(t => t.Id == tripId);
        if (tripIndex < 0)
        {
            return (null, new ApiError("TRIP_NOT_FOUND", "Khong tim thay chuyen xe."));
        }

        var currentTrip = trips[tripIndex];
        var assignedDriverId = currentTrip.DriverId;

        if (newStatus == "Matched" && assignedDriverId is null)
        {
            var driverIndex = string.IsNullOrWhiteSpace(requestedDriverId)
                ? drivers.FindIndex(d => d.IsAvailable)
                : drivers.FindIndex(d => d.Id == requestedDriverId.Trim() && d.IsAvailable);

            if (driverIndex < 0)
            {
                return (null, new ApiError("NO_DRIVER_AVAILABLE", "Hien khong co tai xe kha dung."));
            }

            drivers[driverIndex] = drivers[driverIndex] with { IsAvailable = false };
            assignedDriverId = drivers[driverIndex].Id;
        }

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
            DriverId = assignedDriverId,
            UpdatedAt = DateTimeOffset.UtcNow
        };

        trips[tripIndex] = updatedTrip;
        return (updatedTrip, null);
    }
}

static Task NotifyTripStatusChangedAsync(TripDto trip, IHubContext<TripHub> hubContext)
{
    var message = new TripStatusMessage(
        trip.Id,
        trip.DriverId,
        trip.Status,
        trip.UpdatedAt);

    return hubContext.Clients
        .Group(TripGroups.ForTrip(trip.Id))
        .SendAsync("TripStatusChanged", message);
}

// --- SIGNALR HUB & GROUP HELPER ---

sealed class TripHub : Hub
{
    public Task WatchTrip(string tripId)
    {
        return Groups.AddToGroupAsync(Context.ConnectionId, TripGroups.ForTrip(tripId));
    }
}

static class TripGroups
{
    public static string ForTrip(Guid tripId) => ForTrip(tripId.ToString());
    public static string ForTrip(string tripId) => $"trip:{tripId}";
}

// --- DTOs ---

record PassengerDto(string Id, string FullName);
record DriverDto(string Id, string FullName, string LicensePlate, bool IsAvailable);
record CreateTripRequest(string UserId, string PickupLocation, string DropoffLocation);
record EstimateTripHttpRequest(string? PickupLocation, string? DropoffLocation);
record EstimateTripHttpResponse(double DistanceKm, int EstimatedFareVnd, int EtaMinutes, string Estimator);
record UpdateTripStatusRequest(string Status, string? DriverId = null);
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