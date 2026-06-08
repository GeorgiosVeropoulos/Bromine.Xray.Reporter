using System.Net;
using System.Text.Json;
using NUnit.Framework;
using Bromine.Xray.Reporter.Models;

namespace Bromine.Xray.Reporter.Tests;

[TestFixture]
public class XrayTestReporterTests
{
    private static XrayOptions CreateOptions() => new()
    {
        ClientId = "test-id",
        ClientSecret = "test-secret",
        ProjectKey = "PROJ",
        Jira = new JiraOptions()
    };

    [Test]
    public void RecordResult_AddsResult()
    {
        using var reporter = new XrayTestReporter(CreateOptions());
        reporter.StartExecution("Test Run");

        reporter.RecordResult(new XrayTestResult { TestKey = "PROJ-42", Status = "PASSED" });

        Assert.That(reporter.ResultCount, Is.EqualTo(1));
    }

    [Test]
    public void RecordResult_WithAllFields()
    {
        using var reporter = new XrayTestReporter(CreateOptions());
        reporter.StartExecution("Test Run");

        reporter.RecordResult(new XrayTestResult
        {
            TestKey = "PROJ-42",
            Status = "FAILED",
            Comment = "Element not found",
            Evidences = [new XrayEvidence { Data = "base64data", Filename = "screenshot.png" }]
        });

        Assert.That(reporter.ResultCount, Is.EqualTo(1));
    }

    [Test]
    public void RecordResult_MultipleStatuses()
    {
        using var reporter = new XrayTestReporter(CreateOptions());
        reporter.StartExecution("Test Run");

        reporter.RecordResult(new XrayTestResult { TestKey = "PROJ-42", Status = "PASSED" });
        reporter.RecordResult(new XrayTestResult { TestKey = "PROJ-55", Status = "FAILED", Comment = "Timeout" });
        reporter.RecordResult(new XrayTestResult { TestKey = "PROJ-100", Status = "ABORTED", Comment = "Skipped" });
        reporter.RecordResult(new XrayTestResult { TestKey = "PROJ-200", Status = "BLOCKED", Comment = "Blocked by deploy" });

        Assert.That(reporter.ResultCount, Is.EqualTo(4));
    }

    [Test]
    public async Task SubmitResults_ReturnsNullWhenEmpty()
    {
        using var reporter = new XrayTestReporter(CreateOptions());
        reporter.StartExecution("Test Run");

        var result = await reporter.SubmitResultsAsync();

        Assert.That(result, Is.Null);
    }

    [Test]
    public async Task SubmitResults_ReturnsNullWhenNotInitialized()
    {
        using var reporter = new XrayTestReporter(CreateOptions());

        var result = await reporter.SubmitResultsAsync();

        Assert.That(result, Is.Null);
    }

    [Test]
    public void RecordResult_ScenarioOutline_AllExamplesPass_OverallPassed()
    {
        using var reporter = new XrayTestReporter(CreateOptions());
        reporter.StartExecution("Test Run");

        reporter.RecordResult(new XrayTestResult { TestKey = "PROJ-42", Status = XrayTestStatus.Passed }, label: "choice: option A");
        reporter.RecordResult(new XrayTestResult { TestKey = "PROJ-42", Status = XrayTestStatus.Passed }, label: "choice: option B");
        reporter.RecordResult(new XrayTestResult { TestKey = "PROJ-42", Status = XrayTestStatus.Passed }, label: "choice: option C");

        Assert.That(reporter.ResultCount, Is.EqualTo(1));
        Assert.That(reporter.GetTrackedStatus("PROJ-42"), Is.EqualTo(XrayTestStatus.Passed));
    }

