using Client.Core;
using Client.Data.Local;
using Shared.Contracts;
using Xunit;

namespace Tests;

public sealed partial class LocalAuthTests
{
    [Fact]
    public async Task EightCharacterPasswordsCanBeRegisteredAndSet()
    {
        var auth = CreateService();
        var request = new RegisterRequest("Alice", "alice@example.test", "abc1234", "abc1234");
        Assert.Equal(AuthError.InvalidPassword, (await auth.RegisterAsync(request)).Error);
        Assert.True((await auth.RegisterAsync(request with { Password = "abc12345", ConfirmPassword = "abc12345" })).Succeeded);
        Assert.True((await auth.LoginAsync(new("Alice", "abc12345", false))).Succeeded);
        Assert.True((await auth.ChangePasswordAsync(new("abc12345", "12345abc", "12345abc"))).Succeeded);
        Assert.True((await auth.LoginAsync(new("Alice", "12345abc", false))).Succeeded);
    }

    [Fact]
    public async Task PublicationSupportsMetadataVersionsAndDeletionWithOwnerChecks()
    {
        var auth = CreateService();
        await auth.RegisterAsync(Register("Alice", "alice@example.test"));
        await auth.RegisterAsync(Register("Bob", "bob@example.test"));
        var path = Path.Combine(directory, "programs");
        var storage = new PublicationStorage(path);
        var service = new LocalPublicationService(dbFactory, auth, ZipPackageTests.Validator(), storage, clock);
        var catalog = new LocalProgramService(dbFactory, storage);
        var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jfYQAAAAASUVORK5CYII=");
        var metadata = new ProgramMetadata("Example", "Description", 1, ["тест", "ТЕСТ"], new(png, [png]));
        await using var initial = ZipPackageTests.MakeArchive();
        var preview = await service.PreviewAsync(initial);

        await Assert.ThrowsAsync<PublicationException>(() => service.PublishAsync(initial, preview.Sha256, metadata));
        Assert.True((await auth.LoginAsync(new("Alice", Password, false))).Succeeded);
        await Assert.ThrowsAsync<PublicationException>(() => service.PublishAsync(initial, new string('0', 64), metadata));
        Assert.Empty(await service.ListMineAsync());
        Assert.Empty(Directory.GetFiles(path));

        var id = await service.PublishAsync(initial, preview.Sha256, metadata);
        Assert.Equal(id, Assert.Single(await service.ListMineAsync()).Id);
        var details = Assert.IsType<ProgramDetails>(await catalog.GetAsync(id));
        Assert.Equal("1.0.0", details.Summary.Version);
        Assert.Single(details.Tags);
        Assert.Equal(png, details.Media?.Icon);
        Assert.Equal(png, Assert.Single(details.Media!.Screenshots));

        await service.UpdateAsync(id, metadata with { Title = "Changed", CategoryId = 2, Tags = ["новый"], Media = null });
        var edited = Assert.IsType<ProgramDetails>(await catalog.GetAsync(id));
        Assert.Equal("Changed", edited.Summary.Title);
        Assert.Equal("Обучение", edited.Summary.Category);
        Assert.Equal("новый", Assert.Single(edited.Tags));
        Assert.Equal(png, edited.Media?.Icon);

        await Assert.ThrowsAsync<PublicationException>(() => service.AddVersionAsync(id, initial, preview.Sha256));
        Assert.Single(Directory.GetFiles(path, "*.zip"));
        Assert.Empty(Directory.GetFiles(path, "*.upload"));

        await using var next = ZipPackageTests.MakeArchive(preview.Manifest with { Version = "2.0.0" });
        var nextInfo = await service.PreviewAsync(next);
        await service.AddVersionAsync(id, next, nextInfo.Sha256);
        var owned = Assert.Single(await service.ListMineAsync());
        Assert.Equal("2.0.0", owned.CurrentVersion);
        Assert.Equal(2, owned.Versions.Count);
        Assert.Equal("2.0.0", (await catalog.GetAsync(id))?.Summary.Version);

        Assert.True((await auth.LoginAsync(new("Bob", Password, false))).Succeeded);
        Assert.Empty(await service.ListMineAsync());
        await Assert.ThrowsAsync<PublicationException>(() => service.UpdateAsync(id, metadata));
        await Assert.ThrowsAsync<PublicationException>(() => service.AddVersionAsync(id, next, nextInfo.Sha256));
        await Assert.ThrowsAsync<PublicationException>(() => service.DeleteAsync(id));

        Assert.True((await auth.LoginAsync(new("Alice", Password, false))).Succeeded);
        await service.UpdateAsync(id, metadata with { Media = new(null, []) });
        Assert.Empty(Directory.GetFiles(path, "*.png"));
        await service.DeleteAsync(id);
        Assert.Null(await catalog.GetAsync(id));
        Assert.Empty(await service.ListMineAsync());
        Assert.Empty(Directory.GetFiles(path));
    }
}
