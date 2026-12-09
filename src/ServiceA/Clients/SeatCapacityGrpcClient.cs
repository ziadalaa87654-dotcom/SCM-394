using Grpc.Core;
using Microsoft.AspNetCore.Mvc;
using Scm4394.Capacity.V1;
using Scm4394.ServiceA.Models;

namespace Scm4394.ServiceA.Clients;

public interface ISeatCapacityClient
{
    Task<CourseAvailabilityResponse> GetAvailabilityAsync(string resourceId, CancellationToken ct = default);
    Task<IReadOnlyList<CourseAvailabilityResponse>> ListAvailabilityAsync(CancellationToken ct = default);
    Task<CapacityChangeResponse> ReserveSeatsAsync(string enrolmentId, string resourceId, int seats, CancellationToken ct = default);
    Task<CapacityChangeResponse> AdjustReservationAsync(string enrolmentId, string newResourceId, int newSeats, CancellationToken ct = default);
    Task<CapacityChangeResponse> ReleaseSeatsAsync(string enrolmentId, CancellationToken ct = default);
    Task<IReadOnlyList<CourseAvailabilityResponse>> ResetCapacityAsync(CancellationToken ct = default);
}

public sealed class SeatCapacityGrpcClient : ISeatCapacityClient
{
    private readonly SeatCapacityService.SeatCapacityServiceClient _stub;
    private readonly TimeSpan _timeout = TimeSpan.FromSeconds(3);

    public SeatCapacityGrpcClient(SeatCapacityService.SeatCapacityServiceClient stub)
    {
        _stub = stub;
    }

    private DateTime Deadline() => DateTime.UtcNow.Add(_timeout);

    private static CourseAvailabilityResponse ToDto(AvailabilityResponse item) =>
        new(item.ResourceId, item.CourseName, item.InitialCapacity, item.AvailableSeats, item.ReservedSeats);

    public async Task<CourseAvailabilityResponse> GetAvailabilityAsync(string resourceId, CancellationToken ct = default)
    {
        var resp = await _stub.GetAvailabilityAsync(
            new GetAvailabilityRequest { ResourceId = resourceId },
            deadline: Deadline(),
            cancellationToken: ct);
        return ToDto(resp);
    }

    public async Task<IReadOnlyList<CourseAvailabilityResponse>> ListAvailabilityAsync(CancellationToken ct = default)
    {
        var resp = await _stub.ListAvailabilityAsync(
            new ListAvailabilityRequest(),
            deadline: Deadline(),
            cancellationToken: ct);
        return resp.Resources.Select(ToDto).ToList();
    }

    public async Task<CapacityChangeResponse> ReserveSeatsAsync(string enrolmentId, string resourceId, int seats, CancellationToken ct = default)
    {
        return await _stub.ReserveSeatsAsync(
            new ReserveSeatsRequest
            {
                EnrolmentId = enrolmentId,
                ResourceId = resourceId,
                Seats = seats
            },
            deadline: Deadline(),
            cancellationToken: ct);
    }

    public async Task<CapacityChangeResponse> AdjustReservationAsync(string enrolmentId, string newResourceId, int newSeats, CancellationToken ct = default)
    {
        return await _stub.AdjustReservationAsync(
            new AdjustReservationRequest
            {
                EnrolmentId = enrolmentId,
                NewResourceId = newResourceId,
                NewSeats = newSeats
            },
            deadline: Deadline(),
            cancellationToken: ct);
    }

    public async Task<CapacityChangeResponse> ReleaseSeatsAsync(string enrolmentId, CancellationToken ct = default)
    {
        return await _stub.ReleaseSeatsAsync(
            new ReleaseSeatsRequest { EnrolmentId = enrolmentId },
            deadline: Deadline(),
            cancellationToken: ct);
    }

    public async Task<IReadOnlyList<CourseAvailabilityResponse>> ResetCapacityAsync(CancellationToken ct = default)
    {
        var resp = await _stub.ResetCapacityAsync(
            new ResetCapacityRequest(),
            deadline: Deadline(),
            cancellationToken: ct);
        return resp.Resources.Select(ToDto).ToList();
    }

    public static IActionResult MapRpcException(RpcException ex)
    {
        var detail = string.IsNullOrWhiteSpace(ex.Status.Detail) ? ex.Message : ex.Status.Detail;
        return ex.StatusCode switch
        {
            StatusCode.InvalidArgument => new BadRequestObjectResult(new ErrorResponse(detail)),
            StatusCode.NotFound => new NotFoundObjectResult(new ErrorResponse(detail)),
            StatusCode.FailedPrecondition or StatusCode.AlreadyExists or StatusCode.ResourceExhausted
                => new ConflictObjectResult(new ErrorResponse(detail)),
            _ => new ObjectResult(new ErrorResponse($"Seat capacity service unavailable: {detail}"))
            {
                StatusCode = StatusCodes.Status503ServiceUnavailable
            }
        };
    }
}
