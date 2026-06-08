using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Bromine.Xray.Reporter.Models;

namespace Bromine.Xray.Reporter;

public sealed class XrayCloudClient : IXrayCloudClient
{
    private readonly HttpClient _http;
    private readonly ILogger _logger;
    private readonly XrayCredentials _xray;
    private readonly JiraCredentials _jira;
    private string? _token;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    /// <summary>Xray Cloud API credentials and base URL.</summary>
    private sealed record XrayCredentials(string BaseUrl, string ClientId, string ClientSecret);

    /// <summary>Jira Cloud REST credentials. Optional — only required for find/create, parent, labels, transitions.</summary>
    private sealed class JiraCredentials
    {
        public string BaseUrl { get; init; } = "";
        public string? Email { get; init; }
        public string? ApiToken { get; init; }

        /// <summary>True only when both Email and ApiToken are set.</summary>
        public bool IsConfigured =>
            !string.IsNullOrEmpty(Email) && !string.IsNullOrEmpty(ApiToken);

        /// <summary>
        /// Throws <see cref="InvalidOperationException"/> if Jira credentials are missing.
        /// Returns the Basic-auth header value (base64 of "email:token") ready for the Authorization header.
        /// </summary>
        public string GetBasicAuthOrThrow(string operationDescription)
        {
            if (!IsConfigured)
                throw new InvalidOperationException(
                    $"Jira credentials (JiraOptions.Email + JiraOptions.ApiToken) are required to {operationDescription}.");
            return Convert.ToBase64String(Encoding.UTF8.GetBytes($"{Email}:{ApiToken}"));
        }
    }

    public XrayCloudClient(XrayOptions options, ILogger<XrayCloudClient>? logger = null)
        : this(options, new HttpClient { Timeout = TimeSpan.FromMinutes(5) }, logger) { }

    public XrayCloudClient(XrayOptions options, HttpClient httpClient, ILogger<XrayCloudClient>? logger = null)
    {
        options.Validate();
        _xray = new XrayCredentials(
            BaseUrl: options.CloudBaseUrl.TrimEnd('/'),
            ClientId: options.ClientId,
            ClientSecret: options.ClientSecret);
        _jira = new JiraCredentials
        {
            BaseUrl = options.Jira.BaseUrl?.TrimEnd('/') ?? "",
            Email = options.Jira.Email,
            ApiToken = options.Jira.ApiToken
        };
        _http = httpClient;
        _logger = logger ?? NullLogger<XrayCloudClient>.Instance;
    }

    public async Task AuthenticateAsync(CancellationToken cancellationToken = default)
    {
        var payload = new { client_id = _xray.ClientId, client_secret = _xray.ClientSecret };
        var response = await _http.PostAsJsonAsync($"{_xray.BaseUrl}/api/v2/authenticate", payload, cancellationToken);
        response.EnsureSuccessStatusCode();

        _token = JsonSerializer.Deserialize<string>(await response.Content.ReadAsStringAsync(cancellationToken));

        if (string.IsNullOrEmpty(_token))
            throw new InvalidOperationException("Xray Cloud authentication returned an empty token.");
    }

