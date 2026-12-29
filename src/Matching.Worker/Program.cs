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

    var assignedDriver = SelectDriver(job.Priority);
    Console.WriteLine(
        $"[pid={Environment.ProcessId}] Hoan tat ghep Trip={job.TripId} -> Tai xe={assignedDriver}");

    await channel.BasicAckAsync(eventArgs.DeliveryTag, multiple: false);
};

await channel.BasicConsumeAsync(
    queue: MessagingNames.DispatchQueue,
    autoAck: false,
    consumer: consumer);

Console.WriteLine(
    $"[pid={Environment.ProcessId}] Matching.Worker dang lang nghe hang doi '{MessagingNames.DispatchQueue}' tai '{rabbitMqHostName}'.");
Console.WriteLine("Nhan Ctrl+C de dung worker.");

await Task.Delay(Timeout.InfiniteTimeSpan);

static string SelectDriver(int priority) => priority >= 2 ? "D002 (Uu tien)" : "D001";
