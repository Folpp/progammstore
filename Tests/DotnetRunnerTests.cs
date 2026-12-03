using Client.Core;
using Xunit;

namespace Tests;

public sealed class DotnetRunnerTests
{
    [Theory]
    [InlineData("Disable", "10.0.0")]
    [InlineData("LatestPatch", "10.0.13")]
    [InlineData("Minor", "10.0.13")]
    [InlineData("LatestMinor", "10.1.2")]
    [InlineData("Major", "10.0.13")]
    [InlineData("LatestMajor", "11.0.2")]
    public void RuntimeSelectionFollowsRollForward(string policy, string expected)
    {
        var framework = new DotnetFramework(DotnetConfiguration.Core, new(10, 0, 0), Enum.Parse<DotnetRollForward>(policy));
        var versions = new[] { "9.0.14", "10.0.0", "10.0.13", "10.1.2", "11.0.2" }.Select(Version.Parse);
        Assert.Equal(Version.Parse(expected), DotnetConfiguration.SelectVersion(framework, versions));
    }

    [Fact]
    public void ChecksEverySharedFrameworkAndTheSelectedCoreAgainstTheManifest()
    {
        var config = DotnetConfiguration.Read("""
            {"runtimeOptions":{"rollForward":"Major","frameworks":[
                {"name":"Microsoft.NETCore.App","version":"10.0.0"},
                {"name":"Microsoft.WindowsDesktop.App","version":"10.0.0","rollForward":"LatestPatch"}
            ]}}
            """u8.ToArray());
        var coreOnly = DotnetRuntimeDetector.ParseFrameworks("""
            Microsoft.NETCore.App 10.0.13 [C:\Program Files\dotnet\shared\Microsoft.NETCore.App]
            Microsoft.NETCore.App 11.0.1 [C:\Program Files\dotnet\shared\Microsoft.NETCore.App]
            Microsoft.NETCore.App 11.0.2-preview.1 [C:\Program Files\dotnet\shared\Microsoft.NETCore.App]
            """);
        Assert.Equal(2, coreOnly[DotnetConfiguration.Core].Count);
        Assert.Contains("Microsoft.WindowsDesktop.App", DotnetRunner.Assess(config, new(10, 0, 0), coreOnly).Error);

        var both = new Dictionary<string, IReadOnlyList<Version>>(coreOnly)
        {
            ["Microsoft.WindowsDesktop.App"] = [new(10, 0, 13)]
        };
        Assert.Equal(new Version(10, 0, 13), DotnetRunner.Assess(config, new(10, 0, 0), both).Core);
        Assert.Contains("manifest.json", DotnetRunner.Assess(config, new(11, 0, 0), both).Error);
    }

    [Fact]
    public void ReportsMalformedAndSelfContainedConfigurations()
    {
        Assert.Throws<LaunchException>(() => DotnetConfiguration.Read("not-json"u8.ToArray()));
        Assert.Throws<LaunchException>(() => DotnetConfiguration.Read(
            """{"runtimeOptions":{"includedFrameworks":[{"name":"Microsoft.NETCore.App","version":"10.0.0"}]}}"""u8.ToArray()));
    }
}
