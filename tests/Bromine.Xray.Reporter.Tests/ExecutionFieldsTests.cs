using System.Net;
using System.Text.Json;
using NUnit.Framework;
using Bromine.Xray.Reporter.Models;

namespace Bromine.Xray.Reporter.Tests;

/// <summary>
/// End-to-end reporter flows through <see cref="FakeHttpHandler"/> covering rich (ADF)
/// descriptions and <see cref="XrayTestReporter.SetField"/> / <see cref="XrayTestReporter.SetFields"/>.
/// </summary>
[TestFixture]
public class ExecutionFieldsTests
{
    private static XrayOptions CreateOptions() => new()
    {
        ClientId = "test-id",
        ClientSecret = "test-secret",
        ProjectKey = "PROJ",
        Jira = new JiraOptions
        {
            BaseUrl = "https://jira.example.com",
            Email = "qa@example.com",
            ApiToken = "jira-token"
        }
    };

    private static HttpResponseMessage Ok(string body) =>
        new(HttpStatusCode.OK) { Content = new StringContent(body) };

    private static HttpResponseMessage ImportCreated(string key) =>
        Ok(JsonSerializer.Serialize(new XrayExecutionResponse { Key = key }));

    /// <summary>Field list with Jira's system Environment field AND a custom select list of the same name.</summary>
    private const string FieldListJson =
        """
        [
          {"id":"summary","name":"Summary","schema":{"type":"string","system":"summary"}},
          {"id":"environment","name":"Environment","schema":{"type":"string","system":"environment"}},
          {"id":"customfield_10055","name":"Environment","schema":{"type":"option","custom":"com.atlassian.jira.plugin.system.customfieldtypes:select","customId":10055}}
        ]
        """;

    [Test]
    public async Task SetField_ByName_PrefersCustomFieldAndShapesSelectValue()
    {
        var handler = new FakeHttpHandler(
            Ok("\"token\""),            // 0: xray auth
            ImportCreated("PROJ-EXEC"), // 1: import (new execution)
            Ok(""),                     // 2: PUT summary/description
            Ok(FieldListJson),          // 3: GET /field
            Ok(""));                    // 4: PUT issue fields

        var options = CreateOptions();
        using var client = new XrayCloudClient(options, new HttpClient(handler));
        using var reporter = new XrayTestReporter(options, client);

        reporter.StartExecution("Test Run");
        reporter.SetField("Environment", "Staging");
        reporter.RecordResult(new XrayTestResult { TestKey = "PROJ-42", Status = "PASSED" });

        await reporter.SubmitResultsAsync();

        Assert.That(handler.Requests.Count, Is.EqualTo(5));
        Assert.That(handler.Requests[3].url, Does.EndWith("/rest/api/3/field"));

        var (url, body) = handler.Requests[4];
        Assert.That(url, Does.EndWith("/rest/api/3/issue/PROJ-EXEC"));
        // Name resolution picked the custom select list (not the system environment field)
        // and wrapped the string as a select option.
        Assert.That(body, Does.Contain("\"customfield_10055\":{\"value\":\"Staging\"}"));
        Assert.That(body, Does.Not.Contain("\"environment\""));
    }

    [Test]
    public async Task SetField_SystemEnvironmentById_IsWrappedAsAdf()
    {
        var handler = new FakeHttpHandler(
            Ok("\"token\""),
            ImportCreated("PROJ-EXEC"),
            Ok(""),
            Ok(FieldListJson),
            Ok(""));

        var options = CreateOptions();
        using var client = new XrayCloudClient(options, new HttpClient(handler));
        using var reporter = new XrayTestReporter(options, client);

        reporter.StartExecution("Test Run");
        reporter.SetField("environment", "Staging GR"); // exact ID match beats name lookup
        reporter.RecordResult(new XrayTestResult { TestKey = "PROJ-42", Status = "PASSED" });

        await reporter.SubmitResultsAsync();

        var body = handler.Requests[4].body;
        // System rich-text field → plain string is wrapped as an ADF document
        Assert.That(body, Does.Contain("\"environment\":{\"type\":\"doc\""));
        Assert.That(body, Does.Contain("Staging GR"));
    }

    [Test]
    public async Task SetField_ExplicitUnknownCustomFieldId_PassesValueThrough()
    {
        var handler = new FakeHttpHandler(
            Ok("\"token\""),
            ImportCreated("PROJ-EXEC"),
            Ok(""),
            Ok(FieldListJson),
            Ok(""));

        var options = CreateOptions();
        using var client = new XrayCloudClient(options, new HttpClient(handler));
        using var reporter = new XrayTestReporter(options, client);

        reporter.StartExecution("Test Run");
        reporter.SetField("customfield_99999", new { value = "Pre-shaped" });
        reporter.RecordResult(new XrayTestResult { TestKey = "PROJ-42", Status = "PASSED" });

        await reporter.SubmitResultsAsync();

        var body = handler.Requests[4].body;
        Assert.That(body, Does.Contain("\"customfield_99999\":{\"value\":\"Pre-shaped\"}"));
    }

