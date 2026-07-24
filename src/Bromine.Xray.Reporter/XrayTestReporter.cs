using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Bromine.Xray.Reporter.Models;

namespace Bromine.Xray.Reporter;

public sealed class XrayTestReporter : IXrayTestReporter
{
    private readonly XrayOptions _options;
    private readonly IXrayCloudClient _client;
    private readonly ILogger _logger;
    private readonly ConcurrentDictionary<string, TrackedTest> _tracked = new();
    private readonly ConcurrentDictionary<string, ConcurrentBag<XrayEvidence>> _pendingEvidence = new();
    private readonly ConcurrentDictionary<string, System.Text.StringBuilder> _pendingComments = new();
    private bool _initialized;
    private DateTime _startTime;

    private readonly ExecutionContext _execution = new();

    /// <summary>
    /// Holds everything the reporter needs to know about the Test Execution being built.
    /// Populated by <see cref="StartExecution"/> / <see cref="StartExecutionAsync"/> /
    /// <see cref="LinkToParent"/>; read by <see cref="SubmitResultsAsync"/>.
    /// </summary>
    private sealed class ExecutionContext
    {
        /// <summary>
        /// The Jira issue summary (title) for the Test Execution.
        /// Used as <c>info.summary</c> when creating a new execution, and pushed via Jira REST
        /// to update the title on every reuse run so it always reflects the latest summary.
        /// Example: "Staging_GR_TestResults".
        /// </summary>
        public string? Summary { get; set; }

        /// <summary>
        /// The Jira issue description for the Test Execution, as rich ADF content (plain strings
        /// convert implicitly). The library appends a "Last run: ... | Duration: ..." paragraph
        /// to a copy on every submit, so the description always shows when the execution was
        /// last updated without mutating the caller's document.
        /// </summary>
        public AdfDocument? Description { get; set; }

        /// <summary>
        /// Jira key of the Test Plan to link this execution to (e.g. "PROJ-100").
        /// For new executions, sent in <c>info.testPlanKey</c> so Xray creates the link.
        /// For existing executions, used post-import via Jira issue link (Xray's import
        /// can't update this custom field on an existing execution).
        /// </summary>
        public string? TestPlanKey { get; set; }

        /// <summary>
        /// Jira key of the Test Execution itself (e.g. "PROJ-200"). When set, Xray's
        /// import endpoint UPDATES that execution instead of creating a new one — results
        /// are appended to existing test runs.
        /// </summary>
        public string? TestExecutionKey { get; set; }

        /// <summary>
        /// True when <see cref="TestExecutionKey"/> refers to an execution we found via label
        /// (not one we're about to create). Drives several behaviors:
        /// <list type="bullet">
        ///   <item>Omit <c>info</c> block from the import payload (Xray rejects updates to TestPlan/TestEnvironments custom fields).</item>
        ///   <item>Update summary/description via Jira REST instead.</item>
        ///   <item>Re-link the Test Plan via Jira issue link (vs. via <c>info.testPlanKey</c>).</item>
        ///   <item>Re-set labels (including the execution label) so the find-by-label flow keeps working.</item>
        /// </list>
        /// </summary>
        public bool IsExistingExecution { get; set; }

        /// <summary>
        /// The Jira label used to find this Test Execution across runs (e.g.
        /// "nightly-smoke-staging"). Set on the issue after creation so subsequent runs
        /// can find and reuse the same execution. Must be preserved when re-setting labels
        /// on reuse (Jira's labels field is replace-all, not merge).
        /// </summary>
        public string? ExecutionLabel { get; set; }

        /// <summary>
        /// Jira key of the parent issue (Epic, Story, etc.) to link the Test Execution to.
        /// Configured via <see cref="LinkToParent"/>. Set via Jira REST <c>PUT /issue/{key}</c>
        /// with <c>fields.parent</c> after the import succeeds. Optional.
        /// </summary>
        public string? ParentIssueKey { get; set; }

        /// <summary>
        /// Test Environments to set on the execution (e.g. ["Staging"]). Sent in
        /// <c>info.testEnvironments</c> when creating a new execution. Cannot be updated
        /// on an existing execution (Xray-managed custom field not on the edit screen).
        /// </summary>
        public List<string>? Environments { get; set; }

        /// <summary>
        /// Additional Jira labels to apply to the Test Execution (e.g. ["Smoke", "Staging"]).
        /// Merged with <see cref="ExecutionLabel"/> when setting labels on the issue.
        /// Used for grouping/filtering in Jira/Xray; not part of the test results themselves.
        /// </summary>
        public List<string>? Labels { get; set; }

