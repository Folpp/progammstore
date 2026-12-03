using Client.Data.Local;
using Client.Core;
using CommunityToolkit.Mvvm.Input;
using ProgramHub.Desktop;
using Shared.Contracts;
using Xunit;

namespace Tests;

public sealed partial class LocalAuthTests
{
    [Fact]
    public async Task CatalogSortsFiltersAndOpensPublishedProgramsAndAuthors()
    {
        await DemoCatalog.SeedAsync(dbFactory);
        await DemoCatalog.SeedAsync(dbFactory);
        var catalog = new LocalProgramService(dbFactory);
        var users = new LocalUserService(dbFactory, CreateService(), Path.Combine(directory, "avatars"));

        var newest = await catalog.BrowseAsync(new(CatalogSort.New));
        Assert.Equal(3, newest.Programs.Count);
        Assert.Equal(ProgramType.Web, newest.Programs[0].Type);
        var popular = await catalog.BrowseAsync(new(CatalogSort.Popular));
        var converter = popular.Programs[0];
        Assert.Equal(ProgramType.Python, converter.Type);
        Assert.Equal(1, converter.Likes);

        Assert.Single((await catalog.BrowseAsync(new(CatalogSort.New, "КОНВЕРТЕР математика DEMOstudio"))).Programs);
        var tools = Assert.Single(await catalog.GetCategoriesAsync(), category => category.Name == "Инструменты");
        Assert.Equal(converter, Assert.Single((await catalog.BrowseAsync(new(CatalogSort.New, CategoryId: tools.Id,
            Type: ProgramType.Python))).Programs));
        Assert.Empty((await catalog.BrowseAsync(new(CatalogSort.New, CategoryId: tools.Id, Type: ProgramType.Web))).Programs);

        var detail = Assert.IsType<ProgramDetails>(await catalog.GetAsync(converter.Id));
        Assert.Equal("1.0.0", detail.Summary.Version);
        Assert.Equal("win-x64", Assert.Single(detail.Platforms));
        Assert.Equal("математика", Assert.Single(detail.Tags));

        var author = Assert.IsType<AuthorProfile>(await users.GetProfileAsync(detail.Summary.AuthorId));
        Assert.Equal("DemoStudio", author.UserName);
        Assert.Equal(1, author.SubscriberCount);
        Assert.Equal(2, author.Programs.Count);
    }

    [Fact]
    public async Task ProfileChangesPersistForActiveAccountAndAvatarCanBeRemoved()
    {
        var auth = CreateService();
        var registration = await auth.RegisterAsync(Register("Alice", "alice@example.test"));
        var account = Assert.IsType<AccountDto>(registration.Account);
        var path = Path.Combine(directory, "avatars");
        var users = new LocalUserService(dbFactory, auth, path);
        var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jfYQAAAAASUVORK5CYII=");

        Assert.Equal(ProfileError.SessionExpired, await users.UpdateMyProfileAsync(new("About me", null)));
        Assert.True((await auth.LoginAsync(new("alice", Password, false))).Succeeded);
        Assert.Equal(ProfileError.BioTooLong, await users.UpdateMyProfileAsync(new(new string('x', 501), null)));
        Assert.Equal(ProfileError.InvalidAvatar, await users.UpdateMyProfileAsync(new("", [1, 2, 3])));
        Assert.Null(await users.UpdateMyProfileAsync(new("  About me  ", png)));

        var reopened = new LocalUserService(dbFactory, CreateService(), path);
        var saved = Assert.IsType<AuthorProfile>(await reopened.GetProfileAsync(account.Id));
        Assert.Equal("About me", saved.Bio);
        Assert.Equal(png, saved.Avatar);
        Assert.Single(Directory.GetFiles(path));

        Assert.Null(await users.UpdateMyProfileAsync(new("Updated", null)));
        var updated = Assert.IsType<AuthorProfile>(await reopened.GetProfileAsync(account.Id));
        Assert.Equal("Updated", updated.Bio);
        Assert.Null(updated.Avatar);
        Assert.Empty(Directory.GetFiles(path));
    }

    [Fact]
    public async Task DesktopCatalogOpensDetailsAndOnlyEditsTheSignedInProfile()
    {
        await DemoCatalog.SeedAsync(dbFactory);
        var auth = CreateService();
        await auth.RegisterAsync(Register("Alice", "alice@example.test"));
        var login = await auth.LoginAsync(new("alice", Password, false));
        var account = Assert.IsType<AccountDto>(login.Account);
        var users = new LocalUserService(dbFactory, auth, Path.Combine(directory, "avatars"));
        var programs = new LocalProgramService(dbFactory);
        var storage = new PublicationStorage(Path.Combine(directory, "programs"));
        var publication = new LocalPublicationService(dbFactory, auth,
            new ZipPackageValidator(new ManifestValidator(), new DefaultFileScanner()), storage, clock);
        using var manager = new RunningProgramManager(clock);
        var packageValidator = ZipPackageTests.Validator();
        var launch = new ProgramLaunchService(auth, new LocalLaunchRepository(dbFactory, storage, clock),
            new ProgramRunnerFactory([]), new ProgramCache(Path.Combine(directory, "cache"), packageValidator), manager);
        var social = new LocalSocialService(dbFactory, auth, clock);
        using var view = new CatalogViewModel(programs, users, new MyProgramsViewModel(publication, programs),
            launch, new ProcessesViewModel(manager), social, social, social);
        await view.InitializeAsync(account, new AsyncRelayCommand(() => auth.LogoutAsync()));
        Assert.True(view.ShowCatalog);
        Assert.Equal(3, view.Entries.Count);

        await view.OpenPopularCommand.ExecuteAsync(null);
        var program = view.Entries[0];
        await view.OpenProgramCommand.ExecuteAsync(program);
        Assert.True(view.ShowProgram);
        Assert.Equal(program, view.Program?.Summary);
        await view.ToggleLikeCommand.ExecuteAsync(null);
        Assert.True(view.Liked);
        Assert.Equal(program.Likes + 1, view.Program?.Summary.Likes);
        await view.ToggleSavedCommand.ExecuteAsync(null);
        Assert.True(view.Saved);
        await view.OpenProgramAuthorCommand.ExecuteAsync(null);
        Assert.True(view.ShowProfile);
        Assert.False(view.IsOwnProfile);
        await view.ToggleSubscriptionCommand.ExecuteAsync(null);
        Assert.True(view.Subscribed);
        await view.OpenSubscriptionsCommand.ExecuteAsync(null);
        Assert.True(view.ShowSubscriptions);
        Assert.Contains(view.Entries, x => x.Id == program.Id);
        await view.OpenSubscribedAuthorCommand.ExecuteAsync(Assert.Single(view.SubscribedAuthors));
        Assert.True(view.ShowProfile);
        Assert.True(view.Subscribed);
        view.EditProfileCommand.Execute(null);
        Assert.False(view.Editing);

        await view.OpenSavedCommand.ExecuteAsync(null);
        Assert.Equal(program.Id, Assert.Single(view.Entries).Id);
        await view.OpenOwnProfileCommand.ExecuteAsync(null);
        Assert.True(view.IsOwnProfile);
        view.EditProfileCommand.Execute(null);
        view.Bio = "Desktop profile";
        view.CancelEditCommand.Execute(null);
        Assert.Empty(view.Bio);

        view.EditProfileCommand.Execute(null);
        view.Bio = "Desktop profile";
        await view.SaveProfileCommand.ExecuteAsync(null);
        Assert.False(view.Editing);
        Assert.Equal("Desktop profile", view.Profile?.Bio);
        Assert.NotNull(view.Notice);
    }
}
