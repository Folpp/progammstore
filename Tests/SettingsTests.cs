using Client.Core;
using Client.Data.Local;
using Client.Data.Remote;
using Microsoft.Extensions.DependencyInjection;
using ProgramHub.Desktop;
using Shared.Contracts;
using Xunit;

namespace Tests;

public sealed class SettingsTests
{
    [Theory]
    [InlineData("https://example.test/api/", true, "https://example.test/api")]
    [InlineData("http://127.0.0.1:8080", true, "http://127.0.0.1:8080")]
    [InlineData("http://example.test", false, "")]
    [InlineData("https://name:password@example.test", false, "")]
    [InlineData("https://example.test/?secret=1", false, "")]
    public void NormalizesServerAddress(string input, bool valid, string expected)
    {
        Assert.Equal(valid, DesktopSettings.TryNormalizeAddress(input, out var address));
        Assert.Equal(expected, address);
    }

    [Fact]
    public async Task PersistsThemeAndSelectsRemoteOrLocalServices()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var root = Path.Combine(Path.GetTempPath(), "ProgramHub.SettingsTests", Guid.NewGuid().ToString("N"));
        try
        {
            var services = new DesktopServices(root, false, "ProgramHub.exe", null);
            Assert.Equal(new DesktopSettings(), services.Settings.Read());
            var selected = new DesktopSettings(ThemeMode.Dark, ConnectionMode.Server, "https://example.test/api");
            await services.Settings.SaveAsync(selected);
            Assert.Equal(selected, services.Settings.Read());

            using (var remote = services.Build(services.Settings.Read()))
            {
                Assert.IsType<RemoteAuthService>(remote.GetRequiredService<IAuthService>());
                Assert.IsType<RemoteProgramService>(remote.GetRequiredService<IProgramService>());
                Assert.IsType<RemoteSocialServices>(remote.GetRequiredService<ILibraryService>());
                Assert.Equal(new Uri("https://example.test/api/"), remote.GetRequiredService<HttpClient>().BaseAddress);
                Assert.Equal(AuthError.SessionExpired, (await remote.GetRequiredService<IAuthService>().RestoreAsync()).Error);
                Assert.False(File.Exists(Path.Combine(root, "catalog.db")));
            }

            var localSettings = selected with { Mode = ConnectionMode.Local, Theme = ThemeMode.Light };
            await services.Settings.SaveAsync(localSettings);
            Assert.Equal(localSettings, services.Settings.Read());
            using var local = services.Build(localSettings);
            Assert.IsType<LocalAuthService>(local.GetRequiredService<IAuthService>());
            Assert.IsType<LocalProgramService>(local.GetRequiredService<IProgramService>());
            Assert.IsType<LocalSocialService>(local.GetRequiredService<ILibraryService>());
            Assert.True(File.Exists(Path.Combine(root, "catalog.db")));
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task CleansAbandonedCacheButKeepsLiveAndLegacyFolders()
    {
        var root = Path.Combine(Path.GetTempPath(), "ProgramHub.CacheTests", Guid.NewGuid().ToString("N"));
        try
        {
            using var zip = ZipPackageTests.MakeArchive();
            var validator = ZipPackageTests.Validator();
            var info = await validator.ValidateAsync(zip);
            var first = new ProgramCache(root, validator);
            var cleaner = new ProgramCache(root, validator);
            using var active = await first.PrepareAsync(zip, info.Sha256, CancellationToken.None);
            var abandoned = Path.Combine(root, Guid.NewGuid().ToString("N"));
            var legacy = Path.Combine(root, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(abandoned);
            Directory.CreateDirectory(legacy);
            await File.WriteAllTextAsync(abandoned + ".lease", "");
            await File.WriteAllTextAsync(Path.Combine(abandoned, "leftover.txt"), "leftover");
            await File.WriteAllTextAsync(Path.Combine(legacy, "older.txt"), "legacy");
            var before = cleaner.Measure();

            var cleaned = cleaner.Clear();
            Assert.Equal(1, cleaned.Removed);
            Assert.Equal(2, cleaned.Skipped);
            Assert.True(cleaned.Bytes < before.Bytes);
            Assert.False(Directory.Exists(abandoned));
            Assert.True(File.Exists(Path.Combine(active.DirectoryPath, "manifest.json")));
            Assert.True(Directory.Exists(legacy));
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }
}