        /// <summary>
        /// Arbitrary Jira fields to set on the Test Execution issue after import, keyed by field
        /// name or ID (e.g. a project-specific "Environment" select list). Distinct from
        /// <see cref="Environments"/>, which maps to Xray's own "Test Environments" field.
        /// Applied via Jira REST on every submit, so it works for reused executions too.
        /// </summary>
        public ConcurrentDictionary<string, object?> CustomFields { get; } = new();
    }

    public int ResultCount => _tracked.Count;

    public string? GetTrackedStatus(string testKey) =>
        _tracked.TryGetValue(testKey, out var t) ? t.Status : null;

    public XrayTestReporter(XrayOptions options, ILogger<XrayTestReporter>? logger = null)
    {
        _options = options;
        _logger = logger ?? NullLogger<XrayTestReporter>.Instance;
        _client = new XrayCloudClient(options);
    }

    /// <summary>
    /// Construct with an <see cref="ILoggerFactory"/> so both the reporter and the underlying
    /// <see cref="XrayCloudClient"/> get loggers. Use this overload when you want to see the
    /// HTTP payloads logged at Debug level.
    /// </summary>
    public XrayTestReporter(XrayOptions options, ILoggerFactory loggerFactory)
    {
        _options = options;
        _logger = loggerFactory.CreateLogger<XrayTestReporter>();
        _client = new XrayCloudClient(options, loggerFactory.CreateLogger<XrayCloudClient>());
    }

    public XrayTestReporter(XrayOptions options, IXrayCloudClient client, ILogger<XrayTestReporter>? logger = null)
    {
        _options = options;
        _client = client;
        _logger = logger ?? NullLogger<XrayTestReporter>.Instance;
    }

    public void StartExecution(string summary, AdfDocument? description = null,
        string? environment = null, string? testPlanKey = null, string? testExecutionKey = null,
        List<string>? labels = null)
    {
        _execution.Summary = summary;
        _execution.Description = description;
        _execution.TestPlanKey = testPlanKey;
        _execution.TestExecutionKey = testExecutionKey;
        _execution.Environments = environment is not null ? [environment] : null;
        _execution.Labels = labels;
        _startTime = DateTime.UtcNow;
        _initialized = true;
    }

    public async Task StartExecutionAsync(string summary, AdfDocument? description = null,
        string? environment = null, TestPlanRef? plan = null, TestExecutionRef? execution = null,
        List<string>? labels = null, CancellationToken cancellationToken = default)
    {
        string? testPlanKey = null;
        string? testExecutionKey = null;

        if (plan is not null)
        {
            // Explicit key bypasses find/create entirely
            testPlanKey = !string.IsNullOrEmpty(plan.Key)
                ? plan.Key
                : await _client.GetOrCreateTestPlanAsync(
                    _options.ProjectKey, plan.Summary, plan.Label, plan.Description, cancellationToken);
        }

        if (execution is not null)
        {
            testExecutionKey = await _client.FindTestExecutionAsync(
                _options.ProjectKey, execution.Label, cancellationToken);
            _execution.IsExistingExecution = testExecutionKey is not null;
            _execution.ExecutionLabel = execution.Label;
        }

        StartExecution(summary, description, environment, testPlanKey, testExecutionKey, labels);
    }

    public void LinkToParent(string parentIssueKey) => _execution.ParentIssueKey = parentIssueKey;

    /// <summary>
    /// Sets an arbitrary Jira field on the Test Execution issue — e.g. a project-specific
    /// "Environment" select list. This is distinct from the <c>environment</c> parameter of
    /// <see cref="StartExecution"/>, which maps to Xray's own "Test Environments" field.
    /// <para>
    /// <paramref name="fieldNameOrId"/> can be a display name ("Environment") or a field ID
    /// ("customfield_10055"). String values are auto-shaped from the field schema (select lists,
    /// multi-selects, rich-text); pass an <see cref="AdfDocument"/> or a pre-shaped object for
    /// full control. Applied via Jira REST after every import — works for new and reused
    /// executions — and failures are logged without blocking the import or other post-steps.
    /// Requires Jira credentials. Calling again with the same field overwrites the value.
    /// </para>
    /// </summary>
    public void SetField(string fieldNameOrId, object? value) =>
        _execution.CustomFields[fieldNameOrId] = value;

    /// <summary>
    /// Bulk variant of <see cref="SetField"/>: merges all entries into the buffered field map
    /// (last write per field wins). However many fields are buffered, they are resolved against
    /// one cached field-list lookup and applied in a single Jira update at submit time.
    /// </summary>
    public void SetFields(IReadOnlyDictionary<string, object?> fields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        foreach (var (nameOrId, value) in fields)
            _execution.CustomFields[nameOrId] = value;
    }

