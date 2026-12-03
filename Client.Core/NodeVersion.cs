using System.Text.RegularExpressions;

namespace Client.Core;

internal static partial class NodeVersion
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
        if (!match.Success)
            return false;

        var number = match.Groups["number"].Value;
        if (!Version.TryParse(number.Contains('.') ? number : number + ".0", out var parsed))
            return false;

        version = new(new Version(parsed.Major, parsed.Minor, Math.Max(parsed.Build, 0), Math.Max(parsed.Revision, 0)),
            match.Groups["pre"].Success, text);
        return true;
    }

    [GeneratedRegex(@"(?m)^[ \t]*v(?<version>[^\s]+)[ \t\r]*$", RegexOptions.CultureInvariant)]
    private static partial Regex Banner();

    [GeneratedRegex(@"\A(?<number>[0-9]+(?:\.[0-9]+){0,3})(?:-(?<pre>[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?(?:\+[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?\z",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex VersionPattern();
}
