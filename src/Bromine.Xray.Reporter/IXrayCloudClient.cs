using Bromine.Xray.Reporter.Models;

namespace Bromine.Xray.Reporter;

public interface IXrayCloudClient : IDisposable
{
    Task AuthenticateAsync(CancellationToken cancellationToken = default);
    Task<XrayExecutionResponse> ImportExecutionAsync(XrayExecutionPayload payload, CancellationToken cancellationToken = default);

    Task<string?> FindIssueByLabelAsync(string projectKey, string issueType, string label, CancellationToken cancellationToken = default);
    Task<List<string>> FindIssuesByLabelAsync(string projectKey, string issueType, string label, int maxResults = 5, CancellationToken cancellationToken = default);
    Task<string> CreateIssueAsync(string projectKey, string issueType, string summary, AdfDocument? description = null, List<string>? labels = null, CancellationToken cancellationToken = default);
    Task<string> GetOrCreateTestPlanAsync(string projectKey, string summary, string label, AdfDocument? description = null, CancellationToken cancellationToken = default);
    Task<string?> FindTestExecutionAsync(string projectKey, string label, CancellationToken cancellationToken = default);

    Task UpdateSummaryAsync(string issueKey, string summary, AdfDocument? description = null, CancellationToken cancellationToken = default);
    Task SetParentAsync(string issueKey, string parentKey, CancellationToken cancellationToken = default);
    Task SetLabelsAsync(string issueKey, List<string> labels, CancellationToken cancellationToken = default);
    Task SetIssueFieldsAsync(string issueKey, IReadOnlyDictionary<string, object?> fields, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<JiraField>> GetFieldsAsync(CancellationToken cancellationToken = default);
    Task TransitionIssueAsync(string issueKey, string transitionName, CancellationToken cancellationToken = default);
    Task LinkIssueAsync(string issueKey, string parentKey, string linkType = "is child of", CancellationToken cancellationToken = default);
}
