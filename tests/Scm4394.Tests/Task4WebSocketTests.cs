using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Xunit;

namespace Scm4394.Tests;

public sealed class Task4WebSocketTests
{
    private static async Task SendTextAsync(WebSocket ws, string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        await ws.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, endOfMessage: true, CancellationToken.None);
    }

    private static async Task<JsonDocument> ReceiveJsonAsync(WebSocket ws)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var buffer = new byte[4096];
        using var ms = new MemoryStream();
        WebSocketReceiveResult result;
        do
        {
            result = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), cts.Token);
            ms.Write(buffer, 0, result.Count);
        }
        while (!result.EndOfMessage);

        return JsonDocument.Parse(ms.ToArray());
    }

    [Fact]
    public async Task WebSocket_ValidatesSubscription_AndEmitsCreateUpdateCancelOnSameConnection()
    {
        using var harness = new TestServiceHarness();
        var userToken = harness.MintToken(role: "user");
        var adminToken = harness.MintToken(role: "admin");

        var wsClient = harness.ServiceAFactory.Server.CreateWebSocketClient();
        wsClient.ConfigureRequest = req =>
            req.Headers.Authorization = $"Bearer {userToken}";

        using var ws = await wsClient.ConnectAsync(
            new Uri(harness.ServiceAFactory.Server.BaseAddress, "ws/enrolments"),
            CancellationToken.None);

        // 1. Invalid JSON -> validation error, connection remains open
        await SendTextAsync(ws, "{not-valid-json");
        using (var errDoc = await ReceiveJsonAsync(ws))
        {
            Assert.Equal("error", errDoc.RootElement.GetProperty("type").GetString());
            Assert.Equal("INVALID_JSON", errDoc.RootElement.GetProperty("code").GetString());
        }

        // 2. Unknown resource -> validation error, connection remains open
        await SendTextAsync(ws, "{\"action\":\"subscribe\",\"resource_id\":\"NO-SUCH-COURSE\"}");
        using (var unknownDoc = await ReceiveJsonAsync(ws))
        {
            Assert.Equal("error", unknownDoc.RootElement.GetProperty("type").GetString());
            Assert.Equal("UNKNOWN_RESOURCE", unknownDoc.RootElement.GetProperty("code").GetString());
        }

        // 3. Valid subscribe -> acknowledgement
        await SendTextAsync(ws, "{\"action\":\"subscribe\",\"resource_id\":\"4394-R1\"}");
        using (var ackDoc = await ReceiveJsonAsync(ws))
        {
            Assert.Equal("ack", ackDoc.RootElement.GetProperty("type").GetString());
            Assert.Equal("subscribe", ackDoc.RootElement.GetProperty("action").GetString());
            Assert.Equal("4394-R1", ackDoc.RootElement.GetProperty("resource_id").GetString());
            Assert.Equal(4414, ackDoc.RootElement.GetProperty("available_seats").GetInt32());
        }

        // 4. Failed REST request (>5 seats) must NOT emit a WebSocket notification
        using var invalidCreateReq = harness.CreateAuthorizedRequest(
            HttpMethod.Post,
            "/api/enrolments",
            userToken,
            new { team_id = "ws-team-invalid", course_id = "4394-R1", seats = 6 });
        using var invalidCreateResp = await harness.Client.SendAsync(invalidCreateReq);
        Assert.Equal(HttpStatusCode.BadRequest, invalidCreateResp.StatusCode);

        // 5. Successful REST CREATE -> CREATED notification on the same WebSocket connection
        using var createReq = harness.CreateAuthorizedRequest(
            HttpMethod.Post,
            "/api/enrolments",
            userToken,
            new { team_id = "ws-team-1", course_id = "4394-R1", seats = 3 });
        using var createResp = await harness.Client.SendAsync(createReq);
        Assert.Equal(HttpStatusCode.Created, createResp.StatusCode);
        var createdBody = JsonDocument.Parse(await createResp.Content.ReadAsStringAsync());
        var enrolmentId = createdBody.RootElement.GetProperty("id").GetString()!;

        using (var createdEvent = await ReceiveJsonAsync(ws))
        {
            Assert.Equal(enrolmentId, createdEvent.RootElement.GetProperty("transaction_id").GetString());
            Assert.Equal("4394-R1", createdEvent.RootElement.GetProperty("resource_id").GetString());
            Assert.Equal("CREATED", createdEvent.RootElement.GetProperty("event_type").GetString());
            Assert.Equal(4411, createdEvent.RootElement.GetProperty("remaining_capacity").GetInt32());
        }

        // 6. Successful REST UPDATE -> UPDATED notification on the same WebSocket connection
        using var updateReq = harness.CreateAuthorizedRequest(
            HttpMethod.Put,
            $"/api/enrolments/{enrolmentId}",
            adminToken,
            new { team_id = "ws-team-1", course_id = "4394-R1", seats = 5 });
        using var updateResp = await harness.Client.SendAsync(updateReq);
        Assert.Equal(HttpStatusCode.OK, updateResp.StatusCode);

        using (var updatedEvent = await ReceiveJsonAsync(ws))
        {
            Assert.Equal(enrolmentId, updatedEvent.RootElement.GetProperty("transaction_id").GetString());
            Assert.Equal("4394-R1", updatedEvent.RootElement.GetProperty("resource_id").GetString());
            Assert.Equal("UPDATED", updatedEvent.RootElement.GetProperty("event_type").GetString());
            Assert.Equal(4409, updatedEvent.RootElement.GetProperty("remaining_capacity").GetInt32());
        }

        // 7. Successful REST DELETE -> CANCELLED notification on the same WebSocket connection
        using var deleteReq = harness.CreateAuthorizedRequest(
            HttpMethod.Delete,
            $"/api/enrolments/{enrolmentId}",
            adminToken);
        using var deleteResp = await harness.Client.SendAsync(deleteReq);
        Assert.Equal(HttpStatusCode.OK, deleteResp.StatusCode);

        using (var cancelledEvent = await ReceiveJsonAsync(ws))
        {
            Assert.Equal(enrolmentId, cancelledEvent.RootElement.GetProperty("transaction_id").GetString());
            Assert.Equal("4394-R1", cancelledEvent.RootElement.GetProperty("resource_id").GetString());
            Assert.Equal("CANCELLED", cancelledEvent.RootElement.GetProperty("event_type").GetString());
            Assert.Equal(4414, cancelledEvent.RootElement.GetProperty("remaining_capacity").GetInt32());
        }

        await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "Done", CancellationToken.None);
    }
}
