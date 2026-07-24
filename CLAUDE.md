# Bromine.Xray.Reporter

.NET library for reporting BDD/test results to Xray Cloud. Framework-agnostic — no Reqnroll/SpecFlow dependency. Distributed as the `Bromine.Xray.Reporter` NuGet package.

This file is the maintainer-facing summary of design decisions, Xray Cloud quirks, and architectural shape. For consumer-facing docs, see [README.md](README.md).

## Architecture

```
src/Bromine.Xray.Reporter/
├── XrayTestReporter.cs          # Main orchestrator: track, collect, batch upload
├── IXrayTestReporter.cs         # Public interface (for DI/mocking)
├── XrayCloudClient.cs           # Xray Cloud auth + import, Jira REST (parent/labels/find-create), retry
├── IXrayCloudClient.cs          # Public interface
├── Models/
│   ├── XrayOptions.cs           # Configuration (credentials, project key, Jira nested options, status overrides)
│   ├── JiraOptions.cs           # Jira REST credentials (BaseUrl, Email, ApiToken)
│   ├── XrayExecutionPayload.cs  # Import payload (info + tests array), XrayExecutionInfo
│   ├── XrayExecutionResponse.cs # Response (key, id, self URL)
│   ├── XrayTestResult.cs        # Per-test result (key, status, comment, evidences, examples), XrayEvidence
│   ├── XrayTestStatus.cs        # Status constants (static class): PASSED, FAILED, ABORTED, BLOCKED, etc.
│   ├── XrayContentType.cs       # MIME type enum + JsonConverter: Png, Jpeg, Gif, Pdf, etc.
│   ├── TestPlanRef.cs           # ByLabel(summary, label) or ByKey(jiraKey) — find-or-create vs explicit
│   ├── TestExecutionRef.cs      # Execution reference (label for find-or-create reuse)
│   └── AdfDocument.cs           # Jira rich text (ADF): FromText/FromJson/builder + AdfParagraph marks; implicit from string
└── Extensions/
    └── ScenarioContextExtensions.cs  # TagExtensions — GetXrayKey(prefix?)/GetXrayKeys(prefix?) on IEnumerable<string>
```

## Public surface (high level)

`XrayTestReporter` orchestrates:

1. **`StartExecutionAsync(summary, ..., plan, execution, labels, ct)`** — finds/creates Test Plan and Test Execution by label (or uses explicit `TestPlanRef.ByKey(...)`); sets execution metadata. Synchronous `StartExecution(...)` variant accepts pre-resolved keys.
2. **`LinkToParent(parentIssueKey)`** — configures an Epic/Story to set as parent after the import.
2b. **`SetField(fieldNameOrId, value)` / `SetFields(map)`** — buffer arbitrary Jira fields (e.g. a project-specific "Environment" select list) to set on the execution issue post-import via `SetIssueFieldsAsync`. Any number of fields = one cached field-list fetch + one PUT. Jira's PUT is all-or-nothing, so per-field 400 rejections (field not on the project's edit screen) are parsed out of the error body, dropped with a warning, and the PUT retried once with the survivors. `GetFieldsAsync` (client) / `GetJiraFieldsAsync` (reporter) expose the cached field list for discovery. Name→ID resolution against `GET /rest/api/3/field` (cached, case-insensitive; ID match is case-*sensitive*; on name collision a single custom field beats system fields). String values auto-shaped from the field schema: option → `{"value"}`, array-of-option → `[{"value"}]`, rich-text (system environment/description, `:textarea` customs) → ADF. Distinct from the `environment` param, which maps to Xray's own Test Environments field.
3. **`StartTracking(testKey)`** — stamps the start time of the current attempt for a test key. Idempotent.
4. **`AttachEvidence(testKey, base64, filename, contentType?)`** — buffers evidence mid-test; merged into the result at `RecordResult` time. Default content type is `XrayContentType.Png`.
5. **`AppendComment(testKey, text)`** — buffers text lines per test key. Drained into the test's comment at `RecordResult` time. Used for step-by-step progress, log lines, anything that should end up in the Xray Test Run comment.
6. **`RecordResult(XrayTestResult, label?)`** — records an attempt for a test key. Supports retries (same key called multiple times) and ScenarioOutlines (each example row recorded with a distinct `label`).
7. **`SubmitResultsAsync(ct)`** — batch POSTs to `/api/v2/import/execution`. Returns `null` if not initialized or no results (no exception). After import, runs resilient post-processing (parent, labels, Test Plan link, summary/description update) — each in its own try/catch so one failure doesn't block the others.

