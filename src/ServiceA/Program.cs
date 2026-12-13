using System.Reflection;
using System.Text.Json.Serialization;
using CoreWCF;
using CoreWCF.Channels;
using CoreWCF.Configuration;
using CoreWCF.Description;
using Grpc.Net.Client;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.OpenApi.Models;
using Scm4394.Capacity.V1;
using Scm4394.ServiceA.Clients;
using Scm4394.ServiceA.Security;
using Scm4394.ServiceA.Soap;
using Scm4394.ServiceA.Store;
using Scm4394.ServiceA.Swagger;
using Scm4394.ServiceA.WebSockets;
using Scm4394.Shared;

var builder = WebApplication.CreateBuilder(args);

var restPort = int.TryParse(Environment.GetEnvironmentVariable("REST_PORT"), out var parsedPort)
    ? parsedPort
    : 8000;

builder.WebHost.ConfigureKestrel(options =>
{
    options.AllowSynchronousIO = true;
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

// Task 4: WebSocket subscription manager & handler
builder.Services.AddSingleton<WebSocketSubscriptionManager>();
builder.Services.AddSingleton<IEnrolmentEventNotifier>(sp => sp.GetRequiredService<WebSocketSubscriptionManager>());
builder.Services.AddSingleton<EnrolmentWebSocketHandler>();

// Task 3: CoreWCF SOAP 1.1 & WSDL metadata
builder.Services.AddServiceModelServices();
builder.Services.AddServiceModelMetadata();
builder.Services.AddSingleton<IServiceBehavior, UseRequestHeadersForMetadataAddressBehavior>();
builder.Services.AddTransient<SeatAvailabilitySoapService>();

// Task 5: JWT Bearer authentication & role-based access control (resolved via DI so runtime/test overrides apply)
builder.Services.AddSingleton(sp =>
    JwtRuntimeSettings.Load(
        sp.GetRequiredService<IConfiguration>(),
        sp.GetRequiredService<IHostEnvironment>()));

builder.Services
    .AddAuthentication(options =>
    {
        options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
        options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
    })
    .AddJwtBearer();

builder.Services
    .AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
    .Configure<JwtRuntimeSettings>((options, jwtSettings) =>
    {
        options.MapInboundClaims = false;
        options.TokenValidationParameters = jwtSettings.CreateValidationParameters();
        options.Events = new JwtBearerEvents
        {
            OnMessageReceived = context =>
            {
                var accessToken = context.Request.Query["access_token"];
                if (!string.IsNullOrWhiteSpace(accessToken) &&
                    context.HttpContext.Request.Path.StartsWithSegments("/ws"))
                {
                    context.Token = accessToken;
                }
                return Task.CompletedTask;
            }
        };
    });

builder.Services.AddAuthorization();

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

    options.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Name = "Authorization",
        Type = SecuritySchemeType.Http,
        Scheme = "bearer",
        BearerFormat = "JWT",
        In = ParameterLocation.Header,
        Description = "Supply a signed JWT access token. PUT, DELETE and /api/reset require role 'admin'."
    });

    options.AddSecurityRequirement(new OpenApiSecurityRequirement
    {
        {
            new OpenApiSecurityScheme
            {
                Reference = new OpenApiReference
                {
                    Type = ReferenceType.SecurityScheme,
                    Id = "Bearer"
                }
            },
            Array.Empty<string>()
        }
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

var jwtSettings = app.Services.GetRequiredService<JwtRuntimeSettings>();
if (jwtSettings.UsedEphemeralKey)
{
    app.Logger.LogWarning(
        "JWT_SIGNING_KEY was not provided at runtime; generated an ephemeral in-memory HS256 key. " +
        "Set JWT_SIGNING_KEY before starting Service A to validate externally minted tokens.");
}

app.UseSwagger();
app.UseSwaggerUI();

app.UseRouting();

app.UseAuthentication();

// Keep SOAP internal (Task 5b) by mounting CoreWCF before ASP.NET Core UseAuthorization().
app.UseServiceModel(serviceBuilder =>
{
    serviceBuilder.AddService<SeatAvailabilitySoapService>(serviceOptions =>
    {
        serviceOptions.BaseAddresses.Clear();
        serviceOptions.BaseAddresses.Add(new Uri($"http://localhost:{restPort}"));
    });

    serviceBuilder.AddServiceEndpoint<SeatAvailabilitySoapService, ISeatAvailabilitySoapService>(
        new BasicHttpBinding(BasicHttpSecurityMode.None),
        "/soap/availability");
});

var serviceMetadataBehavior = app.Services.GetRequiredService<ServiceMetadataBehavior>();
serviceMetadataBehavior.HttpGetEnabled = true;

app.UseAuthorization();

app.UseWebSockets(new WebSocketOptions
{
    KeepAliveInterval = TimeSpan.FromSeconds(30)
});

app.MapControllers();

app.MapGet("/ws/enrolments", (HttpContext context, EnrolmentWebSocketHandler handler) =>
        handler.HandleAsync(context))
    .RequireAuthorization();

app.Run();

namespace Scm4394.ServiceA
{
    public sealed class ServiceAEntryPoint { }
}
