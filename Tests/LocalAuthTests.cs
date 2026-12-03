using Client.Core;
using Client.Data.Local;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using ProgramHub.Desktop;
using Shared.Contracts;
using Xunit;

namespace Tests;

public sealed partial class LocalAuthTests : IAsyncLifetime
{
    private const string Password = "example-test-password";
    private readonly string directory = Path.Combine(Path.GetTempPath(), "ProgramHub.Tests", Guid.NewGuid().ToString("N"));
    private readonly MemorySessionStore store = new();
    private readonly TestClock clock = new();
    private DatabaseFactory dbFactory = null!;

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(directory);
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(directory, "test.db"), ForeignKeys = true, Pooling = false
        }.ToString();
        dbFactory = new(new DbContextOptionsBuilder<CatalogDb>().UseSqlite(connectionString).Options);
        await using var db = dbFactory.CreateDbContext();
        await db.Database.MigrateAsync();
    }

    public Task DisposeAsync()
    {
        Directory.Delete(directory, recursive: true);
        return Task.CompletedTask;
    }

    [Fact]
    public async Task ConcurrentRegistrationAssignsOnlyOneAdmin()
    {
        var results = await Task.WhenAll(
            Task.Run(() => CreateService().RegisterAsync(Register("Alice", "alice@example.test"))),
            Task.Run(() => CreateService().RegisterAsync(Register("Bob", "bob@example.test"))));

        Assert.All(results, result => Assert.True(result.Succeeded));
        Assert.Single(results, result => result.Account?.Role == UserRole.Admin);
        Assert.Single(results, result => result.Account?.Role == UserRole.User);
    }

    [Fact]
    public async Task RegistrationValidatesAndEnforcesCaseInsensitiveUniqueness()
    {
        var service = CreateService();
        var request = Register("Alice", "Alice@example.test");
        Assert.Equal(AuthError.InvalidUserName, (await service.RegisterAsync(request with { UserName = "a!" })).Error);
        Assert.Equal(AuthError.InvalidEmail, (await service.RegisterAsync(request with { Email = "wrong" })).Error);
        Assert.Equal(AuthError.InvalidPassword, (await service.RegisterAsync(request with { Password = "short" })).Error);
        Assert.Equal(AuthError.PasswordMismatch, (await service.RegisterAsync(request with { ConfirmPassword = "different" })).Error);
        Assert.True((await service.RegisterAsync(request)).Succeeded);
        Assert.Equal(AuthError.DuplicateUserName, (await service.RegisterAsync(Register("alice", "other@example.test"))).Error);
        Assert.Equal(AuthError.DuplicateEmail, (await service.RegisterAsync(Register("other", "alice@example.test"))).Error);
    }

    [Fact]
    public async Task RememberedSessionRestoresAndLogoutRevokesIt()
    {
        var service = CreateService();
        var registration = await service.RegisterAsync(Register("Alice", "alice@example.test"));
        Assert.Equal(AuthError.InvalidCredentials, (await service.LoginAsync(new("alice", "wrong", true))).Error);
        Assert.Equal(registration.Account, (await service.LoginAsync(new("ALICE@example.test", Password, true))).Account);
        var copiedToken = Assert.IsType<string>(store.Token);
        var restarted = CreateService();
        Assert.Equal(registration.Account, (await restarted.RestoreAsync()).Account);
        await restarted.LogoutAsync();
        Assert.Null(restarted.CurrentAccount);
        Assert.Null(store.Token);

        store.Token = copiedToken;
        Assert.Equal(AuthError.SessionExpired, (await CreateService().RestoreAsync()).Error);
    }

    [Fact]
    public async Task PasswordChangeRevokesAllSessionsAndRequiresNewPassword()
    {
        var service = CreateService();
        await service.RegisterAsync(Register("Alice", "alice@example.test"));
        Assert.True((await service.LoginAsync(new("alice", Password, true))).Succeeded);

        var secondStore = new MemorySessionStore();
        var secondClient = new LocalAuthService(dbFactory, secondStore, clock);
        Assert.True((await secondClient.LoginAsync(new("alice", Password, true))).Succeeded);

        const string replacement = "replacement-test-password";
        Assert.True((await service.ChangePasswordAsync(new(Password, replacement, replacement))).Succeeded);
        Assert.Equal(AuthError.SessionExpired, (await secondClient.RestoreAsync()).Error);
        Assert.Equal(AuthError.InvalidCredentials, (await service.LoginAsync(new("alice", Password, false))).Error);
        Assert.True((await service.LoginAsync(new("alice", replacement, false))).Succeeded);
        Assert.Null(store.Token);
        Assert.Equal(AuthError.SessionExpired, (await CreateService().RestoreAsync()).Error);
    }

    [Fact]
    public async Task RememberedSessionExpiresAfterThirtyDays()
    {
        var service = CreateService();
        await service.RegisterAsync(Register("Alice", "alice@example.test"));
        Assert.True((await service.LoginAsync(new("alice", Password, true))).Succeeded);
        clock.Now = clock.Now.AddDays(30);

        Assert.Equal(AuthError.SessionExpired, (await CreateService().RestoreAsync()).Error);
        Assert.Null(store.Token);
    }

    private LocalAuthService CreateService() => new(dbFactory, store, clock);
    private static RegisterRequest Register(string name, string email) => new(name, email, Password, Password);

    private sealed class DatabaseFactory(DbContextOptions<CatalogDb> options) : IDbContextFactory<CatalogDb>
    {
        public CatalogDb CreateDbContext() => new(options);
    }

    private sealed class MemorySessionStore : ISessionStore
    {
        public string? Token { get; set; }
        public Task<string?> ReadAsync(CancellationToken cancellationToken) => Task.FromResult(Token);

        public Task WriteAsync(string token, CancellationToken cancellationToken)
        {
            Token = token;
            return Task.CompletedTask;
        }

        public Task ClearAsync(CancellationToken cancellationToken)
        {
            Token = null;
            return Task.CompletedTask;
        }
    }

    private sealed class TestClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 2, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
