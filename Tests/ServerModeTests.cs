using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Client.Core;
using Client.Data.Remote;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Server.Api;
using Shared.Contracts;
using Xunit;

namespace Tests;

public sealed class ServerModeTests
{
    [Fact]
    public async Task RemoteServicesUseJwtAndKeepAccountDataScoped()
    {
        var root = Path.Combine(Path.GetTempPath(), "ProgramHub.ServerTests", Guid.NewGuid().ToString("N"));
        try
        {
            await using var server = ServerApplication.Build([
                "--urls=http://127.0.0.1:0", "--ProgramHub:Data=" + root,
                "--ProgramHub:JwtKey=" + Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
                "--Logging:LogLevel:Default=Warning"]);
            await server.StartAsync();
            var addresses = server.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!;
            using var http = new HttpClient(new HttpClientHandler { UseProxy = false }) { BaseAddress = new(addresses.Addresses.Single()) };
            using var unauthorized = await http.GetAsync("/api/v1/categories");
            Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);

            var aliceStore = new MemoryStore();
            var aliceSession = new RemoteSession(http, aliceStore, TimeProvider.System);
            var aliceApi = new RemoteApi(aliceSession);
            var alice = new RemoteAuthService(aliceApi, aliceSession);
            const string password = "test-password";
            var created = await alice.RegisterAsync(new("alice", "alice@example.test", password, password));
            Assert.Equal(UserRole.User, created.Account?.Role);
            Assert.True((await alice.LoginAsync(new("alice", password, true))).Succeeded);
            var oldTokens = (await aliceSession.GetAsync(CancellationToken.None))!;
            Assert.Equal(oldTokens.RefreshToken, aliceStore.Token);

            var restartedSession = new RemoteSession(http, aliceStore, TimeProvider.System);
            var restartedApi = new RemoteApi(restartedSession);
            var restartedAuth = new RemoteAuthService(restartedApi, restartedSession);
            Assert.Equal(created.Account, (await restartedAuth.RestoreAsync()).Account);
            Assert.NotEqual(oldTokens.RefreshToken, aliceStore.Token);
            using var replay = await http.PostAsJsonAsync("/api/v1/auth/refresh", new RefreshRequest(oldTokens.RefreshToken));
            Assert.Equal(HttpStatusCode.Unauthorized, replay.StatusCode);
            using var oldRequest = new HttpRequestMessage(HttpMethod.Get, "/api/v1/categories");
            oldRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", oldTokens.AccessToken);
            using var obsolete = await http.SendAsync(oldRequest);
            Assert.Equal(HttpStatusCode.Unauthorized, obsolete.StatusCode);

            var programs = new RemoteProgramService(restartedApi);
            var validator = ZipPackageTests.Validator();
            var publisher = new RemotePublicationService(restartedApi, validator);
            var category = (await programs.GetCategoriesAsync()).First();
            using var zip = ZipPackageTests.MakeArchive();
            var preview = await publisher.PreviewAsync(zip);
            var metadata = new ProgramMetadata("Example", "Description", category.Id, ["tag"]);
            var id = await publisher.PublishAsync(zip, preview.Sha256, metadata);
            Assert.Equal(id, Assert.Single(await publisher.ListMineAsync()).Id);
            Assert.Equal(id, Assert.Single((await programs.BrowseAsync(new(CatalogSort.New, "tag"))).Programs).Id);
            var users = new RemoteUserService(restartedApi);
            Assert.Null(await users.UpdateMyProfileAsync(new("Test bio", null)));
            Assert.Equal("Test bio", (await users.GetProfileAsync(created.Account!.Id))?.Bio);

            var bobSession = new RemoteSession(http, new MemoryStore(), TimeProvider.System);
            var bobApi = new RemoteApi(bobSession);
            var bob = new RemoteAuthService(bobApi, bobSession);
            Assert.True((await bob.RegisterAsync(new("bob", "bob@example.test", password, password))).Succeeded);
            Assert.True((await bob.LoginAsync(new("bob", password, false))).Succeeded);
            var bobPublisher = new RemotePublicationService(bobApi, validator);
            await Assert.ThrowsAsync<RemoteApiException>(() => bobPublisher.DeleteAsync(id));

            var social = new RemoteSocialServices(bobApi);
            Assert.True((await social.SetLikeAsync(id, true)).IsLiked);
            Assert.True((await social.SetSubscriptionAsync(created.Account.Id, true)).IsSubscribed);
            Assert.Equal(id, Assert.Single((await social.GetFeedAsync(new(CatalogSort.New))).Programs).Id);
            await social.SetSavedAsync(id, true);
            Assert.True(await social.IsSavedAsync(id));
            Assert.False(await new RemoteSocialServices(restartedApi).IsSavedAsync(id));

            var launch = new RemoteLaunchRepository(bobApi);
            var target = Assert.IsType<LaunchTarget>(await launch.GetTargetAsync(id, CancellationToken.None));
            await using var downloaded = await launch.OpenArchiveAsync(target, CancellationToken.None);
            Assert.Equal(preview.Sha256, (await validator.ValidateAsync(downloaded)).Sha256);
            var eventId = Guid.NewGuid();
            await launch.RecordLaunchAsync(bob.CurrentAccount!.Id, target, CancellationToken.None, eventId);
            await launch.RecordLaunchAsync(bob.CurrentAccount.Id, target, CancellationToken.None, eventId);
            Assert.Equal(1, (await programs.GetAsync(id))?.Summary.LaunchCount);
            Assert.True(await launch.HasConsentAsync(bob.CurrentAccount.Id, target.Sha256, CancellationToken.None));

            var bobTokens = (await bobSession.GetAsync(CancellationToken.None))!;
            await bob.LogoutAsync();
            using var revokedRequest = new HttpRequestMessage(HttpMethod.Get, "/api/v1/categories");
            revokedRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bobTokens.AccessToken);
            using var revoked = await http.SendAsync(revokedRequest);
            Assert.Equal(HttpStatusCode.Unauthorized, revoked.StatusCode);

            await publisher.DeleteAsync(id);
            Assert.Null(await programs.GetAsync(id));
            Assert.True((await restartedAuth.ChangePasswordAsync(new(password, "new-password", "new-password"))).Succeeded);
            Assert.Null(restartedAuth.CurrentAccount);
            Assert.True((await restartedAuth.LoginAsync(new("alice", "new-password", false))).Succeeded);
            await server.StopAsync();
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    private sealed class MemoryStore : ISessionStore
    {
        public string? Token { get; set; }
        public Task<string?> ReadAsync(CancellationToken cancellationToken) => Task.FromResult(Token);
        public Task WriteAsync(string token, CancellationToken cancellationToken) { Token = token; return Task.CompletedTask; }
        public Task ClearAsync(CancellationToken cancellationToken) { Token = null; return Task.CompletedTask; }
    }
}
