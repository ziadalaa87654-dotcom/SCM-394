using System.Net;
using System.Text;
using System.Xml.Linq;
using Scm4394.ServiceA.Soap;
using Xunit;

namespace Scm4394.Tests;

public sealed class Task3SoapTests
{
    private static async Task<HttpResponseMessage> PostSoapGetAvailabilityAsync(HttpClient client, string resourceId)
    {
        var envelope =
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
            "<soapenv:Envelope xmlns:soapenv=\"http://schemas.xmlsoap.org/soap/envelope/\" " +
            $"xmlns:avail=\"{SoapConstants.Namespace}\">" +
            "<soapenv:Header/>" +
            "<soapenv:Body>" +
            "<avail:GetCourseAvailability>" +
            $"<avail:resourceId>{WebUtility.HtmlEncode(resourceId)}</avail:resourceId>" +
            "</avail:GetCourseAvailability>" +
            "</soapenv:Body>" +
            "</soapenv:Envelope>";

        var content = new StringContent(envelope, Encoding.UTF8, "text/xml");
        content.Headers.Add("SOAPAction", $"\"{SoapConstants.Namespace}/ISeatAvailabilitySoapService/GetCourseAvailability\"");
        return await client.PostAsync("/soap/availability", content);
    }

    [Fact]
    public async Task Wsdl_IsExposed_AndDescribesSoap11AvailabilityContract()
    {
        using var harness = new TestServiceHarness();

        var wsdlResponse = await harness.Client.GetAsync("/soap/availability?singlewsdl");
        Assert.Equal(HttpStatusCode.OK, wsdlResponse.StatusCode);

        var wsdl = await wsdlResponse.Content.ReadAsStringAsync();
        Assert.Contains("definitions", wsdl);
        Assert.Contains("GetCourseAvailability", wsdl);
        Assert.Contains("ListCourseAvailability", wsdl);
        Assert.Contains("BasicHttpBinding_ISeatAvailabilitySoapService", wsdl);
    }

    [Fact]
    public async Task Soap_ReflectsRestTransaction_AndRemainsInternalWithoutJwt()
    {
        using var harness = new TestServiceHarness();
        var userToken = harness.MintToken(role: "user");

        using var createReq = harness.CreateAuthorizedRequest(
            HttpMethod.Post,
            "/api/enrolments",
            userToken,
            new { team_id = "soap-team-1", course_id = "4394-R1", seats = 4 });
        using var createResp = await harness.Client.SendAsync(createReq);
        Assert.Equal(HttpStatusCode.Created, createResp.StatusCode);

        // SOAP endpoint is internal (no JWT header required per Task 5b)
        using var soapResp = await PostSoapGetAvailabilityAsync(harness.Client, "4394-R1");
        Assert.Equal(HttpStatusCode.OK, soapResp.StatusCode);

        var xml = await soapResp.Content.ReadAsStringAsync();
        var doc = XDocument.Parse(xml);
        XNamespace ns = SoapConstants.Namespace;

        var availableSeats = doc.Descendants(ns + "AvailableSeats").Single().Value;
        var reservedSeats = doc.Descendants(ns + "ReservedSeats").Single().Value;

        Assert.Equal("4410", availableSeats);
        Assert.Equal("4", reservedSeats);
    }

    [Fact]
    public async Task Soap_ReturnsSoapFault_ForInvalidResourceId()
    {
        using var harness = new TestServiceHarness();

        using var soapResp = await PostSoapGetAvailabilityAsync(harness.Client, "INVALID-999");
        Assert.Equal(HttpStatusCode.InternalServerError, soapResp.StatusCode);

        var xml = await soapResp.Content.ReadAsStringAsync();
        var doc = XDocument.Parse(xml);
        XNamespace soap11 = "http://schemas.xmlsoap.org/soap/envelope/";
        XNamespace ns = SoapConstants.Namespace;

        var fault = doc.Descendants(soap11 + "Fault").SingleOrDefault();
        Assert.NotNull(fault);
        Assert.Contains("Unknown resource_id 'INVALID-999'", fault!.Element("faultstring")?.Value ?? string.Empty);
        Assert.Equal("NOTFOUND", doc.Descendants(ns + "ErrorCode").Single().Value);
    }
}