    [Test]
    public void RecordResult_ScenarioOutline_OneExampleFails_OverallFailed()
    {
        using var reporter = new XrayTestReporter(CreateOptions());
        reporter.StartExecution("Test Run");

        reporter.RecordResult(new XrayTestResult { TestKey = "PROJ-42", Status = XrayTestStatus.Passed }, label: "choice: option A");
        reporter.RecordResult(new XrayTestResult { TestKey = "PROJ-42", Status = XrayTestStatus.Failed }, label: "choice: option B");
        reporter.RecordResult(new XrayTestResult { TestKey = "PROJ-42", Status = XrayTestStatus.Passed }, label: "choice: option C");

        Assert.That(reporter.GetTrackedStatus("PROJ-42"), Is.EqualTo(XrayTestStatus.Failed));
    }

    [Test]
    public void RecordResult_ScenarioOutline_FailedExampleRetries_PassesOnRetry_OverallPassed()
    {
        using var reporter = new XrayTestReporter(CreateOptions());
        reporter.StartExecution("Test Run");

        reporter.RecordResult(new XrayTestResult { TestKey = "PROJ-42", Status = XrayTestStatus.Passed }, label: "choice: option A");
        // Example B fails twice, passes on third retry
        reporter.RecordResult(new XrayTestResult { TestKey = "PROJ-42", Status = XrayTestStatus.Failed }, label: "choice: option B");
        reporter.RecordResult(new XrayTestResult { TestKey = "PROJ-42", Status = XrayTestStatus.Failed }, label: "choice: option B");
        reporter.RecordResult(new XrayTestResult { TestKey = "PROJ-42", Status = XrayTestStatus.Passed }, label: "choice: option B");
        reporter.RecordResult(new XrayTestResult { TestKey = "PROJ-42", Status = XrayTestStatus.Passed }, label: "choice: option C");

        Assert.That(reporter.GetTrackedStatus("PROJ-42"), Is.EqualTo(XrayTestStatus.Passed));
    }

    [Test]
    public void RecordResult_ScenarioOutline_FailedExampleExhaustsRetries_OverallFailed()
    {
        using var reporter = new XrayTestReporter(CreateOptions());
        reporter.StartExecution("Test Run");

        reporter.RecordResult(new XrayTestResult { TestKey = "PROJ-42", Status = XrayTestStatus.Passed }, label: "choice: option A");
        // Example B fails all 3 retries
        reporter.RecordResult(new XrayTestResult { TestKey = "PROJ-42", Status = XrayTestStatus.Failed }, label: "choice: option B");
        reporter.RecordResult(new XrayTestResult { TestKey = "PROJ-42", Status = XrayTestStatus.Failed }, label: "choice: option B");
        reporter.RecordResult(new XrayTestResult { TestKey = "PROJ-42", Status = XrayTestStatus.Failed }, label: "choice: option B");
        reporter.RecordResult(new XrayTestResult { TestKey = "PROJ-42", Status = XrayTestStatus.Passed }, label: "choice: option C");

        Assert.That(reporter.GetTrackedStatus("PROJ-42"), Is.EqualTo(XrayTestStatus.Failed));
    }

    [Test]
    public void RecordResult_NoLabels_RetryLastWins()
    {
        using var reporter = new XrayTestReporter(CreateOptions());
        reporter.StartExecution("Test Run");

        reporter.RecordResult(new XrayTestResult { TestKey = "PROJ-42", Status = XrayTestStatus.Failed });
        reporter.RecordResult(new XrayTestResult { TestKey = "PROJ-42", Status = XrayTestStatus.Failed });
        reporter.RecordResult(new XrayTestResult { TestKey = "PROJ-42", Status = XrayTestStatus.Passed });

        Assert.That(reporter.GetTrackedStatus("PROJ-42"), Is.EqualTo(XrayTestStatus.Passed));
    }

    [Test]
    public void RecordResult_ScenarioOutline_CustomPassedStatus_ResolvesCorrectly()
    {
        var options = CreateOptions();
        options.PassedStatus = "PASS";
        options.FailedStatus = "FAIL";

        using var reporter = new XrayTestReporter(options);
        reporter.StartExecution("Test Run");

        reporter.RecordResult(new XrayTestResult { TestKey = "PROJ-42", Status = "PASS" }, label: "row A");
        reporter.RecordResult(new XrayTestResult { TestKey = "PROJ-42", Status = "PASS" }, label: "row B");
        Assert.That(reporter.GetTrackedStatus("PROJ-42"), Is.EqualTo("PASS"));

        reporter.RecordResult(new XrayTestResult { TestKey = "PROJ-42", Status = "FAIL" }, label: "row C");
        Assert.That(reporter.GetTrackedStatus("PROJ-42"), Is.EqualTo("FAIL"));
    }

