using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Scm4394.Capacity.V1;
using Scm4394.ServiceA.Clients;
using Scm4394.ServiceA.Models;
using Scm4394.ServiceA.Store;
using Scm4394.ServiceA.WebSockets;
using Scm4394.Shared;

namespace Scm4394.ServiceA.Controllers;

[ApiController]
[Authorize]
[Route("api/enrolments")]
[Produces("application/json")]
public sealed class EnrolmentsController : ControllerBase
{
    private readonly EnrolmentStore _store;
    private readonly ISeatCapacityClient _capacityClient;
    private readonly AssignmentConfig _config;
    private readonly ILogger<EnrolmentsController> _logger;
    private readonly IEnrolmentEventNotifier _notifier;

    public EnrolmentsController(
        EnrolmentStore store,
        ISeatCapacityClient capacityClient,
        AssignmentConfig config,
        ILogger<EnrolmentsController> logger,
        IEnrolmentEventNotifier? notifier = null)
    {
        _store = store;
        _capacityClient = capacityClient;
        _config = config;
        _logger = logger;
        _notifier = notifier ?? NullEnrolmentEventNotifier.Instance;
    }

    private async Task NotifySubscribersAsync(EnrolmentRecord record, string eventType, CancellationToken ct)
    {
        var notification = new EnrolmentEventNotification(
            Type: "event",
            TransactionId: record.Id,
            ResourceId: record.CourseId,
            EventType: eventType,
            RemainingCapacity: record.RemainingCapacity,
            Seats: record.Seats,
            TeamId: record.TeamId,
            Timestamp: DateTimeOffset.UtcNow);

        try
        {
            await _notifier.NotifyAsync(notification, ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to notify WebSocket subscribers for {TransactionId}.", record.Id);
        }
    }

    private bool ValidateSeatRange(int seats, out IActionResult? errorResult)
    {
        if (seats < _config.BusinessRules.MinSeatsPerEnrolment || seats > _config.BusinessRules.MaxSeatsPerEnrolment)
        {
            errorResult = UnprocessableEntity(new ErrorResponse(
                $"Seats per enrolment must be between {_config.BusinessRules.MinSeatsPerEnrolment} and {_config.BusinessRules.MaxSeatsPerEnrolment}."));
            return false;
        }
        errorResult = null;
        return true;
    }

    /// <summary>Create an enrolment transaction and reserve seats via Service B (gRPC).</summary>
    [HttpPost]
    [ProducesResponseType(typeof(EnrolmentResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Create([FromBody] EnrolmentCreateRequest request, CancellationToken ct)
    {
        if (!ValidateSeatRange(request.Seats, out var seatError))
        {
            return seatError!;
        }

        var teamId = request.TeamId.Trim();
        var courseId = request.CourseId.Trim();

        await _store.Gate.WaitAsync(ct);
        try
        {
            if (_store.HasActiveEnrolment(teamId, courseId))
            {
                return Conflict(new ErrorResponse(
                    $"Team '{teamId}' already has an active enrolment for course '{courseId}'."));
            }

            var enrolmentId = _store.NextId();
            CapacityChangeResponse capResult;
            try
            {
                capResult = await _capacityClient.ReserveSeatsAsync(enrolmentId, courseId, request.Seats, ct);
            }
            catch (RpcException ex)
            {
                _logger.LogWarning("ReserveSeats failed for {EnrolmentId}: {Detail}", enrolmentId, ex.Status.Detail);
                return SeatCapacityGrpcClient.MapRpcException(ex);
            }

            var now = DateTimeOffset.UtcNow;
            var saved = _store.Save(new EnrolmentRecord(
                enrolmentId,
                teamId,
                courseId,
                request.Seats,
                EnrolmentStatus.ACTIVE,
                capResult.AvailableSeats,
                now,
                now));

            await NotifySubscribersAsync(saved, "CREATED", ct);

            return CreatedAtAction(nameof(GetById), new { enrolmentId = saved.Id }, saved.ToResponse());
        }
        finally
        {
            _store.Gate.Release();
        }
    }

    /// <summary>List all enrolment transactions.</summary>
    [HttpGet]
    [ProducesResponseType(typeof(IReadOnlyList<EnrolmentResponse>), StatusCodes.Status200OK)]
    public async Task<IActionResult> List([FromQuery(Name = "active_only")] bool activeOnly = false, CancellationToken ct = default)
    {
        await _store.Gate.WaitAsync(ct);
        try
        {
            var list = _store.ListAll(activeOnly).Select(r => r.ToResponse()).ToList();
            return Ok(list);
        }
        finally
        {
            _store.Gate.Release();
        }
    }

    /// <summary>Get an enrolment transaction by ID.</summary>
    [HttpGet("{enrolmentId}")]
    [ProducesResponseType(typeof(EnrolmentResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetById(string enrolmentId, CancellationToken ct)
    {
        await _store.Gate.WaitAsync(ct);
        try
        {
            var existing = _store.Get(enrolmentId);
            if (existing is null)
            {
                return NotFound(new ErrorResponse($"Enrolment '{enrolmentId}' not found."));
            }
            return Ok(existing.ToResponse());
        }
        finally
        {
            _store.Gate.Release();
        }
    }

    /// <summary>Update an active enrolment and adjust seat reservation via Service B (gRPC).</summary>
    [HttpPut("{enrolmentId}")]
    [Authorize(Roles = "admin")]
    [ProducesResponseType(typeof(EnrolmentResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Update(string enrolmentId, [FromBody] EnrolmentUpdateRequest request, CancellationToken ct)
    {
        if (!ValidateSeatRange(request.Seats, out var seatError))
        {
            return seatError!;
        }

        var teamId = request.TeamId.Trim();
        var courseId = request.CourseId.Trim();

        await _store.Gate.WaitAsync(ct);
        try
        {
            var existing = _store.Get(enrolmentId);
            if (existing is null)
            {
                return NotFound(new ErrorResponse($"Enrolment '{enrolmentId}' not found."));
            }
            if (existing.Status != EnrolmentStatus.ACTIVE)
            {
                return Conflict(new ErrorResponse($"Enrolment '{enrolmentId}' is cancelled and cannot be updated."));
            }
            if (_store.HasActiveEnrolment(teamId, courseId, excludeId: enrolmentId))
            {
                return Conflict(new ErrorResponse(
                    $"Team '{teamId}' already has another active enrolment for course '{courseId}'."));
            }

            CapacityChangeResponse capResult;
            try
            {
                capResult = await _capacityClient.AdjustReservationAsync(enrolmentId, courseId, request.Seats, ct);
            }
            catch (RpcException ex)
            {
                _logger.LogWarning("AdjustReservation failed for {EnrolmentId}: {Detail}", enrolmentId, ex.Status.Detail);
                return SeatCapacityGrpcClient.MapRpcException(ex);
            }

            var updated = _store.Save(existing with
            {
                TeamId = teamId,
                CourseId = courseId,
                Seats = request.Seats,
                RemainingCapacity = capResult.AvailableSeats,
                UpdatedAt = DateTimeOffset.UtcNow
            });

            if (!string.Equals(existing.CourseId, updated.CourseId, StringComparison.Ordinal))
            {
                try
                {
                    var oldCourseAvailability = await _capacityClient.GetAvailabilityAsync(existing.CourseId, ct);
                    await NotifySubscribersAsync(
                        updated with
                        {
                            CourseId = existing.CourseId,
                            RemainingCapacity = oldCourseAvailability.AvailableSeats
                        },
                        "UPDATED",
                        ct);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Could not fetch updated availability for previous course {CourseId}.", existing.CourseId);
                }
            }

            await NotifySubscribersAsync(updated, "UPDATED", ct);

            return Ok(updated.ToResponse());
        }
        finally
        {
            _store.Gate.Release();
        }
    }

    /// <summary>Cancel an enrolment and release seats via Service B (gRPC).</summary>
    [HttpDelete("{enrolmentId}")]
    [Authorize(Roles = "admin")]
    [ProducesResponseType(typeof(EnrolmentResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Delete(string enrolmentId, CancellationToken ct)
    {
        await _store.Gate.WaitAsync(ct);
        try
        {
            var existing = _store.Get(enrolmentId);
            if (existing is null)
            {
                return NotFound(new ErrorResponse($"Enrolment '{enrolmentId}' not found."));
            }
            if (existing.Status == EnrolmentStatus.CANCELLED)
            {
                return Conflict(new ErrorResponse(
                    $"Enrolment '{enrolmentId}' was already cancelled (duplicate release prevented)."));
            }

            CapacityChangeResponse capResult;
            try
            {
                capResult = await _capacityClient.ReleaseSeatsAsync(enrolmentId, ct);
            }
            catch (RpcException ex)
            {
                _logger.LogWarning("ReleaseSeats failed for {EnrolmentId}: {Detail}", enrolmentId, ex.Status.Detail);
                return SeatCapacityGrpcClient.MapRpcException(ex);
            }

            var cancelled = _store.Save(existing with
            {
                Status = EnrolmentStatus.CANCELLED,
                RemainingCapacity = capResult.AvailableSeats,
                UpdatedAt = DateTimeOffset.UtcNow
            });

            await NotifySubscribersAsync(cancelled, "CANCELLED", ct);

            return Ok(cancelled.ToResponse());
        }
        finally
        {
            _store.Gate.Release();
        }
    }
}