    public async Task<XrayExecutionResponse> ImportExecutionAsync(XrayExecutionPayload payload, CancellationToken cancellationToken = default)
    {
        if (_token is null)
            await AuthenticateAsync(cancellationToken);

        var jsonPayload = JsonSerializer.Serialize(payload, JsonOptions);
        _logger.LogDebug("Xray import payload: {Payload}", jsonPayload);

        var response = await SendWithRetryAsync("Xray import", () =>
        {
            var request = new HttpRequestMessage(HttpMethod.Post, $"{_xray.BaseUrl}/api/v2/import/execution")
            {
                Content = new StringContent(jsonPayload, Encoding.UTF8, "application/json")
            };
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _token);
            return request;
        }, cancellationToken);

        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        return JsonSerializer.Deserialize<XrayExecutionResponse>(body)
               ?? throw new InvalidOperationException($"Failed to parse Xray response: {body}");
    }

    public async Task TransitionIssueAsync(string issueKey, string transitionName, CancellationToken cancellationToken = default)
    {
        var authValue = _jira.GetBasicAuthOrThrow("transition issues");

        var transitionsResponse = await SendJiraRequest(HttpMethod.Get,
            $"{_jira.BaseUrl}/rest/api/3/issue/{issueKey}/transitions", authValue, cancellationToken: cancellationToken);

        var transitionsDoc = JsonDocument.Parse(transitionsResponse);
        string? transitionId = null;
        foreach (var t in transitionsDoc.RootElement.GetProperty("transitions").EnumerateArray())
        {
            if (t.GetProperty("name").GetString()?.Equals(transitionName, StringComparison.OrdinalIgnoreCase) == true)
            {
                transitionId = t.GetProperty("id").GetString();
                break;
            }
        }

        if (transitionId is null)
            throw new InvalidOperationException($"Transition '{transitionName}' not found on issue {issueKey}.");

        var body = JsonSerializer.Serialize(new { transition = new { id = transitionId } });
        await SendJiraRequest(HttpMethod.Post,
            $"{_jira.BaseUrl}/rest/api/3/issue/{issueKey}/transitions", authValue, body, cancellationToken);
    }

    public async Task UpdateSummaryAsync(string issueKey, string summary, string? description = null, CancellationToken cancellationToken = default)
    {
        var authValue = _jira.GetBasicAuthOrThrow("update issues");

        var fields = new Dictionary<string, object> { ["summary"] = summary };
        if (description is not null)
        {
            fields["description"] = new
            {
                type = "doc",
                version = 1,
                content = new[]
                {
                    new
                    {
                        type = "paragraph",
                        content = new[] { new { type = "text", text = description } }
                    }
                }
            };
        }

        var body = JsonSerializer.Serialize(new { fields });

        await SendJiraRequest(HttpMethod.Put,
            $"{_jira.BaseUrl}/rest/api/3/issue/{issueKey}", authValue, body, cancellationToken);
    }

    public async Task SetParentAsync(string issueKey, string parentKey, CancellationToken cancellationToken = default)
    {
        var authValue = _jira.GetBasicAuthOrThrow("set parent");

        var body = JsonSerializer.Serialize(new
        {
            fields = new { parent = new { key = parentKey } }
        });

        await SendJiraRequest(HttpMethod.Put,
            $"{_jira.BaseUrl}/rest/api/3/issue/{issueKey}", authValue, body, cancellationToken);
    }

    public async Task SetLabelsAsync(string issueKey, List<string> labels, CancellationToken cancellationToken = default)
    {
        var authValue = _jira.GetBasicAuthOrThrow("set labels");

        var body = JsonSerializer.Serialize(new
        {
            fields = new { labels }
        });

        await SendJiraRequest(HttpMethod.Put,
            $"{_jira.BaseUrl}/rest/api/3/issue/{issueKey}", authValue, body, cancellationToken);
    }

    public async Task<string?> FindIssueByLabelAsync(string projectKey, string issueType, string label, CancellationToken cancellationToken = default)
    {
        var all = await FindIssuesByLabelAsync(projectKey, issueType, label, maxResults: 1, cancellationToken);
        return all.Count > 0 ? all[0] : null;
    }

    /// <summary>
    /// Returns matching issue keys ordered by creation time (oldest first).
    /// Useful for detecting concurrent creates — if more than one exists, the earliest wins.
    /// </summary>
    public async Task<List<string>> FindIssuesByLabelAsync(string projectKey, string issueType, string label, int maxResults = 5, CancellationToken cancellationToken = default)
    {
        var authValue = _jira.GetBasicAuthOrThrow("search issues");

        var jql = $"project = {projectKey} AND issuetype = \"{issueType}\" AND labels = \"{label}\" ORDER BY created ASC";
        var body = JsonSerializer.Serialize(new { jql, fields = new[] { "key" }, maxResults });

        var responseBody = await SendJiraRequest(HttpMethod.Post,
            $"{_jira.BaseUrl}/rest/api/3/search/jql", authValue, body, cancellationToken);
        var doc = JsonDocument.Parse(responseBody);

        var keys = new List<string>();
        foreach (var issue in doc.RootElement.GetProperty("issues").EnumerateArray())
        {
            var key = issue.GetProperty("key").GetString();
            if (!string.IsNullOrEmpty(key))
                keys.Add(key);
        }
        return keys;
    }

    public async Task<string> CreateIssueAsync(string projectKey, string issueType, string summary, string? description = null, List<string>? labels = null, CancellationToken cancellationToken = default)
    {
        var authValue = _jira.GetBasicAuthOrThrow("create issues");

        var fields = new Dictionary<string, object>
        {
            ["project"] = new { key = projectKey },
            ["issuetype"] = new { name = issueType },
            ["summary"] = summary
        };

        if (description is not null)
            fields["description"] = new
            {
                type = "doc",
                version = 1,
                content = new[]
                {
                    new
                    {
                        type = "paragraph",
                        content = new[] { new { type = "text", text = description } }
                    }
                }
            };

        if (labels is { Count: > 0 })
            fields["labels"] = labels;

        var body = JsonSerializer.Serialize(new { fields });
        var responseBody = await SendJiraRequest(HttpMethod.Post,
            $"{_jira.BaseUrl}/rest/api/3/issue", authValue, body, cancellationToken);

        var doc = JsonDocument.Parse(responseBody);
        return doc.RootElement.GetProperty("key").GetString()
               ?? throw new InvalidOperationException($"Failed to parse created issue key: {responseBody}");
    }

    /// <summary>
    /// Find an existing Test Plan by label, or create one. Concurrency-safe:
    /// uses jittered retry before creating to reduce races, and verifies after creating
    /// that no concurrent job won — earliest-created plan wins (deterministic by JQL ORDER BY).
    /// </summary>
    public async Task<string> GetOrCreateTestPlanAsync(string projectKey, string summary, string label, string? description = null, CancellationToken cancellationToken = default)
    {
        // First check
        var existing = await FindIssueByLabelAsync(projectKey, "Test Plan", label, cancellationToken);
        if (existing is not null)
            return existing;

        // Jittered retry — gives concurrent jobs a chance to finish their create + index propagation
        var jitterMs = Random.Shared.Next(500, 3000);
        _logger.LogInformation("Test Plan with label '{Label}' not found, waiting {JitterMs}ms before retry to avoid concurrent creates", label, jitterMs);
        await Task.Delay(jitterMs, cancellationToken);

        existing = await FindIssueByLabelAsync(projectKey, "Test Plan", label, cancellationToken);
        if (existing is not null)
        {
            _logger.LogInformation("Another job created Test Plan {Key} during retry window", existing);
            return existing;
        }

        // Still not found — create it
        var created = await CreateIssueAsync(projectKey, "Test Plan", summary, description, [label], cancellationToken);
        _logger.LogInformation("Created Test Plan {Key}: {Summary}", created, summary);

        // Wait for Jira's search index to propagate, then verify nobody else created concurrently
        await Task.Delay(2000, cancellationToken);
        var all = await FindIssuesByLabelAsync(projectKey, "Test Plan", label, maxResults: 5, cancellationToken);
        if (all.Count > 1 && all[0] != created)
        {
            _logger.LogWarning("Concurrent Test Plan creation detected for label '{Label}'. We created {Ours} but {Winner} was created earlier. Using {Winner}.", label, created, all[0], all[0]);
            return all[0];
        }
        return created;
    }

    public async Task<string?> FindTestExecutionAsync(string projectKey, string label, CancellationToken cancellationToken = default)
    {
        var existingKey = await FindIssueByLabelAsync(projectKey, "Test Execution", label, cancellationToken);
        if (existingKey is not null)
            _logger.LogInformation("Found existing Test Execution {Key} (label: {Label})", existingKey, label);
        return existingKey;
    }

    public async Task LinkIssueAsync(string issueKey, string parentKey, string linkType = "is child of", CancellationToken cancellationToken = default)
    {
        var authValue = _jira.GetBasicAuthOrThrow("link issues");

        var body = JsonSerializer.Serialize(new
        {
            type = new { name = linkType },
            inwardIssue = new { key = issueKey },
            outwardIssue = new { key = parentKey }
        });

        await SendJiraRequest(HttpMethod.Post,
            $"{_jira.BaseUrl}/rest/api/3/issueLink", authValue, body, cancellationToken);
    }

    private async Task<string> SendJiraRequest(HttpMethod method, string url, string authValue, string? jsonBody = null, CancellationToken cancellationToken = default)
    {
        var response = await SendWithRetryAsync("Jira", () =>
        {
            var request = new HttpRequestMessage(method, url);
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Basic", authValue);

            if (jsonBody is not null)
                request.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");

            return request;
        }, cancellationToken);

        return await response.Content.ReadAsStringAsync(cancellationToken);
    }

    /// <summary>
    /// Sends an HTTP request, retrying on 429 (rate limit) and 5xx (server errors).
    /// Honors the Retry-After header when present; otherwise uses exponential backoff: 1s, 2s, 4s.
    /// Max 4 total attempts.
    /// </summary>
    private async Task<HttpResponseMessage> SendWithRetryAsync(string apiName, Func<HttpRequestMessage> requestFactory, CancellationToken cancellationToken)
    {
        const int maxAttempts = 4;
        var delays = new[] { 1000, 2000, 4000 };

        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var request = requestFactory();
            var response = await _http.SendAsync(request, cancellationToken);

            if (response.IsSuccessStatusCode)
                return response;

            var status = (int)response.StatusCode;
            var isRetryable = status == 429 || status >= 500;

            if (!isRetryable || attempt == maxAttempts)
            {
                var errBody = await response.Content.ReadAsStringAsync(cancellationToken);
                throw new HttpRequestException($"{apiName} API failed ({status}): {errBody}");
            }

            // Honor Retry-After header (seconds) if provided, otherwise exponential backoff
            int delayMs;
            if (response.Headers.RetryAfter?.Delta is { } delta)
                delayMs = (int)delta.TotalMilliseconds;
            else if (response.Headers.RetryAfter?.Date is { } date)
                delayMs = (int)Math.Max(0, (date - DateTimeOffset.UtcNow).TotalMilliseconds);
            else
                delayMs = delays[attempt - 1];

            _logger.LogWarning("{Api} {Status} on attempt {Attempt}, retrying in {DelayMs}ms", apiName, status, attempt, delayMs);
            response.Dispose();
            await Task.Delay(delayMs, cancellationToken);
        }

        // Unreachable
        throw new InvalidOperationException("SendWithRetryAsync exhausted retries without throwing.");
    }

    public void Dispose() => _http.Dispose();
}
