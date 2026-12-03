using System.Text.RegularExpressions;

namespace Client.Core;

internal static partial class PythonVersion
{
    public static bool TryReadBanner(string output, out RuntimeVersion version)
    {
        var match = Banner().Match(output);
        return TryParse(match.Groups["version"].Value, out version);
    }

    public static bool TryParse(string text, out RuntimeVersion version)
    {
        version = default;
        var match = VersionPattern().Match(text);
        // Version.TryParse expects at least two components. The manifest can specify just the major version.
        var number = match.Groups["number"].Value;
        if (!match.Success || !Version.TryParse(number.Contains('.') ? number : number + ".0", out var parsed))
            return false;
        version = new(new Version(parsed.Major, parsed.Minor, Math.Max(parsed.Build, 0), Math.Max(parsed.Revision, 0)),
            match.Groups["pre"].Success, text);
        return true;
    }

    [GeneratedRegex(@"(?m)^[ \t]*Python[ \t]+(?<version>[^\s]+)[ \t\r]*$", RegexOptions.CultureInvariant)]
    private static partial Regex Banner();

    [GeneratedRegex(@"\A(?<number>[0-9]+(?:\.[0-9]+){0,3})(?<pre>(?:a|b|rc)[0-9]+|\.dev[0-9]+)?\+?\z",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex VersionPattern();
}
