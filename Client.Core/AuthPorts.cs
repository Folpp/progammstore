using Shared.Contracts;

namespace Client.Core;

public interface IAuthService
{
    AccountDto? CurrentAccount { get; }
    Task<AuthResult> RegisterAsync(RegisterRequest request, CancellationToken cancellationToken = default);
    Task<AuthResult> LoginAsync(LoginRequest request, CancellationToken cancellationToken = default);
    Task<AuthResult> RestoreAsync(CancellationToken cancellationToken = default);
    Task LogoutAsync(CancellationToken cancellationToken = default);
    Task<AuthResult> ChangePasswordAsync(ChangePasswordRequest request, CancellationToken cancellationToken = default);
}

public interface ISessionStore
{
    Task<string?> ReadAsync(CancellationToken cancellationToken);
    Task WriteAsync(string token, CancellationToken cancellationToken);
    Task ClearAsync(CancellationToken cancellationToken);
}
