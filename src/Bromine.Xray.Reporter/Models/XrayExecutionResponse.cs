using System.Text.Json.Serialization;

namespace Bromine.Xray.Reporter.Models;

public class XrayExecutionResponse
{
    [JsonPropertyName("key")]
    public string Key { get; set; } = "";

    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    [JsonPropertyName("self")]
    public string Self { get; set; } = "";
}
