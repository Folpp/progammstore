using System.Linq.Expressions;
using System.Text;
using System.Text.Json;
using Client.Core;
using Microsoft.EntityFrameworkCore;
using Shared.Contracts;

namespace Client.Data.Local;

public sealed class LocalProgramService(IDbContextFactory<CatalogDb> database, PublicationStorage? storage = null) : IProgramService
{
    private const int PageSize = 20;
    internal static readonly Expression<Func<CatalogProgram, ProgramSummary>> Summary = program =>
        new(program.Id, program.Title, program.Description, program.AuthorId, program.Author.UserName,
            program.Category.Name, program.CurrentVersion!.Type, program.CurrentVersion.Version,
            program.Likes.Count, program.LaunchCount, program.CreatedAtUtc);

    public async Task<IReadOnlyList<CategoryDto>> GetCategoriesAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await database.CreateDbContextAsync(cancellationToken);
        return await db.Categories.OrderBy(x => x.Name).Select(x => new CategoryDto(x.Id, x.Name))
            .ToListAsync(cancellationToken);
    }

    public async Task<CatalogPage> BrowseAsync(CatalogQuery query, CancellationToken cancellationToken = default)
    {
        await using var db = await database.CreateDbContextAsync(cancellationToken);
        return await ReadPageAsync(Published(db), query, cancellationToken);
    }

    internal static async Task<CatalogPage> ReadPageAsync(IQueryable<CatalogProgram> programs, CatalogQuery query,
        CancellationToken cancellationToken, Expression<Func<CatalogProgram, DateTime>>? newOrder = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(query.Page);
        foreach (var term in Normalize(query.Search).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            programs = programs.Where(x => x.NormalizedTitle.Contains(term) || x.Author.NormalizedUserName.Contains(term)
                || x.Tags.Any(tag => tag.Tag.NormalizedName.Contains(term)));
        if (query.CategoryId is int category)
            programs = programs.Where(x => x.CategoryId == category);
        if (query.Type is ProgramType type)
            programs = programs.Where(x => x.CurrentVersion!.Type == type);

        var sorted = query.Sort == CatalogSort.Popular
            ? programs.OrderByDescending(x => x.Likes.Count).ThenByDescending(x => x.LaunchCount).ThenByDescending(x => x.CreatedAtUtc)
            : programs.OrderByDescending(newOrder ?? (x => x.CreatedAtUtc));
        var page = await sorted.ThenBy(x => x.Id).Skip(checked(query.Page * PageSize)).Take(PageSize + 1)
            .Select(Summary).ToListAsync(cancellationToken);
        return new(page.Take(PageSize).ToArray(), page.Count > PageSize);
    }

    public async Task<ProgramDetails?> GetAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var db = await database.CreateDbContextAsync(cancellationToken);
        var program = Published(db).Where(x => x.Id == id);
        var summary = await program.Select(Summary).SingleOrDefaultAsync(cancellationToken);
        if (summary is null)
            return null;

        var metadata = await program.Select(x => new
        {
            x.CurrentVersion!.Platforms,
            x.IconKey,
            Tags = x.Tags.OrderBy(tag => tag.Tag.Name).Select(tag => tag.Tag.Name).ToList()
        }).SingleOrDefaultAsync(cancellationToken);
        if (metadata is null)
            return null;

        var media = await LoadMediaAsync(db, id, metadata.IconKey, cancellationToken);
        return new(summary, metadata.Tags,
            JsonSerializer.Deserialize<string[]>(metadata.Platforms) ?? [], media);
    }

    private async Task<ProgramMedia?> LoadMediaAsync(CatalogDb db, Guid id, string? iconKey, CancellationToken cancellationToken)
    {
        if (storage is null)
            return null;

        var icon = await storage.ReadImageAsync(iconKey, PublicationStorage.MaxIconBytes, cancellationToken);
        var keys = await db.ProgramScreenshots.Where(x => x.ProgramId == id)
            .OrderBy(x => x.SortOrder).Select(x => x.StorageKey).ToListAsync(cancellationToken);
        var screenshots = new List<byte[]>();
        foreach (var key in keys)
        {
            if (await storage.ReadImageAsync(key, PublicationStorage.MaxScreenshotBytes, cancellationToken) is { } image)
                screenshots.Add(image);
        }

        return new(icon, screenshots);
    }

    internal static IQueryable<CatalogProgram> Published(CatalogDb db) =>
        db.Programs.AsNoTracking().Where(x => x.CurrentVersionId != null);

    internal static string Normalize(string value) => value.Normalize(NormalizationForm.FormKC).ToUpperInvariant();
}