    /// <summary>
    /// Lists every Jira field (system + custom) with schema info — handy for discovering the
    /// names/IDs to map with <see cref="SetField"/>/<see cref="SetFields"/>. Requires Jira credentials.
    /// </summary>
    public Task<IReadOnlyList<JiraField>> GetJiraFieldsAsync(CancellationToken cancellationToken = default) =>
        _client.GetFieldsAsync(cancellationToken);

    public async Task<string> GetOrCreateTestPlanAsync(string summary, string label, AdfDocument? description = null, CancellationToken cancellationToken = default)
    {
        return await _client.GetOrCreateTestPlanAsync(_options.ProjectKey, summary, label, description, cancellationToken);
    }

    /// <summary>
    /// Start tracking a test key. Records the start time for this attempt.
    /// Thread-safe — call from [BeforeScenario] for each run/retry.
    /// </summary>
    public void StartTracking(string testKey)
    {
        var tracked = _tracked.GetOrAdd(testKey, _ => new TrackedTest());
        lock (tracked)
        {
            tracked.CurrentAttemptStart = DateTime.UtcNow;
        }
    }

    /// <summary>
    /// Attach evidence to a test key. Can be called from anywhere during the scenario.
    /// </summary>
    public void AttachEvidence(string testKey, string base64Data, string filename, XrayContentType contentType = XrayContentType.Png)
    {
        var bag = _pendingEvidence.GetOrAdd(testKey, _ => new ConcurrentBag<XrayEvidence>());
        bag.Add(new XrayEvidence { Data = base64Data, Filename = filename, ContentType = contentType });
    }

    /// <summary>
    /// Append a line of text to the comment buffered for this test key. Useful for incrementally
    /// recording step-by-step progress, log lines, or any context that should end up in the
    /// Xray test run's comment. Drained and prepended to <see cref="XrayTestResult.Comment"/>
    /// when <see cref="RecordResult"/> is called.
    /// </summary>
    public void AppendComment(string testKey, string text)
    {
        var sb = _pendingComments.GetOrAdd(testKey, _ => new System.Text.StringBuilder());
        lock (sb)
        {
            if (sb.Length > 0) sb.Append('\n');
            sb.Append(text);
        }
    }

    /// <summary>
    /// Record a test result. Each call adds an iteration (attempt) for the test key.
    /// Retries, ScenarioOutlines — all attempts are preserved. The overall status is the last attempt.
    /// Pass a label to identify the attempt (e.g. ScenarioOutline example data or retry number).
    /// </summary>
    public void RecordResult(XrayTestResult result, string? label = null)
    {
        // Drain any buffered AppendComment text and merge with the result's comment
        string? mergedComment = result.Comment;
        if (_pendingComments.TryRemove(result.TestKey, out var buffer))
        {
            string buffered;
            lock (buffer) { buffered = buffer.ToString(); }

            if (!string.IsNullOrEmpty(buffered))
            {
                mergedComment = string.IsNullOrEmpty(mergedComment)
                    ? buffered
                    : $"{buffered}\n{mergedComment}";
            }
        }

        if (mergedComment is not null)
            mergedComment = Truncate(mergedComment, _options.MaxCommentLength);

        var now = DateTime.UtcNow;
        var tracked = _tracked.GetOrAdd(result.TestKey, _ => new TrackedTest());

        lock (tracked)
        {
            var attemptStart = tracked.CurrentAttemptStart ?? now;
            var attemptNumber = tracked.Iterations.Count + 1;

            // Collect any pending evidence for this attempt
            List<XrayEvidence>? evidences = null;
            if (_pendingEvidence.TryRemove(result.TestKey, out var pending))
            {
                evidences = [..pending];
            }
            if (result.Evidences is { Count: > 0 })
            {
                evidences ??= [];
                evidences.AddRange(result.Evidences);
            }

            tracked.Iterations.Add(new Attempt
            {
                Label = label,
                Status = result.Status,
                Comment = mergedComment,
                Start = attemptStart,
                Finish = now,
                Evidences = evidences
            });

            if (tracked.Start == default || attemptStart < tracked.Start)
                tracked.Start = attemptStart;
            tracked.Finish = now;
            tracked.Status = ResolveOverallStatus(tracked.Iterations, _options.PassedStatus, _options.FailedStatus);
            tracked.CurrentAttemptStart = null;
        }
    }

