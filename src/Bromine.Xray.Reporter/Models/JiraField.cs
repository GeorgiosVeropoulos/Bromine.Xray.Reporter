namespace Bromine.Xray.Reporter.Models;

/// <summary>
/// A Jira field definition from <c>GET /rest/api/3/field</c> — id, display name, and schema.
/// Returned by <c>GetFieldsAsync</c> / <c>GetJiraFieldsAsync</c> so consumers can discover which
/// names/IDs to map with <c>SetField</c>/<c>SetFields</c>.
/// </summary>
/// <param name="Id">Field ID used in REST payloads — <c>customfield_10055</c>, <c>environment</c>, ...</param>
/// <param name="Name">Display name shown in Jira ("Environment", "Sprint", ...). Not unique.</param>
/// <param name="IsCustom">True for <c>customfield_*</c> fields.</param>
/// <param name="SchemaType">Value type: <c>string</c>, <c>option</c>, <c>array</c>, <c>number</c>, ...</param>
/// <param name="SchemaItems">Item type when <see cref="SchemaType"/> is <c>array</c> (e.g. <c>option</c>).</param>
/// <param name="SchemaSystem">System key for built-in fields (e.g. <c>environment</c>, <c>description</c>).</param>
/// <param name="SchemaCustom">Custom field type key (e.g. <c>...customfieldtypes:select</c>).</param>
public sealed record JiraField(
    string Id,
    string Name,
    bool IsCustom,
    string? SchemaType,
    string? SchemaItems,
    string? SchemaSystem,
    string? SchemaCustom);