    [Test]
    public async Task SetFields_ManyFields_OneFieldLookupAndOnePut()
    {
        var handler = new FakeHttpHandler(
            Ok("\"token\""),            // 0: xray auth
            ImportCreated("PROJ-EXEC"), // 1: import
            Ok(""),                     // 2: PUT summary/description
            Ok(FieldListJson),          // 3: GET /field — exactly once, cached
            Ok(""));                    // 4: PUT issue fields — one update for everything

        var options = CreateOptions();
        using var client = new XrayCloudClient(options, new HttpClient(handler));
        using var reporter = new XrayTestReporter(options, client);

        reporter.StartExecution("Test Run");
        reporter.SetFields(new Dictionary<string, object?>
        {
            ["Environment"] = "Staging",                        // name → custom select, shaped
            ["environment"] = "Raw system env",                 // exact ID → system field, ADF-wrapped
            ["customfield_99999"] = new { value = "Pre-shaped" } // unknown ID → passthrough
        });
        reporter.RecordResult(new XrayTestResult { TestKey = "PROJ-42", Status = "PASSED" });

        await reporter.SubmitResultsAsync();

        // 3 fields did NOT mean 3 lookups or 3 updates
        Assert.That(handler.Requests.Count, Is.EqualTo(5));

        var body = handler.Requests[4].body;
        Assert.That(body, Does.Contain("\"customfield_10055\":{\"value\":\"Staging\"}"));
        Assert.That(body, Does.Contain("\"environment\":{\"type\":\"doc\""));
        Assert.That(body, Does.Contain("\"customfield_99999\":{\"value\":\"Pre-shaped\"}"));
    }

    [Test]
    public async Task SubmitResults_RichDescription_SentAsAdfViaJiraRest()
    {
        var handler = new FakeHttpHandler(
            Ok("\"token\""),            // 0: xray auth
            ImportCreated("PROJ-EXEC"), // 1: import
            Ok(""));                    // 2: PUT summary/description

        var options = CreateOptions();
        using var client = new XrayCloudClient(options, new HttpClient(handler));
        using var reporter = new XrayTestReporter(options, client);

        var description = new AdfDocument()
            .Paragraph(p => p.Text("test comment ").Bold("bold").Text(" ").Italic("italic"));

        reporter.StartExecution("Test Run", description);
        reporter.RecordResult(new XrayTestResult { TestKey = "PROJ-42", Status = "PASSED" });

        await reporter.SubmitResultsAsync();

        // Xray's import payload carries only the plain-text projection...
        var importBody = handler.Requests[1].body;
        Assert.That(importBody, Does.Contain("test comment bold italic"));
        Assert.That(importBody, Does.Not.Contain("\"marks\""));

        // ...while the Jira REST update carries the real ADF with marks + the Last run paragraph.
        var (url, body) = handler.Requests[2];
        Assert.That(url, Does.EndWith("/rest/api/3/issue/PROJ-EXEC"));
        Assert.That(body, Does.Contain("\"type\":\"doc\""));
        Assert.That(body, Does.Contain("\"marks\":[{\"type\":\"strong\"}]"));
        Assert.That(body, Does.Contain("\"marks\":[{\"type\":\"em\"}]"));
        Assert.That(body, Does.Contain("Last run:"));
    }

    [Test]
    public async Task SubmitResults_PlainStringDescription_BecomesParagraphPerLine()
    {
        var handler = new FakeHttpHandler(
            Ok("\"token\""),
            ImportCreated("PROJ-EXEC"),
            Ok(""));

        var options = CreateOptions();
        using var client = new XrayCloudClient(options, new HttpClient(handler));
        using var reporter = new XrayTestReporter(options, client);

        reporter.StartExecution("Test Run", "First line\nSecond line");
        reporter.RecordResult(new XrayTestResult { TestKey = "PROJ-42", Status = "PASSED" });

        await reporter.SubmitResultsAsync();

        var body = handler.Requests[2].body;
        Assert.That(body, Does.Contain("\"text\":\"First line\""));
        Assert.That(body, Does.Contain("\"text\":\"Second line\""));
        Assert.That(body, Does.Contain("Last run:"));
        // Lines are separate paragraphs, not one text node with a raw \n (which Jira wouldn't render)
        Assert.That(body, Does.Not.Contain("First line\\nSecond line"));
    }

