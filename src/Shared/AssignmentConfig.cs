using System.Text.Json;
using System.Text.Json.Serialization;

namespace Scm4394.Shared;

public sealed class AssignmentConfig
{
    [JsonPropertyName("studentId")]
    public string StudentId { get; set; } = string.Empty;

    [JsonPropertyName("assignmentNumber")]
    public int AssignmentNumber { get; set; }

    [JsonPropertyName("project")]
    public string Project { get; set; } = string.Empty;

    [JsonPropertyName("namespace")]
    public string Namespace { get; set; } = string.Empty;

    [JsonPropertyName("businessRules")]
    public BusinessRulesConfig BusinessRules { get; set; } = new();

    [JsonPropertyName("initialResources")]
    public List<ResourceSeed> InitialResources { get; set; } = new();

    public static AssignmentConfig Load(string? explicitPath = null)
    {
        var path = explicitPath ?? Environment.GetEnvironmentVariable("ASSIGNMENT_CONFIG_PATH");
        if (string.IsNullOrWhiteSpace(path))
        {
            path = FindConfigInParents(AppContext.BaseDirectory)
                ?? FindConfigInParents(Directory.GetCurrentDirectory())
                ?? throw new FileNotFoundException("Could not locate assignment-config.json.");
        }

        var json = File.ReadAllText(path);
        return JsonSerializer.Deserialize<AssignmentConfig>(json)
            ?? throw new InvalidOperationException("Failed to deserialize assignment-config.json.");
    }

    private static string? FindConfigInParents(string startDir)
    {
        var dir = new DirectoryInfo(startDir);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "assignment-config.json");
            if (File.Exists(candidate))
            {
                return candidate;
            }
            dir = dir.Parent;
        }
        return null;
    }
}

public sealed class BusinessRulesConfig
{
    [JsonPropertyName("description")]
    public string Description { get; set; } = string.Empty;

    [JsonPropertyName("maxActiveEnrolmentsPerTeamPerCourse")]
    public int MaxActiveEnrolmentsPerTeamPerCourse { get; set; } = 1;

    [JsonPropertyName("maxSeatsPerEnrolment")]
    public int MaxSeatsPerEnrolment { get; set; } = 5;

    [JsonPropertyName("minSeatsPerEnrolment")]
    public int MinSeatsPerEnrolment { get; set; } = 1;
}

public sealed class ResourceSeed
{
    [JsonPropertyName("resourceId")]
    public string ResourceId { get; set; } = string.Empty;

    [JsonPropertyName("courseName")]
    public string CourseName { get; set; } = string.Empty;

    [JsonPropertyName("initialCapacity")]
    public int InitialCapacity { get; set; }
}
