using Client.Core;
using Shared.Contracts;

namespace Client.Data.Remote;

public sealed class RemoteSocialServices(RemoteApi api) : ILikeService, ISubscriptionService, ILibraryService
{
    public async Task<LikeState> GetLikeAsync(Guid programId, CancellationToken cancellationToken = default) =>
        await api.SendAsync<LikeState>(HttpMethod.Get, $"programs/{programId}/like", cancellationToken) ?? new(false, 0);
    public async Task<LikeState> SetLikeAsync(Guid programId, bool liked, CancellationToken cancellationToken = default) =>
        await api.SendAsync<LikeState>(liked ? HttpMethod.Put : HttpMethod.Delete, $"programs/{programId}/like", cancellationToken) ?? new(false, 0);
    public async Task<SubscriptionState> GetSubscriptionAsync(Guid authorId, CancellationToken cancellationToken = default) =>
        await api.SendAsync<SubscriptionState>(HttpMethod.Get, $"me/subscriptions/{authorId}", cancellationToken) ?? new(false, 0);
    public async Task<SubscriptionState> SetSubscriptionAsync(Guid authorId, bool subscribed, CancellationToken cancellationToken = default) =>
        await api.SendAsync<SubscriptionState>(subscribed ? HttpMethod.Put : HttpMethod.Delete, $"me/subscriptions/{authorId}", cancellationToken) ?? new(false, 0);
    public async Task<IReadOnlyList<SubscribedAuthor>> GetAuthorsAsync(CancellationToken cancellationToken = default) =>
        await api.SendAsync<SubscribedAuthor[]>(HttpMethod.Get, "me/subscriptions", cancellationToken) ?? [];
    public async Task<CatalogPage> GetFeedAsync(CatalogQuery query, CancellationToken cancellationToken = default) =>
        await api.SendAsync<CatalogPage>(HttpMethod.Get, RemoteApi.Browse("me/feed", query), cancellationToken) ?? new([], false);
    public Task<bool> IsSavedAsync(Guid programId, CancellationToken cancellationToken = default) =>
        api.SendAsync<bool>(HttpMethod.Get, $"me/library/{programId}", cancellationToken);
    public Task SetSavedAsync(Guid programId, bool saved, CancellationToken cancellationToken = default) =>
        api.SendAsync<object>(saved ? HttpMethod.Put : HttpMethod.Delete, $"me/library/{programId}", cancellationToken);
    public async Task<CatalogPage> GetSavedAsync(CatalogQuery query, CancellationToken cancellationToken = default) =>
        await api.SendAsync<CatalogPage>(HttpMethod.Get, RemoteApi.Browse("me/library", query), cancellationToken) ?? new([], false);
}
