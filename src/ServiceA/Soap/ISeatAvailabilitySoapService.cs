using System.Runtime.Serialization;
using CoreWCF;

namespace Scm4394.ServiceA.Soap;

public static class SoapConstants
{
    public const string Namespace = "http://scm4394.training.local/soap/availability";
}

[DataContract(Namespace = SoapConstants.Namespace)]
public sealed class CourseAvailabilitySoapDto
{
    [DataMember(Order = 1)]
    public string ResourceId { get; set; } = string.Empty;

    [DataMember(Order = 2)]
    public string CourseName { get; set; } = string.Empty;

    [DataMember(Order = 3)]
    public int InitialCapacity { get; set; }

    [DataMember(Order = 4)]
    public int AvailableSeats { get; set; }

    [DataMember(Order = 5)]
    public int ReservedSeats { get; set; }
}

[DataContract(Namespace = SoapConstants.Namespace)]
public sealed class SoapFaultDetail
{
    [DataMember(Order = 1)]
    public string ErrorCode { get; set; } = string.Empty;

    [DataMember(Order = 2)]
    public string Message { get; set; } = string.Empty;

    [DataMember(Order = 3)]
    public string? ResourceId { get; set; }
}

[ServiceContract(Namespace = SoapConstants.Namespace)]
public interface ISeatAvailabilitySoapService
{
    [OperationContract(
        Name = "GetCourseAvailability",
        Action = SoapConstants.Namespace + "/ISeatAvailabilitySoapService/GetCourseAvailability",
        ReplyAction = SoapConstants.Namespace + "/ISeatAvailabilitySoapService/GetCourseAvailabilityResponse")]
    [FaultContract(typeof(SoapFaultDetail))]
    Task<CourseAvailabilitySoapDto> GetCourseAvailabilityAsync(string resourceId);

    [OperationContract(
        Name = "ListCourseAvailability",
        Action = SoapConstants.Namespace + "/ISeatAvailabilitySoapService/ListCourseAvailability",
        ReplyAction = SoapConstants.Namespace + "/ISeatAvailabilitySoapService/ListCourseAvailabilityResponse")]
    [FaultContract(typeof(SoapFaultDetail))]
    Task<List<CourseAvailabilitySoapDto>> ListCourseAvailabilityAsync();
}
