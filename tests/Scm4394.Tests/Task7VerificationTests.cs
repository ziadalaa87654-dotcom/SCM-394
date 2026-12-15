using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Xml.Linq;
using Grpc.Net.Client;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Scm4394.Capacity.V1;
using Scm4394.ServiceA;
using Scm4394.ServiceA.Models;
using Scm4394.ServiceA.Security;
using Scm4394.ServiceA.Soap;
using Scm4394.ServiceB;
using Scm4394.ServiceB.Store;
using Scm4394.Shared;
using Xunit;

namespace Scm4394.Tests;

public sealed class Task7VerificationTests
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    private sealed class VerificationEnv : IDisposable
    {
        public string SigningKey { get; }
        public WebApplicationFactory<ServiceBEntryPoint> FactoryB { get; }
        public WebApplicationFactory<ServiceAEntryPoint> FactoryA { get; }
        public HttpClient Client { get; }
        public ToggleableOutageHandler OutageHandler { get; }

        public VerificationEnv(AssignmentConfig? customConfig = null)
        {
            SigningKey = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            FactoryB = new WebApplicationFactory<ServiceBEntryPoint>();
            if (customConfig is not null)
            {
                FactoryB = FactoryB.WithWebHostBuilder(b => b.ConfigureServices(s =>
                {
                    s.AddSingleton(customConfig);
                    s.AddSingleton(new SeatCapacityStore(customConfig));
                }));
            }

            OutageHandler = new ToggleableOutageHandler(FactoryB.Server.CreateHandler());
            var channel = GrpcChannel.ForAddress("http://localhost", new GrpcChannelOptions
            {
                HttpHandler = OutageHandler
            });
            var grpcStub = new SeatCapacityService.SeatCapacityServiceClient(channel);

            FactoryA = new WebApplicationFactory<ServiceAEntryPoint>()
                .WithWebHostBuilder(b =>
                {
                    TestServiceHarness.ConfigureTestJwt(b, SigningKey);
                    b.ConfigureServices(s =>
                    {
                        if (customConfig is not null)
                        {
                            s.AddSingleton(customConfig);
                        }
                        s.RemoveAll<GrpcChannel>();
                        s.RemoveAll<SeatCapacityService.SeatCapacityServiceClient>();
                        s.AddSingleton(channel);
                        s.AddSingleton(grpcStub);
                    });
                });

            FactoryA.Server.AllowSynchronousIO = true;
            Client = FactoryA.CreateClient();
        }

        public HttpRequestMessage AuthRequest(HttpMethod method, string uri, string? token, object? body = null)
        {
            var req = new HttpRequestMessage(method, uri);
            if (token is not null)
            {
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            }
            if (body is not null)
            {
                req.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
            }
            return req;
        }

        public string Mint(string role = "user", string subject = "demo-user", string? issuer = null, string? audience = null, string? key = null, TimeSpan? lifetime = null) =>
            TestServiceHarness.MintJwtToken(
                key ?? SigningKey,
                role,
                subject,
                issuer ?? JwtRuntimeSettings.DefaultIssuer,
                audience ?? JwtRuntimeSettings.DefaultAudience,
                lifetime ?? TimeSpan.FromMinutes(15));

        public void Dispose()
        {
            Client.Dispose();
            FactoryA.Dispose();
            FactoryB.Dispose();
        }
    }

    [Fact]
    public async Task BusinessRuleBoundaries_FailedOperations_LeaveStateUnchanged()
    {
        using var env = new VerificationEnv();
        var adminToken = env.Mint(role: "admin");
        env.Client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", adminToken);

        // Below min (0) and above max (6) rejected before mutating state
        var zeroResp = await env.Client.PostAsJsonAsync("/api/enrolments", new { team_id = "t-min", course_id = "4394-R1", seats = 0 });
        Assert.Equal(HttpStatusCode.BadRequest, zeroResp.StatusCode);

        var sixResp = await env.Client.PostAsJsonAsync("/api/enrolments", new { team_id = "t-max", course_id = "4394-R1", seats = 6 });
        Assert.Equal(HttpStatusCode.BadRequest, sixResp.StatusCode);

        Assert.Empty((await env.Client.GetFromJsonAsync<List<EnrolmentResponse>>("/api/enrolments", JsonOpts))!);
        Assert.Equal(4414, (await env.Client.GetFromJsonAsync<CourseAvailabilityResponse>("/api/courses/4394-R1", JsonOpts))!.AvailableSeats);

        // Min boundary (1) and max boundary (5) succeed
        var oneResp = await env.Client.PostAsJsonAsync("/api/enrolments", new { team_id = "t-one", course_id = "4394-R1", seats = 1 });
        Assert.Equal(HttpStatusCode.Created, oneResp.StatusCode);
        var enr1 = (await oneResp.Content.ReadFromJsonAsync<EnrolmentResponse>(JsonOpts))!;

        var fiveResp = await env.Client.PostAsJsonAsync("/api/enrolments", new { team_id = "t-five", course_id = "4394-R1", seats = 5 });
        Assert.Equal(HttpStatusCode.Created, fiveResp.StatusCode);

        Assert.Equal(4408, (await env.Client.GetFromJsonAsync<CourseAvailabilityResponse>("/api/courses/4394-R1", JsonOpts))!.AvailableSeats);

        // Duplicate active enrolment for same team + course -> 409, state unchanged
        var dupResp = await env.Client.PostAsJsonAsync("/api/enrolments", new { team_id = "t-one", course_id = "4394-R1", seats = 2 });
        Assert.Equal(HttpStatusCode.Conflict, dupResp.StatusCode);
        Assert.Equal(2, (await env.Client.GetFromJsonAsync<List<EnrolmentResponse>>("/api/enrolments", JsonOpts))!.Count);
        Assert.Equal(4408, (await env.Client.GetFromJsonAsync<CourseAvailabilityResponse>("/api/courses/4394-R1", JsonOpts))!.AvailableSeats);

        // Failed PUT (out-of-range seats and colliding team+course) leave enrolment and capacity unchanged
        var badPutRange = await env.Client.PutAsJsonAsync($"/api/enrolments/{enr1.Id}", new { team_id = "t-one", course_id = "4394-R1", seats = 6 });
        Assert.Equal(HttpStatusCode.BadRequest, badPutRange.StatusCode);

        var badPutCollision = await env.Client.PutAsJsonAsync($"/api/enrolments/{enr1.Id}", new { team_id = "t-five", course_id = "4394-R1", seats = 3 });
        Assert.Equal(HttpStatusCode.Conflict, badPutCollision.StatusCode);

        var unchangedEnr1 = await env.Client.GetFromJsonAsync<EnrolmentResponse>($"/api/enrolments/{enr1.Id}", JsonOpts);
        Assert.Equal(1, unchangedEnr1!.Seats);
        Assert.Equal("t-one", unchangedEnr1.TeamId);
        Assert.Equal(4408, (await env.Client.GetFromJsonAsync<CourseAvailabilityResponse>("/api/courses/4394-R1", JsonOpts))!.AvailableSeats);

        // After cancelling enr1, same team can enrol again on same course
        var delResp = await env.Client.DeleteAsync($"/api/enrolments/{enr1.Id}");
        Assert.Equal(HttpStatusCode.OK, delResp.StatusCode);
        var reEnrolResp = await env.Client.PostAsJsonAsync("/api/enrolments", new { team_id = "t-one", course_id = "4394-R1", seats = 2 });
        Assert.Equal(HttpStatusCode.Created, reEnrolResp.StatusCode);
        Assert.Equal(4407, (await env.Client.GetFromJsonAsync<CourseAvailabilityResponse>("/api/courses/4394-R1", JsonOpts))!.AvailableSeats);
    }

    [Fact]
    public async Task InsufficientCapacity_OnCreateAndUpdate_LeavesStateUnchanged()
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

        using var env = new VerificationEnv(smallConfig);
        var adminToken = env.Mint(role: "admin");
        env.Client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", adminToken);

        var r1 = await env.Client.PostAsJsonAsync("/api/enrolments", new { team_id = "cap-t1", course_id = "4394-R1", seats = 3 });
        Assert.Equal(HttpStatusCode.Created, r1.StatusCode);
        var created = (await r1.Content.ReadFromJsonAsync<EnrolmentResponse>(JsonOpts))!;

        // Create exceeding remaining capacity (2 > 1) -> 409, state unchanged
        var overCreate = await env.Client.PostAsJsonAsync("/api/enrolments", new { team_id = "cap-t2", course_id = "4394-R1", seats = 2 });
        Assert.Equal(HttpStatusCode.Conflict, overCreate.StatusCode);
        Assert.Single((await env.Client.GetFromJsonAsync<List<EnrolmentResponse>>("/api/enrolments", JsonOpts))!);
        Assert.Equal(1, (await env.Client.GetFromJsonAsync<CourseAvailabilityResponse>("/api/courses/4394-R1", JsonOpts))!.AvailableSeats);

        // Update exceeding remaining capacity (3 -> 5 requires +2, only 1 available) -> 409, state unchanged
        var overUpdate = await env.Client.PutAsJsonAsync($"/api/enrolments/{created.Id}", new { team_id = "cap-t1", course_id = "4394-R1", seats = 5 });
        Assert.Equal(HttpStatusCode.Conflict, overUpdate.StatusCode);

        var fetched = await env.Client.GetFromJsonAsync<EnrolmentResponse>($"/api/enrolments/{created.Id}", JsonOpts);
        Assert.Equal(3, fetched!.Seats);
        Assert.Equal(1, (await env.Client.GetFromJsonAsync<CourseAvailabilityResponse>("/api/courses/4394-R1", JsonOpts))!.AvailableSeats);
    }

    [Fact]
    public async Task GrpcOutage_Returns503_AndRecoveryShowsStateUnchanged()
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

        using var env = new VerificationEnv(smallConfig);
        var adminToken = env.Mint(role: "admin");
        env.Client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", adminToken);

        var createResp = await env.Client.PostAsJsonAsync("/api/enrolments", new { team_id = "grpc-t1", course_id = "4394-R1", seats = 3 });
        Assert.Equal(HttpStatusCode.Created, createResp.StatusCode);
        var created = (await createResp.Content.ReadFromJsonAsync<EnrolmentResponse>(JsonOpts))!;

        env.OutageHandler.SimulateOutage = true;

        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await env.Client.GetAsync("/api/courses")).StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await env.Client.PostAsJsonAsync("/api/enrolments", new { team_id = "grpc-t2", course_id = "4394-R1", seats = 1 })).StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await env.Client.PutAsJsonAsync($"/api/enrolments/{created.Id}", new { team_id = "grpc-t1", course_id = "4394-R1", seats = 4 })).StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await env.Client.DeleteAsync($"/api/enrolments/{created.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await env.Client.PostAsync("/api/reset", null)).StatusCode);

        // Restore gRPC connectivity and verify both Service A and Service B states are unchanged
        env.OutageHandler.SimulateOutage = false;

        var enrolments = await env.Client.GetFromJsonAsync<List<EnrolmentResponse>>("/api/enrolments", JsonOpts);
        Assert.Single(enrolments!);
        Assert.Equal(EnrolmentStatus.ACTIVE, enrolments![0].Status);
        Assert.Equal(3, enrolments[0].Seats);

        var course = await env.Client.GetFromJsonAsync<CourseAvailabilityResponse>("/api/courses/4394-R1", JsonOpts);
        Assert.Equal(1, course!.AvailableSeats);
        Assert.Equal(3, course.ReservedSeats);
    }

    [Fact]
    public async Task JwtRejection_And_RoleRestrictions_LeaveStateUnchanged()
    {
        using var env = new VerificationEnv();
        var userToken = env.Mint(role: "user", subject: "student-1");
        var adminToken = env.Mint(role: "admin", subject: "admin-1");
        var expiredToken = env.Mint(role: "admin", lifetime: TimeSpan.FromMinutes(-5));
        var badSigToken = env.Mint(role: "admin", key: "wrong-signing-key-with-at-least-32-bytes!!");

        // Rejected JWT POST attempts leave state empty
        using (var noAuthPost = env.AuthRequest(HttpMethod.Post, "/api/enrolments", null, new { team_id = "sec-1", course_id = "4394-R1", seats = 2 }))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await env.Client.SendAsync(noAuthPost)).StatusCode);
        }
        using (var expPost = env.AuthRequest(HttpMethod.Post, "/api/enrolments", expiredToken, new { team_id = "sec-1", course_id = "4394-R1", seats = 2 }))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await env.Client.SendAsync(expPost)).StatusCode);
        }
        using (var badSigPost = env.AuthRequest(HttpMethod.Post, "/api/enrolments", badSigToken, new { team_id = "sec-1", course_id = "4394-R1", seats = 2 }))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await env.Client.SendAsync(badSigPost)).StatusCode);
        }

        // Valid user creates enrolment
        using var userCreate = env.AuthRequest(HttpMethod.Post, "/api/enrolments", userToken, new { team_id = "sec-1", course_id = "4394-R1", seats = 2 });
        var createResp = await env.Client.SendAsync(userCreate);
        Assert.Equal(HttpStatusCode.Created, createResp.StatusCode);
        var created = (await createResp.Content.ReadFromJsonAsync<EnrolmentResponse>(JsonOpts))!;

        // Non-admin PUT, DELETE, and RESET -> 403 Forbidden, state unchanged
        using (var userPut = env.AuthRequest(HttpMethod.Put, $"/api/enrolments/{created.Id}", userToken, new { team_id = "sec-1", course_id = "4394-R1", seats = 4 }))
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await env.Client.SendAsync(userPut)).StatusCode);
        }
        using (var userDel = env.AuthRequest(HttpMethod.Delete, $"/api/enrolments/{created.Id}", userToken))
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await env.Client.SendAsync(userDel)).StatusCode);
        }
        using (var userReset = env.AuthRequest(HttpMethod.Post, "/api/reset", userToken))
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await env.Client.SendAsync(userReset)).StatusCode);
        }

        using (var verifyGet = env.AuthRequest(HttpMethod.Get, $"/api/enrolments/{created.Id}", userToken))
        {
            var current = await (await env.Client.SendAsync(verifyGet)).Content.ReadFromJsonAsync<EnrolmentResponse>(JsonOpts);
            Assert.Equal(2, current!.Seats);
            Assert.Equal(EnrolmentStatus.ACTIVE, current.Status);
        }
        using (var verifyCourse = env.AuthRequest(HttpMethod.Get, "/api/courses/4394-R1", userToken))
        {
            var course = await (await env.Client.SendAsync(verifyCourse)).Content.ReadFromJsonAsync<CourseAvailabilityResponse>(JsonOpts);
            Assert.Equal(4412, course!.AvailableSeats);
        }

        // Admin PUT and DELETE succeed
        using (var adminPut = env.AuthRequest(HttpMethod.Put, $"/api/enrolments/{created.Id}", adminToken, new { team_id = "sec-1", course_id = "4394-R1", seats = 4 }))
        {
            Assert.Equal(HttpStatusCode.OK, (await env.Client.SendAsync(adminPut)).StatusCode);
        }
        using (var adminDel = env.AuthRequest(HttpMethod.Delete, $"/api/enrolments/{created.Id}", adminToken))
        {
            Assert.Equal(HttpStatusCode.OK, (await env.Client.SendAsync(adminDel)).StatusCode);
        }
    }

    [Fact]
    public async Task SoapListAvailability_And_Fault_LeaveStateUnchanged()
    {
        using var env = new VerificationEnv();
        var userToken = env.Mint(role: "user");

        using var createReq = env.AuthRequest(HttpMethod.Post, "/api/enrolments", userToken, new { team_id = "soap-list-team", course_id = "4394-R2", seats = 3 });
        var createResp = await env.Client.SendAsync(createReq);
        Assert.Equal(HttpStatusCode.Created, createResp.StatusCode);

        var listEnvelope =
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
            "<soapenv:Envelope xmlns:soapenv=\"http://schemas.xmlsoap.org/soap/envelope/\" " +
            $"xmlns:avail=\"{SoapConstants.Namespace}\">" +
            "<soapenv:Header/>" +
            "<soapenv:Body><avail:ListCourseAvailability/></soapenv:Body>" +
            "</soapenv:Envelope>";

        var listContent = new StringContent(listEnvelope, Encoding.UTF8, "text/xml");
        listContent.Headers.Add("SOAPAction", $"\"{SoapConstants.Namespace}/ISeatAvailabilitySoapService/ListCourseAvailability\"");
        var listResp = await env.Client.PostAsync("/soap/availability", listContent);
        Assert.Equal(HttpStatusCode.OK, listResp.StatusCode);

        var doc = XDocument.Parse(await listResp.Content.ReadAsStringAsync());
        XNamespace ns = SoapConstants.Namespace;
        var r2Node = doc.Descendants(ns + nameof(CourseAvailabilitySoapDto))
            .Single(x => x.Element(ns + "ResourceId")?.Value == "4394-R2");
        Assert.Equal("4416", r2Node.Element(ns + "AvailableSeats")?.Value);
        Assert.Equal("3", r2Node.Element(ns + "ReservedSeats")?.Value);

        // SOAP Fault for invalid resourceId leaves state unchanged
        var faultEnvelope =
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
            "<soapenv:Envelope xmlns:soapenv=\"http://schemas.xmlsoap.org/soap/envelope/\" " +
            $"xmlns:avail=\"{SoapConstants.Namespace}\">" +
            "<soapenv:Header/>" +
            "<soapenv:Body><avail:GetCourseAvailability><avail:resourceId>INVALID-SOAP-ID</avail:resourceId></avail:GetCourseAvailability></soapenv:Body>" +
            "</soapenv:Envelope>";

        var faultContent = new StringContent(faultEnvelope, Encoding.UTF8, "text/xml");
        faultContent.Headers.Add("SOAPAction", $"\"{SoapConstants.Namespace}/ISeatAvailabilitySoapService/GetCourseAvailability\"");
        var faultResp = await env.Client.PostAsync("/soap/availability", faultContent);
        Assert.Equal(HttpStatusCode.InternalServerError, faultResp.StatusCode);

        var faultDoc = XDocument.Parse(await faultResp.Content.ReadAsStringAsync());
        Assert.Equal("NOTFOUND", faultDoc.Descendants(ns + "ErrorCode").Single().Value);

        using var verifyCourse = env.AuthRequest(HttpMethod.Get, "/api/courses/4394-R2", userToken);
        var courseAfterFault = await (await env.Client.SendAsync(verifyCourse)).Content.ReadFromJsonAsync<CourseAvailabilityResponse>(JsonOpts);
        Assert.Equal(4416, courseAfterFault!.AvailableSeats);
    }
}