Constructor overloads accept an optional `ILogger<XrayTestReporter>`, `ILoggerFactory` (passes loggers down to the underlying `XrayCloudClient`), or an injected `IXrayCloudClient` for testing.

All `description` parameters (`StartExecution(Async)`, `TestPlanRef`, `UpdateSummaryAsync`, `CreateIssueAsync`) take `AdfDocument`, implicitly convertible from `string` (line-per-paragraph). The Xray import's `info.description` gets the `ToPlainText()` projection; the real ADF goes through Jira REST. The "Last run | Duration" line is appended as a paragraph to a `Clone()` so the caller's document isn't mutated across submits.

## How submission works

`SubmitResultsAsync` builds the payload from tracked state:

- Each tracked test key becomes one `XrayTestResult` in `payload.tests`
- Multiple labeled `RecordResult` calls for the same key → grouped by label (preserving first-occurrence order), each group's last status becomes one entry in `examples[]`
- Multiple unlabeled `RecordResult` calls → last attempt's status wins
- All buffered comment text and evidence is drained and attached
- Per-attempt timing and status appears in the comment

Then the actual HTTP flow depends on whether the execution is new or reused:

**New execution** (no existing execution found by label):
- Payload includes full `info` block (Project, Summary, Description, StartDate, FinishDate, TestPlanKey, TestEnvironments)
- Xray creates the execution → returns its key
- Post-import: explicit `UpdateSummaryAsync` (sets summary + description via Jira REST, since `info.description` is unreliable on create), then `SetLabelsAsync` with the execution label + any user labels, then `SetParentAsync`

