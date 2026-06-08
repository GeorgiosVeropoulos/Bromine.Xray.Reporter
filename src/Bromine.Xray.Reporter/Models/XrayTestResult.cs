using System.Text.Json.Serialization;

namespace Bromine.Xray.Reporter.Models;

public class XrayTestResult
{
    [JsonPropertyName("testKey")]
    public required string TestKey { get; set; }

    [JsonPropertyName("status")]
    public required string Status { get; set; }

    [JsonPropertyName("start")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Start { get; set; }

    [JsonPropertyName("finish")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Finish { get; set; }

    [JsonPropertyName("comment")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Comment { get; set; }

    [JsonPropertyName("evidences")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<XrayEvidence>? Evidences { get; set; }

    /// <summary>
    /// Per-row statuses for a Scenario Outline test, in feature-file order.
    /// Xray Cloud maps these to the Examples table rows defined on the test in Xray.
    /// Example: ["PASSED", "FAILED", "PASSED"] for a 3-row outline.
    /// </summary>
    [JsonPropertyName("examples")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? Examples { get; set; }
}

public class XrayEvidence
{
    [JsonPropertyName("data")]
    public required string Data { get; set; }

    [JsonPropertyName("filename")]
    public required string Filename { get; set; }

    [JsonPropertyName("contentType")]
    [JsonConverter(typeof(XrayContentTypeJsonConverter))]
    public XrayContentType ContentType { get; set; } = XrayContentType.Png;
}
