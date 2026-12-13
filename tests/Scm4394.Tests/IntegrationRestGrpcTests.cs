using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Grpc.Net.Client;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Scm4394.Capacity.V1;
using Scm4394.ServiceA;
using Scm4394.ServiceA.Models;
using Scm4394.ServiceB;
using Scm4394.ServiceB.Store;
using Scm4394.Shared;
using Xunit;

namespace Scm4394.Tests;

internal sealed class ToggleableOutageHandler : DelegatingHandler
{
    public bool SimulateOutage { get; set; }

    public ToggleableOutageHandler(HttpMessageHandler innerHandler) : base(innerHandler) { }

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        if (SimulateOutage)
        {
            throw new HttpRequestException("Simulated Service B gRPC outage.");
        }

        var response = await base.SendAsync(request, cancellationToken);
        response.Version = request.Version;
        return response;
    }
}

public sealed class IntegrationRestGrpcTests
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    private static (
        WebApplicationFactory<ServiceBEntryPoint> FactoryB,
        WebApplicationFactory<ServiceAEntryPoint> FactoryA,
        HttpClient HttpClient,
        ToggleableOutageHandler OutageHandler) CreateEnv(AssignmentConfig? customConfig = null)
    {
        var factoryB = new WebApplicationFactory<ServiceBEntryPoint>();
        if (customConfig is not null)
        {
            factoryB = factoryB.WithWebHostBuilder(b => b.ConfigureServices(s =>
            {
                s.AddSingleton(customConfig);
                s.AddSingleton(new SeatCapacityStore(customConfig));
            }));
        }

        var outageHandler = new ToggleableOutageHandler(factoryB.Server.CreateHandler());
        var channel = GrpcChannel.ForAddress("http://localhost", new GrpcChannelOptions { HttpHandler = outageHandler });
        var grpcStub = new SeatCapacityService.SeatCapacityServiceClient(channel);

        var signingKey = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var factoryA = new WebApplicationFactory<ServiceAEntryPoint>()
            .WithWebHostBuilder(b =>
            {
                TestServiceHarness.ConfigureTestJwt(b, signingKey);
                b.ConfigureServices(s =>
                {
                    if (customConfig is not null)
                    {
                        s.AddSingleton(customConfig);
                    }
                    s.AddSingleton(grpcStub);
                });
            });

        var client = factoryA.CreateClient();
        var adminToken = TestServiceHarness.MintJwtToken(signingKey, role: "admin", subject: "integration-admin");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", adminToken);

        return (factoryB, factoryA, client, outageHandler);
    }

    [Fact]
    public async Task SeedCourses_And_SwaggerOpenApi_AreServed()
    {
        var (factoryB, factoryA, client, _) = CreateEnv();
        using (factoryB)
        using (factoryA)
        {
            var courses = await client.GetFromJsonAsync<List<CourseAvailabilityResponse>>("/api/courses", JsonOpts);
            Assert.NotNull(courses);
            var byId = courses.ToDictionary(c => c.ResourceId);
            Assert.Equal(4414, byId["4394-R1"].InitialCapacity);
            Assert.Equal(4419, byId["4394-R2"].InitialCapacity);
            Assert.Equal(4424, byId["4394-R3"].InitialCapacity);

            var swaggerJson = await client.GetStringAsync("/swagger/v1/swagger.json");
            Assert.Contains("/api/enrolments", swaggerJson);
            Assert.Contains("EnrolmentCreateRequest", swaggerJson);

            var swaggerUi = await client.GetAsync("/swagger/index.html");
            Assert.Equal(HttpStatusCode.OK, swaggerUi.StatusCode);
        }
    }

    [Fact]
    public async Task RestCrudLifecycle_And_Reset_WorkAcrossGrpc()
    {
        var (factoryB, factoryA, client, _) = CreateEnv();
        using (factoryB)
        using (factoryA)
        {
            var createResp = await client.PostAsJsonAsync("/api/enrolments", new
            {
                team_id = "team-alpha",
                course_id = "4394-R1",
                seats = 3
            });
            Assert.Equal(HttpStatusCode.Created, createResp.StatusCode);
            var created = await createResp.Content.ReadFromJsonAsync<EnrolmentResponse>(JsonOpts);
            Assert.NotNull(created);
            Assert.Equal(EnrolmentStatus.ACTIVE, created.Status);
            Assert.Equal(4411, created.RemainingCapacity);

            var fetched = await client.GetFromJsonAsync<EnrolmentResponse>($"/api/enrolments/{created.Id}", JsonOpts);
            Assert.Equal("team-alpha", fetched!.TeamId);

            var putResp = await client.PutAsJsonAsync($"/api/enrolments/{created.Id}", new
            {
                team_id = "team-alpha",
                course_id = "4394-R1",
                seats = 5
            });
            Assert.Equal(HttpStatusCode.OK, putResp.StatusCode);
            var updated = await putResp.Content.ReadFromJsonAsync<EnrolmentResponse>(JsonOpts);
            Assert.Equal(4409, updated!.RemainingCapacity);

            var moveResp = await client.PutAsJsonAsync($"/api/enrolments/{created.Id}", new
            {
                team_id = "team-alpha",
                course_id = "4394-R2",
                seats = 2
            });
            Assert.Equal(HttpStatusCode.OK, moveResp.StatusCode);
            var moved = await moveResp.Content.ReadFromJsonAsync<EnrolmentResponse>(JsonOpts);
            Assert.Equal(4417, moved!.RemainingCapacity);
            Assert.Equal(4414, (await client.GetFromJsonAsync<CourseAvailabilityResponse>("/api/courses/4394-R1", JsonOpts))!.AvailableSeats);

            var delResp = await client.DeleteAsync($"/api/enrolments/{created.Id}");
            Assert.Equal(HttpStatusCode.OK, delResp.StatusCode);
            var cancelled = await delResp.Content.ReadFromJsonAsync<EnrolmentResponse>(JsonOpts);
            Assert.Equal(EnrolmentStatus.CANCELLED, cancelled!.Status);
            Assert.Equal(4419, cancelled.RemainingCapacity);

            var dupDel = await client.DeleteAsync($"/api/enrolments/{created.Id}");
            Assert.Equal(HttpStatusCode.Conflict, dupDel.StatusCode);
            Assert.Equal(4419, (await client.GetFromJsonAsync<CourseAvailabilityResponse>("/api/courses/4394-R2", JsonOpts))!.AvailableSeats);

            var resetResp = await client.PostAsync("/api/reset", content: null);
            Assert.Equal(HttpStatusCode.OK, resetResp.StatusCode);
            var allEnrolments = await client.GetFromJsonAsync<List<EnrolmentResponse>>("/api/enrolments", JsonOpts);
            Assert.Empty(allEnrolments!);
        }
    }

    [Fact]
    public async Task BusinessRules_And_ValidationBoundaries_AreEnforced()
    {
        var (factoryB, factoryA, client, _) = CreateEnv();
        using (factoryB)
        using (factoryA)
        {
            var zeroSeats = await client.PostAsJsonAsync("/api/enrolments", new { team_id = "t1", course_id = "4394-R1", seats = 0 });
            Assert.Equal(HttpStatusCode.BadRequest, zeroSeats.StatusCode);

            var sixSeats = await client.PostAsJsonAsync("/api/enrolments", new { team_id = "t1", course_id = "4394-R1", seats = 6 });
            Assert.Equal(HttpStatusCode.BadRequest, sixSeats.StatusCode);

            var okFive = await client.PostAsJsonAsync("/api/enrolments", new { team_id = "t1", course_id = "4394-R1", seats = 5 });
            Assert.Equal(HttpStatusCode.Created, okFive.StatusCode);

            var dupTeamCourse = await client.PostAsJsonAsync("/api/enrolments", new { team_id = "t1", course_id = "4394-R1", seats = 1 });
            Assert.Equal(HttpStatusCode.Conflict, dupTeamCourse.StatusCode);
            Assert.Equal(4409, (await client.GetFromJsonAsync<CourseAvailabilityResponse>("/api/courses/4394-R1", JsonOpts))!.AvailableSeats);

            var unknownCourse = await client.PostAsJsonAsync("/api/enrolments", new { team_id = "t2", course_id = "4394-R99", seats = 2 });
            Assert.Equal(HttpStatusCode.NotFound, unknownCourse.StatusCode);
        }
    }

    [Fact]
    public async Task InsufficientCapacity_And_GrpcOutage_LeaveStateUnchanged()
    {
        var smallConfig = new AssignmentConfig
        {
            StudentId = "2124393",
            AssignmentNumber = 4394,
            Project = "Training: Enrolment / Seat capacity",
            Namespace = "scm-4394",
            InitialResources =
            [
                new ResourceSeed { ResourceId = "4394-R1", CourseName = "Course 4394-R1", InitialCapacity = 4 }
            ]
        };

        var (factoryB, factoryA, client, outageHandler) = CreateEnv(smallConfig);
        using (factoryB)
        using (factoryA)
        {
            var r1 = await client.PostAsJsonAsync("/api/enrolments", new { team_id = "team-a", course_id = "4394-R1", seats = 3 });
            Assert.Equal(HttpStatusCode.Created, r1.StatusCode);
            var created = await r1.Content.ReadFromJsonAsync<EnrolmentResponse>(JsonOpts);

            var r2 = await client.PostAsJsonAsync("/api/enrolments", new { team_id = "team-b", course_id = "4394-R1", seats = 2 });
            Assert.Equal(HttpStatusCode.Conflict, r2.StatusCode);
            Assert.Equal(1, (await client.GetFromJsonAsync<CourseAvailabilityResponse>("/api/courses/4394-R1", JsonOpts))!.AvailableSeats);

            // Simulate Service B gRPC outage
            outageHandler.SimulateOutage = true;

            var failPost = await client.PostAsJsonAsync("/api/enrolments", new { team_id = "team-c", course_id = "4394-R1", seats = 1 });
            Assert.Equal(HttpStatusCode.ServiceUnavailable, failPost.StatusCode);
            Assert.Single((await client.GetFromJsonAsync<List<EnrolmentResponse>>("/api/enrolments", JsonOpts))!);

            var failPut = await client.PutAsJsonAsync($"/api/enrolments/{created!.Id}", new { team_id = "team-a", course_id = "4394-R1", seats = 4 });
            Assert.Equal(HttpStatusCode.ServiceUnavailable, failPut.StatusCode);
            Assert.Equal(3, (await client.GetFromJsonAsync<EnrolmentResponse>($"/api/enrolments/{created.Id}", JsonOpts))!.Seats);

            var failDel = await client.DeleteAsync($"/api/enrolments/{created.Id}");
            Assert.Equal(HttpStatusCode.ServiceUnavailable, failDel.StatusCode);
            Assert.Equal(EnrolmentStatus.ACTIVE, (await client.GetFromJsonAsync<EnrolmentResponse>($"/api/enrolments/{created.Id}", JsonOpts))!.Status);
        }
    }
}
