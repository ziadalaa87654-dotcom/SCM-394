using Grpc.Core;
using Scm4394.Shared;

namespace Scm4394.ServiceB.Store;

public sealed class CapacityDomainException : Exception
{
    public StatusCode GrpcStatusCode { get; }

    public CapacityDomainException(StatusCode statusCode, string message) : base(message)
    {
        GrpcStatusCode = statusCode;
    }
}

public sealed record ResourceStateSnapshot(
    string ResourceId,
    string CourseName,
    int InitialCapacity,
    int AvailableSeats,
    int ReservedSeats);

public sealed record ReservationResult(
    string EnrolmentId,
    string ResourceId,
    int ReservedSeatsForEnrolment,
    int AvailableSeats);

public sealed class SeatCapacityStore
{
    private sealed class MutableResource
    {
        public required string ResourceId { get; init; }
        public required string CourseName { get; init; }
        public required int InitialCapacity { get; init; }
        public int AvailableSeats { get; set; }

        public ResourceStateSnapshot ToSnapshot() => new(
            ResourceId,
            CourseName,
            InitialCapacity,
            AvailableSeats,
            InitialCapacity - AvailableSeats);
    }

    private sealed class MutableReservation
    {
        public required string EnrolmentId { get; init; }
        public required string ResourceId { get; set; }
        public required int Seats { get; set; }
    }

    private readonly AssignmentConfig _config;
    private readonly object _gate = new();
    private readonly Dictionary<string, MutableResource> _resources = new(StringComparer.Ordinal);
    private readonly Dictionary<string, MutableReservation> _activeReservations = new(StringComparer.Ordinal);
    private readonly HashSet<string> _releasedEnrolments = new(StringComparer.Ordinal);

    public SeatCapacityStore(AssignmentConfig config)
    {
        _config = config;
        Reset();
    }

    public IReadOnlyList<ResourceStateSnapshot> Reset()
    {
        lock (_gate)
        {
            _resources.Clear();
            foreach (var r in _config.InitialResources)
            {
                _resources[r.ResourceId] = new MutableResource
                {
                    ResourceId = r.ResourceId,
                    CourseName = r.CourseName,
                    InitialCapacity = r.InitialCapacity,
                    AvailableSeats = r.InitialCapacity
                };
            }

            _activeReservations.Clear();
            _releasedEnrolments.Clear();
            return ListAvailability();
        }
    }

    public ResourceStateSnapshot GetAvailability(string resourceId)
    {
        var id = resourceId.Trim();
        if (string.IsNullOrEmpty(id))
        {
            throw new CapacityDomainException(StatusCode.InvalidArgument, "resource_id must not be empty.");
        }

        lock (_gate)
        {
            if (!_resources.TryGetValue(id, out var res))
            {
                throw new CapacityDomainException(StatusCode.NotFound, $"Unknown resource_id '{id}'.");
            }
            return res.ToSnapshot();
        }
    }

    public IReadOnlyList<ResourceStateSnapshot> ListAvailability()
    {
        lock (_gate)
        {
            return _resources.Values.Select(r => r.ToSnapshot()).ToList();
        }
    }

    public ReservationResult ReserveSeats(string enrolmentId, string resourceId, int seats)
    {
        var eid = enrolmentId.Trim();
        var rid = resourceId.Trim();

        if (string.IsNullOrEmpty(eid))
        {
            throw new CapacityDomainException(StatusCode.InvalidArgument, "enrolment_id must not be empty.");
        }
        if (string.IsNullOrEmpty(rid))
        {
            throw new CapacityDomainException(StatusCode.InvalidArgument, "resource_id must not be empty.");
        }
        if (seats <= 0)
        {
            throw new CapacityDomainException(StatusCode.InvalidArgument, "seats must be greater than 0.");
        }

        lock (_gate)
        {
            if (!_resources.TryGetValue(rid, out var res))
            {
                throw new CapacityDomainException(StatusCode.NotFound, $"Unknown resource_id '{rid}'.");
            }
            if (_activeReservations.ContainsKey(eid))
            {
                throw new CapacityDomainException(StatusCode.AlreadyExists, $"Reservation already exists for enrolment '{eid}'.");
            }
            if (_releasedEnrolments.Contains(eid))
            {
                throw new CapacityDomainException(StatusCode.FailedPrecondition, $"Enrolment '{eid}' was already released and cannot be re-reserved.");
            }
            if (seats > res.AvailableSeats)
            {
                throw new CapacityDomainException(
                    StatusCode.FailedPrecondition,
                    $"Insufficient capacity on '{rid}': requested {seats}, available {res.AvailableSeats}.");
            }

            res.AvailableSeats -= seats;
            _activeReservations[eid] = new MutableReservation
            {
                EnrolmentId = eid,
                ResourceId = rid,
                Seats = seats
            };

            return new ReservationResult(eid, rid, seats, res.AvailableSeats);
        }
    }

