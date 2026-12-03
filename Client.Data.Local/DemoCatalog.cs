using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Shared.Contracts;

namespace Client.Data.Local;

public static class DemoCatalog
{
    public static async Task SeedAsync(IDbContextFactory<CatalogDb> database)
    {
        await using var db = await database.CreateDbContextAsync();
        await using var transaction = await db.Database.BeginTransactionAsync();
        var authorId = Guid.Parse("81392ece-0164-49e8-9d8e-09937393e7fb");
        if (await db.Users.AnyAsync(x => x.Id == authorId))
            return;

        var date = new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);
        var passwordHash = await PasswordHasher.HashAsync(Convert.ToHexString(RandomNumberGenerator.GetBytes(32)), default);
        var author = new User
        {
            Id = authorId, UserName = "DemoStudio", NormalizedUserName = "DEMOSTUDIO",
            Email = "studio@example.invalid", NormalizedEmail = "STUDIO@EXAMPLE.INVALID", PasswordHash = passwordHash,
            Bio = "Примеры программ для демонстрационного каталога.", CreatedAtUtc = date
        };
        var secondAuthor = new User
        {
            Id = Guid.NewGuid(), UserName = "DemoLab", NormalizedUserName = "DEMOLAB",
            Email = "lab@example.invalid", NormalizedEmail = "LAB@EXAMPLE.INVALID", PasswordHash = passwordHash,
            Bio = "Учебные проекты и эксперименты.", CreatedAtUtc = date
        };
        var tag = new Tag { Name = "математика", NormalizedName = LocalProgramService.Normalize("математика") };
        db.Users.AddRange(author, secondAuthor);
        db.Tags.Add(tag);
        var types = new Dictionary<Guid, ProgramType>();
        var converter = AddProgram(author, 1, "Конвертер единиц", "Преобразование единиц длины, массы и температуры.",
            ProgramType.Python, 84, date.AddDays(-2));
        AddProgram(secondAuthor, 2, "Тренажёр таблицы умножения", "Задания на умножение для самостоятельной практики.",
            ProgramType.Web, 31, date);
        AddProgram(author, 3, "Лабиринт", "Пройдите лабиринт и соберите все жетоны.",
            ProgramType.Dotnet, 12, date.AddDays(-1));
        await db.SaveChangesAsync();

        foreach (var program in db.Programs.Local)
        {
            var version = new ProgramVersion
            {
                Id = Guid.NewGuid(), ProgramId = program.Id, Version = "1.0.0",
                Type = types[program.Id], Platforms = JsonSerializer.Serialize(new[] { "win-x64" }), CreatedAtUtc = program.CreatedAtUtc
            };
            db.ProgramVersions.Add(version);
        }
        await db.SaveChangesAsync();
        foreach (var version in db.ProgramVersions.Local)
            db.Programs.Local.Single(x => x.Id == version.ProgramId).CurrentVersionId = version.Id;

        db.ProgramTags.Add(new() { ProgramId = converter.Id, TagId = tag.Id });
        db.Likes.Add(new() { ProgramId = converter.Id, UserId = secondAuthor.Id, CreatedAtUtc = date });
        db.Subscriptions.Add(new() { AuthorId = author.Id, SubscriberId = secondAuthor.Id, CreatedAtUtc = date });
        await db.SaveChangesAsync();
        await transaction.CommitAsync();

        CatalogProgram AddProgram(User user, int category, string title, string description, ProgramType type, long launches, DateTime published)
        {
            var program = new CatalogProgram
            {
                Id = Guid.NewGuid(), AuthorId = user.Id, CategoryId = category, Title = title,
                NormalizedTitle = LocalProgramService.Normalize(title), Description = description,
                LaunchCount = launches, CreatedAtUtc = published, UpdatedAtUtc = published
            };
            db.Programs.Add(program);
            types.Add(program.Id, type);
            return program;
        }
    }
}
