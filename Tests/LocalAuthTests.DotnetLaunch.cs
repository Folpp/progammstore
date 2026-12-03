using System.IO.Compression;
using System.Runtime.InteropServices;
using Client.Core;
using Client.Data.Local;
using Shared.Contracts;
using Xunit;

namespace Tests;

public sealed partial class LocalAuthTests
{
    [Fact]
    public async Task RunsARealDllAndBlocksMissingOrIncompatibleConfiguration()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var rid = $"win-{RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant()}";
        var auth = CreateService();
        var user = (await auth.RegisterAsync(Register("Alice", "alice@example.test"))).Account!;
        Assert.True((await auth.LoginAsync(new("alice", Password, false))).Succeeded);

        var validator = ZipPackageTests.Validator();
        var storage = new PublicationStorage(Path.Combine(directory, "dotnet-packages"));
        var publisher = new LocalPublicationService(dbFactory, auth, validator, storage, clock);
        var repository = new LocalLaunchRepository(dbFactory, storage, clock);
        using var manager = new RunningProgramManager(clock);
        var launcher = new ProgramLaunchService(auth, repository,
            new ProgramRunnerFactory([new DotnetRunner(new FixedHost(rid), new DotnetRuntimeDetector(), repository, validator)]),
            new ProgramCache(Path.Combine(directory, "cache"), validator), manager);

        var manifest = new ProgramManifest(1, "Managed fixture", "1.0.0", "Managed DLL test", "dotnet",
            "app/NativeFixture.dll", ["literal argument", "--wait"], [rid], new("dotnet", "10.0"));
        using var missing = Package(manifest, includeConfig: false);
        var missingPreview = await publisher.PreviewAsync(missing);
        var id = await publisher.PublishAsync(missing, missingPreview.Sha256, new("Managed fixture", "Test", 1, []));
        var unavailable = await launcher.InspectAsync(id);
        Assert.False(unavailable.CanLaunch);
        Assert.Contains("app/NativeFixture.runtimeconfig.json", unavailable.Message);

        using var runnable = Package(manifest with { Version = "2.0.0" });
        var preview = await publisher.PreviewAsync(runnable);
        await publisher.AddVersionAsync(id, runnable, preview.Sha256);
        var available = await launcher.InspectAsync(id);
        Assert.True(available.CanLaunch, available.Message);
        var run = await launcher.LaunchAsync(Assert.IsType<LaunchTarget>(available.Target), consentGranted: true);
        await WaitUntilAsync(() =>
        {
            var output = manager.ReadOutput(user.Id, run.RunId);
            return output?.Stdout.Contains("stdout: literal argument") == true
                && output.Stderr.Contains("stderr: fixture is running");
        });
        manager.Stop(user.Id, run.RunId);
        await WaitUntilAsync(() => !Assert.Single(manager.List(user.Id)).Running);

        using var tooNew = Package(manifest with { Version = "3.0.0", Requirements = new("dotnet", "999") });
        var newPreview = await publisher.PreviewAsync(tooNew);
        await publisher.AddVersionAsync(id, tooNew, newPreview.Sha256);
        var tooOld = await launcher.InspectAsync(id);
        Assert.False(tooOld.CanLaunch);
        Assert.Contains("999", tooOld.Message);
    }

    private static MemoryStream Package(ProgramManifest manifest, bool includeConfig = true) => ZipPackageTests.MakeArchive(manifest, archive =>
    {
        var fixture = Path.Combine(AppContext.BaseDirectory, "NativeFixture");
        archive.CreateEntryFromFile(Path.Combine(fixture, "NativeFixture.dll"), "app/NativeFixture.dll");
        archive.CreateEntryFromFile(Path.Combine(fixture, "NativeFixture.deps.json"), "app/NativeFixture.deps.json");
        if (includeConfig)
            archive.CreateEntryFromFile(Path.Combine(fixture, "NativeFixture.runtimeconfig.json"), "app/NativeFixture.runtimeconfig.json");
    });
}
