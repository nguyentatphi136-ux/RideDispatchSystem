var builder = WebApplication.CreateBuilder(args);

builder.Services.AddSignalR();
builder.Services.AddSingleton<NotificationStore>();
builder.Services.AddHostedService<RabbitMqTripMatchedSubscriber>();

var app = builder.Build();

app.MapGet("/", () => Results.Ok(new
{
    service = "Notification.Api",
    status = "running",
    signalrHub = "/hubs/notifications"
}));

app.MapGet("/api/trips/{tripId:guid}/notifications", (Guid tripId, NotificationStore store) =>
{
    var notification = store.Get(tripId);
    return notification is null
        ? Results.NotFound()
        : Results.Ok(notification);
});

app.MapHub<TripNotificationHub>("/hubs/notifications");

app.Run();
