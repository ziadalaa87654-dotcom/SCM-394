using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Scm4394.ServiceA.Clients;
using Scm4394.ServiceA.Models;

namespace Scm4394.ServiceA.Controllers;

[ApiController]
[Authorize]
[Route("api/courses")]
[Produces("application/json")]
public sealed class CoursesController : ControllerBase
{
    private readonly ISeatCapacityClient _capacityClient;

    public CoursesController(ISeatCapacityClient capacityClient)
    {
        _capacityClient = capacityClient;
    }

    /// <summary>List all course capacities via Service B (gRPC).</summary>
    [HttpGet]
    [ProducesResponseType(typeof(IReadOnlyList<CourseAvailabilityResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> ListCourses(CancellationToken ct)
    {
        try
        {
            var courses = await _capacityClient.ListAvailabilityAsync(ct);
            return Ok(courses);
        }
        catch (RpcException ex)
        {
            return SeatCapacityGrpcClient.MapRpcException(ex);
        }
    }

    /// <summary>Get availability for a single course via Service B (gRPC).</summary>
    [HttpGet("{courseId}")]
    [ProducesResponseType(typeof(CourseAvailabilityResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> GetCourse(string courseId, CancellationToken ct)
    {
        try
        {
            var course = await _capacityClient.GetAvailabilityAsync(courseId, ct);
            return Ok(course);
        }
        catch (RpcException ex)
        {
            return SeatCapacityGrpcClient.MapRpcException(ex);
        }
    }
}
