using System.Text.Json.Serialization;

namespace Scm4394.ServiceA.WebSockets;

public sealed class WebSocketClientRequest
{
    [JsonPropertyName("action")]
    public string? Action { get; set; }

    [JsonPropertyName("resource_id")]
    public string? ResourceId { get; set; }
}

public sealed record WebSocketAckMessage(
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("action")] string Action,
    [property: JsonPropertyName("resource_id")] string ResourceId,
    [property: JsonPropertyName("available_seats")] int? AvailableSeats,
    [property: JsonPropertyName("message")] string Message);

public sealed record WebSocketErrorMessage(
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("code")] string Code,
    [property: JsonPropertyName("message")] string Message,
    [property: JsonPropertyName("resource_id")] string? ResourceId = null);

public sealed record EnrolmentEventNotification(
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("transaction_id")] string TransactionId,
    [property: JsonPropertyName("resource_id")] string ResourceId,
    [property: JsonPropertyName("event_type")] string EventType,
    [property: JsonPropertyName("remaining_capacity")] int RemainingCapacity,
    [property: JsonPropertyName("seats")] int Seats,
    [property: JsonPropertyName("team_id")] string TeamId,
    [property: JsonPropertyName("timestamp")] DateTimeOffset Timestamp);