    /// <summary>
    /// Submits results to Xray Cloud. Returns null if nothing to submit.
    /// Each test key includes all attempts as iterations.
    /// </summary>
    public async Task<XrayExecutionResponse?> SubmitResultsAsync(CancellationToken cancellationToken = default)
    {
        if (!_initialized || _tracked.IsEmpty)
        {
            _logger.LogInformation("Nothing to submit — initialized={Initialized}, results={Count}", _initialized, _tracked.Count);
            return null;
        }

        var finishTime = DateTime.UtcNow;
        var duration = finishTime - _startTime;

        var tests = new List<XrayTestResult>();
        foreach (var (testKey, tracked) in _tracked)
        {
            var testResult = new XrayTestResult
            {
                TestKey = testKey,
                Status = tracked.Status ?? XrayTestStatus.ToDo,
                Start = tracked.Start.ToString("yyyy-MM-ddTHH:mm:ss+00:00"),
                Finish = (tracked.Finish ?? finishTime).ToString("yyyy-MM-ddTHH:mm:ss+00:00"),
            };

            if (tracked.Iterations.Count == 1)
            {
                var single = tracked.Iterations[0];
                var body = FormatAttempt(single, includeHeaderEvenWithoutLabel: false);
                testResult.Comment = string.IsNullOrEmpty(body) ? null : body;
                testResult.Evidences = single.Evidences;
            }
            else if (tracked.Iterations.Count > 1)
            {
                var lines = tracked.Iterations
                    .Select(a => FormatAttempt(a, includeHeaderEvenWithoutLabel: true))
                    .Where(s => !string.IsNullOrEmpty(s));
                testResult.Comment = string.Join("\n---\n", lines);

                // Merge all evidence
                var allEvidence = tracked.Iterations
                    .Where(a => a.Evidences is { Count: > 0 })
                    .SelectMany(a => a.Evidences!)
                    .ToList();
                if (allEvidence.Count > 0)
                    testResult.Evidences = allEvidence;
            }

            // ScenarioOutline native support: emit per-row statuses as `examples`.
            // GroupBy preserves first-occurrence order = feature-file order (assuming the
            // consumer recorded rows in order). Each row's final attempt status wins.
            var labeledIterations = tracked.Iterations.Where(a => a.Label is not null).ToList();
            if (labeledIterations.Count > 0)
            {
                testResult.Examples = labeledIterations
                    .GroupBy(a => a.Label!)
                    .Select(g => g.Last().Status)
                    .ToList();
            }

            tests.Add(testResult);
        }

        var finalSummary = _execution.Summary ?? $"Test Execution - {DateTime.UtcNow:yyyy-MM-dd HH:mm}";
        var finalDescription = (_execution.Description?.Clone() ?? new AdfDocument())
            .Paragraph($"Last run: {finishTime:yyyy-MM-dd HH:mm} UTC | Duration: {duration:hh\\:mm\\:ss}");

        var payload = new XrayExecutionPayload
        {
            TestExecutionKey = _execution.TestExecutionKey,
            // Xray rejects info fields when updating an existing execution
            Info = _execution.IsExistingExecution ? null : new XrayExecutionInfo
            {
                Project = _options.ProjectKey,
                Summary = finalSummary,
                // Xray's import description is a plain string (and unreliable anyway) — the real
                // rich-text description is set via Jira REST below.
                Description = finalDescription.ToPlainText(),
                StartDate = _startTime.ToString("yyyy-MM-ddTHH:mm:ss+00:00"),
                FinishDate = finishTime.ToString("yyyy-MM-ddTHH:mm:ss+00:00"),
                TestPlanKey = _execution.TestPlanKey,
                TestEnvironments = _execution.Environments
            },
            Tests = tests
        };

        // For existing executions, update summary + description via Jira REST (Xray import ignores info on update)
        if (_execution.IsExistingExecution && !string.IsNullOrEmpty(_execution.TestExecutionKey))
        {
            try
            {
                await _client.UpdateSummaryAsync(_execution.TestExecutionKey, finalSummary, finalDescription, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Failed to update summary/description on {Key}", _execution.TestExecutionKey);
            }
        }

        var response = await _client.ImportExecutionAsync(payload, cancellationToken);

        if (!string.IsNullOrEmpty(response.Key))
        {
            // New execution created by Xray import — Xray's import endpoint doesn't reliably populate
            // the description via info.description, so set summary + description explicitly via Jira REST.
            // Also set the label so the execution can be found next time.
            if (!_execution.IsExistingExecution)
            {
                try
                {
                    await _client.UpdateSummaryAsync(response.Key, finalSummary, finalDescription, cancellationToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogWarning(ex, "Failed to set description on new execution {Key}", response.Key);
                }

                if (!string.IsNullOrEmpty(_execution.ExecutionLabel))
                {
                    try
                    {
                        var allLabels = new List<string> { _execution.ExecutionLabel };
                        if (_execution.Labels is { Count: > 0 })
                            allLabels.AddRange(_execution.Labels);
                        await _client.SetLabelsAsync(response.Key, allLabels, cancellationToken);
                        _logger.LogInformation("Created Test Execution {Key}, set label: {Label}", response.Key, _execution.ExecutionLabel);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        _logger.LogWarning(ex, "Failed to set label on {Key}", response.Key);
                    }
                }
            }

            if (_execution.IsExistingExecution && !string.IsNullOrEmpty(_execution.TestPlanKey))
            {
                try
                {
                    await _client.LinkIssueAsync(response.Key, _execution.TestPlanKey, "Test Plan", cancellationToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogWarning(ex, "Failed to link Test Plan {PlanKey} to {Key}", _execution.TestPlanKey, response.Key);
                }
            }

            if (!string.IsNullOrEmpty(_execution.ParentIssueKey))
            {
                try
                {
                    await _client.SetParentAsync(response.Key, _execution.ParentIssueKey, cancellationToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogWarning(ex, "Failed to set parent {ParentKey} on {Key}", _execution.ParentIssueKey, response.Key);
                }
            }

            // For new executions, labels were already set above (merged with execution label).
            // For existing executions, re-set labels — but include the execution label so it
            // survives the PUT (Jira's labels field is replace-all, not merge).
            if (_execution.IsExistingExecution && (_execution.Labels is { Count: > 0 } || !string.IsNullOrEmpty(_execution.ExecutionLabel)))
            {
                try
                {
                    var allLabels = new List<string>();
                    if (!string.IsNullOrEmpty(_execution.ExecutionLabel))
                        allLabels.Add(_execution.ExecutionLabel);
                    if (_execution.Labels is { Count: > 0 })
                        allLabels.AddRange(_execution.Labels);
                    await _client.SetLabelsAsync(response.Key, allLabels, cancellationToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogWarning(ex, "Failed to set labels on {Key}", response.Key);
                }
            }

            // Arbitrary Jira fields (e.g. a project-specific "Environment" select list) — set on
            // every submit so reused executions stay up to date too.
            if (!_execution.CustomFields.IsEmpty)
            {
                try
                {
                    await _client.SetIssueFieldsAsync(response.Key,
                        new Dictionary<string, object?>(_execution.CustomFields), cancellationToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogWarning(ex, "Failed to set Jira fields on {Key}", response.Key);
                }
            }
        }

        return response;
    }

    public void Dispose() => _client.Dispose();

    /// <summary>
    /// Overall PASSED only if every example row's last attempt matches <paramref name="passedStatus"/>.
    /// For retries (no labels), last attempt wins.
    /// </summary>
    private static string ResolveOverallStatus(List<Attempt> iterations, string passedStatus, string failedStatus)
    {
        var hasLabels = iterations.Any(a => a.Label is not null);

        if (!hasLabels)
            return iterations[^1].Status;

        // Group by label, take each group's last attempt status
        var lastStatusPerLabel = iterations
            .GroupBy(a => a.Label)
            .Select(g => g.Last().Status);

        return lastStatusPerLabel.All(s => s == passedStatus)
            ? passedStatus
            : failedStatus;
    }

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..(maxLength - 3)] + "...";

    /// <summary>
    /// Renders a single attempt: header line + comment (if any).
    /// </summary>
    private static string FormatAttempt(Attempt attempt, bool includeHeaderEvenWithoutLabel)
    {
        var dur = attempt.Finish - attempt.Start;
        var sb = new System.Text.StringBuilder();

        if (attempt.Label is not null)
            sb.Append($"[{attempt.Label}] {attempt.Status} ({dur:mm\\:ss})");
        else if (includeHeaderEvenWithoutLabel)
            sb.Append($"{attempt.Status} ({dur:mm\\:ss})");

        if (!string.IsNullOrEmpty(attempt.Comment))
        {
            if (sb.Length > 0) sb.Append('\n');
            sb.Append(attempt.Comment);
        }

        return sb.ToString();
    }

    private class Attempt
    {
        public string? Label { get; init; }
        public required string Status { get; init; }
        public string? Comment { get; init; }
        public DateTime Start { get; init; }
        public DateTime Finish { get; init; }
        public List<XrayEvidence>? Evidences { get; init; }
    }

    private class TrackedTest
    {
        public DateTime Start { get; set; }
        public DateTime? Finish { get; set; }
        public string? Status { get; set; }
        public DateTime? CurrentAttemptStart { get; set; }
        public List<Attempt> Iterations { get; } = [];
    }
}
