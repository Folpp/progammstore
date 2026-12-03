using Client.Core;
using Microsoft.EntityFrameworkCore;
using Shared.Contracts;

namespace Client.Data.Local;

public sealed class LocalSocialService(IDbContextFactory<CatalogDb> database, IAuthService auth, TimeProvider clock)
    : ILikeService, ISubscriptionService, ILibraryService
{
    public async Task<LikeState> GetLikeAsync(Guid programId, CancellationToken cancellationToken = default)
    {
        var user = await RequireUserAsync(cancellationToken);
        await using var db = await database.CreateDbContextAsync(cancellationToken);
        return await ReadLikeAsync(db, user, programId, cancellationToken);
    }

    public async Task<LikeState> SetLikeAsync(Guid programId, bool liked, CancellationToken cancellationToken = default)
    {
        var user = await RequireUserAsync(cancellationToken);
        await using var db = await database.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await RequireProgramAsync(db, programId, cancellationToken);
        await SetRelationAsync(db, db.Likes.Where(x => x.UserId == user && x.ProgramId == programId), liked,
            () => new ProgramLike { UserId = user, ProgramId = programId, CreatedAtUtc = clock.GetUtcNow().UtcDateTime }, cancellationToken);
        var state = await ReadLikeAsync(db, user, programId, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return state;
    }

    public async Task<SubscriptionState> GetSubscriptionAsync(Guid authorId, CancellationToken cancellationToken = default)
    {
        var user = await RequireUserAsync(cancellationToken);
        await using var db = await database.CreateDbContextAsync(cancellationToken);
        return await ReadSubscriptionAsync(db, user, authorId, cancellationToken);
    }

    public async Task<SubscriptionState> SetSubscriptionAsync(Guid authorId, bool subscribed, CancellationToken cancellationToken = default)
    {
        var user = await RequireUserAsync(cancellationToken);
        if (authorId == user)
            throw new SocialException("Подписаться на свой профиль нельзя.");

        await using var db = await database.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (!await db.Users.AnyAsync(x => x.Id == authorId, cancellationToken))
            throw new SocialException("Профиль автора больше недоступен.");

        await SetRelationAsync(db, db.Subscriptions.Where(x => x.SubscriberId == user && x.AuthorId == authorId), subscribed,
            () => new Subscription { SubscriberId = user, AuthorId = authorId, CreatedAtUtc = clock.GetUtcNow().UtcDateTime }, cancellationToken);
        var state = await ReadSubscriptionAsync(db, user, authorId, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return state;
    }

    public async Task<IReadOnlyList<SubscribedAuthor>> GetAuthorsAsync(CancellationToken cancellationToken = default)
    {
        var user = await RequireUserAsync(cancellationToken);
        await using var db = await database.CreateDbContextAsync(cancellationToken);
        return await (from subscription in db.Subscriptions
                      join author in db.Users on subscription.AuthorId equals author.Id
                      where subscription.SubscriberId == user
                      orderby author.NormalizedUserName
                      select new SubscribedAuthor(author.Id, author.UserName)).ToListAsync(cancellationToken);
    }

    public async Task<CatalogPage> GetFeedAsync(CatalogQuery query, CancellationToken cancellationToken = default)
    {
        var user = await RequireUserAsync(cancellationToken);
        await using var db = await database.CreateDbContextAsync(cancellationToken);
        var feed = LocalProgramService.Published(db).Where(program =>
            db.Subscriptions.Any(x => x.SubscriberId == user && x.AuthorId == program.AuthorId));
        return await LocalProgramService.ReadPageAsync(feed, query with { Sort = CatalogSort.New }, cancellationToken);
    }

    public async Task<bool> IsSavedAsync(Guid programId, CancellationToken cancellationToken = default)
    {
        var user = await RequireUserAsync(cancellationToken);
        await using var db = await database.CreateDbContextAsync(cancellationToken);
        return await db.SavedPrograms.AnyAsync(x => x.UserId == user && x.ProgramId == programId, cancellationToken);
    }

    public async Task SetSavedAsync(Guid programId, bool saved, CancellationToken cancellationToken = default)
    {
        var user = await RequireUserAsync(cancellationToken);
        await using var db = await database.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await RequireProgramAsync(db, programId, cancellationToken);
        await SetRelationAsync(db, db.SavedPrograms.Where(x => x.UserId == user && x.ProgramId == programId), saved,
            () => new SavedProgram { UserId = user, ProgramId = programId, CreatedAtUtc = clock.GetUtcNow().UtcDateTime }, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public async Task<CatalogPage> GetSavedAsync(CatalogQuery query, CancellationToken cancellationToken = default)
    {
        var user = await RequireUserAsync(cancellationToken);
        await using var db = await database.CreateDbContextAsync(cancellationToken);
        var saved = db.SavedPrograms.Where(x => x.UserId == user);
        var list = LocalProgramService.Published(db).Where(program => saved.Any(x => x.ProgramId == program.Id));
        return await LocalProgramService.ReadPageAsync(list, query with { Sort = CatalogSort.New }, cancellationToken,
            program => saved.Where(x => x.ProgramId == program.Id).Select(x => x.CreatedAtUtc).First());
    }

    private async Task<Guid> RequireUserAsync(CancellationToken cancellationToken)
    {
        if (auth.CurrentAccount is { } current && (await auth.RestoreAsync(cancellationToken)).Account?.Id == current.Id)
            return current.Id;
        throw new SocialException("Сессия истекла. Войдите в аккаунт заново.");
    }

    private static async Task RequireProgramAsync(CatalogDb db, Guid id, CancellationToken cancellationToken)
    {
        if (!await LocalProgramService.Published(db).AnyAsync(x => x.Id == id, cancellationToken))
            throw new SocialException("Программа больше недоступна.");
    }

    private static async Task SetRelationAsync<TEntity>(CatalogDb db, IQueryable<TEntity> relation, bool enabled,
        Func<TEntity> create, CancellationToken cancellationToken) where TEntity : class
    {
        if (!enabled)
        {
            await relation.ExecuteDeleteAsync(cancellationToken);
            return;
        }

        // The SQLite writer transaction serializes the existence check and insertion.
        if (!await relation.AnyAsync(cancellationToken))
        {
            db.Add(create());
            await db.SaveChangesAsync(cancellationToken);
        }
    }

    private static async Task<LikeState> ReadLikeAsync(CatalogDb db, Guid user, Guid program, CancellationToken cancellationToken)
    {
        var likes = db.Likes.Where(x => x.ProgramId == program);
        return new(await likes.AnyAsync(x => x.UserId == user, cancellationToken), await likes.CountAsync(cancellationToken));
    }

    private static async Task<SubscriptionState> ReadSubscriptionAsync(CatalogDb db, Guid user, Guid author, CancellationToken cancellationToken)
    {
        var subscriptions = db.Subscriptions.Where(x => x.AuthorId == author);
        return new(await subscriptions.AnyAsync(x => x.SubscriberId == user, cancellationToken), await subscriptions.CountAsync(cancellationToken));
    }
}

internal sealed class SavedProgram
{
    public Guid UserId { get; init; }
    public Guid ProgramId { get; init; }
    public DateTime CreatedAtUtc { get; init; }
}
