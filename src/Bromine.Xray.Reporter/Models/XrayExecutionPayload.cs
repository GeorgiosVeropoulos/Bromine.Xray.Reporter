using System.Text.Json.Serialization;

namespace Bromine.Xray.Reporter.Models;

public class XrayExecutionPayload
{
    [JsonPropertyName("testExecutionKey")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TestExecutionKey { get; set; }

    [JsonPropertyName("info")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public XrayExecutionInfo? Info { get; set; }

    [JsonPropertyName("tests")]
    public required List<XrayTestResult> Tests { get; set; }
}

public class XrayExecutionInfo
{
    [JsonPropertyName("project")]
    public required string Project { get; set; }

    [JsonPropertyName("summary")]
    public required string Summary { get; set; }

    [JsonPropertyName("description")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Description { get; set; }

    [JsonPropertyName("testPlanKey")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TestPlanKey { get; set; }

    [JsonPropertyName("startDate")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? StartDate { get; set; }

    [JsonPropertyName("finishDate")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? FinishDate { get; set; }

    [JsonPropertyName("testEnvironments")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? TestEnvironments { get; set; }

}