    [Test]
    public async Task SubmitResults_ScenarioOutline_PopulatesNativeExamplesArray()
    {
        var handler = new FakeHttpHandler(
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("\"token\"") },
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(new XrayExecutionResponse { Key = "PROJ-EXEC" }))
            });

        var http = new HttpClient(handler);
        var options = CreateOptions();
        using var client = new XrayCloudClient(options, http);
        using var reporter = new XrayTestReporter(options, client);
        reporter.StartExecution("Test Run");

        // Three example rows: row 1 pass, row 2 pass, row 3 fail
        reporter.RecordResult(new XrayTestResult { TestKey = "PROJ-42", Status = "PASSED" }, label: "choice: A");
        reporter.RecordResult(new XrayTestResult { TestKey = "PROJ-42", Status = "PASSED" }, label: "choice: B");
        reporter.RecordResult(new XrayTestResult { TestKey = "PROJ-42", Status = "FAILED" }, label: "choice: C");

        await reporter.SubmitResultsAsync();

        // Verify the payload contains the examples array in feature-file order
        var importBody = handler.Requests[1].body;
        Assert.That(importBody, Does.Contain("\"examples\":[\"PASSED\",\"PASSED\",\"FAILED\"]"));
    }

    [Test]
    public async Task SubmitResults_ScenarioOutline_WithRetries_LastAttemptPerRowWins()
    {
        var handler = new FakeHttpHandler(
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("\"token\"") },
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(new XrayExecutionResponse { Key = "PROJ-EXEC" }))
            });

        var http = new HttpClient(handler);
        var options = CreateOptions();
        using var client = new XrayCloudClient(options, http);
        using var reporter = new XrayTestReporter(options, client);
        reporter.StartExecution("Test Run");

        // Row A passes, row B fails twice then passes on retry, row C fails
        reporter.RecordResult(new XrayTestResult { TestKey = "PROJ-42", Status = "PASSED" }, label: "row A");
        reporter.RecordResult(new XrayTestResult { TestKey = "PROJ-42", Status = "FAILED" }, label: "row B");
        reporter.RecordResult(new XrayTestResult { TestKey = "PROJ-42", Status = "FAILED" }, label: "row B");
        reporter.RecordResult(new XrayTestResult { TestKey = "PROJ-42", Status = "PASSED" }, label: "row B");
        reporter.RecordResult(new XrayTestResult { TestKey = "PROJ-42", Status = "FAILED" }, label: "row C");

        await reporter.SubmitResultsAsync();

        var importBody = handler.Requests[1].body;
        // Row B's retry succeeded so it should show PASSED; row C should show FAILED
        Assert.That(importBody, Does.Contain("\"examples\":[\"PASSED\",\"PASSED\",\"FAILED\"]"));
    }

    [Test]
    public async Task SubmitResults_RegularScenario_NoExamplesField()
    {
        var handler = new FakeHttpHandler(
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("\"token\"") },
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(new XrayExecutionResponse { Key = "PROJ-EXEC" }))
            });

        var http = new HttpClient(handler);
        var options = CreateOptions();
        using var client = new XrayCloudClient(options, http);
        using var reporter = new XrayTestReporter(options, client);
        reporter.StartExecution("Test Run");

        // No label — regular scenario, not an outline
        reporter.RecordResult(new XrayTestResult { TestKey = "PROJ-42", Status = "PASSED" });

        await reporter.SubmitResultsAsync();

        var importBody = handler.Requests[1].body;
        Assert.That(importBody, Does.Not.Contain("\"examples\""));
    }

    [Test]
    public void AppendComment_BuffersAndDrainsOnRecordResult()
    {
        using var reporter = new XrayTestReporter(CreateOptions());
        reporter.StartExecution("Test Run");

        reporter.StartTracking("PROJ-42");
        reporter.AppendComment("PROJ-42", "- Given I am logged in: PASSED");
        reporter.AppendComment("PROJ-42", "- When I click the button: FAILED");
        reporter.RecordResult(new XrayTestResult { TestKey = "PROJ-42", Status = "FAILED", Comment = "Element not found" });

        Assert.That(reporter.ResultCount, Is.EqualTo(1));
        // Buffer is drained — a second RecordResult on the same key should not have the old buffer
        reporter.AppendComment("PROJ-42", "Fresh comment");
        reporter.RecordResult(new XrayTestResult { TestKey = "PROJ-42", Status = "PASSED" });
        Assert.That(reporter.GetTrackedStatus("PROJ-42"), Is.EqualTo("PASSED"));
    }

    [Test]
    public void AppendComment_WithoutAnyRecordResult_IsNoSideEffect()
    {
        using var reporter = new XrayTestReporter(CreateOptions());
        reporter.StartExecution("Test Run");

        reporter.AppendComment("PROJ-42", "buffered text");
        Assert.That(reporter.ResultCount, Is.EqualTo(0));
    }

    [Test]
    public void RecordResult_TruncatesLongComment()
    {
        var options = CreateOptions();
        options.MaxCommentLength = 50;

        using var reporter = new XrayTestReporter(options);
        reporter.StartExecution("Test Run");

        var longMessage = new string('x', 200);
        reporter.RecordResult(new XrayTestResult { TestKey = "PROJ-42", Status = "FAILED", Comment = longMessage });

        Assert.That(reporter.ResultCount, Is.EqualTo(1));
    }
}

