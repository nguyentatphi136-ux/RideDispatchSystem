using System.Text;
using System.Text.Json;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using RideDispatch.Contracts;

var rabbitMqHostName = Environment.GetEnvironmentVariable("RabbitMq__HostName")
    ?? Environment.GetEnvironmentVariable("RabbitMQ__HostName")
    ?? "localhost";

var factory = new ConnectionFactory
{
    HostName = rabbitMqHostName,
    AutomaticRecoveryEnabled = true,
    NetworkRecoveryInterval = TimeSpan.FromSeconds(10)
};

await using var connection = await factory.CreateConnectionAsync();
await using var channel = await connection.CreateChannelAsync();

await channel.QueueDeclareAsync(
    queue: MessagingNames.DispatchQueue,
    durable: true,
    exclusive: false,
    autoDelete: false,
    arguments: null);

await channel.ExchangeDeclareAsync(
    exchange: MessagingNames.TripEventsExchange,
    type: ExchangeType.Topic,
    durable: true,
    autoDelete: false,
    arguments: null);

// Giới hạn mỗi worker chỉ nhận 1 job chưa ACK tại một thời điểm (cạnh tranh công bằng)
await channel.BasicQosAsync(prefetchSize: 0, prefetchCount: 1, global: false);

var consumer = new AsyncEventingBasicConsumer(channel);
consumer.ReceivedAsync += async (_, eventArgs) =>
{
    DispatchJobMessage? job;
    try
    {
        var json = Encoding.UTF8.GetString(eventArgs.Body.Span);
        job = JsonSerializer.Deserialize<DispatchJobMessage>(json);
    }
    catch (JsonException)
    {
        job = null;
    }

    if (job is null ||
        job.TripId == Guid.Empty ||
        string.IsNullOrWhiteSpace(job.PickupLocation) ||
        string.IsNullOrWhiteSpace(job.DropoffLocation))
    {
        Console.WriteLine($"[pid={Environment.ProcessId}] Tu choi thong diep hong (requeue=false).");
        await channel.BasicNackAsync(eventArgs.DeliveryTag, multiple: false, requeue: false);
        return;
    }

    Console.WriteLine(
        $"[pid={Environment.ProcessId}] Nhan job Trip={job.TripId} | User={job.UserId} | " +
        $"Priority={job.Priority} | Redelivered={eventArgs.Redelivered} | " +
        $"{job.PickupLocation} -> {job.DropoffLocation}");

    // Mô phỏng thời gian tìm và ghép tài xế ở tiến trình nền
    var processingDelayMs = job.Priority >= 2 ? 1000 : 2000;
    await Task.Delay(processingDelayMs);

    var (driverId, driverName, licensePlate) = SelectDriver(job.Priority);
    var (estimatedFareVnd, etaMinutes) = CalculateEstimate(job.PickupLocation, job.DropoffLocation);

    var matchedEvent = new TripMatchedEvent(
        EventId: Guid.NewGuid().ToString("N"),
        EventType: MessagingNames.TripMatchedRoutingKey,
        Version: "1.0",
        TripId: job.TripId,
        UserId: job.UserId,
        DriverId: driverId,
        DriverName: driverName,
        LicensePlate: licensePlate,
        EstimatedFareVnd: estimatedFareVnd,
        EtaMinutes: etaMinutes,
        Status: "Matched",
        MatchedAt: DateTimeOffset.UtcNow);

    // Phát sự kiện lên Topic Exchange trước khi ACK job để tránh mất sự kiện khi gặp lỗi giữa chừng
    await PublishTripMatchedEventAsync(channel, matchedEvent);

    Console.WriteLine(
        $"[pid={Environment.ProcessId}] Hoan tat ghep Trip={job.TripId} -> Tai xe={driverId} ({licensePlate}). " +
        $"Da phat event {MessagingNames.TripMatchedRoutingKey} (EventId={matchedEvent.EventId}).");

    await channel.BasicAckAsync(eventArgs.DeliveryTag, multiple: false);
};

await channel.BasicConsumeAsync(
    queue: MessagingNames.DispatchQueue,
    autoAck: false,
    consumer: consumer);

Console.WriteLine(
    $"[pid={Environment.ProcessId}] Matching.Worker dang lang nghe '{MessagingNames.DispatchQueue}' " +
    $"va se phat event len exchange '{MessagingNames.TripEventsExchange}' tai '{rabbitMqHostName}'.");
Console.WriteLine("Nhan Ctrl+C de dung worker.");

await Task.Delay(Timeout.InfiniteTimeSpan);

static async Task PublishTripMatchedEventAsync(IChannel channel, TripMatchedEvent matchedEvent)
{
    var body = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(matchedEvent));
    var properties = new BasicProperties
    {
        ContentType = "application/json",
        MessageId = matchedEvent.EventId,
        Type = nameof(TripMatchedEvent),
        Persistent = true
    };

    await channel.BasicPublishAsync(
        exchange: MessagingNames.TripEventsExchange,
        routingKey: MessagingNames.TripMatchedRoutingKey,
        mandatory: false,
        basicProperties: properties,
        body: body);
}

static (string DriverId, string DriverName, string LicensePlate) SelectDriver(int priority) =>
    priority >= 2
        ? ("D002", "Tai xe Hung (Uu tien)", "20A-678.90")
        : ("D001", "Tai xe Minh", "20A-123.45");

static (int EstimatedFareVnd, int EtaMinutes) CalculateEstimate(string pickupLocation, string dropoffLocation)
{
    var seed = pickupLocation.Trim().Length + dropoffLocation.Trim().Length;
    var distanceKm = Math.Round(2.0 + (seed % 12) * 0.7, 1);
    var estimatedFareVnd = 12000 + (int)(distanceKm * 11000);
    var etaMinutes = Math.Max(3, (int)Math.Ceiling(distanceKm * 2.2));
    return (estimatedFareVnd, etaMinutes);
}
