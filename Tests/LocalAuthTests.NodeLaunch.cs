using System.IO.Compression;
using System.Runtime.InteropServices;
using Client.Core;
using Client.Data.Local;
using Shared.Contracts;
using Xunit;

namespace Tests;

public sealed partial class LocalAuthTests
{
    [NodeInstalledFact]
    public async Task RunsARealNodeScriptAndChecksTheManifestMinimum()
    {
        var rid = $"win-{RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant()}";
        var auth = CreateService();
        var user = (await auth.RegisterAsync(Register("Alice", "alice@example.test"))).Account!;
        Assert.True((await auth.LoginAsync(new("alice", Password, false))).Succeeded);

        var validator = ZipPackageTests.Validator();
        var storage = new PublicationStorage(Path.Combine(directory, "node-packages"));
        var publisher = new LocalPublicationService(dbFactory, auth, validator, storage, clock);
        var repository = new LocalLaunchRepository(dbFactory, storage, clock);
        using var manager = new RunningProgramManager(clock);
        var launcher = new ProgramLaunchService(auth, repository,
            new ProgramRunnerFactory([new NodeRunner(new FixedHost(rid), new RuntimeDetector())]),
            new ProgramCache(Path.Combine(directory, "cache"), validator), manager);

        var manifest = new ProgramManifest(1, "Node fixture", "1.0.0", "Node test", "node",
            "app/demo.js", ["--literal", "two words", "Привет"], [rid], new("node", "20"));
        using var zip = MakeNodePackage(manifest);
        var preview = await publisher.PreviewAsync(zip);
        var id = await publisher.PublishAsync(zip, preview.Sha256, new("Node fixture", "Test", 1, []));
        var available = await launcher.InspectAsync(id);
        Assert.True(available.CanLaunch, available.Message);
        var run = await launcher.LaunchAsync(Assert.IsType<LaunchTarget>(available.Target), consentGranted: true);
        await WaitUntilAsync(() =>
        {
            var output = manager.ReadOutput(user.Id, run.RunId);
            return output?.Stdout.Contains("""stdout: ["--literal","two words","Привет"]""") == true
                && output.Stderr.Contains("stderr: Node.js fixture is running");
        });
        manager.Stop(user.Id, run.RunId);
        await WaitUntilAsync(() => !Assert.Single(manager.List(user.Id)).Running);

        using var tooNew = MakeNodePackage(manifest with { Version = "2.0.0", Requirements = new("node", "999") });
        var newPreview = await publisher.PreviewAsync(tooNew);
        await publisher.AddVersionAsync(id, tooNew, newPreview.Sha256);
        var unavailable = await launcher.InspectAsync(id);
        Assert.False(unavailable.CanLaunch);
        Assert.Contains("Node.js 999", unavailable.Message);
    }

    private static MemoryStream MakeNodePackage(ProgramManifest manifest) => ZipPackageTests.MakeArchive(manifest, archive =>
        archive.CreateEntryFromFile(Path.Combine(AppContext.BaseDirectory, "NodeFixture", "demo.js"), manifest.EntryPoint));
}

internal sealed class NodeInstalledFactAttribute : FactAttribute
{
    public NodeInstalledFactAttribute()
    {
        if (!OperatingSystem.IsWindows())
            Skip = "The desktop launch integration test runs on Windows.";
        else
        {
            var result = new RuntimeDetector().DetectAsync(new("node", "20")).GetAwaiter().GetResult();
            if (result.Executable is null)
                Skip = result.Error;
        }
    }
}
