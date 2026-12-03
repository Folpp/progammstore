namespace Shared.Contracts;

public sealed record ServerPasswordRequest(ChangePasswordRequest Password, string RefreshToken);