**Reused execution** (found by label):
- Payload omits `info` block entirely — Xray rejects updates to `TestPlanKey` / `TestEnvironments` on existing executions ("Field cannot be set. It is not on the appropriate screen.")
- Before import: `UpdateSummaryAsync` to refresh summary + description via Jira REST
- Import sends `testExecutionKey` + `tests` only — Xray appends/updates test runs
- Post-import: `LinkIssueAsync` to relink Test Plan via Jira issue link, then `SetParentAsync`, then `SetLabelsAsync` (must include the execution label, since Jira's labels field is replace-all not merge — stripping the label here would orphan the execution from future find-by-label flows)

## Status resolution for ScenarioOutlines

`ResolveOverallStatus` in `XrayTestReporter`:

- **No labels** (regular scenario, possibly retried) → last attempt's status wins
- **Has labels** (ScenarioOutline) → group by label, take each group's last attempt status. Overall PASSED only if every group's final status equals `XrayOptions.PassedStatus` (defaults to `"PASSED"`); otherwise `XrayOptions.FailedStatus` (defaults to `"FAILED"`).

`PassedStatus`/`FailedStatus` are configurable because some Xray projects rename the built-in statuses (e.g. "PASS"/"FAIL").

## Test Plan / Test Execution reuse (find-by-label)

`StartExecutionAsync` accepts:
- `TestPlanRef.ByLabel(summary, label, description?)` — find or create by label
- `TestPlanRef.ByKey(jiraKey)` — use an explicit key, skip find/create entirely
- `TestExecutionRef(label)` — find by label; create-on-import if not found

`GetOrCreateTestPlanAsync` is race-safe for concurrent CI jobs:

1. Search by label (deterministic JQL `ORDER BY created ASC`)
2. If not found, wait 500-3000ms jittered, then search again (catches concurrent creates)
3. Still not found, create
4. After create, wait 2s for Jira index propagation, search again. If duplicates exist, the earliest-created one wins (deterministic). The job's own duplicate is left orphaned with a warning log.

For Test Executions, the library uses `FindTestExecutionAsync` (no auto-create — Xray's import creates the execution when no `testExecutionKey` is passed and the label is added post-create via `SetLabelsAsync`).

## Constants and enums

### `XrayTestStatus` (static class — `const string`)

Status values are plain strings because they vary per Xray project configuration. Built-in constants:

| Constant | Default value |
|---|---|
| `Passed` | `"PASSED"` |
| `Failed` | `"FAILED"` |
| `Aborted` | `"ABORTED"` |
| `Blocked` | `"BLOCKED"` |
| `Retest` | `"RETEST"` |
| `ToDo` | `"TO DO"` |
| `Executing` | `"EXECUTING"` |

Consumers can pass any custom string. Xray validates at submission time.

### `XrayContentType` (enum)

Proper enum — consumers can't pass arbitrary MIME strings. Used by `XrayEvidence.ContentType` and `AttachEvidence()`. Serializes via `XrayContentTypeJsonConverter`.

| Enum | MIME |
|---|---|
| `Png` | `image/png` |
| `Jpeg` | `image/jpeg` |
| `Gif` | `image/gif` |
| `Pdf` | `application/pdf` |
| `Json` | `application/json` |
| `Xml` | `application/xml` |
| `PlainText` | `text/plain` |
| `Html` | `text/html` |
| `Csv` | `text/csv` |
| `Zip` | `application/zip` |

## Xray API constraints (hard-won knowledge)

1. **Gherkin field stores body only, not the keyword line**. Xray Cloud auto-derives `scenarioType` (`"scenario"` vs `"scenario_outline"`) from whether the Gherkin contains an `Examples:` block. If you include `Scenario Outline: <title>` as the first line in the Gherkin field, the parser fails to identify the Examples table → `scenarioType` stays as `"scenario"` → the `examples` import array is silently ignored.

2. **The REST v2 `examples` field maps to in-Gherkin Examples rows**, not to manually-added Data Sets. The Cucumber Test Type field must be derived correctly (see #1) for the array to be honored.

3. **`testInfo` / TestPlan / TestEnvironments are not on the Jira edit screen.** This means you cannot update these via Jira REST or via Xray's import endpoint once an execution exists. The library compensates by:
   - Omitting `info` block entirely when `testExecutionKey` is set (reuse mode)
   - Re-linking the Test Plan via Jira issue link post-import
   - TestEnvironments stays as set at creation (can't be updated; documented limitation)

4. **`info.description` is unreliable on new executions.** Xray sometimes doesn't populate it during import. The library always calls `UpdateSummaryAsync` post-import (which sets summary + description via Jira REST) to ensure both are set consistently for new and reused executions.

5. **Jira's `labels` field is replace-all on PUT**, not merge. When re-setting labels on a reused execution, the execution label (used for find-by-label reuse) must be included — otherwise it's stripped and the next run can't find the execution → creates a new one → orphans the old.

6. **Missing test keys fail the entire batch.** If even one `testKey` in the payload doesn't exist as a Jira issue, Xray returns 400 with `"Test with key XXX not found."` and no results are imported. There's no partial success.

7. **`iterations` / `labels` fields in `info` return 400.** Don't include them — `examples` (array of statuses) on individual tests is the correct mechanism for parameterized scenarios.

8. **`scenarioType` field is read-only via GraphQL.** No `updateScenarioType` mutation exists. To change it on an existing test, update the Gherkin via `updateGherkinTestDefinition` so that the presence/absence of `Examples:` triggers re-derivation.

9. **Xray Cloud GraphQL rate limits**: 300 req/5min standard, 1000 req/5min enterprise. The library doesn't currently use GraphQL but documenting for future Gherkin sync work.

10. **Jira REST v3 rich text is ADF; text nodes render verbatim.** Wiki markup (`*bold*`) and Markdown are never parsed inside a `text` node — that parsing only existed in REST v2's plain-string fields. Formatting must be structural (`marks: [{type:"strong"}]`, separate paragraphs). Raw `\n` inside a text node does not render as a line break either — use paragraphs or `hardBreak` nodes. This is why `AdfDocument.FromText` splits lines into paragraphs. ADF fields in v3: `description`, system `environment`, comment bodies, `:textarea` custom fields.

11. **Xray's `info.testEnvironments` only feeds Xray's own "Test Environments" field.** The import endpoint cannot set arbitrary Jira fields on the execution issue (that's only possible with Xray's *multipart* import endpoint, which takes a full Jira `fields` object — not used here). Projects that track environment in their own Jira field (e.g. a custom "Environment" select list) use `SetField`/`SetFields`, which PUT via Jira REST post-import — and, unlike Test Environments, work on reused executions. Note Jira's *system* Environment field always exists, so a custom field named "Environment" is always ambiguous by name — resolution prefers the single custom match.

### Xray API docs

- Xray Cloud REST API v2: https://docs.getxray.app/display/XRAYCLOUD/Import+Execution+Results+-+REST+v2
- Xray Cloud authentication: https://docs.getxray.app/display/XRAYCLOUD/Authentication+-+REST+v2
- Xray Cloud GraphQL: https://docs.getxray.app/display/XRAYCLOUD/GraphQL+API
- Jira Cloud REST API v3: https://developer.atlassian.com/cloud/jira/platform/rest/v3/intro/

## Key design decisions

- **Minimal external dependencies** — only `Microsoft.Extensions.Logging.Abstractions` (the standard .NET logging contract, ~30 KB, no transitive deps)
- **Framework-agnostic** — tag parsing works on `IEnumerable<string>`; consumers pass their own tag arrays. No Reqnroll/SpecFlow types referenced.
- **Thread-safe** — `ConcurrentDictionary<string, TrackedTest>` etc. for parallel test execution
- **Xray Cloud only** — uses REST v2 API, not Jira Server/DC Xray plugin
- **Jira Cloud REST v3** — for parent linking, labels, find/create, transitions (requires `JiraOptions.Email` + `JiraOptions.ApiToken`)
- **Resilient post-import** — every Jira REST call after import is in its own try/catch; one failure doesn't block the others
- **Consumer controls status** — `RecordResult(XrayTestResult)` accepts any status string; no hardcoded PASSED/FAILED enforcement
- **Status as strings, content type as enum** — status values vary per Xray project (so flexible string); MIME types don't vary (so strict enum with converter)
- **Auto-retry on 429/5xx** — `XrayCloudClient.SendWithRetryAsync` does jittered exponential backoff (1s, 2s, 4s), honors `Retry-After` header, max 4 attempts
- **`HttpClient` timeout = 5 minutes** by default — Xray import can be slow for large payloads
- **`CancellationToken` throughout** — all public async methods accept one; threading through retry delays and HTTP calls
- **ILogger optional** — `NullLogger` by default; structured log messages with placeholders so consumers' logging frameworks can capture context
- **Sealed classes** — `XrayTestReporter`, `XrayCloudClient` sealed (no inheritance needed; library mocks via interfaces)

## Tag format

Default tag: `@Key:PROJ-42`. Regex `^{prefix}:([A-Z]+-\d+)$` extracts the Jira key. Prefix defaults to `"Key"` but is configurable per call.

```csharp
tags.GetXrayKey()            // matches @Key:PROJ-42
tags.GetXrayKey("TestId")    // matches @TestId:PROJ-42
tags.GetXrayKeys("Xray")     // matches @Xray:PROJ-312, @Xray:PROJ-313 (multi-key)
```

The extension class is named `TagExtensions` (file is historically named `ScenarioContextExtensions.cs`) — it extends `IEnumerable<string>`, not any specific framework's scenario context type.

## Integration pattern (Reqnroll hooks example)

```csharp
[BeforeTestRun]
public static async Task BeforeTestRun()
{
    _reporter = new XrayTestReporter(new XrayOptions { ... }, loggerFactory);

    await _reporter.StartExecutionAsync(
        summary: "Nightly_Smoke_Tests",
        environment: "Staging",
        plan: TestPlanRef.ByLabel("Smoke Test Coverage", "smoke-coverage"),
        execution: new TestExecutionRef("nightly-smoke-staging"),
        labels: new List<string> { "Smoke", "Staging" });

    _reporter.LinkToParent("PROJ-999");
}

[BeforeScenario]
public void BeforeScenario() => _reporter.StartTracking(key);

[BeforeStep]
public void BeforeStep() => _stepStart = DateTime.UtcNow;

[AfterStep]
public void AfterStep() => _reporter.AppendComment(key, $"- {step}: {status}");

[AfterScenario]
public void AfterScenario() => _reporter.RecordResult(new XrayTestResult { ... }, label);

[AfterTestRun]
public static async Task AfterTestRun() => await _reporter.SubmitResultsAsync();
```

## Local development

```bash
# Build
dotnet build

# Test
dotnet test

# Pack locally
dotnet pack src/Bromine.Xray.Reporter/Bromine.Xray.Reporter.csproj -c Release -o ./nupkgs -p:PackageVersion=1.0.0-local
```

## CI/CD

- **`.github/workflows/ci.yml`** — runs build + tests on every PR and push to `dev`
- **`.github/workflows/publish.yml`** — packs and pushes to nuget.org on tags matching `v*.*.*`. Requires a `NUGET_API_KEY` repository secret.

To cut a release:

```bash
git tag v1.0.0
git push origin v1.0.0
```
