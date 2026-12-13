using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Grpc.Core;
using Scm4394.ServiceA.Clients;

namespace Scm4394.ServiceA.WebSockets;

public sealed class EnrolmentWebSocketHandler
{
    private const int MaxMessageBytes = 16 * 1024;
    private readonly WebSocketSubscriptionManager _manager;
    private readonly ISeatCapacityClient _capacityClient;
    private readonly ILogger<EnrolmentWebSocketHandler> _logger;

    public EnrolmentWebSocketHandler(
        WebSocketSubscriptionManager manager,
        ISeatCapacityClient capacityClient,
        ILogger<EnrolmentWebSocketHandler> logger)
    {
        _manager = manager;
        _capacityClient = capacityClient;
        _logger = logger;
    }

    public async Task HandleAsync(HttpContext context)
    {
        if (!context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            await context.Response.WriteAsJsonAsync(new { detail = "WebSocket upgrade required." }, context.RequestAborted);
            return;
        }

        using var socket = await context.WebSockets.AcceptWebSocketAsync();
        var sessionId = _manager.Register(socket);
        var ct = context.RequestAborted;

        try
        {
            var buffer = new byte[4096];
            while (socket.State == WebSocketState.Open && !ct.IsCancellationRequested)
            {
                using var ms = new MemoryStream();
                WebSocketReceiveResult result;
                do
                {
                    result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), ct);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        if (socket.State == WebSocketState.CloseReceived)
                        {
                            await socket.CloseAsync(
                                result.CloseStatus ?? WebSocketCloseStatus.NormalClosure,
                                result.CloseStatusDescription ?? "Closed",
                                CancellationToken.None);
                        }
                        return;
                    }

                    if (ms.Length + result.Count > MaxMessageBytes)
                    {
                        await _manager.SendToSessionAsync(
                            sessionId,
                            new WebSocketErrorMessage("error", "MESSAGE_TOO_LARGE", "Message exceeds maximum allowed size."),
                            ct);
                        await socket.CloseAsync(WebSocketCloseStatus.MessageTooBig, "Message too large", CancellationToken.None);
                        return;
                    }

                    ms.Write(buffer, 0, result.Count);
                }
                while (!result.EndOfMessage);

                if (result.MessageType != WebSocketMessageType.Text)
                {
                    await _manager.SendToSessionAsync(
                        sessionId,
                        new WebSocketErrorMessage("error", "UNSUPPORTED_FRAME", "Only UTF-8 JSON text messages are supported."),
                        ct);
                    continue;
                }

                var rawMessage = Encoding.UTF8.GetString(ms.ToArray());
                await ProcessMessageAsync(sessionId, rawMessage, ct);
            }
        }
        catch (OperationCanceledException)
        {
            // Connection cancelled by client or server shutdown.
        }
        catch (WebSocketException ex)
        {
            _logger.LogDebug(ex, "WebSocket connection {SessionId} terminated.", sessionId);
        }
        finally
        {
            _manager.Unregister(sessionId);
        }
    }

    private async Task ProcessMessageAsync(string sessionId, string rawMessage, CancellationToken ct)
    {
        WebSocketClientRequest? request;
        try
        {
            request = JsonSerializer.Deserialize<WebSocketClientRequest>(rawMessage);
        }
        catch (JsonException)
        {
            await _manager.SendToSessionAsync(
                sessionId,
                new WebSocketErrorMessage("error", "INVALID_JSON", "Request payload must be valid JSON."),
                ct);
            return;
        }

        if (request is null || string.IsNullOrWhiteSpace(request.Action))
        {
            await _manager.SendToSessionAsync(
                sessionId,
                new WebSocketErrorMessage("error", "VALIDATION_ERROR", "Field 'action' is required ('subscribe' or 'unsubscribe')."),
                ct);
            return;
        }

        var action = request.Action.Trim().ToLowerInvariant();
        if (action is not ("subscribe" or "unsubscribe"))
        {
            await _manager.SendToSessionAsync(
                sessionId,
                new WebSocketErrorMessage("error", "VALIDATION_ERROR", $"Unsupported action '{request.Action}'. Use 'subscribe' or 'unsubscribe'."),
                ct);
            return;
        }

        var resourceId = request.ResourceId?.Trim();
        if (string.IsNullOrWhiteSpace(resourceId))
        {
            await _manager.SendToSessionAsync(
                sessionId,
                new WebSocketErrorMessage("error", "VALIDATION_ERROR", "Field 'resource_id' is required."),
                ct);
            return;
        }

        if (action == "unsubscribe")
        {
            var removed = _manager.Unsubscribe(sessionId, resourceId);
            await _manager.SendToSessionAsync(
                sessionId,
                new WebSocketAckMessage(
                    "ack",
                    "unsubscribe",
                    resourceId,
                    null,
                    removed
                        ? $"Unsubscribed from resource '{resourceId}'."
                        : $"Not currently subscribed to resource '{resourceId}'."),
                ct);
            return;
        }

        try
        {
            var availability = await _capacityClient.GetAvailabilityAsync(resourceId, ct);
            _manager.Subscribe(sessionId, availability.ResourceId);

            await _manager.SendToSessionAsync(
                sessionId,
                new WebSocketAckMessage(
                    "ack",
                    "subscribe",
                    availability.ResourceId,
                    availability.AvailableSeats,
                    $"Subscribed to resource '{availability.ResourceId}'."),
                ct);
        }
        catch (RpcException ex) when (ex.StatusCode is StatusCode.NotFound or StatusCode.InvalidArgument)
        {
            await _manager.SendToSessionAsync(
                sessionId,
                new WebSocketErrorMessage(
                    "error",
                    "UNKNOWN_RESOURCE",
                    string.IsNullOrWhiteSpace(ex.Status.Detail) ? $"Unknown resource_id '{resourceId}'." : ex.Status.Detail,
                    resourceId),
                ct);
        }
        catch (RpcException ex)
        {
            await _manager.SendToSessionAsync(
                sessionId,
                new WebSocketErrorMessage(
                    "error",
                    "SERVICE_UNAVAILABLE",
                    $"Seat capacity service unavailable: {ex.Status.Detail}",
                    resourceId),
                ct);
        }
    }
}
