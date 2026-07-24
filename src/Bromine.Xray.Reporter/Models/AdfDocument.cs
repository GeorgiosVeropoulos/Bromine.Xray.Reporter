using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.Json.Nodes;

namespace Bromine.Xray.Reporter.Models;

/// <summary>
/// A Jira Cloud rich-text document in Atlassian Document Format (ADF) — the format Jira REST v3
/// requires for issue descriptions and other rich-text fields.
/// <para>
/// Jira renders ADF text nodes verbatim: wiki markup (<c>*bold*</c>) and Markdown are NOT parsed.
/// Formatting must be structural — separate text nodes with marks. Build documents fluently with
/// <see cref="Paragraph(Action{AdfParagraph})"/>, or wrap pre-built ADF via <see cref="FromJson"/> /
/// <see cref="FromNode"/> for anything the builder doesn't cover (tables, panels, media, ...).
/// </para>
/// <para>
/// Implicitly convertible from <see cref="string"/> (via <see cref="FromText"/>), so plain-text
/// call sites keep working unchanged: each line becomes its own paragraph.
/// </para>
/// </summary>
public sealed class AdfDocument
{
    private readonly JsonArray _content;

    /// <summary>Creates an empty document. Add blocks with the <c>Paragraph</c> methods.</summary>
    public AdfDocument() : this([]) { }

    private AdfDocument(JsonArray content) => _content = content;

    /// <summary>True when the document contains no blocks.</summary>
    public bool IsEmpty => _content.Count == 0;

    /// <summary>
    /// Creates a document from plain text. Each line becomes its own paragraph so line breaks
    /// survive — a raw <c>\n</c> inside an ADF text node does not render as a line break.
    /// </summary>
    public static AdfDocument FromText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var doc = new AdfDocument();
        foreach (var line in text.ReplaceLineEndings("\n").Split('\n'))
            doc.Paragraph(line);
        return doc;
    }

    /// <summary>
    /// Wraps existing ADF JSON. Accepts a full document (<c>{"type":"doc",...}</c>), a bare
    /// <c>content</c> array of block nodes, or a single block node — the latter two are wrapped
    /// into a document automatically.
    /// </summary>
    public static AdfDocument FromJson(string adfJson)
    {
        var node = JsonNode.Parse(adfJson) ?? throw new ArgumentException("ADF JSON parsed to null.", nameof(adfJson));
        return FromNode(node);
    }

    /// <summary>Same as <see cref="FromJson"/> for an already-parsed <see cref="JsonNode"/>. The node is deep-cloned.</summary>
    public static AdfDocument FromNode(JsonNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        var clone = node.DeepClone();
        switch (clone)
        {
            case JsonArray blocks:
                return new AdfDocument(blocks);
            case JsonObject doc when (string?)doc["type"] == "doc":
                if (doc["content"] is not JsonArray content)
                    return new AdfDocument();
                doc.Remove("content"); // detach so the array can live in this document
                return new AdfDocument(content);
            case JsonObject block:
                return new AdfDocument([block]);
            default:
                throw new ArgumentException("Expected an ADF document, a content array, or a block node.", nameof(node));
        }
    }

    /// <summary>Plain strings convert via <see cref="FromText"/> — existing call sites keep compiling.</summary>
    [return: NotNullIfNotNull(nameof(text))]
    public static implicit operator AdfDocument?(string? text) => text is null ? null : FromText(text);

    /// <summary>Appends a paragraph containing a single plain-text node. Empty string → blank line.</summary>
    public AdfDocument Paragraph(string text)
    {
        var content = new JsonArray();
        if (text.Length > 0)
            content.Add(new JsonObject { ["type"] = "text", ["text"] = text });
        _content.Add(new JsonObject { ["type"] = "paragraph", ["content"] = content });
        return this;
    }

    /// <summary>Appends a paragraph built from formatted inline nodes (bold, italic, links, ...).</summary>
    public AdfDocument Paragraph(Action<AdfParagraph> build)
    {
        ArgumentNullException.ThrowIfNull(build);
        var paragraph = new AdfParagraph();
        build(paragraph);
        _content.Add(paragraph.ToNode());
        return this;
    }

    /// <summary>Deep copy. The reporter appends run metadata to a clone so your instance is never mutated.</summary>
    public AdfDocument Clone() => new((JsonArray)_content.DeepClone());

    /// <summary>The full ADF document node (<c>{"type":"doc","version":1,"content":[...]}</c>). Deep-cloned on every call.</summary>
    public JsonNode ToJsonNode() => new JsonObject
    {
        ["type"] = "doc",
        ["version"] = 1,
        ["content"] = _content.DeepClone()
    };

    /// <summary>
    /// Plain-text projection: text nodes concatenated, blocks separated by newlines, formatting
    /// dropped. Used for Xray's import <c>info.description</c>, which is a plain string field.
    /// </summary>
    public string ToPlainText()
    {
        var sb = new StringBuilder();
        for (var i = 0; i < _content.Count; i++)
        {
            if (i > 0) sb.Append('\n');
            CollectText(_content[i], sb);
        }
        return sb.ToString();
    }

    private static void CollectText(JsonNode? node, StringBuilder sb)
    {
        if (node is not JsonObject obj) return;
        switch ((string?)obj["type"])
        {
            case "text":
                sb.Append((string?)obj["text"]);
                return;
            case "hardBreak":
                sb.Append('\n');
                return;
        }
        if (obj["content"] is JsonArray children)
            foreach (var child in children)
                CollectText(child, sb);
    }
}

/// <summary>
/// Fluent builder for a single ADF paragraph: chain <see cref="Text"/>, <see cref="Bold"/>,
/// <see cref="Italic"/>, <see cref="Code"/>, <see cref="Link"/>, and <see cref="LineBreak"/>.
/// </summary>
public sealed class AdfParagraph
{
    private readonly JsonArray _inlines = [];

    /// <summary>Plain text node.</summary>
    public AdfParagraph Text(string text) => AddText(text);

    /// <summary>Text with the <c>strong</c> mark.</summary>
    public AdfParagraph Bold(string text) => AddText(text, new JsonObject { ["type"] = "strong" });

    /// <summary>Text with the <c>em</c> mark.</summary>
    public AdfParagraph Italic(string text) => AddText(text, new JsonObject { ["type"] = "em" });

    /// <summary>Text with the inline <c>code</c> mark.</summary>
    public AdfParagraph Code(string text) => AddText(text, new JsonObject { ["type"] = "code" });

    /// <summary>Text with a <c>link</c> mark pointing at <paramref name="url"/>.</summary>
    public AdfParagraph Link(string text, string url) =>
        AddText(text, new JsonObject { ["type"] = "link", ["attrs"] = new JsonObject { ["href"] = url } });

    /// <summary>Line break within the paragraph (ADF <c>hardBreak</c> node).</summary>
    public AdfParagraph LineBreak()
    {
        _inlines.Add(new JsonObject { ["type"] = "hardBreak" });
        return this;
    }

    private AdfParagraph AddText(string text, JsonObject? mark = null)
    {
        if (string.IsNullOrEmpty(text)) return this; // ADF text nodes must be non-empty
        var node = new JsonObject { ["type"] = "text", ["text"] = text };
        if (mark is not null)
            node["marks"] = new JsonArray(mark);
        _inlines.Add(node);
        return this;
    }

    internal JsonObject ToNode() => new() { ["type"] = "paragraph", ["content"] = _inlines };
}
