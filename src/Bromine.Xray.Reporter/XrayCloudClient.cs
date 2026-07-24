using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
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

    public async Task UpdateSummaryAsync(string issueKey, string summary, AdfDocument? description = null, CancellationToken cancellationToken = default)
    {
        var authValue = _jira.GetBasicAuthOrThrow("update issues");

        var fields = new Dictionary<string, object> { ["summary"] = summary };
        if (description is not null)
            fields["description"] = description.ToJsonNode();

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

    public async Task<string> CreateIssueAsync(string projectKey, string issueType, string summary, AdfDocument? description = null, List<string>? labels = null, CancellationToken cancellationToken = default)
    {
        var authValue = _jira.GetBasicAuthOrThrow("create issues");

        var fields = new Dictionary<string, object>
        {
            ["project"] = new { key = projectKey },
            ["issuetype"] = new { name = issueType },
            ["summary"] = summary
        };

        if (description is not null)
            fields["description"] = description.ToJsonNode();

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
    public async Task<string> GetOrCreateTestPlanAsync(string projectKey, string summary, string label, AdfDocument? description = null, CancellationToken cancellationToken = default)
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

    /// <summary>
    /// Sets arbitrary Jira fields on an issue (e.g. a project-specific "Environment" select list).
    /// Keys can be field IDs (<c>customfield_10055</c>, <c>environment</c>) or display names
    /// ("Environment") — names are resolved case-insensitively via <c>GET /rest/api/3/field</c>
    /// (cached per client instance). When a name matches both a system field and a single custom
    /// field (Jira's built-in Environment vs. your own), the custom field wins.
    /// <para>
    /// String values are auto-shaped from the field schema: select lists become
    /// <c>{"value": s}</c>, multi-selects <c>[{"value": s}]</c>, and rich-text fields
    /// (environment/description/textarea) are wrapped as ADF. Pass an <see cref="AdfDocument"/>
    /// or a pre-shaped object/<see cref="JsonNode"/> for full control over anything else.
    /// </para>
    /// </summary>
    public async Task SetIssueFieldsAsync(string issueKey, IReadOnlyDictionary<string, object?> fields, CancellationToken cancellationToken = default)
    {
        var authValue = _jira.GetBasicAuthOrThrow("set issue fields");

        var resolved = new Dictionary<string, object?>();
        foreach (var (nameOrId, value) in fields)
        {
            var field = await ResolveFieldAsync(nameOrId, authValue, cancellationToken);
            if (field is null)
            {
                // Unknown customfield_ IDs are trusted verbatim (the field list can lag behind);
                // unresolvable names are skipped so one typo doesn't fail the whole update.
                if (nameOrId.StartsWith("customfield_", StringComparison.OrdinalIgnoreCase))
                {
                    resolved[nameOrId] = ShapeFieldValue(value, null);
                    continue;
                }
                _logger.LogWarning("Jira field '{Field}' not found or ambiguous — skipping. Use the field ID (customfield_XXXXX) to disambiguate.", nameOrId);
                continue;
            }
            resolved[field.Id] = ShapeFieldValue(value, field);
        }

        if (resolved.Count == 0)
        {
            _logger.LogWarning("No resolvable Jira fields to set on {Key}.", issueKey);
            return;
        }

        var url = $"{_jira.BaseUrl}/rest/api/3/issue/{issueKey}";
        try
        {
            await SendJiraRequest(HttpMethod.Put, url, authValue,
                JsonSerializer.Serialize(new { fields = resolved }), cancellationToken);
        }
        catch (HttpRequestException ex)
        {
            // Jira's PUT is all-or-nothing: a single field that isn't on the project's edit screen
            // 400s the entire update. Strip the per-field offenders and retry once so the rest land.
            var rejected = ExtractRejectedFields(ex.Message, resolved.Keys);
            if (rejected.Count == 0)
                throw;

            foreach (var (fieldId, reason) in rejected)
            {
                resolved.Remove(fieldId);
                _logger.LogWarning("Jira rejected field '{FieldId}' on {Key}: {Reason} — retrying without it.",
                    fieldId, issueKey, reason);
            }

            if (resolved.Count == 0)
                return;

            await SendJiraRequest(HttpMethod.Put, url, authValue,
                JsonSerializer.Serialize(new { fields = resolved }), cancellationToken);
        }
    }

    /// <summary>
    /// Pulls per-field rejections out of a Jira 400 payload (<c>{"errors":{"customfield_x":"..."}}</c>)
    /// embedded in the exception message. Returns only fields we actually sent.
    /// </summary>
    private static List<(string FieldId, string? Reason)> ExtractRejectedFields(string exceptionMessage, IEnumerable<string> sentFieldIds)
    {
        var start = exceptionMessage.IndexOf('{');
        if (start < 0)
            return [];
        try
        {
            using var doc = JsonDocument.Parse(exceptionMessage[start..]);
            if (!doc.RootElement.TryGetProperty("errors", out var errors) || errors.ValueKind != JsonValueKind.Object)
                return [];
            return sentFieldIds
                .Where(id => errors.TryGetProperty(id, out _))
                .Select(id => (id, errors.GetProperty(id).GetString()))
                .ToList();
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private List<JiraField>? _fieldCache;

    /// <summary>
    /// Lists every field in the Jira instance (system + custom) with its schema — useful for
    /// discovering the names/IDs to map with <see cref="SetIssueFieldsAsync"/>. Cached per
    /// client instance. Requires Jira credentials.
    /// </summary>
    public async Task<IReadOnlyList<JiraField>> GetFieldsAsync(CancellationToken cancellationToken = default)
    {
        var authValue = _jira.GetBasicAuthOrThrow("list fields");
        return await GetFieldsAsync(authValue, cancellationToken);
    }

    private async Task<JiraField?> ResolveFieldAsync(string nameOrId, string authValue, CancellationToken cancellationToken)
    {
        var all = await GetFieldsAsync(authValue, cancellationToken);

        // IDs are exact identifiers ("environment", "customfield_10055") — match them ordinally,
        // otherwise the display name "Environment" would collide with the system field's ID and
        // never reach name resolution (where custom fields are preferred).
        var byId = all.FirstOrDefault(f => string.Equals(f.Id, nameOrId, StringComparison.Ordinal));
        if (byId is not null)
            return byId;

        var byName = all.Where(f => string.Equals(f.Name, nameOrId.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
        if (byName.Count == 1)
            return byName[0];

        if (byName.Count > 1)
        {
            // A custom field named like a system field (the classic case: "Environment") —
            // the custom one is almost always the intended target.
            var custom = byName.Where(f => f.IsCustom).ToList();
            if (custom.Count == 1)
            {
                _logger.LogInformation("Jira field name '{Name}' matches {Count} fields; using custom field {Id}.",
                    nameOrId, byName.Count, custom[0].Id);
                return custom[0];
            }
            _logger.LogWarning("Jira field name '{Name}' is ambiguous between: {Ids}.",
                nameOrId, string.Join(", ", byName.Select(f => f.Id)));
        }
        return null;
    }

    private async Task<List<JiraField>> GetFieldsAsync(string authValue, CancellationToken cancellationToken)
    {
        if (_fieldCache is not null)
            return _fieldCache;

        var responseBody = await SendJiraRequest(HttpMethod.Get,
            $"{_jira.BaseUrl}/rest/api/3/field", authValue, cancellationToken: cancellationToken);
        var doc = JsonDocument.Parse(responseBody);

        var result = new List<JiraField>();
        foreach (var f in doc.RootElement.EnumerateArray())
        {
            var id = f.TryGetProperty("id", out var idProp) ? idProp.GetString() : null;
            if (string.IsNullOrEmpty(id))
                continue;

            string? type = null, items = null, system = null, custom = null;
            if (f.TryGetProperty("schema", out var schema))
            {
                type = schema.TryGetProperty("type", out var t) ? t.GetString() : null;
                items = schema.TryGetProperty("items", out var i) ? i.GetString() : null;
                system = schema.TryGetProperty("system", out var s) ? s.GetString() : null;
                custom = schema.TryGetProperty("custom", out var c) ? c.GetString() : null;
            }

            result.Add(new JiraField(
                Id: id,
                Name: f.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "",
                IsCustom: id.StartsWith("customfield_", StringComparison.OrdinalIgnoreCase),
                SchemaType: type, SchemaItems: items, SchemaSystem: system, SchemaCustom: custom));
        }
        return _fieldCache = result;
    }

    private static object? ShapeFieldValue(object? value, JiraField? field)
    {
        if (value is AdfDocument doc)
            return doc.ToJsonNode();
        if (value is null || field is null)
            return value;

        var isSelect = field.SchemaType == "option";
        var isMultiSelect = field.SchemaType == "array" && field.SchemaItems == "option";
        var isRichText = field.SchemaSystem is "environment" or "description"
                         || field.SchemaCustom?.EndsWith(":textarea", StringComparison.Ordinal) == true;

        return value switch
        {
            string s when isSelect => new { value = s },
            string s when isMultiSelect => new[] { new { value = s } },
            string s when isRichText => AdfDocument.FromText(s).ToJsonNode(),
            IEnumerable<string> list when isMultiSelect => list.Select(s => new { value = s }).ToArray(),
            _ => value
        };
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
