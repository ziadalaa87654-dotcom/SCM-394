using Microsoft.OpenApi.Any;
using Microsoft.OpenApi.Models;
using Scm4394.ServiceA.Models;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace Scm4394.ServiceA.Swagger;

public sealed class ExampleSchemaFilter : ISchemaFilter
{
    public void Apply(OpenApiSchema schema, SchemaFilterContext context)
    {
        if (context.Type == typeof(EnrolmentCreateRequest))
        {
            schema.Example = new OpenApiObject
            {
                ["team_id"] = new OpenApiString("team-alpha"),
                ["course_id"] = new OpenApiString("4394-R1"),
                ["seats"] = new OpenApiInteger(3)
            };
        }
        else if (context.Type == typeof(EnrolmentUpdateRequest))
        {
            schema.Example = new OpenApiObject
            {
                ["team_id"] = new OpenApiString("team-alpha"),
                ["course_id"] = new OpenApiString("4394-R1"),
                ["seats"] = new OpenApiInteger(5)
            };
        }
        else if (context.Type == typeof(EnrolmentResponse))
        {
            schema.Example = new OpenApiObject
            {
                ["id"] = new OpenApiString("ENR-0001"),
                ["team_id"] = new OpenApiString("team-alpha"),
                ["course_id"] = new OpenApiString("4394-R1"),
                ["seats"] = new OpenApiInteger(3),
                ["status"] = new OpenApiString("ACTIVE"),
                ["remaining_capacity"] = new OpenApiInteger(4411),
                ["created_at"] = new OpenApiString("2026-12-09T16:00:00Z"),
                ["updated_at"] = new OpenApiString("2026-12-09T16:00:00Z")
            };
        }
        else if (context.Type == typeof(CourseAvailabilityResponse))
        {
            schema.Example = new OpenApiObject
            {
                ["resource_id"] = new OpenApiString("4394-R1"),
                ["course_name"] = new OpenApiString("Course 4394-R1"),
                ["initial_capacity"] = new OpenApiInteger(4414),
                ["available_seats"] = new OpenApiInteger(4411),
                ["reserved_seats"] = new OpenApiInteger(3)
            };
        }
        else if (context.Type == typeof(ErrorResponse))
        {
            schema.Example = new OpenApiObject
            {
                ["detail"] = new OpenApiString("Team 'team-alpha' already has an active enrolment for course '4394-R1'.")
            };
        }
    }
}
