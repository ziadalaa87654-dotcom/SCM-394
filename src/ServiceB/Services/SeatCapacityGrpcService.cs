using Grpc.Core;
using Scm4394.Capacity.V1;
using Scm4394.ServiceB.Store;

namespace Scm4394.ServiceB.Services;

public sealed class SeatCapacityGrpcService : SeatCapacityService.SeatCapacityServiceBase
{
    private readonly SeatCapacityStore _store;
    private readonly ILogger<SeatCapacityGrpcService> _logger;

    public SeatCapacityGrpcService(SeatCapacityStore store, ILogger<SeatCapacityGrpcService> logger)
    {
        _store = store;
        _logger = logger;
    }

    private static AvailabilityResponse ToProto(ResourceStateSnapshot snapshot) => new()
    {
        ResourceId = snapshot.ResourceId,
        CourseName = snapshot.CourseName,
        InitialCapacity = snapshot.InitialCapacity,
        AvailableSeats = snapshot.AvailableSeats,
        ReservedSeats = snapshot.ReservedSeats
    };

    public override Task<AvailabilityResponse> GetAvailability(GetAvailabilityRequest request, ServerCallContext context)
    {
        try
        {
            var state = _store.GetAvailability(request.ResourceId);
            return Task.FromResult(ToProto(state));
        }
        catch (CapacityDomainException ex)
        {
            _logger.LogWarning("GetAvailability rejected [{StatusCode}]: {Message}", ex.GrpcStatusCode, ex.Message);
            throw new RpcException(new Status(ex.GrpcStatusCode, ex.Message));
        }
    }

    public override Task<ListAvailabilityResponse> ListAvailability(ListAvailabilityRequest request, ServerCallContext context)
    {
        var resp = new ListAvailabilityResponse();
        resp.Resources.AddRange(_store.ListAvailability().Select(ToProto));
        return Task.FromResult(resp);
    }

    public override Task<CapacityChangeResponse> ReserveSeats(ReserveSeatsRequest request, ServerCallContext context)
    {
        try
        {
            var result = _store.ReserveSeats(request.EnrolmentId, request.ResourceId, request.Seats);
            _logger.LogInformation(
                "Reserved {Seats} seat(s) on {ResourceId} for enrolment {EnrolmentId} (remaining={Remaining})",
                result.ReservedSeatsForEnrolment,
                result.ResourceId,
                result.EnrolmentId,
                result.AvailableSeats);

            return Task.FromResult(new CapacityChangeResponse
            {
                Success = true,
                EnrolmentId = result.EnrolmentId,
                ResourceId = result.ResourceId,
                ReservedSeatsForEnrolment = result.ReservedSeatsForEnrolment,
                AvailableSeats = result.AvailableSeats,
                Message = "Seats reserved successfully."
            });
        }
        catch (CapacityDomainException ex)
        {
            _logger.LogWarning("ReserveSeats rejected [{StatusCode}]: {Message}", ex.GrpcStatusCode, ex.Message);
            throw new RpcException(new Status(ex.GrpcStatusCode, ex.Message));
        }
    }

    public override Task<CapacityChangeResponse> AdjustReservation(AdjustReservationRequest request, ServerCallContext context)
    {
        try
        {
            var result = _store.AdjustReservation(request.EnrolmentId, request.NewResourceId, request.NewSeats);
            _logger.LogInformation(
                "Adjusted enrolment {EnrolmentId} to {Seats} seat(s) on {ResourceId} (remaining={Remaining})",
                result.EnrolmentId,
                result.ReservedSeatsForEnrolment,
                result.ResourceId,
                result.AvailableSeats);

            return Task.FromResult(new CapacityChangeResponse
            {
                Success = true,
                EnrolmentId = result.EnrolmentId,
                ResourceId = result.ResourceId,
                ReservedSeatsForEnrolment = result.ReservedSeatsForEnrolment,
                AvailableSeats = result.AvailableSeats,
                Message = "Reservation adjusted successfully."
            });
        }
        catch (CapacityDomainException ex)
        {
            _logger.LogWarning("AdjustReservation rejected [{StatusCode}]: {Message}", ex.GrpcStatusCode, ex.Message);
            throw new RpcException(new Status(ex.GrpcStatusCode, ex.Message));
        }
    }

    public override Task<CapacityChangeResponse> ReleaseSeats(ReleaseSeatsRequest request, ServerCallContext context)
    {
        try
        {
            var result = _store.ReleaseSeats(request.EnrolmentId);
            _logger.LogInformation(
                "Released seats for enrolment {EnrolmentId} on {ResourceId} (remaining={Remaining})",
                result.EnrolmentId,
                result.ResourceId,
                result.AvailableSeats);

            return Task.FromResult(new CapacityChangeResponse
            {
                Success = true,
                EnrolmentId = result.EnrolmentId,
                ResourceId = result.ResourceId,
                ReservedSeatsForEnrolment = 0,
                AvailableSeats = result.AvailableSeats,
                Message = "Seats released successfully."
            });
        }
        catch (CapacityDomainException ex)
        {
            _logger.LogWarning("ReleaseSeats rejected [{StatusCode}]: {Message}", ex.GrpcStatusCode, ex.Message);
            throw new RpcException(new Status(ex.GrpcStatusCode, ex.Message));
        }
    }

    public override Task<ListAvailabilityResponse> ResetCapacity(ResetCapacityRequest request, ServerCallContext context)
    {
        var states = _store.Reset();
        _logger.LogInformation("Reset all course capacities to initial seed values.");
        var resp = new ListAvailabilityResponse();
        resp.Resources.AddRange(states.Select(ToProto));
        return Task.FromResult(resp);
    }
}
