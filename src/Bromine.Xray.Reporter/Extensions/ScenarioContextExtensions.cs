using System.Text.RegularExpressions;

namespace Bromine.Xray.Reporter.Extensions;

public static class TagExtensions
{
    private const string DefaultPrefix = "Key";

    public static string? GetXrayKey(this IEnumerable<string> tags, string prefix = DefaultPrefix)
    {
        var pattern = BuildPattern(prefix);
        foreach (var tag in tags)
        {
            var match = pattern.Match(tag);
            if (match.Success)
                return match.Groups[1].Value;
        }
        return null;
    }

    public static List<string> GetXrayKeys(this IEnumerable<string> tags, string prefix = DefaultPrefix)
    {
        var pattern = BuildPattern(prefix);
        var keys = new List<string>();
        foreach (var tag in tags)
        {
            var match = pattern.Match(tag);
            if (match.Success)
                keys.Add(match.Groups[1].Value);
        }
        return keys;
    }

    private static Regex BuildPattern(string prefix) =>
        new($@"^{Regex.Escape(prefix)}:([A-Z]+-\d+)$");
}
