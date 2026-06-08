namespace Bromine.Xray.Reporter.Models;

/// <summary>
/// Configuration for connecting to Xray Cloud (and optionally Jira Cloud for parent/labels/transitions).
/// </summary>
public class XrayOptions
{
    /// <summary>Xray Cloud API client ID.</summary>
    public required string ClientId { get; set; }

    /// <summary>Xray Cloud API client secret.</summary>
    public required string ClientSecret { get; set; }

    /// <summary>Jira project key (e.g. "PROJ"). Used as the target project for test executions.</summary>
    public required string ProjectKey { get; set; }

    /// <summary>Xray Cloud base URL. Override only for self-hosted-style proxies or non-standard tenants.</summary>
    public string CloudBaseUrl { get; set; } = "https://xray.cloud.getxray.app";

    /// <summary>Maximum length for failure comments. Longer comments are truncated with an ellipsis.</summary>
    public int MaxCommentLength { get; set; } = 2000;

    /// <summary>
    /// The status string that represents a successful test in your Xray project.
    /// Defaults to <see cref="XrayTestStatus.Passed"/> ("PASSED"). Override if your Xray admin
    /// renamed the success status (e.g. "PASS", "OK", "SUCCESS").
    /// Used by the overall-status resolver to determine PASSED vs FAILED for ScenarioOutlines.
    /// </summary>
    public string PassedStatus { get; set; } = XrayTestStatus.Passed;

    /// <summary>
    /// The status string that represents a failed test in your Xray project.
    /// Defaults to <see cref="XrayTestStatus.Failed"/> ("FAILED"). Override if your Xray admin
    /// renamed the failure status (e.g. "FAIL", "FAILURE").
    /// </summary>
    public string FailedStatus { get; set; } = XrayTestStatus.Failed;

    /// <summary>Jira Cloud credentials. Required for find/create operations, parent linking, and transitions.</summary>
    public required JiraOptions Jira { get; set; }

    /// <summary>
    /// Throws <see cref="ArgumentException"/> if required fields are missing or invalid.
    /// Called automatically by <see cref="XrayCloudClient"/> on construction.
    /// </summary>
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(ClientId))
            throw new ArgumentException("XrayOptions.ClientId is required.", nameof(ClientId));
        if (string.IsNullOrWhiteSpace(ClientSecret))
            throw new ArgumentException("XrayOptions.ClientSecret is required.", nameof(ClientSecret));
        if (string.IsNullOrWhiteSpace(ProjectKey))
            throw new ArgumentException("XrayOptions.ProjectKey is required.", nameof(ProjectKey));
        if (string.IsNullOrWhiteSpace(CloudBaseUrl))
            throw new ArgumentException("XrayOptions.CloudBaseUrl cannot be empty.", nameof(CloudBaseUrl));
        if (MaxCommentLength < 10)
            throw new ArgumentException("XrayOptions.MaxCommentLength must be at least 10.", nameof(MaxCommentLength));
        if (Jira is null)
            throw new ArgumentException("XrayOptions.Jira is required.", nameof(Jira));
    }
}
