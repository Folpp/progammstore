using System.Text.Json;
using Client.Core;
using Microsoft.EntityFrameworkCore;
using Shared.Contracts;

namespace Client.Data.Local;

public sealed class LocalPublicationService(IDbContextFactory<CatalogDb> database, IAuthService auth,
    IPackageValidator validator, PublicationStorage storage, TimeProvider clock) : IPublicationService
{
    public async Task<IReadOnlyList<OwnedProgram>> ListMineAsync(CancellationToken cancellationToken = default)
    {
        var authorId = await RequireAccountAsync(cancellationToken);
        await using var db = await database.CreateDbContextAsync(cancellationToken);
        var programs = await LocalProgramService.Published(db).Where(x => x.AuthorId == authorId)
            .OrderByDescending(x => x.UpdatedAtUtc).Select(x => new
            {
                x.Id, x.Title, x.Description, x.CategoryId, Current = x.CurrentVersion!.Version,
                Tags = x.Tags.OrderBy(tag => tag.Tag.Name).Select(tag => tag.Tag.Name).ToList()
            }).ToListAsync(cancellationToken);
        var versions = (await db.ProgramVersions.Where(x => db.Programs.Any(p => p.Id == x.ProgramId && p.AuthorId == authorId))
            .OrderByDescending(x => x.CreatedAtUtc).Select(x => new { x.ProgramId, x.Version })
            .ToListAsync(cancellationToken)).ToLookup(x => x.ProgramId, x => x.Version);

        return programs.Select(x => new OwnedProgram(x.Id, x.Title, x.Description, x.CategoryId, x.Tags,
            versions[x.Id].ToArray(), x.Current)).ToArray();
    }

    public Task<PackageInfo> PreviewAsync(Stream archive, IProgress<UploadProgress>? progress = null,
        CancellationToken cancellationToken = default) => validator.ValidateAsync(archive, progress, cancellationToken);

    public async Task<Guid> PublishAsync(Stream archive, string expectedHash, ProgramMetadata metadata,
        IProgress<UploadProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var authorId = await RequireAccountAsync(cancellationToken);
        metadata = ValidateMetadata(metadata);
        using var package = await storage.StageAsync(archive, expectedHash, validator, progress, cancellationToken);
        RequireExecutablePackage(package.Info);
        await RequireAccountAsync(cancellationToken, authorId);

        await using var db = await database.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await RequireCategoryAsync(db, metadata.CategoryId, cancellationToken);
        var now = clock.GetUtcNow().UtcDateTime;
        var program = new CatalogProgram
        {
            Id = Guid.NewGuid(), AuthorId = authorId, CategoryId = metadata.CategoryId, Title = metadata.Title,
            NormalizedTitle = LocalProgramService.Normalize(metadata.Title), Description = metadata.Description,
            CreatedAtUtc = now, UpdatedAtUtc = now
        };
        var newImages = new List<string>();
        try
        {
            db.Programs.Add(program);
            await db.SaveChangesAsync(cancellationToken);
            await SetTagsAsync(db, program.Id, metadata.Tags, cancellationToken);
            if (metadata.Media is { } media)
                await WriteMediaAsync(db, program, media, newImages, cancellationToken);

            await AddVersionRecordAsync(db, program, package, now, cancellationToken);
            await CommitPackageAsync(db, transaction, package, progress, cancellationToken);
            return program.Id;
        }
        catch
        {
            DeleteFiles(newImages);
            throw;
        }
    }

    public async Task UpdateAsync(Guid id, ProgramMetadata metadata, CancellationToken cancellationToken = default)
    {
        var authorId = await RequireAccountAsync(cancellationToken);
        metadata = ValidateMetadata(metadata);
        await using var db = await database.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var program = await RequireProgramAsync(db, id, authorId, cancellationToken);
        await RequireCategoryAsync(db, metadata.CategoryId, cancellationToken);
        var newImages = new List<string>();
        var replacedImages = new List<string?>();
        try
        {
            program.Title = metadata.Title;
            program.NormalizedTitle = LocalProgramService.Normalize(metadata.Title);
            program.Description = metadata.Description;
            program.CategoryId = metadata.CategoryId;
            program.UpdatedAtUtc = clock.GetUtcNow().UtcDateTime;
            await SetTagsAsync(db, id, metadata.Tags, cancellationToken);
            if (metadata.Media is { } media)
            {
                replacedImages.Add(program.IconKey);
                replacedImages.AddRange(await db.ProgramScreenshots.Where(x => x.ProgramId == id)
                    .Select(x => x.StorageKey).ToListAsync(cancellationToken));
                await db.ProgramScreenshots.Where(x => x.ProgramId == id).ExecuteDeleteAsync(cancellationToken);
                await WriteMediaAsync(db, program, media, newImages, cancellationToken);
            }

            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch
        {
            DeleteFiles(newImages);
            throw;
        }

        DeleteFiles(replacedImages);
    }

    public async Task AddVersionAsync(Guid id, Stream archive, string expectedHash,
        IProgress<UploadProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var authorId = await RequireAccountAsync(cancellationToken);
        await using var db = await database.CreateDbContextAsync(cancellationToken);
        if (!await db.Programs.AnyAsync(x => x.Id == id && x.AuthorId == authorId, cancellationToken))
            throw ProgramUnavailable();

        using var package = await storage.StageAsync(archive, expectedHash, validator, progress, cancellationToken);
        RequireExecutablePackage(package.Info);
        await RequireAccountAsync(cancellationToken, authorId);

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var program = await RequireProgramAsync(db, id, authorId, cancellationToken);
        var version = package.Info.Manifest.Version;
        if (await db.ProgramVersions.AnyAsync(x => x.ProgramId == id && x.Version == version, cancellationToken))
            throw new PublicationException($"Версия {version} уже опубликована.");

        await AddVersionRecordAsync(db, program, package, clock.GetUtcNow().UtcDateTime, cancellationToken);
        await CommitPackageAsync(db, transaction, package, progress, cancellationToken);
    }

    public async Task DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var authorId = await RequireAccountAsync(cancellationToken);
        await using var db = await database.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var program = await RequireProgramAsync(db, id, authorId, cancellationToken);
        var files = await db.ProgramVersions.Where(x => x.ProgramId == id).Select(x => x.ArchiveKey).ToListAsync(cancellationToken);
        files.Add(program.IconKey);
        files.AddRange(await db.ProgramScreenshots.Where(x => x.ProgramId == id).Select(x => x.StorageKey)
            .ToListAsync(cancellationToken));

        // Break the reference to the current version before cascading the program's version rows.
        program.CurrentVersionId = null;
        await db.SaveChangesAsync(cancellationToken);
        db.Programs.Remove(program);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        DeleteFiles(files);
    }

    private static async Task AddVersionRecordAsync(CatalogDb db, CatalogProgram program, PublicationStorage.StagedPackage package,
        DateTime now, CancellationToken cancellationToken)
    {
        var info = package.Info;
        var version = new ProgramVersion
        {
            Id = Guid.NewGuid(), ProgramId = program.Id, Version = info.Manifest.Version, Type = info.Type,
            Platforms = JsonSerializer.Serialize(info.Manifest.Platforms),
            ManifestJson = JsonSerializer.Serialize(info.Manifest, new JsonSerializerOptions(JsonSerializerDefaults.Web)),
            ArchiveKey = package.Key, Sha256 = info.Sha256, CompressedBytes = info.CompressedBytes, CreatedAtUtc = now
        };

        db.ProgramVersions.Add(version);
        await db.SaveChangesAsync(cancellationToken);
        program.CurrentVersionId = version.Id;
        program.UpdatedAtUtc = now;
    }

    private static async Task CommitPackageAsync(CatalogDb db, Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transaction,
        PublicationStorage.StagedPackage package, IProgress<UploadProgress>? progress, CancellationToken cancellationToken)
    {
        progress?.Report(new("Сохранение публикации", 0));
        await db.SaveChangesAsync(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        package.Promote();
        await transaction.CommitAsync(CancellationToken.None);
        package.Commit();
    }

    private async Task<Guid> RequireAccountAsync(CancellationToken cancellationToken, Guid? expected = null)
    {
        if (auth.CurrentAccount is { } current && (expected is null || current.Id == expected)
            && (await auth.RestoreAsync(cancellationToken)).Account?.Id == current.Id)
            return current.Id;
        throw new PublicationException("Войдите в аккаунт, чтобы управлять публикациями.");
    }

    private static async Task<CatalogProgram> RequireProgramAsync(CatalogDb db, Guid id, Guid authorId,
        CancellationToken cancellationToken) =>
        await db.Programs.SingleOrDefaultAsync(x => x.Id == id && x.AuthorId == authorId, cancellationToken)
        ?? throw ProgramUnavailable();

    private static PublicationException ProgramUnavailable() => new("Программа недоступна для изменения в этом аккаунте.");

    private static void RequireExecutablePackage(PackageInfo package)
    {
        if (package.Type != ProgramType.Native || package.Manifest.Type != "native"
            || package.Files is not { Count: 1 } files || files[0] != package.Manifest.EntryPoint
            || !package.Manifest.EntryPoint.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            throw new PublicationException("Можно публиковать только один Windows-файл .exe без дополнительных файлов.");
    }

    private static async Task RequireCategoryAsync(CatalogDb db, int categoryId, CancellationToken cancellationToken)
    {
        if (!await db.Categories.AnyAsync(category => category.Id == categoryId, cancellationToken))
            throw new PublicationException("Выберите категорию программы.");
    }

    private static ProgramMetadata ValidateMetadata(ProgramMetadata metadata)
    {
        var title = metadata.Title?.Trim() ?? "";
        var description = metadata.Description?.Trim() ?? "";
        if (title.Length is 0 or > 120 || description.Length is 0 or > 4000)
            throw new PublicationException("Введите название до 120 и описание до 4000 символов.");

        var tags = (metadata.Tags ?? []).Select(x => x?.Trim() ?? "").Where(x => x.Length != 0)
            .DistinctBy(LocalProgramService.Normalize).ToArray();
        if (tags.Length > 10 || tags.Any(x => x.Length > 32 || x.Contains(',')))
            throw new PublicationException("Введите до 10 тегов по 32 символа, разделяя их запятыми.");
        if (metadata.Media is { } media)
            PublicationStorage.ValidateMedia(media);

        return metadata with { Title = title, Description = description, Tags = tags };
    }

    private static async Task SetTagsAsync(CatalogDb db, Guid programId, IReadOnlyList<string> tags, CancellationToken cancellationToken)
    {
        await db.ProgramTags.Where(x => x.ProgramId == programId).ExecuteDeleteAsync(cancellationToken);
        var keys = tags.Select(LocalProgramService.Normalize).ToArray();
        var oldTags = await db.Tags.Where(x => keys.Contains(x.NormalizedName)).ToDictionaryAsync(x => x.NormalizedName, cancellationToken);
        foreach (var name in tags)
        {
            var key = LocalProgramService.Normalize(name);
            if (!oldTags.TryGetValue(key, out var tag))
                tag = new Tag { Name = name, NormalizedName = key };
            db.ProgramTags.Add(new() { ProgramId = programId, Tag = tag });
        }
    }

    private async Task WriteMediaAsync(CatalogDb db, CatalogProgram program, ProgramMedia media, List<string> newImages,
        CancellationToken cancellationToken)
    {
        program.IconKey = media.Icon is null ? null : await SaveImageAsync(media.Icon);
        for (var index = 0; index < media.Screenshots.Count; index++)
            db.ProgramScreenshots.Add(new()
            {
                Id = Guid.NewGuid(), ProgramId = program.Id, SortOrder = index, StorageKey = await SaveImageAsync(media.Screenshots[index])
            });

        async Task<string> SaveImageAsync(byte[] image)
        {
            var key = await storage.WriteImageAsync(image, cancellationToken);
            newImages.Add(key);
            return key;
        }
    }

    private void DeleteFiles(IEnumerable<string?> files)
    {
        foreach (var file in files)
            storage.Delete(file);
    }
}