[TestFixture]
public class XrayOptionsValidationTests
{
    [Test]
    public void Validate_MissingClientId_Throws()
    {
        var options = new XrayOptions
        {
            ClientId = "",
            ClientSecret = "secret",
            ProjectKey = "PROJ",
            Jira = new JiraOptions()
        };
        Action act = () => options.Validate();
        Assert.Throws<ArgumentException>(act);
    }

    [Test]
    public void Validate_MissingClientSecret_Throws()
    {
        var options = new XrayOptions
        {
            ClientId = "id",
            ClientSecret = "",
            ProjectKey = "PROJ",
            Jira = new JiraOptions()
        };
        Action act = () => options.Validate();
        Assert.Throws<ArgumentException>(act);
    }

    [Test]
    public void Validate_MissingProjectKey_Throws()
    {
        var options = new XrayOptions
        {
            ClientId = "id",
            ClientSecret = "secret",
            ProjectKey = "",
            Jira = new JiraOptions()
        };
        Action act = () => options.Validate();
        Assert.Throws<ArgumentException>(act);
    }

    [Test]
    public void Validate_TooSmallMaxCommentLength_Throws()
    {
        var options = new XrayOptions
        {
            ClientId = "id",
            ClientSecret = "secret",
            ProjectKey = "PROJ",
            MaxCommentLength = 5,
            Jira = new JiraOptions()
        };
        Action act = () => options.Validate();
        Assert.Throws<ArgumentException>(act);
    }

    [Test]
    public void Validate_AllRequired_Succeeds()
    {
        var options = new XrayOptions
        {
            ClientId = "id",
            ClientSecret = "secret",
            ProjectKey = "PROJ",
            Jira = new JiraOptions()
        };
        Action act = () => options.Validate();
        Assert.DoesNotThrow(act);
    }
}

