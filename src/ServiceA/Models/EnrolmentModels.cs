using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace Scm4394.ServiceA.Models;

public enum EnrolmentStatus
{
    ACTIVE,
    CANCELLED
}

public sealed class EnrolmentCreateRequest : IValidatableObject
{
    [Required]
    [StringLength(64, MinimumLength = 1)]
    [JsonPropertyName("team_id")]
    public string TeamId { get; set; } = string.Empty;

    [Required]
    [StringLength(64, MinimumLength = 1)]
    [JsonPropertyName("course_id")]
    public string CourseId { get; set; } = string.Empty;

    [Range(1, 5)]
    [JsonPropertyName("seats")]
    public int Seats { get; set; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (string.IsNullOrWhiteSpace(TeamId))
        {
            yield return new ValidationResult("team_id must not be empty or whitespace.", new[] { nameof(TeamId) });
        }
        if (string.IsNullOrWhiteSpace(CourseId))
        {
            yield return new ValidationResult("course_id must not be empty or whitespace.", new[] { nameof(CourseId) });
        }
    }
}

public sealed class EnrolmentUpdateRequest : IValidatableObject
{
    [Required]
    [StringLength(64, MinimumLength = 1)]
    [JsonPropertyName("team_id")]
    public string TeamId { get; set; } = string.Empty;

    [Required]
    [StringLength(64, MinimumLength = 1)]
    [JsonPropertyName("course_id")]
    public string CourseId { get; set; } = string.Empty;

    [Range(1, 5)]
    [JsonPropertyName("seats")]
    public int Seats { get; set; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (string.IsNullOrWhiteSpace(TeamId))
        {
            yield return new ValidationResult("team_id must not be empty or whitespace.", new[] { nameof(TeamId) });
        }
        if (string.IsNullOrWhiteSpace(CourseId))
        {
            yield return new ValidationResult("course_id must not be empty or whitespace.", new[] { nameof(CourseId) });
        }
    }
}

public sealed record EnrolmentResponse(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("team_id")] string TeamId,
    [property: JsonPropertyName("course_id")] string CourseId,
    [property: JsonPropertyName("seats")] int Seats,
    [property: JsonPropertyName("status")] EnrolmentStatus Status,
    [property: JsonPropertyName("remaining_capacity")] int RemainingCapacity,
    [property: JsonPropertyName("created_at")] DateTimeOffset CreatedAt,
    [property: JsonPropertyName("updated_at")] DateTimeOffset UpdatedAt);

public sealed record CourseAvailabilityResponse(
    [property: JsonPropertyName("resource_id")] string ResourceId,
    [property: JsonPropertyName("course_name")] string CourseName,
    [property: JsonPropertyName("initial_capacity")] int InitialCapacity,
    [property: JsonPropertyName("available_seats")] int AvailableSeats,
    [property: JsonPropertyName("reserved_seats")] int ReservedSeats);

public sealed record ErrorResponse(
    [property: JsonPropertyName("detail")] string Detail);

public sealed record ResetResponse(
    [property: JsonPropertyName("message")] string Message,
    [property: JsonPropertyName("courses")] IReadOnlyList<CourseAvailabilityResponse> Courses);
