namespace Shared.Contracts;

public sealed record RefreshRequest(string RefreshToken);
public sealed record SessionTokens(AccountDto Account, string AccessToken, DateTimeOffset ExpiresAt, string RefreshToken);
public sealed record ServerLogin(AuthResult Result, SessionTokens? Tokens = null);
public sealed record LaunchEventRequest(Guid EventId, Guid VersionId, string Sha256);
public sealed record ApiError(string Message);