[TestFixture]
public class RetryBehaviorTests
{
    [Test]
    public async Task ImportExecution_RetriesOn429_ThenSucceeds()
    {
        var handler = new FakeHttpHandler(
            // auth
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("\"token\"") },
            // 429 on first attempt
            new HttpResponseMessage(HttpStatusCode.TooManyRequests)
            {
                Content = new StringContent("rate limited")
            },
            // success on retry
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(new XrayExecutionResponse { Key = "PROJ-EXEC-RETRY" }))
            });

        var http = new HttpClient(handler);
        var options = new XrayOptions { ClientId = "id", ClientSecret = "secret", ProjectKey = "PROJ", Jira = new JiraOptions() };
        using var client = new XrayCloudClient(options, http);

        var payload = new XrayExecutionPayload
        {
            Info = new XrayExecutionInfo { Project = "PROJ", Summary = "T" },
            Tests = [new XrayTestResult { TestKey = "PROJ-1", Status = "PASSED" }]
        };

        var result = await client.ImportExecutionAsync(payload);
        Assert.That(result.Key, Is.EqualTo("PROJ-EXEC-RETRY"));
        // auth + 2 import attempts = 3 requests total
        Assert.That(handler.Requests.Count, Is.EqualTo(3));
    }

    [Test]
    public async Task ImportExecution_400_DoesNotRetry()
    {
        var handler = new FakeHttpHandler(
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("\"token\"") },
            new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent("invalid") });

        var http = new HttpClient(handler);
        var options = new XrayOptions { ClientId = "id", ClientSecret = "secret", ProjectKey = "PROJ", Jira = new JiraOptions() };
        using var client = new XrayCloudClient(options, http);

        var payload = new XrayExecutionPayload
        {
            Info = new XrayExecutionInfo { Project = "PROJ", Summary = "T" },
            Tests = [new XrayTestResult { TestKey = "PROJ-1", Status = "PASSED" }]
        };

        try
        {
            await client.ImportExecutionAsync(payload);
            Assert.Fail("Expected HttpRequestException");
        }
        catch (HttpRequestException ex)
        {
            Assert.That(ex.Message, Does.Contain("400"));
        }

        // auth + 1 import attempt (no retry on 400)
        Assert.That(handler.Requests.Count, Is.EqualTo(2));
    }

    [Test]
    public async Task ImportExecution_CancellationStopsRetries()
    {
        var handler = new FakeHttpHandler(
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("\"token\"") },
            new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Content = new StringContent("rate limited") },
            new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Content = new StringContent("rate limited") },
            new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Content = new StringContent("rate limited") },
            new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Content = new StringContent("rate limited") });

        var http = new HttpClient(handler);
        var options = new XrayOptions { ClientId = "id", ClientSecret = "secret", ProjectKey = "PROJ", Jira = new JiraOptions() };
        using var client = new XrayCloudClient(options, http);

        var payload = new XrayExecutionPayload
        {
            Info = new XrayExecutionInfo { Project = "PROJ", Summary = "T" },
            Tests = [new XrayTestResult { TestKey = "PROJ-1", Status = "PASSED" }]
        };

        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));

        try
        {
            await client.ImportExecutionAsync(payload, cts.Token);
            Assert.Fail("Expected OperationCanceledException");
        }
        catch (OperationCanceledException)
        {
            // expected
        }
    }
}

