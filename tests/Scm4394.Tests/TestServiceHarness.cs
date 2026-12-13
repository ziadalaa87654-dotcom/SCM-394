using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Grpc.Net.Client;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.IdentityModel.Tokens;
using Scm4394.Capacity.V1;
using Scm4394.ServiceA;
using Scm4394.ServiceA.Security;
using Scm4394.ServiceB;

namespace Scm4394.Tests;

internal sealed class TestServiceHarness : IDisposable
{
    public string SigningKey { get; }
    public WebApplicationFactory<ServiceBEntryPoint> ServiceBFactory { get; }
    public WebApplicationFactory<ServiceAEntryPoint> ServiceAFactory { get; }
    public HttpClient Client { get; }

    public TestServiceHarness()
    {
        SigningKey = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

        ServiceBFactory = new WebApplicationFactory<ServiceBEntryPoint>();
        var grpcHandler = new ResponseVersionHandler(ServiceBFactory.Server.CreateHandler());
        var grpcChannel = GrpcChannel.ForAddress("http://localhost", new GrpcChannelOptions
        {
            HttpHandler = grpcHandler
        });

        ServiceAFactory = new WebApplicationFactory<ServiceAEntryPoint>()
            .WithWebHostBuilder(builder =>
            {
                ConfigureTestJwt(builder, SigningKey);

                builder.ConfigureTestServices(services =>
                {
                    services.RemoveAll<GrpcChannel>();
                    services.RemoveAll<SeatCapacityService.SeatCapacityServiceClient>();
                    services.AddSingleton(grpcChannel);
                    services.AddSingleton(new SeatCapacityService.SeatCapacityServiceClient(grpcChannel));
                });
            });

        ServiceAFactory.Server.AllowSynchronousIO = true;
        Client = ServiceAFactory.CreateClient();
    }

    public string MintToken(
        string role = "user",
        string subject = "test-user",
        string? issuer = null,
        string? audience = null,
        string? signingKeyOverride = null,
        TimeSpan? lifetime = null) =>
        MintJwtToken(
            signingKeyOverride ?? SigningKey,
            role,
            subject,
            issuer ?? JwtRuntimeSettings.DefaultIssuer,
            audience ?? JwtRuntimeSettings.DefaultAudience,
            lifetime ?? TimeSpan.FromMinutes(15));

    public static string MintJwtToken(
        string signingKey,
        string role = "user",
        string subject = "test-user",
        string issuer = JwtRuntimeSettings.DefaultIssuer,
        string audience = JwtRuntimeSettings.DefaultAudience,
        TimeSpan? lifetime = null)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var ttl = lifetime ?? TimeSpan.FromMinutes(15);
        var exp = now + (long)ttl.TotalSeconds;

        var header = Base64UrlEncode(Encoding.UTF8.GetBytes("{\"alg\":\"HS256\",\"typ\":\"JWT\"}"));
        var payloadJson = JsonSerializer.Serialize(new
        {
            sub = subject,
            role,
            iss = issuer,
            aud = audience,
            iat = now,
            nbf = Math.Min(now - 5, exp - 5),
            exp
        });
        var payload = Base64UrlEncode(Encoding.UTF8.GetBytes(payloadJson));
        var signingInput = $"{header}.{payload}";

        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(signingKey));
        var signature = Base64UrlEncode(hmac.ComputeHash(Encoding.UTF8.GetBytes(signingInput)));
        return $"{signingInput}.{signature}";
    }

    public static void ConfigureTestJwt(IWebHostBuilder builder, string signingKey)
    {
        builder.ConfigureTestServices(services =>
        {
            services.PostConfigure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, o =>
            {
                o.TokenValidationParameters.IssuerSigningKey =
                    new SymmetricSecurityKey(Encoding.UTF8.GetBytes(signingKey));
                o.TokenValidationParameters.ValidIssuer = JwtRuntimeSettings.DefaultIssuer;
                o.TokenValidationParameters.ValidAudience = JwtRuntimeSettings.DefaultAudience;
            });
        });
    }

    public HttpRequestMessage CreateAuthorizedRequest(HttpMethod method, string uri, string token, object? body = null)
    {
        var req = new HttpRequestMessage(method, uri);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null)
        {
            req.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        }
        return req;
    }

    private static string Base64UrlEncode(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public void Dispose()
    {
        Client.Dispose();
        ServiceAFactory.Dispose();
        ServiceBFactory.Dispose();
    }
}
