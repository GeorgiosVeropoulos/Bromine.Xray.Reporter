using System.Text.Json.Nodes;
using NUnit.Framework;
using Bromine.Xray.Reporter.Models;

namespace Bromine.Xray.Reporter.Tests;

[TestFixture]
public class AdfDocumentTests
{
    [Test]
    public void FromText_SingleLine_ProducesDocWithOneParagraph()
    {
        var node = AdfDocument.FromText("hello world").ToJsonNode();

        Assert.That((string?)node["type"], Is.EqualTo("doc"));
        Assert.That((int?)node["version"], Is.EqualTo(1));

        var content = node["content"]!.AsArray();
        Assert.That(content.Count, Is.EqualTo(1));
        Assert.That((string?)content[0]!["type"], Is.EqualTo("paragraph"));
        Assert.That((string?)content[0]!["content"]![0]!["text"], Is.EqualTo("hello world"));
    }

    [Test]
    public void FromText_MultiLine_ParagraphPerLine()
    {
        var doc = AdfDocument.FromText("line1\nline2\r\nline3");

        var content = doc.ToJsonNode()["content"]!.AsArray();
        Assert.That(content.Count, Is.EqualTo(3));
        Assert.That(doc.ToPlainText(), Is.EqualTo("line1\nline2\nline3"));
    }

    [Test]
    public void FromText_EmptyLine_ProducesBlankParagraph()
    {
        var doc = AdfDocument.FromText("a\n\nb");

        var content = doc.ToJsonNode()["content"]!.AsArray();
        Assert.That(content.Count, Is.EqualTo(3));
        Assert.That(content[1]!["content"]!.AsArray().Count, Is.EqualTo(0));
        Assert.That(doc.ToPlainText(), Is.EqualTo("a\n\nb"));
    }

    [Test]
    public void ImplicitConversion_FromString_Works()
    {
        AdfDocument? doc = "plain text";

        Assert.That(doc, Is.Not.Null);
        Assert.That(doc!.ToPlainText(), Is.EqualTo("plain text"));
    }

    [Test]
    public void ImplicitConversion_FromNullString_IsNull()
    {
        AdfDocument? doc = (string?)null;

        Assert.That(doc, Is.Null);
    }

    [Test]
    public void Builder_BoldAndItalic_ProduceMarks()
    {
        // Mirrors the Jira editor output for "test comment **bold** *italic*"
        var doc = new AdfDocument()
            .Paragraph(p => p.Text("test comment ").Bold("bold").Text(" ").Italic("italic"));

        var json = doc.ToJsonNode().ToJsonString();
        Assert.That(json, Does.Contain("\"marks\":[{\"type\":\"strong\"}]"));
        Assert.That(json, Does.Contain("\"marks\":[{\"type\":\"em\"}]"));

        var inlines = doc.ToJsonNode()["content"]![0]!["content"]!.AsArray();
        Assert.That(inlines.Count, Is.EqualTo(4));
    }

    [Test]
    public void Builder_Link_ProducesLinkMarkWithHref()
    {
        var doc = new AdfDocument()
            .Paragraph(p => p.Text("see ").Link("the pipeline", "https://ci.example.com/run/1"));

        var json = doc.ToJsonNode().ToJsonString();
        Assert.That(json, Does.Contain("\"type\":\"link\""));
        Assert.That(json, Does.Contain("\"href\":\"https://ci.example.com/run/1\""));
    }

    [Test]
    public void Builder_LineBreak_InsertsHardBreak()
    {
        var doc = new AdfDocument().Paragraph(p => p.Text("first").LineBreak().Text("second"));

        var json = doc.ToJsonNode().ToJsonString();
        Assert.That(json, Does.Contain("\"type\":\"hardBreak\""));
        Assert.That(doc.ToPlainText(), Is.EqualTo("first\nsecond"));
    }

    [Test]
    public void FromJson_FullDocument_IsAccepted()
    {
        var doc = AdfDocument.FromJson(
            """{"type":"doc","version":1,"content":[{"type":"paragraph","content":[{"type":"text","text":"x"}]}]}""");

        Assert.That(doc.ToPlainText(), Is.EqualTo("x"));
        Assert.That((string?)doc.ToJsonNode()["type"], Is.EqualTo("doc"));
    }

    [Test]
    public void FromJson_BareContentArray_IsWrapped()
    {
        var doc = AdfDocument.FromJson(
            """[{"type":"paragraph","content":[{"type":"text","text":"bold","marks":[{"type":"strong"}]}]}]""");

        Assert.That((string?)doc.ToJsonNode()["type"], Is.EqualTo("doc"));
        Assert.That(doc.ToPlainText(), Is.EqualTo("bold"));
        Assert.That(doc.ToJsonNode().ToJsonString(), Does.Contain("\"strong\""));
    }

    [Test]
    public void FromJson_SingleBlockNode_IsWrapped()
    {
        var doc = AdfDocument.FromJson(
            """{"type":"paragraph","content":[{"type":"text","text":"y"}]}""");

        Assert.That((string?)doc.ToJsonNode()["type"], Is.EqualTo("doc"));
        Assert.That(doc.ToPlainText(), Is.EqualTo("y"));
    }

    [Test]
    public void FromNode_DeepClones_SourceStaysUsable()
    {
        var source = JsonNode.Parse("""{"type":"paragraph","content":[{"type":"text","text":"z"}]}""")!;

        var doc1 = AdfDocument.FromNode(source);
        var doc2 = AdfDocument.FromNode(source); // would throw on parent conflict without cloning

        Assert.That(doc1.ToPlainText(), Is.EqualTo("z"));
        Assert.That(doc2.ToPlainText(), Is.EqualTo("z"));
    }

    [Test]
    public void Clone_IsIndependentOfOriginal()
    {
        var original = AdfDocument.FromText("base");
        var clone = original.Clone().Paragraph("appended");

        Assert.That(original.ToPlainText(), Is.EqualTo("base"));
        Assert.That(clone.ToPlainText(), Is.EqualTo("base\nappended"));
    }

    [Test]
    public void ToJsonNode_CalledTwice_DoesNotThrow()
    {
        var doc = AdfDocument.FromText("repeat");

        var first = doc.ToJsonNode().ToJsonString();
        var second = doc.ToJsonNode().ToJsonString();

        Assert.That(second, Is.EqualTo(first));
    }

    [Test]
    public void ToPlainText_DropsFormatting()
    {
        var doc = new AdfDocument()
            .Paragraph(p => p.Text("test comment ").Bold("bold").Text(" ").Italic("italic"));

        Assert.That(doc.ToPlainText(), Is.EqualTo("test comment bold italic"));
    }
}
