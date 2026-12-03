using System.Diagnostics;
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
    public async Task NativeRunnerRequiresMatchingWindowsPlatformAndExecutableFormat()
    {
        var runner = new NativeRunner(new FixedHost("win-x64"));
        var target = new LaunchTarget(Guid.NewGuid(), Guid.NewGuid(), "Example", "1.0.0", ProgramType.Native, ["win-x64"], "");
        Assert.Null((await runner.CheckAsync(target)).Error);
        Assert.NotNull((await runner.CheckAsync(target with { Platforms = ["win-arm64"] })).Error);
        Assert.NotNull((await new NativeRunner(new FixedHost("linux-x64")).CheckAsync(target)).Error);

        var executable = Path.Combine(directory, "fixture.exe");
        File.WriteAllText(executable, "A text file wearing an .exe extension");
        var manifest = new ProgramManifest(1, "Example", "1.0.0", "Example package", "native",
            "fixture.exe", [], ["win-x64"], null);
        Assert.Throws<LaunchException>(() => runner.Prepare(manifest, directory, new(null)));
    }

    [Fact]
    public async Task NativeLaunchChecksHashAndConsentAndManagesRealProcess()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var rid = $"win-{RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant()}";
        var archiveRoot = Path.Combine(directory, "packages");
        var cacheRoot = Path.Combine(directory, "cache");
        var auth = CreateService();
        var user = (await auth.RegisterAsync(Register("Alice", "alice@example.test"))).Account!;
        await auth.RegisterAsync(Register("Bob", "bob@example.test"));
        await auth.LoginAsync(new("alice", Password, false));

        var validator = ZipPackageTests.Validator();
        var storage = new PublicationStorage(archiveRoot);
        var publisher = new LocalPublicationService(dbFactory, auth, validator, storage, clock);
        var repository = new LocalLaunchRepository(dbFactory, storage, clock);
        using var manager = new RunningProgramManager(clock);
        var launcher = new ProgramLaunchService(auth, repository, new ProgramRunnerFactory([new NativeRunner(new FixedHost(rid))]),
            new ProgramCache(cacheRoot, validator), manager);

        var manifest = new ProgramManifest(1, "Fixture", "1.0.0", "A test executable", "native",
            "NativeFixture.exe", ["argument with spaces and \"quotes\"", "--wait", "--spawn-child"], [rid], null);
        await using var zip = MakeNativeArchive(manifest);
        var package = await publisher.PreviewAsync(zip);
        var id = await publisher.PublishAsync(zip, package.Sha256, new("Fixture", "A test executable", 1, []));
        var availability = await launcher.InspectAsync(id);
        var target = Assert.IsType<LaunchTarget>(availability.Target);
        Assert.True(availability.RequiresConsent);
        await Assert.ThrowsAsync<LaunchException>(() => launcher.LaunchAsync(target, consentGranted: false));
        await Assert.ThrowsAsync<LaunchException>(() =>
            launcher.LaunchAsync(target with { VersionId = Guid.NewGuid() }, consentGranted: true));

        var wrongPlatform = new ProgramLaunchService(auth, repository,
            new ProgramRunnerFactory([new NativeRunner(new FixedHost(rid == "win-arm64" ? "win-x64" : "win-arm64"))]),
            new ProgramCache(cacheRoot, validator), manager);
        Assert.False((await wrongPlatform.InspectAsync(id)).CanLaunch);

        var savedArchive = Assert.Single(Directory.GetFiles(archiveRoot, "*.zip"));
        await using var replacement = MakeNativeArchive(manifest with { Version = "2.0.0" });
        await File.WriteAllBytesAsync(savedArchive, replacement.ToArray());
        var mismatch = await Assert.ThrowsAsync<PublicationException>(() => launcher.LaunchAsync(target, consentGranted: true));
        Assert.Contains("SHA-256", mismatch.Message);
        Assert.Empty(Directory.GetFileSystemEntries(cacheRoot));
        Assert.Empty(manager.List(user.Id));
        Assert.True((await launcher.InspectAsync(id)).RequiresConsent);
        await File.WriteAllBytesAsync(savedArchive, zip.ToArray());

        var started = await launcher.LaunchAsync(target, consentGranted: true);
        Assert.Null(started.Notice);
        Assert.False((await launcher.InspectAsync(id)).RequiresConsent);
        Assert.Equal(1, (await new LocalProgramService(dbFactory).GetAsync(id))?.Summary.LaunchCount);
        await WaitUntilAsync(() =>
        {
            var captured = manager.ReadOutput(user.Id, started.RunId);
            return captured?.Stdout.Contains("working-directory: OK") == true
                && captured.Stderr.Contains("stderr: fixture is running");
        });
        var output = Assert.IsType<RunOutput>(manager.ReadOutput(user.Id, started.RunId));
        Assert.Contains("stdout: argument with spaces and \"quotes\"", output.Stdout);
        Assert.Contains("stderr: fixture is running", output.Stderr);
        Assert.Equal(32_768, output.Stdout.Length);
        var childLine = Assert.Single(output.Stdout.Split('\n'), line => line.StartsWith("child:", StringComparison.Ordinal));
        var childId = int.Parse(childLine.AsSpan("child:".Length));
        using var child = Process.GetProcessById(childId);
        Assert.False(child.HasExited);
        Assert.Single(Directory.GetDirectories(cacheRoot));

        await auth.LoginAsync(new("bob", Password, false));
        Assert.True((await launcher.InspectAsync(id)).RequiresConsent);
        var bob = auth.CurrentAccount!;
        Assert.Empty(manager.List(bob.Id));
        Assert.Null(manager.ReadOutput(bob.Id, started.RunId));
        manager.Stop(bob.Id, started.RunId);
        Assert.True(Assert.Single(manager.List(user.Id)).Running);

        manager.Stop(user.Id, started.RunId);
        await WaitUntilAsync(() => !Assert.Single(manager.List(user.Id)).Running && child.HasExited && Directory.GetDirectories(cacheRoot).Length == 0);

        await auth.LoginAsync(new("alice", Password, false));
        var replacementInfo = await publisher.PreviewAsync(replacement);
        await publisher.AddVersionAsync(id, replacement, replacementInfo.Sha256);
        Assert.True((await launcher.InspectAsync(id)).RequiresConsent);
        await Assert.ThrowsAsync<LaunchException>(() => launcher.LaunchAsync(target, consentGranted: true));
    }

    private static MemoryStream MakeNativeArchive(ProgramManifest manifest) => ZipPackageTests.MakeArchive(manifest, archive =>
    {
        var fixture = Path.Combine(AppContext.BaseDirectory, "NativeFixture");
        foreach (var name in new[] { "NativeFixture.exe", "NativeFixture.dll", "NativeFixture.deps.json", "NativeFixture.runtimeconfig.json" })
            archive.CreateEntryFromFile(Path.Combine(fixture, name), name);

        ZipPackageTests.Write(archive, "marker.txt", "This file should be found in the working directory.");
    });

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (!condition())
            await Task.Delay(50, timeout.Token);
    }

    private sealed record FixedHost(string RuntimeId) : IHostPlatform;
}
