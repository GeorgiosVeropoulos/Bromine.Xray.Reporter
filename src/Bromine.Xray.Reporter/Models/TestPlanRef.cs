namespace Bromine.Xray.Reporter.Models;

/// <summary>
/// Reference to a Test Plan. Two modes:
/// <list type="bullet">
/// <item>Find-or-create by label: use the public constructor or <see cref="ByLabel"/>.</item>
/// <item>Use an explicit Jira key (skips find/create): use <see cref="ByKey"/>.</item>
/// </list>
/// </summary>
public class TestPlanRef
{
    /// <summary>Explicit Jira key (e.g. "PROJ-100"). When set, skips find/create.</summary>
    public string? Key { get; }

    /// <summary>Test Plan summary (used when creating).</summary>
    public string Summary { get; }

    /// <summary>Label used to find an existing Test Plan or to tag a newly created one.</summary>
    public string Label { get; }

    /// <summary>Optional description for newly created Test Plans. Accepts plain strings (implicit conversion) or rich <see cref="AdfDocument"/> content.</summary>
    public AdfDocument? Description { get; }

    /// <summary>Find-or-create by label.</summary>
    public TestPlanRef(string summary, string label, AdfDocument? description = null)
    {
        Summary = summary;
        Label = label;
        Description = description;
    }

    private TestPlanRef(string key)
    {
        Key = key;
        Summary = string.Empty;
        Label = string.Empty;
    }

    /// <summary>Use an existing Test Plan by Jira key. Skips find/create.</summary>
    public static TestPlanRef ByKey(string key) => new(key);

    /// <summary>Find-or-create by label (same as the constructor).</summary>
    public static TestPlanRef ByLabel(string summary, string label, AdfDocument? description = null)
        => new(summary, label, description);
}
