using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace Scm4394.ServiceA.WebSockets;

public interface IEnrolmentEventNotifier
{
    Task NotifyAsync(EnrolmentEventNotification notification, CancellationToken ct = default);
}

public sealed class NullEnrolmentEventNotifier : IEnrolmentEventNotifier
{
    public static readonly NullEnrolmentEventNotifier Instance = new();
    public Task NotifyAsync(EnrolmentEventNotification notification, CancellationToken ct = default) => Task.CompletedTask;
}

public sealed class WebSocketSubscriptionManager : IEnrolmentEventNotifier
{
    private sealed class ClientSession : IDisposable
    {
        public string Id { get; } = Guid.NewGuid().ToString("N");
        public required WebSocket Socket { get; init; }
        public ConcurrentDictionary<string, byte> Subscriptions { get; } = new(StringComparer.OrdinalIgnoreCase);
        private readonly SemaphoreSlim _sendGate = new(1, 1);

        public async Task<bool> TrySendAsync(ArraySegment<byte> payload, CancellationToken ct)
        {
            if (Socket.State != WebSocketState.Open)
            {
                return false;
            }

            await _sendGate.WaitAsync(ct);
            try
            {
                if (Socket.State != WebSocketState.Open)
                {
                    return false;
                }
                await Socket.SendAsync(payload, WebSocketMessageType.Text, endOfMessage: true, ct);
                return true;
            }
            catch
            {
                return false;
            }
            finally
            {
                _sendGate.Release();
            }
        }

        public void Dispose() => _sendGate.Dispose();
    }

    private readonly ConcurrentDictionary<string, ClientSession> _sessions = new(StringComparer.Ordinal);
    private readonly ILogger<WebSocketSubscriptionManager> _logger;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = null
    };

    public WebSocketSubscriptionManager(ILogger<WebSocketSubscriptionManager> logger)
    {
        _logger = logger;
    }

    public string Register(WebSocket socket)
    {
        var session = new ClientSession { Socket = socket };
        _sessions[session.Id] = session;
        _logger.LogInformation("WebSocket client {SessionId} connected.", session.Id);
        return session.Id;
    }

    public void Unregister(string sessionId)
    {
        if (_sessions.TryRemove(sessionId, out var session))
        {
            session.Dispose();
            _logger.LogInformation("WebSocket client {SessionId} disconnected.", sessionId);
        }
    }

    public void Subscribe(string sessionId, string resourceId)
    {
        if (_sessions.TryGetValue(sessionId, out var session))
        {
            session.Subscriptions[resourceId] = 0;
        }
    }

    public bool Unsubscribe(string sessionId, string resourceId)
    {
        if (_sessions.TryGetValue(sessionId, out var session))
        {
            return session.Subscriptions.TryRemove(resourceId, out _);
        }
        return false;
    }

    public Task SendToSessionAsync<T>(string sessionId, T message, CancellationToken ct = default)
    {
        if (!_sessions.TryGetValue(sessionId, out var session))
        {
            return Task.CompletedTask;
        }

        var bytes = SerializePayload(message);
        return session.TrySendAsync(bytes, ct);
    }

    public async Task NotifyAsync(EnrolmentEventNotification notification, CancellationToken ct = default)
    {
        var bytes = SerializePayload(notification);
        var failedIds = new List<string>();

        foreach (var (sessionId, session) in _sessions)
        {
            if (!session.Subscriptions.ContainsKey(notification.ResourceId))
            {
                continue;
            }

            var sent = await session.TrySendAsync(bytes, ct);
            if (!sent)
            {
                failedIds.Add(sessionId);
            }
        }

        foreach (var id in failedIds)
        {
            Unregister(id);
        }
    }

    private static ArraySegment<byte> SerializePayload<T>(T message)
    {
        var json = JsonSerializer.Serialize(message, JsonOptions);
        return new ArraySegment<byte>(Encoding.UTF8.GetBytes(json));
    }
}
