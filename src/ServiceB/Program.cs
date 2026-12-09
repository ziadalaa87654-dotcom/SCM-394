using Microsoft.AspNetCore.Server.Kestrel.Core;
using Scm4394.ServiceB.Services;
using Scm4394.ServiceB.Store;
using Scm4394.Shared;

var builder = WebApplication.CreateBuilder(args);

var grpcPort = int.TryParse(Environment.GetEnvironmentVariable("GRPC_PORT"), out var parsedPort)
    ? parsedPort
    : 50051;

builder.WebHost.ConfigureKestrel(options =>
{
    options.ListenAnyIP(grpcPort, listenOptions =>
    {
        listenOptions.Protocols = HttpProtocols.Http2;
    });
});

var config = AssignmentConfig.Load();
builder.Services.AddSingleton(config);
builder.Services.AddSingleton<SeatCapacityStore>();
builder.Services.AddGrpc();

var app = builder.Build();

app.MapGrpcService<SeatCapacityGrpcService>();
app.MapGet("/", () => $"Service B (Seat Capacity gRPC) - Assignment {config.AssignmentNumber} ({config.Project})");

app.Run();

namespace Scm4394.ServiceB
{
    public sealed class ServiceBEntryPoint { }
}
