using Client.Core;
using Shared.Contracts;
using Xunit;

namespace Tests;

public sealed class JavaRunnerTests
{
    [Theory]
    [InlineData("openjdk version \"21.0.10+8-LTS\" 2026-01-20", "21.0.9", true)]
    [InlineData("openjdk version \"17.0.2\"", "17", true)]
    [InlineData("java version \"1.8.0_412\"", "8.0.412", true)]
    [InlineData("java version \"1.8.0_202\"", "8.0.203", false)]
    [InlineData("openjdk version \"17-ea+4\"", "17", false)]
    [InlineData("openjdk version \"17.0.9\"", "17.0.10", false)]
    public void ReadsAndComparesJavaVersions(string banner, string minimum, bool sufficient)
    {
        Assert.True(JavaVersion.TryReadBanner(banner, out var actual));
        Assert.True(JavaVersion.TryParse(minimum, out var required));
        Assert.Equal(sufficient, actual.CompareTo(required) >= 0);
    }

    [Fact]
    public async Task MissingJavaMessageNamesTheRequiredVersionAndDiscoverySettings()
    {
        var result = await RuntimeDetector.DetectJavaAsync("17.0.10", null, ".", CancellationToken.None);
        Assert.Null(result.Executable);
        Assert.Contains("Java 17.0.10", result.Error);
        Assert.Contains("JAVA_HOME или PATH", result.Error);
        Assert.False(JavaVersion.TryReadBanner("tool version \"21.0.2\"", out _));
    }

    [Fact]
    public async Task BlockedJavaRuntimeAndWrongPlatformDoNotPrepareAProcess()
    {
        var requirement = new RuntimeRequirement("java", "17.0.4");
        var runtimes = new StubDetector(new(null, "11.0.21", "Требуется Java 17.0.4 или новее."));
        var runner = new JavaRunner(new FixedHost(), runtimes);
        var target = Target(requirement);
        var unsupported = await runner.CheckAsync(target with { Platforms = ["linux-x64"] });
        Assert.NotNull(unsupported.Error);
        Assert.Equal(0, runtimes.Calls);

        var missing = await runner.CheckAsync(target with { Requirements = null });
        Assert.NotNull(missing.Error);
        Assert.Equal(0, runtimes.Calls);

        var old = await runner.CheckAsync(target);
        Assert.Equal("Требуется Java 17.0.4 или новее.", old.Error);
        Assert.Null(old.RuntimeExecutable);
        Assert.Equal(requirement, runtimes.LastRequirement);
    }

    [Fact]
    public async Task UsesDetectedExecutableAndKeepsJarAndArgumentsSeparate()
    {
        var root = Path.Combine(Path.GetTempPath(), "ProgramHub.JavaTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var java = Path.Combine(root, "Java home", "bin", "java.exe");
            var jar = Path.Combine(root, "test app.jar");
            await File.WriteAllTextAsync(jar, "Runner only checks the path here.");
            var requirement = new RuntimeRequirement("java", "17");
            var runner = new JavaRunner(new FixedHost(), new StubDetector(new(java, "21.0.10", null)));
            var target = Target(requirement);
            var compatibility = await runner.CheckAsync(target);
            Assert.Null(compatibility.Error);
            Assert.Contains("21.0.10", compatibility.Message);
            var manifest = new ProgramManifest(1, "JAR", "1.0.0", "Java app", "java",
                "test app.jar", ["one argument", "\"quoted\""], target.Platforms.ToArray(), requirement);

            var start = runner.Prepare(manifest, root, compatibility);
            Assert.Equal(java, start.FileName);
            Assert.Equal(root, start.WorkingDirectory);
            Assert.Equal(new[] { "-jar", jar, "one argument", "\"quoted\"" }, start.ArgumentList);
            Assert.False(start.UseShellExecute);
            Assert.True(start.RedirectStandardOutput);
            Assert.True(start.RedirectStandardError);
            Assert.Throws<LaunchException>(() => runner.Prepare(manifest with { EntryPoint = "../test app.jar" }, root, compatibility));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static LaunchTarget Target(RuntimeRequirement requirement) =>
        new(Guid.NewGuid(), Guid.NewGuid(), "JAR", "1.0.0", ProgramType.Java, ["win-x64"], "", requirement);

    private sealed class FixedHost : IHostPlatform
    {
        public string RuntimeId => "win-x64";
    }

    private sealed class StubDetector(RuntimeDetection result) : IRuntimeDetector
    {
        public int Calls { get; private set; }
        public RuntimeRequirement? LastRequirement { get; private set; }

        public Task<RuntimeDetection> DetectAsync(RuntimeRequirement requirement, CancellationToken cancellationToken = default)
        {
            Calls++;
            LastRequirement = requirement;
            return Task.FromResult(result);
        }
    }
}
