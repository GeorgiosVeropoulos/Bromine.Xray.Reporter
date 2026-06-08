using Bromine.Xray.Reporter.Models;

namespace Bromine.Xray.Reporter;

public interface IXrayTestReporter : IDisposable
{
    int ResultCount { get; }

    void StartExecution(string summary, string? description = null,
        string? environment = null, string? testPlanKey = null, string? testExecutionKey = null,
        List<string>? labels = null);

    Task StartExecutionAsync(string summary, string? description = null,
        string? environment = null, TestPlanRef? plan = null, TestExecutionRef? execution = null,
        List<string>? labels = null, CancellationToken cancellationToken = default);

    void LinkToParent(string parentIssueKey);

    Task<string> GetOrCreateTestPlanAsync(string summary, string label, string? description = null, CancellationToken cancellationToken = default);

    void StartTracking(string testKey);
    void AttachEvidence(string testKey, string base64Data, string filename, XrayContentType contentType = XrayContentType.Png);
    void AppendComment(string testKey, string text);
    void RecordResult(XrayTestResult result, string? label = null);
    Task<XrayExecutionResponse?> SubmitResultsAsync(CancellationToken cancellationToken = default);
}
