using Client.Core;
using Xunit;

namespace Tests;

public sealed class NodeRunnerTests
{
    [Theory]
    [InlineData("v24.22.3", "20", true)]
    [InlineData("v20.9.0", "20.10", false)]
    [InlineData("v22.0.0-rc.1", "22", false)]
    [InlineData("v22.0.0+build.2", "22.0.0", true)]
    public void ComparesNodeVersions(string banner, string minimum, bool sufficient)
    {
        Assert.True(NodeVersion.TryReadBanner(banner, out var actual));
        Assert.True(NodeVersion.TryParse(minimum, out var required));
        Assert.Equal(sufficient, actual.CompareTo(required) >= 0);
    }

    [Fact]
    public async Task MissingNodeStatusNamesTheRequiredVersion()
    {
        var result = await RuntimeDetector.DetectNodeAsync("20.10", ".", CancellationToken.None);
        Assert.Null(result.Executable);
        Assert.Contains("Node.js 20.10", result.Error);
        Assert.Contains("PATH", result.Error);
    }
}
