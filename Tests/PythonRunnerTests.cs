using Client.Core;
using Shared.Contracts;
using Xunit;

namespace Tests;

public sealed class PythonRunnerTests
{
    [Theory]
    [InlineData("Python 3.10.12", "3.10", true)]
    [InlineData("Python 3.9.20", "3.10", false)]
    [InlineData("Python 3.13.9", "3.13.10", false)]
    [InlineData("Python 3.13.0rc2", "3.13", false)]
    [InlineData("Python 3.13.0", "3", true)]
    [InlineData("Python 3.13.0+", "3.13.0", true)]
    public void ComparesVersionsNumerically(string banner, string minimum, bool sufficient)
    {
        Assert.True(PythonVersion.TryReadBanner(banner, out var actual));
        Assert.True(PythonVersion.TryParse(minimum, out var required));
        Assert.Equal(sufficient, actual.CompareTo(required) >= 0);
    }

    [Fact]
    public async Task RelativePathDoesNotProbeTheWorkingDirectory()
    {
        var result = await RuntimeDetector.DetectPythonAsync("3.10", ".", CancellationToken.None);
        Assert.Null(result.Executable);
        Assert.Contains("Python 3.10", result.Error);
        Assert.Contains("PATH", result.Error);
    }

    [Fact]
    public async Task RunnerChecksCompatibilityAndPassesOptionsAfterTheScriptLiterally()
    {
        var root = Path.Combine(Path.GetTempPath(), "ProgramHub.PythonTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var script = Path.Combine(root, "demo app.py");
            await File.WriteAllTextAsync(script, "print('fixture')");
            var python = Path.Combine(root, "runtime", "python.exe");
            var detector = new Detector(python);
            var runner = new PythonRunner(new Host(), detector);
            var requirement = new RuntimeRequirement("python", "3.10");
            var target = new LaunchTarget(Guid.NewGuid(), Guid.NewGuid(), "Demo", "1.0.0", ProgramType.Python,
                ["win-x64"], "", requirement);

            Assert.NotNull((await runner.CheckAsync(target with { Platforms = ["linux-x64"] })).Error);
            Assert.NotNull((await runner.CheckAsync(target with { Requirements = null })).Error);
            Assert.Null(detector.Requirement);

            var compatibility = await runner.CheckAsync(target);
            Assert.Equal(requirement, detector.Requirement);
            Assert.Contains("3.13.11", compatibility.Message);
            var manifest = new ProgramManifest(1, "Demo", "1.0.0", "Test", "python", "demo app.py",
                ["--literal", "some words"], ["win-x64"], requirement);
            var start = runner.Prepare(manifest, root, compatibility);
            Assert.Equal(python, start.FileName);
            Assert.Equal(root, start.WorkingDirectory);
            Assert.Equal(new[] { "-E", "-u", "--", script, "--literal", "some words" }, start.ArgumentList);
            Assert.False(start.UseShellExecute);
            Assert.True(start.RedirectStandardOutput && start.RedirectStandardError);
            Assert.Throws<LaunchException>(() => runner.Prepare(manifest with { EntryPoint = "../demo app.py" }, root, compatibility));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private sealed class Host : IHostPlatform
    {
        public string RuntimeId => "win-x64";
    }

    private sealed class Detector(string executable) : IRuntimeDetector
    {
        public RuntimeRequirement? Requirement { get; private set; }

        public Task<RuntimeDetection> DetectAsync(RuntimeRequirement requirement, CancellationToken cancellationToken = default)
        {
            Requirement = requirement;
            return Task.FromResult(new RuntimeDetection(executable, "3.13.11", null));
        }
    }
}
