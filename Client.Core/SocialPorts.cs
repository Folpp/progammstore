using Shared.Contracts;

namespace Client.Core;

public interface ILikeService
{
    Task<LikeState> GetLikeAsync(Guid programId, CancellationToken cancellationToken = default);
    Task<LikeState> SetLikeAsync(Guid programId, bool liked, CancellationToken cancellationToken = default);
}

public interface ISubscriptionService
{
    Task<SubscriptionState> GetSubscriptionAsync(Guid authorId, CancellationToken cancellationToken = default);
    Task<SubscriptionState> SetSubscriptionAsync(Guid authorId, bool subscribed, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<SubscribedAuthor>> GetAuthorsAsync(CancellationToken cancellationToken = default);
    Task<CatalogPage> GetFeedAsync(CatalogQuery query, CancellationToken cancellationToken = default);
}

public interface ILibraryService
{
    Task<bool> IsSavedAsync(Guid programId, CancellationToken cancellationToken = default);
    Task SetSavedAsync(Guid programId, bool saved, CancellationToken cancellationToken = default);
    Task<CatalogPage> GetSavedAsync(CatalogQuery query, CancellationToken cancellationToken = default);
}

public sealed class SocialException(string message) : Exception(message);
