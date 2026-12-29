using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.SignalR;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using RideDispatch.Contracts;

/// <summary>
/// Subscriber nền lắng nghe sự kiện trip.matched từ Topic Exchange của RabbitMQ,
/// khử trùng lặp theo EventId, lưu kho thông báo và đẩy realtime qua SignalR.
/// </summary>
public sealed class RabbitMqTripMatchedSubscriber(
    IConfiguration configuration,
    NotificationStore store,
    IHubContext<TripNotificationHub> hubContext,
    ILogger<RabbitMqTripMatchedSubscriber> logger) : BackgroundService
{
    private readonly string _hostName = configuration["RabbitMq:HostName"] ?? "localhost";
    private readonly ConcurrentDictionary<string, byte> _processedEventIds = new(StringComparer.Ordinal);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var factory = new ConnectionFactory
        {
            HostName = _hostName,
            AutomaticRecoveryEnabled = true,
            NetworkRecoveryInterval = TimeSpan.FromSeconds(10)
        };

        await using var connection = await factory.CreateConnectionAsync(stoppingToken);
        await using var channel = await connection.CreateChannelAsync(cancellationToken: stoppingToken);

        await channel.ExchangeDeclareAsync(
            exchange: MessagingNames.TripEventsExchange,
            type: ExchangeType.Topic,
            durable: true,
            autoDelete: false,
            arguments: null,
            cancellationToken: stoppingToken);

        await channel.QueueDeclareAsync(
            queue: MessagingNames.NotificationQueue,
            durable: true,
            exclusive: false,
            autoDelete: false,
            arguments: null,
            cancellationToken: stoppingToken);

        await channel.QueueBindAsync(
            queue: MessagingNames.NotificationQueue,
            exchange: MessagingNames.TripEventsExchange,
            routingKey: MessagingNames.TripMatchedRoutingKey,
            arguments: null,
            cancellationToken: stoppingToken);

        var consumer = new AsyncEventingBasicConsumer(channel);
        consumer.ReceivedAsync += async (_, eventArgs) =>
        {
            TripMatchedEvent? matchedEvent;
            try
            {
                var json = Encoding.UTF8.GetString(eventArgs.Body.Span);
                matchedEvent = JsonSerializer.Deserialize<TripMatchedEvent>(json);
            }
            catch (JsonException)
            {
                matchedEvent = null;
            }

            if (matchedEvent is null ||
                string.IsNullOrWhiteSpace(matchedEvent.EventId) ||
                matchedEvent.TripId == Guid.Empty)
            {
                await channel.BasicNackAsync(
                    eventArgs.DeliveryTag,
                    multiple: false,
                    requeue: false,
                    cancellationToken: stoppingToken);
                return;
            }

            if (!_processedEventIds.TryAdd(matchedEvent.EventId, 0))
            {
                logger.LogInformation("Bo qua su kien trung lap EventId={EventId}", matchedEvent.EventId);
                await channel.BasicAckAsync(
                    eventArgs.DeliveryTag,
                    multiple: false,
                    cancellationToken: stoppingToken);
                return;
            }

            var notification = store.Save(matchedEvent);

            await hubContext.Clients
                .Group(NotificationGroups.ForTrip(matchedEvent.TripId))
                .SendAsync("TripMatched", notification, stoppingToken);

            logger.LogInformation(
                "Da nhan su kien {EventType} (EventId={EventId}) va day SignalR cho Trip {TripId} -> Driver {DriverId}",
                matchedEvent.EventType, matchedEvent.EventId, matchedEvent.TripId, matchedEvent.DriverId);

            await channel.BasicAckAsync(
                eventArgs.DeliveryTag,
                multiple: false,
                cancellationToken: stoppingToken);
        };

        await channel.BasicConsumeAsync(
            queue: MessagingNames.NotificationQueue,
            autoAck: false,
            consumer: consumer,
            cancellationToken: stoppingToken);

        logger.LogInformation(
            "Notification.Api dang lang nghe su kien '{RoutingKey}' tu exchange '{Exchange}' tren queue '{Queue}'.",
            MessagingNames.TripMatchedRoutingKey,
            MessagingNames.TripEventsExchange,
            MessagingNames.NotificationQueue);

        try
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, stoppingToken);
        }
        catch (OperationCanceledException)
        {
            // Dừng dịch vụ nền bình thường khi ứng dụng shutdown
        }
    }
}
