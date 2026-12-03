using Client.Core;
using Client.Data.Local;
using Shared.Contracts;
using Xunit;

namespace Tests;

public sealed partial class LocalAuthTests
{
    [Fact]
    public async Task RepeatedLikesSubscriptionsAndSavesAreIdempotentAndScopedToTheAccount()
    {
        await DemoCatalog.SeedAsync(dbFactory);
        var auth = CreateService();
        var alice = (await auth.RegisterAsync(Register("Alice", "alice@example.test"))).Account!;
        await auth.RegisterAsync(Register("Bob", "bob@example.test"));
        var services = new LocalSocialService(dbFactory, auth, clock);
        var catalog = new LocalProgramService(dbFactory);
        var query = new CatalogQuery(CatalogSort.New);
        var programs = (await catalog.BrowseAsync(query)).Programs;
        var converter = Assert.Single(programs, x => x.Title == "Конвертер единиц");
        var trainer = Assert.Single(programs, x => x.Type == ProgramType.Web);

        await Assert.ThrowsAsync<SocialException>(() => services.GetSavedAsync(query));
        Assert.True((await auth.LoginAsync(new("alice", Password, false))).Succeeded);
        await Assert.ThrowsAsync<SocialException>(() => services.SetSubscriptionAsync(alice.Id, true));
        Assert.Empty((await services.GetFeedAsync(query)).Programs);
        var likes = await Task.WhenAll(Task.Run(() => services.SetLikeAsync(converter.Id, true)),
            Task.Run(() => services.SetLikeAsync(converter.Id, true)));
        Assert.All(likes, state => Assert.Equal(new LikeState(true, converter.Likes + 1), state));

        var firstFollow = await services.SetSubscriptionAsync(converter.AuthorId, true);
        Assert.True(firstFollow.IsSubscribed);
        Assert.Equal(firstFollow, await services.SetSubscriptionAsync(converter.AuthorId, true));
        Assert.Equal(converter.AuthorId, Assert.Single(await services.GetAuthorsAsync()).Id);
        Assert.Equal(2, (await services.GetFeedAsync(query)).Programs.Count);
        Assert.Equal(converter.Id, Assert.Single((await services.GetFeedAsync(query with { Type = ProgramType.Python })).Programs).Id);
        Assert.Empty((await services.GetFeedAsync(query with { Type = ProgramType.Web })).Programs);

        await services.SetSavedAsync(converter.Id, true);
        clock.Now = clock.Now.AddMinutes(1);
        await services.SetSavedAsync(trainer.Id, true);
        await services.SetSavedAsync(converter.Id, true);
        Assert.Equal(new[] { trainer.Id, converter.Id }, (await services.GetSavedAsync(query)).Programs.Select(x => x.Id));

        Assert.True((await auth.LoginAsync(new("bob", Password, false))).Succeeded);
        Assert.Equal(new LikeState(false, converter.Likes + 1), await services.GetLikeAsync(converter.Id));
        Assert.False(await services.IsSavedAsync(converter.Id));
        Assert.Empty((await services.GetSavedAsync(query)).Programs);
        Assert.Empty((await services.GetFeedAsync(query)).Programs);

        Assert.True((await auth.LoginAsync(new("alice", Password, false))).Succeeded);
        Assert.True(await services.IsSavedAsync(converter.Id));
        Assert.Equal(new LikeState(false, converter.Likes), await services.SetLikeAsync(converter.Id, false));
        await services.SetSavedAsync(converter.Id, false);
        Assert.False(await services.IsSavedAsync(converter.Id));
        Assert.False((await services.SetSubscriptionAsync(converter.AuthorId, false)).IsSubscribed);
        Assert.Empty(await services.GetAuthorsAsync());
        Assert.Empty((await services.GetFeedAsync(query)).Programs);
    }

    [Fact]
    public async Task DeletingAPublicationRemovesItFromSavedAndFeed()
    {
        var auth = CreateService();
        var author = (await auth.RegisterAsync(Register("Alice", "alice@example.test"))).Account!;
        await auth.RegisterAsync(Register("Bob", "bob@example.test"));
        var validator = ZipPackageTests.Validator();
        var storage = new PublicationStorage(Path.Combine(directory, "social-packages"));
        var publisher = new LocalPublicationService(dbFactory, auth, validator, storage, clock);
        var social = new LocalSocialService(dbFactory, auth, clock);
        var query = new CatalogQuery(CatalogSort.New);

        await auth.LoginAsync(new("alice", Password, false));
        using var zip = ZipPackageTests.MakeArchive();
        var preview = await publisher.PreviewAsync(zip);
        var id = await publisher.PublishAsync(zip, preview.Sha256, new("Example", "Test", 1, []));
        await auth.LoginAsync(new("bob", Password, false));
        await social.SetSubscriptionAsync(author.Id, true);
        await social.SetSavedAsync(id, true);
        await social.SetLikeAsync(id, true);
        Assert.Single((await social.GetSavedAsync(query)).Programs);
        Assert.Single((await social.GetFeedAsync(query)).Programs);

        await auth.LoginAsync(new("alice", Password, false));
        await publisher.DeleteAsync(id);
        await auth.LoginAsync(new("bob", Password, false));
        Assert.Empty((await social.GetSavedAsync(query)).Programs);
        Assert.Empty((await social.GetFeedAsync(query)).Programs);
        Assert.False(await social.IsSavedAsync(id));
        Assert.Equal(new LikeState(false, 0), await social.GetLikeAsync(id));
        Assert.Equal(author.Id, Assert.Single(await social.GetAuthorsAsync()).Id);
    }
}