    public ReservationResult AdjustReservation(string enrolmentId, string newResourceId, int newSeats)
    {
        var eid = enrolmentId.Trim();
        var targetRidInput = newResourceId.Trim();

        if (string.IsNullOrEmpty(eid))
        {
            throw new CapacityDomainException(StatusCode.InvalidArgument, "enrolment_id must not be empty.");
        }
        if (newSeats <= 0)
        {
            throw new CapacityDomainException(StatusCode.InvalidArgument, "new_seats must be greater than 0.");
        }

        lock (_gate)
        {
            if (_releasedEnrolments.Contains(eid))
            {
                throw new CapacityDomainException(StatusCode.FailedPrecondition, $"Reservation for '{eid}' was already released.");
            }
            if (!_activeReservations.TryGetValue(eid, out var existing))
            {
                throw new CapacityDomainException(StatusCode.NotFound, $"Active reservation not found for enrolment '{eid}'.");
            }

            var targetRid = string.IsNullOrEmpty(targetRidInput) ? existing.ResourceId : targetRidInput;
            if (!_resources.TryGetValue(targetRid, out var targetRes))
            {
                throw new CapacityDomainException(StatusCode.NotFound, $"Unknown resource_id '{targetRid}'.");
            }

            if (string.Equals(targetRid, existing.ResourceId, StringComparison.Ordinal))
            {
                var delta = newSeats - existing.Seats;
                if (delta > targetRes.AvailableSeats)
                {
                    throw new CapacityDomainException(
                        StatusCode.FailedPrecondition,
                        $"Insufficient capacity on '{targetRid}': additional {delta} requested, available {targetRes.AvailableSeats}.");
                }
                targetRes.AvailableSeats -= delta;
                existing.Seats = newSeats;
            }
            else
            {
                if (newSeats > targetRes.AvailableSeats)
                {
                    throw new CapacityDomainException(
                        StatusCode.FailedPrecondition,
                        $"Insufficient capacity on '{targetRid}': requested {newSeats}, available {targetRes.AvailableSeats}.");
                }
                var oldRes = _resources[existing.ResourceId];
                oldRes.AvailableSeats += existing.Seats;
                targetRes.AvailableSeats -= newSeats;
                existing.ResourceId = targetRid;
                existing.Seats = newSeats;
            }

            return new ReservationResult(eid, targetRid, existing.Seats, targetRes.AvailableSeats);
        }
    }

    public ReservationResult ReleaseSeats(string enrolmentId)
    {
        var eid = enrolmentId.Trim();
        if (string.IsNullOrEmpty(eid))
        {
            throw new CapacityDomainException(StatusCode.InvalidArgument, "enrolment_id must not be empty.");
        }

        lock (_gate)
        {
            if (_releasedEnrolments.Contains(eid))
            {
                throw new CapacityDomainException(
                    StatusCode.FailedPrecondition,
                    $"Duplicate release rejected: enrolment '{eid}' was already released.");
            }
            if (!_activeReservations.TryGetValue(eid, out var existing))
            {
                throw new CapacityDomainException(
                    StatusCode.NotFound,
                    $"Active reservation not found for enrolment '{eid}'.");
            }

            var res = _resources[existing.ResourceId];
            res.AvailableSeats += existing.Seats;
            _activeReservations.Remove(eid);
            _releasedEnrolments.Add(eid);

            return new ReservationResult(eid, existing.ResourceId, 0, res.AvailableSeats);
        }
    }
}
