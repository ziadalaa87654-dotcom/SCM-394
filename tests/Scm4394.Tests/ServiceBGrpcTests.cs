using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Scm4394.Capacity.V1;
using Scm4394.ServiceB;
using Scm4394.ServiceB.Store;
using Scm4394.Shared;
using Xunit;

namespace Scm4394.Tests;

internal sealed class ResponseVersionHandler : DelegatingHandler
{
    public ResponseVersionHandler(HttpMessageHandler innerHandler) : base(innerHandler) { }

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        var response = await base.SendAsync(request, cancellationToken);
        response.Version = request.Version;
        return response;
    }
}

public sealed class ServiceBGrpcTests
{
    private static (WebApplicationFactory<ServiceBEntryPoint> Factory, SeatCapacityService.SeatCapacityServiceClient Client) CreateClient(
        AssignmentConfig? customConfig = null)
    {
        var factory = new WebApplicationFactory<ServiceBEntryPoint>();
        if (customConfig is not null)
        {
            factory = factory.WithWebHostBuilder(builder =>
            {
                builder.ConfigureServices(services =>
                {
                    services.AddSingleton(customConfig);
                    services.AddSingleton(new SeatCapacityStore(customConfig));
                });
            });
        }

        var handler = new ResponseVersionHandler(factory.Server.CreateHandler());
        var channel = GrpcChannel.ForAddress("http://localhost", new GrpcChannelOptions { HttpHandler = handler });
        return (factory, new SeatCapacityService.SeatCapacityServiceClient(channel));
    }

    [Fact]
    public async Task SeedData_And_Availability_MatchConfig()
    {
        var (factory, client) = CreateClient();
        using (factory)
        {
            var resp = await client.ListAvailabilityAsync(new ListAvailabilityRequest());
            var byId = resp.Resources.ToDictionary(r => r.ResourceId);

            Assert.Equal(3, byId.Count);
            Assert.Equal(4414, byId["4394-R1"].InitialCapacity);
            Assert.Equal(4414, byId["4394-R1"].AvailableSeats);
            Assert.Equal(4419, byId["4394-R2"].InitialCapacity);
            Assert.Equal(4424, byId["4394-R3"].InitialCapacity);

            var single = await client.GetAvailabilityAsync(new GetAvailabilityRequest { ResourceId = "4394-R2" });
            Assert.Equal(4419, single.AvailableSeats);
        }
    }

    [Fact]
    public async Task InvalidRequests_AreRejected_AndStateUnchanged()
    {
        var (factory, client) = CreateClient();
        using (factory)
        {
            var exUnknown = await Assert.ThrowsAsync<RpcException>(() =>
                client.GetAvailabilityAsync(new GetAvailabilityRequest { ResourceId = "UNKNOWN" }).ResponseAsync);
            Assert.Equal(StatusCode.NotFound, exUnknown.StatusCode);

            var exBadSeats = await Assert.ThrowsAsync<RpcException>(() =>
                client.ReserveSeatsAsync(new ReserveSeatsRequest
                {
                    EnrolmentId = "ENR-1",
                    ResourceId = "4394-R1",
                    Seats = 0
                }).ResponseAsync);
            Assert.Equal(StatusCode.InvalidArgument, exBadSeats.StatusCode);

            var avail = await client.GetAvailabilityAsync(new GetAvailabilityRequest { ResourceId = "4394-R1" });
            Assert.Equal(4414, avail.AvailableSeats);
        }
    }

    [Fact]
    public async Task ReserveAdjustRelease_AndPreventDuplicateRelease()
    {
        var (factory, client) = CreateClient();
        using (factory)
        {
            var res = await client.ReserveSeatsAsync(new ReserveSeatsRequest
            {
                EnrolmentId = "ENR-100",
                ResourceId = "4394-R1",
                Seats = 4
            });
            Assert.True(res.Success);
            Assert.Equal(4410, res.AvailableSeats);

            var dupReserve = await Assert.ThrowsAsync<RpcException>(() =>
                client.ReserveSeatsAsync(new ReserveSeatsRequest
                {
                    EnrolmentId = "ENR-100",
                    ResourceId = "4394-R1",
                    Seats = 1
                }).ResponseAsync);
            Assert.Equal(StatusCode.AlreadyExists, dupReserve.StatusCode);

            var adj1 = await client.AdjustReservationAsync(new AdjustReservationRequest
            {
                EnrolmentId = "ENR-100",
                NewResourceId = "4394-R1",
                NewSeats = 2
            });
            Assert.Equal(4412, adj1.AvailableSeats);

            var adj2 = await client.AdjustReservationAsync(new AdjustReservationRequest
            {
                EnrolmentId = "ENR-100",
                NewResourceId = "4394-R2",
                NewSeats = 3
            });
            Assert.Equal(4416, adj2.AvailableSeats);
            Assert.Equal(4414, (await client.GetAvailabilityAsync(new GetAvailabilityRequest { ResourceId = "4394-R1" })).AvailableSeats);

            var rel = await client.ReleaseSeatsAsync(new ReleaseSeatsRequest { EnrolmentId = "ENR-100" });
            Assert.True(rel.Success);
            Assert.Equal(4419, rel.AvailableSeats);

            var dupRel = await Assert.ThrowsAsync<RpcException>(() =>
                client.ReleaseSeatsAsync(new ReleaseSeatsRequest { EnrolmentId = "ENR-100" }).ResponseAsync);
            Assert.Equal(StatusCode.FailedPrecondition, dupRel.StatusCode);
            Assert.Equal(4419, (await client.GetAvailabilityAsync(new GetAvailabilityRequest { ResourceId = "4394-R2" })).AvailableSeats);
        }
    }

    [Fact]
    public async Task InsufficientCapacity_IsRejected_AndStateUnchanged()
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

        var (factory, client) = CreateClient(smallConfig);
        using (factory)
        {
            await client.ReserveSeatsAsync(new ReserveSeatsRequest
            {
                EnrolmentId = "ENR-1",
                ResourceId = "4394-R1",
                Seats = 3
            });

            var exCap = await Assert.ThrowsAsync<RpcException>(() =>
                client.ReserveSeatsAsync(new ReserveSeatsRequest
                {
                    EnrolmentId = "ENR-2",
                    ResourceId = "4394-R1",
                    Seats = 2
                }).ResponseAsync);
            Assert.Equal(StatusCode.FailedPrecondition, exCap.StatusCode);

            var avail = await client.GetAvailabilityAsync(new GetAvailabilityRequest { ResourceId = "4394-R1" });
            Assert.Equal(1, avail.AvailableSeats);
        }
    }
}