    [Test]
    public async Task SubmitResults_ReusedExecution_UpdatesAdfDescriptionBeforeImport()
    {
        var handler = new FakeHttpHandler(
            Ok("""{"issues":[{"key":"PROJ-200"}]}"""), // 0: find execution by label
            Ok(""),                                    // 1: PUT summary/description (pre-import)
            Ok("\"token\""),                           // 2: xray auth
            ImportCreated("PROJ-200"),                 // 3: import (update mode)
            Ok(""));                                   // 4: PUT labels (re-set execution label)

        var options = CreateOptions();
        using var client = new XrayCloudClient(options, new HttpClient(handler));
        using var reporter = new XrayTestReporter(options, client);

        await reporter.StartExecutionAsync("Test Run",
            description: new AdfDocument().Paragraph(p => p.Bold("Nightly")),
            execution: new TestExecutionRef("nightly-smoke"));

        reporter.RecordResult(new XrayTestResult { TestKey = "PROJ-42", Status = "PASSED" });

        await reporter.SubmitResultsAsync();

        Assert.That(handler.Requests.Count, Is.EqualTo(5));

        var (updateUrl, updateBody) = handler.Requests[1];
        Assert.That(updateUrl, Does.EndWith("/rest/api/3/issue/PROJ-200"));
        Assert.That(updateBody, Does.Contain("\"marks\":[{\"type\":\"strong\"}]"));

        // Reuse mode: import omits the info block entirely
        var importBody = handler.Requests[3].body;
        Assert.That(importBody, Does.Contain("\"testExecutionKey\":\"PROJ-200\""));
        Assert.That(importBody, Does.Not.Contain("\"info\""));

        // Execution label survives the labels PUT
        Assert.That(handler.Requests[4].body, Does.Contain("nightly-smoke"));
    }

    [Test]
    public async Task SetIssueFields_FieldNotOnScreen_RetriesWithoutIt()
    {
        var handler = new FakeHttpHandler(
            Ok(FieldListJson),                                   // 0: GET /field
            new HttpResponseMessage(HttpStatusCode.BadRequest)   // 1: PUT — Jira rejects one field
            {
                Content = new StringContent(
                    """{"errorMessages":[],"errors":{"customfield_10055":"Field 'customfield_10055' cannot be set. It is not on the appropriate screen, or unknown."}}""")
            },
            Ok(""));                                             // 2: retry PUT without the offender

        using var client = new XrayCloudClient(CreateOptions(), new HttpClient(handler));

        await client.SetIssueFieldsAsync("PROJ-1", new Dictionary<string, object?>
        {
            ["Environment"] = "Staging",                          // resolves to customfield_10055 → rejected
            ["customfield_77777"] = new { value = "Survivor" }
        });

        Assert.That(handler.Requests.Count, Is.EqualTo(3));
        var retryBody = handler.Requests[2].body;
        Assert.That(retryBody, Does.Not.Contain("customfield_10055"));
        Assert.That(retryBody, Does.Contain("\"customfield_77777\":{\"value\":\"Survivor\"}"));
    }

    [Test]
    public async Task SetIssueFields_AllFieldsRejected_DoesNotThrowOrRetry()
    {
        var handler = new FakeHttpHandler(
            Ok(FieldListJson),
            new HttpResponseMessage(HttpStatusCode.BadRequest)
            {
                Content = new StringContent(
                    """{"errorMessages":[],"errors":{"customfield_10055":"Field 'customfield_10055' cannot be set."}}""")
            });

        using var client = new XrayCloudClient(CreateOptions(), new HttpClient(handler));

        // Awaiting directly is the does-not-throw assertion
        await client.SetIssueFieldsAsync("PROJ-1",
            new Dictionary<string, object?> { ["Environment"] = "Staging" });

        // GET /field + one PUT — nothing left to retry with
        Assert.That(handler.Requests.Count, Is.EqualTo(2));
    }

    [Test]
    public async Task SetIssueFields_NonFieldError_Rethrows()
    {
        var handler = new FakeHttpHandler(
            Ok(FieldListJson),
            new HttpResponseMessage(HttpStatusCode.BadRequest)
            {
                Content = new StringContent("""{"errorMessages":["Issue does not exist."],"errors":{}}""")
            });

        using var client = new XrayCloudClient(CreateOptions(), new HttpClient(handler));

        try
        {
            await client.SetIssueFieldsAsync("PROJ-404",
                new Dictionary<string, object?> { ["Environment"] = "Staging" });
            Assert.Fail("Expected HttpRequestException");
        }
        catch (HttpRequestException ex)
        {
            Assert.That(ex.Message, Does.Contain("400"));
        }
    }
}
