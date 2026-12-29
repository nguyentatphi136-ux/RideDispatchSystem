using Dispatch.GrpcService.Services;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddGrpc();

var app = builder.Build();

app.MapGrpcService<DispatchGrpcService>();
app.MapGet("/", () => "Dispatch.GrpcService dang chay qua HTTP/2.");

app.Run();
