using Scm4394.ServiceA.Models;

namespace Scm4394.ServiceA.Store;

public sealed record EnrolmentRecord(
    string Id,
    string TeamId,
    string CourseId,
    int Seats,
    EnrolmentStatus Status,
    int RemainingCapacity,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt)
{
    public EnrolmentResponse ToResponse() =>
        new(Id, TeamId, CourseId, Seats, Status, RemainingCapacity, CreatedAt, UpdatedAt);
}

public sealed class EnrolmentStore
{
    private readonly Dictionary<string, EnrolmentRecord> _enrolments = new(StringComparer.Ordinal);
    private int _counter;

    public SemaphoreSlim Gate { get; } = new(1, 1);

    public string NextId()
    {
        _counter++;
        return $"ENR-{_counter:D4}";
    }

    public bool HasActiveEnrolment(string teamId, string courseId, string? excludeId = null)
    {
        var teamNorm = teamId.Trim();
        var courseNorm = courseId.Trim();
        return _enrolments.Values.Any(r =>
            r.Status == EnrolmentStatus.ACTIVE
            && !string.Equals(r.Id, excludeId, StringComparison.Ordinal)
            && string.Equals(r.TeamId, teamNorm, StringComparison.OrdinalIgnoreCase)
            && string.Equals(r.CourseId, courseNorm, StringComparison.OrdinalIgnoreCase));
    }

    public EnrolmentRecord Save(EnrolmentRecord record)
    {
        _enrolments[record.Id] = record;
        return record;
    }

    public EnrolmentRecord? Get(string enrolmentId) =>
        _enrolments.TryGetValue(enrolmentId, out var record) ? record : null;

    public IReadOnlyList<EnrolmentRecord> ListAll(bool activeOnly = false)
    {
        var items = _enrolments.Values.AsEnumerable();
        if (activeOnly)
        {
            items = items.Where(r => r.Status == EnrolmentStatus.ACTIVE);
        }
        return items.ToList();
    }

    public void Reset()
    {
        _enrolments.Clear();
        _counter = 0;
    }
}
