using Microsoft.EntityFrameworkCore;

namespace Client.Data.Local;

internal static class CatalogMapping
{
    public static void Configure(ModelBuilder model)
    {
        model.Entity<Category>().HasData(
            new Category { Id = 1, Name = "Инструменты" },
            new Category { Id = 2, Name = "Обучение" },
            new Category { Id = 3, Name = "Игры" },
            new Category { Id = 4, Name = "Другое" });

        model.Entity<CatalogProgram>(entity =>
        {
            entity.HasIndex(x => x.CreatedAtUtc);
            entity.HasOne(x => x.CurrentVersion).WithMany()
                .HasForeignKey(x => new { x.Id, x.CurrentVersionId })
                .HasPrincipalKey(x => new { x.ProgramId, x.Id }).OnDelete(DeleteBehavior.NoAction);
        });
        model.Entity<ProgramScreenshot>(entity =>
        {
            entity.HasIndex(x => new { x.ProgramId, x.SortOrder }).IsUnique();
            entity.HasOne<CatalogProgram>().WithMany().HasForeignKey(x => x.ProgramId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<ProgramVersion>(entity =>
        {
            entity.HasIndex(x => new { x.ProgramId, x.Version }).IsUnique();
            entity.HasIndex(x => x.Type);
            entity.Property(x => x.Type).HasConversion<string>();
            entity.HasOne<CatalogProgram>().WithMany().HasForeignKey(x => x.ProgramId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<Tag>().HasIndex(x => x.NormalizedName).IsUnique();
        model.Entity<ProgramTag>(entity =>
        {
            entity.HasKey(x => new { x.ProgramId, x.TagId });
            entity.HasOne<CatalogProgram>().WithMany(x => x.Tags).HasForeignKey(x => x.ProgramId);
        });
        model.Entity<ProgramLike>(entity =>
        {
            entity.HasKey(x => new { x.UserId, x.ProgramId });
            entity.HasOne<User>().WithMany().HasForeignKey(x => x.UserId);
            entity.HasOne<CatalogProgram>().WithMany(x => x.Likes).HasForeignKey(x => x.ProgramId);
        });
        model.Entity<LaunchEvent>(entity =>
        {
            entity.HasKey(x => new { x.UserId, x.EventId });
            entity.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<CatalogProgram>().WithMany().HasForeignKey(x => x.ProgramId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<SavedProgram>(entity =>
        {
            entity.HasKey(x => new { x.UserId, x.ProgramId });
            entity.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<CatalogProgram>().WithMany().HasForeignKey(x => x.ProgramId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<Subscription>(entity =>
        {
            entity.HasKey(x => new { x.SubscriberId, x.AuthorId });
            entity.HasOne<User>().WithMany().HasForeignKey(x => x.SubscriberId);
            entity.HasOne<User>().WithMany().HasForeignKey(x => x.AuthorId);
            entity.ToTable("Subscriptions", table => table.HasCheckConstraint("CK_Subscriptions_DifferentUsers", "SubscriberId <> AuthorId"));
        });
    }
}
