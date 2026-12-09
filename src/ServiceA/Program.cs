using System.Reflection;
using System.Text.Json.Serialization;
using Grpc.Net.Client;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.OpenApi.Models;
using Scm4394.Capacity.V1;
using Scm4394.ServiceA.Clients;
using Scm4394.ServiceA.Store;
using Scm4394.ServiceA.Swagger;
using Scm4394.Shared;

var builder = WebApplication.CreateBuilder(args);

var restPort = int.TryParse(Environment.GetEnvironmentVariable("REST_PORT"), out var parsedPort)
    ? parsedPort
    : 8000;

builder.WebHost.ConfigureKestrel(options =>
{
    options.ListenAnyIP(restPort, listenOptions =>
    {
        listenOptions.Protocols = HttpProtocols.Http1;
    });
});

var config = AssignmentConfig.Load();
builder.Services.AddSingleton(config);
builder.Services.AddSingleton<EnrolmentStore>();

var grpcTarget = Environment.GetEnvironmentVariable("GRPC_TARGET")
    ?? builder.Configuration["GrpcTarget"]
    ?? "http://localhost:50051";

builder.Services.AddSingleton(_ => GrpcChannel.ForAddress(grpcTarget));
builder.Services.AddSingleton(sp =>
    new SeatCapacityService.SeatCapacityServiceClient(sp.GetRequiredService<GrpcChannel>()));
builder.Services.AddSingleton<ISeatCapacityClient, SeatCapacityGrpcClient>();

builder.Services.AddControllers()
    .AddJsonOptions(options =>
    {
        options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter());
    });

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "Training Enrolment Service (Service A)",
        Version = "v1",
        Description =
            $"Assignment {config.AssignmentNumber} (Student {config.StudentId}) — {config.Project}. " +
            $"Business rule: {config.BusinessRules.MaxActiveEnrolmentsPerTeamPerCourse} active enrolment per team per course; " +
            $"maximum {config.BusinessRules.MaxSeatsPerEnrolment} seats per enrolment."
    });

    options.SchemaFilter<ExampleSchemaFilter>();

    var xmlFile = $"{Assembly.GetExecutingAssembly().GetName().Name}.xml";
    var xmlPath = Path.Combine(AppContext.BaseDirectory, xmlFile);
    if (File.Exists(xmlPath))
    {
        options.IncludeXmlComments(xmlPath);
    }
});

var app = builder.Build();

app.UseSwagger();
app.UseSwaggerUI();

app.MapControllers();

app.Run();

namespace Scm4394.ServiceA
{
    public sealed class ServiceAEntryPoint { }
}
