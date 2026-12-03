using Microsoft.EntityFrameworkCore;
using Shared.Contracts;

namespace Client.Data.Local;

public sealed class CatalogDb(DbContextOptions<CatalogDb> options) : DbContext(options)
{
    internal DbSet<LaunchEvent> LaunchEvents => Set<LaunchEvent>();
    internal DbSet<LaunchConsent> LaunchConsents => Set<LaunchConsent>();
    internal DbSet<User> Users => Set<User>();
    internal DbSet<UserSession> UserSessions => Set<UserSession>();
    internal DbSet<LocalInstallation> LocalInstallations => Set<LocalInstallation>();

    internal DbSet<CatalogProgram> Programs => Set<CatalogProgram>();
    internal DbSet<ProgramScreenshot> ProgramScreenshots => Set<ProgramScreenshot>();
    internal DbSet<ProgramVersion> ProgramVersions => Set<ProgramVersion>();
    internal DbSet<Category> Categories => Set<Category>();
    internal DbSet<Tag> Tags => Set<Tag>();
    internal DbSet<ProgramTag> ProgramTags => Set<ProgramTag>();
    internal DbSet<ProgramLike> Likes => Set<ProgramLike>();
    internal DbSet<SavedProgram> SavedPrograms => Set<SavedProgram>();
    internal DbSet<Subscription> Subscriptions => Set<Subscription>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        CatalogMapping.Configure(model);
        model.Entity<User>(entity =>
        {
            entity.HasIndex(x => x.NormalizedUserName).IsUnique();
            entity.HasIndex(x => x.NormalizedEmail).IsUnique();
            entity.Property(x => x.Role).HasConversion<string>();
        });
        model.Entity<LaunchConsent>(entity =>
        {
            entity.HasKey(x => new { x.UserId, x.Sha256 });
            entity.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<UserSession>(entity =>
        {
            entity.HasIndex(x => x.TokenHash).IsUnique();
            entity.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });
    }
}

internal sealed class User
{
    public Guid Id { get; init; }
    public required string UserName { get; init; }
    public required string NormalizedUserName { get; init; }
    public required string Email { get; init; }
    public required string NormalizedEmail { get; init; }
    public required string PasswordHash { get; set; }
    public UserRole Role { get; init; }
    public string Bio { get; set; } = "";
    public string? AvatarKey { get; set; }
    public DateTime CreatedAtUtc { get; init; }

    public AccountDto ToAccount() => new(Id, UserName, Email, Role);
}

internal sealed class LocalInstallation
{
    public int Id { get; init; }
}

internal sealed class UserSession
{
    public Guid Id { get; init; }
    public Guid UserId { get; init; }
    public required string TokenHash { get; init; }
    public DateTime ExpiresAtUtc { get; init; }
}
