using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Scm4394.ServiceA.Clients;
using Scm4394.ServiceA.Models;
using Scm4394.ServiceA.Store;
using Scm4394.Shared;

namespace Scm4394.ServiceA.Controllers;

[ApiController]
[Produces("application/json")]
public sealed class SystemController : ControllerBase
{
    private readonly AssignmentConfig _config;
    private readonly EnrolmentStore _store;
    private readonly ISeatCapacityClient _capacityClient;

    public SystemController(
        AssignmentConfig config,
        EnrolmentStore store,
        ISeatCapacityClient capacityClient)
    {
        _config = config;
        _store = store;
        _capacityClient = capacityClient;
    }

    /// <summary>Service health check and assignment metadata.</summary>
    [HttpGet("/health")]
    [AllowAnonymous]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public IActionResult Health() => Ok(new
    {
        status = "ok",
        service = "enrolment-service",
        assignmentNumber = _config.AssignmentNumber,
        project = _config.Project,
        @namespace = _config.Namespace
    });

    /// <summary>Reset all enrolments and Service B capacities to initial seed data.</summary>
    [HttpPost("/api/reset")]
    [Authorize(Roles = "admin")]
    [ProducesResponseType(typeof(ResetResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Reset(CancellationToken ct)
    {
        await _store.Gate.WaitAsync(ct);
        try
        {
            IReadOnlyList<CourseAvailabilityResponse> courses;
            try
            {
                courses = await _capacityClient.ResetCapacityAsync(ct);
            }
            catch (RpcException ex)
            {
                return SeatCapacityGrpcClient.MapRpcException(ex);
            }

            _store.Reset();
            return Ok(new ResetResponse(
                "All enrolments and course capacities reset to initial seed data.",
                courses));
        }
        finally
        {
            _store.Gate.Release();
        }
    }
}
