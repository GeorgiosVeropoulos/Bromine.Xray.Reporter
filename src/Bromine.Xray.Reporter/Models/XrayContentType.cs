using System.Text.Json;
using System.Text.Json.Serialization;

namespace Bromine.Xray.Reporter.Models;

public enum XrayContentType
{
    Png,
    Jpeg,
    Gif,
    Pdf,
    Json,
    Xml,
    PlainText,
    Html,
    Csv,
    Zip
}

public static class XrayContentTypeExtensions
{
    public static string ToMimeString(this XrayContentType contentType) => contentType switch
    {
        XrayContentType.Png => "image/png",
        XrayContentType.Jpeg => "image/jpeg",
        XrayContentType.Gif => "image/gif",
        XrayContentType.Pdf => "application/pdf",
        XrayContentType.Json => "application/json",
        XrayContentType.Xml => "application/xml",
        XrayContentType.PlainText => "text/plain",
        XrayContentType.Html => "text/html",
        XrayContentType.Csv => "text/csv",
        XrayContentType.Zip => "application/zip",
        _ => throw new ArgumentOutOfRangeException(nameof(contentType), contentType, null)
    };
}

public class XrayContentTypeJsonConverter : JsonConverter<XrayContentType>
{
    public override XrayContentType Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var value = reader.GetString();
        return value switch
        {
            "image/png" => XrayContentType.Png,
            "image/jpeg" => XrayContentType.Jpeg,
            "image/gif" => XrayContentType.Gif,
            "application/pdf" => XrayContentType.Pdf,
            "application/json" => XrayContentType.Json,
            "application/xml" => XrayContentType.Xml,
            "text/plain" => XrayContentType.PlainText,
            "text/html" => XrayContentType.Html,
            "text/csv" => XrayContentType.Csv,
            "application/zip" => XrayContentType.Zip,
            _ => throw new JsonException($"Unknown XrayContentType: {value}")
        };
    }

    public override void Write(Utf8JsonWriter writer, XrayContentType value, JsonSerializerOptions options)
    {
        writer.WriteStringValue(value.ToMimeString());
    }
}
