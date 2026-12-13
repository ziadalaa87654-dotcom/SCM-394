using System.Net;
using System.Net.WebSockets;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Scm4394.ServiceA;
using Xunit;

namespace Scm4394.Tests;

public sealed class Task5SecurityTests
{
    [Fact]
    public async Task RestEndpoints_ValidateSignatureExpiryIssuerAndAudience()
    {
        using var harness = new TestServiceHarness();

        // Missing token -> 401
        using var noTokenResp = await harness.Client.GetAsync("/api/courses");
        Assert.Equal(HttpStatusCode.Unauthorized, noTokenResp.StatusCode);

        // Invalid signature -> 401
        var badSig = harness.MintToken(signingKeyOverride: "invalid-signing-key-with-sufficient-length-32bytes");
        using var badSigReq = harness.CreateAuthorizedRequest(HttpMethod.Get, "/api/courses", badSig);
        using var badSigResp = await harness.Client.SendAsync(badSigReq);
        Assert.Equal(HttpStatusCode.Unauthorized, badSigResp.StatusCode);

        // Expired token -> 401
        var expired = harness.MintToken(lifetime: TimeSpan.FromSeconds(-30));
        using var expiredReq = harness.CreateAuthorizedRequest(HttpMethod.Get, "/api/courses", expired);
        using var expiredResp = await harness.Client.SendAsync(expiredReq);
        Assert.Equal(HttpStatusCode.Unauthorized, expiredResp.StatusCode);

        // Wrong issuer -> 401
        var wrongIssuer = harness.MintToken(issuer: "unexpected-issuer");
        using var wrongIssuerReq = harness.CreateAuthorizedRequest(HttpMethod.Get, "/api/courses", wrongIssuer);
        using var wrongIssuerResp = await harness.Client.SendAsync(wrongIssuerReq);
        Assert.Equal(HttpStatusCode.Unauthorized, wrongIssuerResp.StatusCode);

        // Wrong audience -> 401
        var wrongAudience = harness.MintToken(audience: "unexpected-audience");
        using var wrongAudReq = harness.CreateAuthorizedRequest(HttpMethod.Get, "/api/courses", wrongAudience);
        using var wrongAudResp = await harness.Client.SendAsync(wrongAudReq);
        Assert.Equal(HttpStatusCode.Unauthorized, wrongAudResp.StatusCode);

        // Valid token -> 200
        var validUser = harness.MintToken(role: "user");
        using var validReq = harness.CreateAuthorizedRequest(HttpMethod.Get, "/api/courses", validUser);
        using var validResp = await harness.Client.SendAsync(validReq);
        Assert.Equal(HttpStatusCode.OK, validResp.StatusCode);
    }

    [Fact]
    public async Task PutAndDelete_Return403ForNonAdmin_AndSucceedForAdmin()
    {
        using var harness = new TestServiceHarness();
        var userToken = harness.MintToken(role: "user", subject: "student-1");
        var adminToken = harness.MintToken(role: "admin", subject: "admin-1");

        // Non-admin user can create an enrolment
        using var createReq = harness.CreateAuthorizedRequest(
            HttpMethod.Post,
            "/api/enrolments",
            userToken,
            new { team_id = "sec-team", course_id = "4394-R2", seats = 2 });
        using var createResp = await harness.Client.SendAsync(createReq);
        Assert.Equal(HttpStatusCode.Created, createResp.StatusCode);

        var enrolmentId = JsonDocument.Parse(await createResp.Content.ReadAsStringAsync())
            .RootElement.GetProperty("id").GetString()!;

        // Non-admin PUT -> 403 Forbidden
        using var userPutReq = harness.CreateAuthorizedRequest(
            HttpMethod.Put,
            $"/api/enrolments/{enrolmentId}",
            userToken,
            new { team_id = "sec-team", course_id = "4394-R2", seats = 4 });
        using var userPutResp = await harness.Client.SendAsync(userPutReq);
        Assert.Equal(HttpStatusCode.Forbidden, userPutResp.StatusCode);

        // Non-admin DELETE -> 403 Forbidden
        using var userDeleteReq = harness.CreateAuthorizedRequest(
            HttpMethod.Delete,
            $"/api/enrolments/{enrolmentId}",
            userToken);
        using var userDeleteResp = await harness.Client.SendAsync(userDeleteReq);
        Assert.Equal(HttpStatusCode.Forbidden, userDeleteResp.StatusCode);

        // Non-admin /api/reset -> 403 Forbidden
        using var userResetReq = harness.CreateAuthorizedRequest(HttpMethod.Post, "/api/reset", userToken);
        using var userResetResp = await harness.Client.SendAsync(userResetReq);
        Assert.Equal(HttpStatusCode.Forbidden, userResetResp.StatusCode);

        // Admin PUT -> 200 OK
        using var adminPutReq = harness.CreateAuthorizedRequest(
            HttpMethod.Put,
            $"/api/enrolments/{enrolmentId}",
            adminToken,
            new { team_id = "sec-team", course_id = "4394-R2", seats = 4 });
        using var adminPutResp = await harness.Client.SendAsync(adminPutReq);
        Assert.Equal(HttpStatusCode.OK, adminPutResp.StatusCode);

        // Admin DELETE -> 200 OK
        using var adminDeleteReq = harness.CreateAuthorizedRequest(
            HttpMethod.Delete,
            $"/api/enrolments/{enrolmentId}",
            adminToken);
        using var adminDeleteResp = await harness.Client.SendAsync(adminDeleteReq);
        Assert.Equal(HttpStatusCode.OK, adminDeleteResp.StatusCode);
    }

