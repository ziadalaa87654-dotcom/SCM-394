using CoreWCF;
using Grpc.Core;
using Scm4394.ServiceA.Clients;
using Scm4394.ServiceA.Models;

namespace Scm4394.ServiceA.Soap;

/// <summary>
/// Read-only SOAP 1.1 endpoint backed by Service B over gRPC.
/// </summary>
public sealed class SeatAvailabilitySoapService : ISeatAvailabilitySoapService
{
    private readonly ISeatCapacityClient _capacityClient;
    private readonly ILogger<SeatAvailabilitySoapService> _logger;

    public SeatAvailabilitySoapService(
        ISeatCapacityClient capacityClient,
        ILogger<SeatAvailabilitySoapService> logger)
    {
        _capacityClient = capacityClient;
        _logger = logger;
    }

    public async Task<CourseAvailabilitySoapDto> GetCourseAvailabilityAsync(string resourceId)
    {
        try
        {
            var course = await _capacityClient.GetAvailabilityAsync(resourceId ?? string.Empty);
            return Map(course);
        }
        catch (RpcException ex)
        {
            throw ToSoapFault(ex, resourceId);
        }
    }

    public async Task<List<CourseAvailabilitySoapDto>> ListCourseAvailabilityAsync()
    {
        try
        {
            var courses = await _capacityClient.ListAvailabilityAsync();
            return courses.Select(Map).ToList();
        }
        catch (RpcException ex)
        {
            throw ToSoapFault(ex, null);
        }
    }

    private static CourseAvailabilitySoapDto Map(CourseAvailabilityResponse item) => new()
    {
        ResourceId = item.ResourceId,
        CourseName = item.CourseName,
        InitialCapacity = item.InitialCapacity,
        AvailableSeats = item.AvailableSeats,
        ReservedSeats = item.ReservedSeats
    };

    private FaultException<SoapFaultDetail> ToSoapFault(RpcException ex, string? resourceId)
    {
        var detailText = string.IsNullOrWhiteSpace(ex.Status.Detail) ? ex.Message : ex.Status.Detail;
        var isClientFault = ex.StatusCode is StatusCode.InvalidArgument or StatusCode.NotFound;
        var faultCode = new FaultCode(isClientFault ? "Client" : "Server");

        _logger.LogWarning(
            "SOAP availability call failed [{StatusCode}] for resource '{ResourceId}': {Detail}",
            ex.StatusCode,
            resourceId,
            detailText);

        var faultDetail = new SoapFaultDetail
        {
            ErrorCode = ex.StatusCode.ToString().ToUpperInvariant(),
            Message = detailText,
            ResourceId = resourceId
        };

        return new FaultException<SoapFaultDetail>(
            faultDetail,
            new FaultReason(detailText),
            faultCode);
    }
}