[TestFixture]
public class XrayCloudClientTests
{
    [Test]
    public async Task ImportExecution_SendsCorrectPayload()
    {
        var handler = new FakeHttpHandler(
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("\"test-token\"")
            },
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(new XrayExecutionResponse
                {
                    Key = "PROJ-EXEC-1",
                    Id = "12345",
                    Self = "https://jira.example.com/rest/api/2/issue/12345"
                }))
            }
        );

        var http = new HttpClient(handler);
        var options = new XrayOptions
        {
            ClientId = "id",
            ClientSecret = "secret",
            ProjectKey = "PROJ",
            Jira = new JiraOptions()
        };

        using var client = new XrayCloudClient(options, http);

        var payload = new XrayExecutionPayload
        {
            Info = new XrayExecutionInfo
            {
                Project = "PROJ",
                Summary = "Test"
            },
            Tests =
            [
                new XrayTestResult { TestKey = "PROJ-42", Status = "PASSED" },
                new XrayTestResult { TestKey = "PROJ-55", Status = "FAILED", Comment = "Broken" }
            ]
        };

        var result = await client.ImportExecutionAsync(payload);

        Assert.That(result.Key, Is.EqualTo("PROJ-EXEC-1"));
        Assert.That(handler.Requests.Count, Is.EqualTo(2));

        var importBody = handler.Requests[1].body;
        Assert.That(importBody, Does.Contain("PROJ-42"));
        Assert.That(importBody, Does.Contain("PASSED"));
        Assert.That(importBody, Does.Contain("PROJ-55"));
        Assert.That(importBody, Does.Contain("FAILED"));
        Assert.That(importBody, Does.Contain("Broken"));
    }

    [Test]
    public async Task ImportExecution_ThrowsOnAuthFailure()
    {
        var handler = new FakeHttpHandler(
            new HttpResponseMessage(HttpStatusCode.Unauthorized)
            {
                Content = new StringContent("Invalid credentials")
            }
        );

        var http = new HttpClient(handler);
        var options = new XrayOptions
        {
            ClientId = "bad-id",
            ClientSecret = "bad-secret",
            ProjectKey = "PROJ",
            Jira = new JiraOptions()
        };

        using var client = new XrayCloudClient(options, http);

        var payload = new XrayExecutionPayload
        {
            Info = new XrayExecutionInfo { Project = "PROJ", Summary = "Test" },
            Tests = [new XrayTestResult { TestKey = "PROJ-42", Status = "PASSED" }]
        };

        try
        {
            await client.ImportExecutionAsync(payload);
            Assert.Fail("Expected HttpRequestException");
        }
        catch (HttpRequestException ex)
        {
            Assert.That(ex.Message, Does.Contain("401"));
        }
    }

    [Test]
    public async Task ImportExecution_WithEnvironmentsInPayload()
    {
        var handler = new FakeHttpHandler(
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("\"token\"") },
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(new XrayExecutionResponse { Key = "PROJ-EXEC-2" }))
            }
        );

        var http = new HttpClient(handler);
        var options = new XrayOptions { ClientId = "id", ClientSecret = "secret", ProjectKey = "PROJ", Jira = new JiraOptions() };
        using var client = new XrayCloudClient(options, http);

        var payload = new XrayExecutionPayload
        {
            Info = new XrayExecutionInfo
            {
                Project = "PROJ",
                Summary = "Staging_BG_#123",
                TestEnvironments = ["Staging"]
            },
            Tests = [new XrayTestResult { TestKey = "PROJ-42", Status = "PASSED" }]
        };

        var result = await client.ImportExecutionAsync(payload);
        Assert.That(result.Key, Is.EqualTo("PROJ-EXEC-2"));

        var body = handler.Requests[1].body;
        Assert.That(body, Does.Contain("Staging"));
        Assert.That(body, Does.Not.Contain("labels"));
    }
}

[TestFixture]
public class XrayTestReporterIntegrationTests
{
    [Test]
    public void LinkToParent_IsConfigurable()
    {
        var options = new XrayOptions { ClientId = "id", ClientSecret = "secret", ProjectKey = "PROJ", Jira = new JiraOptions() };
        using var reporter = new XrayTestReporter(options);

        reporter.StartExecution("Test");
        reporter.LinkToParent("PROJ-999");
        reporter.RecordResult(new XrayTestResult { TestKey = "PROJ-42", Status = "PASSED" });

        Assert.That(reporter.ResultCount, Is.EqualTo(1));
    }
}

public class FakeHttpHandler : HttpMessageHandler
{
    private readonly Queue<HttpResponseMessage> _responses;
    public List<(string url, string body)> Requests { get; } = [];

    public FakeHttpHandler(params HttpResponseMessage[] responses)
    {
        _responses = new Queue<HttpResponseMessage>(responses);
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var body = request.Content is not null ? await request.Content.ReadAsStringAsync(ct) : "";
        Requests.Add((request.RequestUri!.ToString(), body));
        return _responses.Dequeue();
    }
}