    [Fact]
    public async Task WebSocketHandshake_RequiresValidJwt_ViaHeaderOrQueryString()
    {
        using var harness = new TestServiceHarness();

        // Missing token -> 401 before upgrade
        using var missingResp = await harness.Client.GetAsync("/ws/enrolments");
        Assert.Equal(HttpStatusCode.Unauthorized, missingResp.StatusCode);

        var wsClientMissing = harness.ServiceAFactory.Server.CreateWebSocketClient();
        await Assert.ThrowsAnyAsync<Exception>(() =>
            wsClientMissing.ConnectAsync(
                new Uri(harness.ServiceAFactory.Server.BaseAddress, "ws/enrolments"),
                CancellationToken.None));

        // Invalid signature -> 401 before upgrade
        var badSig = harness.MintToken(signingKeyOverride: "wrong-signing-key-with-at-least-32-characters!!");
        using var badSigReq = harness.CreateAuthorizedRequest(HttpMethod.Get, "/ws/enrolments", badSig);
        using var badSigResp = await harness.Client.SendAsync(badSigReq);
        Assert.Equal(HttpStatusCode.Unauthorized, badSigResp.StatusCode);

        // Expired token -> 401 before upgrade
        var expired = harness.MintToken(lifetime: TimeSpan.FromMinutes(-5));
        using var expiredReq = harness.CreateAuthorizedRequest(HttpMethod.Get, "/ws/enrolments", expired);
        using var expiredResp = await harness.Client.SendAsync(expiredReq);
        Assert.Equal(HttpStatusCode.Unauthorized, expiredResp.StatusCode);

        // Valid token via Authorization header -> connected
        var validToken = harness.MintToken(role: "user");
        var wsClientHeader = harness.ServiceAFactory.Server.CreateWebSocketClient();
        wsClientHeader.ConfigureRequest = req =>
            req.Headers.Authorization = $"Bearer {validToken}";
        using var wsHeader = await wsClientHeader.ConnectAsync(
            new Uri(harness.ServiceAFactory.Server.BaseAddress, "ws/enrolments"),
            CancellationToken.None);
        Assert.Equal(WebSocketState.Open, wsHeader.State);
        await wsHeader.CloseAsync(WebSocketCloseStatus.NormalClosure, "OK", CancellationToken.None);

        // Valid token via ?access_token= query string -> connected
        var wsClientQuery = harness.ServiceAFactory.Server.CreateWebSocketClient();
        using var wsQuery = await wsClientQuery.ConnectAsync(
            new Uri(harness.ServiceAFactory.Server.BaseAddress, $"ws/enrolments?access_token={Uri.EscapeDataString(validToken)}"),
            CancellationToken.None);
        Assert.Equal(WebSocketState.Open, wsQuery.State);
        await wsQuery.CloseAsync(WebSocketCloseStatus.NormalClosure, "OK", CancellationToken.None);
    }

    [Fact]
    public void ProductionMode_WithoutJwtSigningKey_FailsFast()
    {
        var previousEnvKey = Environment.GetEnvironmentVariable("JWT_SIGNING_KEY");
        Environment.SetEnvironmentVariable("JWT_SIGNING_KEY", null);
        try
        {
            using var factory = new WebApplicationFactory<ServiceAEntryPoint>()
                .WithWebHostBuilder(b =>
                {
                    b.UseEnvironment("Production");
                    b.UseSetting("Jwt:SigningKey", "");
                });

            var ex = Assert.Throws<InvalidOperationException>(() => factory.CreateClient());
            Assert.Contains("JWT_SIGNING_KEY", ex.Message);
        }
        finally
        {
            Environment.SetEnvironmentVariable("JWT_SIGNING_KEY", previousEnvKey);
        }
    }
}
