namespace Shared.Contracts;

public sealed record LikeState(bool IsLiked, int Count);
public sealed record SubscribedAuthor(Guid Id, string UserName);
public sealed record SubscriptionState(bool IsSubscribed, int Count);
