using Client.Core;
using Shared.Contracts;

namespace Client.Data.Remote;

public sealed class RemoteAuthService(RemoteApi api, RemoteSession session) : IAuthService
{
    public AccountDto? CurrentAccount => session.Account;

    public async Task<AuthResult> RegisterAsync(RegisterRequest request, CancellationToken cancellationToken = default) =>
        await api.SendAsync<AuthResult>(HttpMethod.Post, "auth/register", cancellationToken, request, authenticated: false)
        ?? throw new RemoteApiException("Сервер не вернул результат регистрации.");

    public async Task<AuthResult> LoginAsync(LoginRequest request, CancellationToken cancellationToken = default)
    {
        var result = await api.SendAsync<ServerLogin>(HttpMethod.Post, "auth/login", cancellationToken, request, authenticated: false)
            ?? throw new RemoteApiException("Сервер не вернул результат входа.");
        if (result.Result.Succeeded)
        {
            if (result.Tokens is null)
                throw new RemoteApiException("Сервер не вернул токены.");
            await session.SetAsync(result.Tokens, request.RememberMe, CancellationToken.None);
        }
        return result.Result;
    }

    public async Task<AuthResult> RestoreAsync(CancellationToken cancellationToken = default) =>
        (await session.GetAsync(cancellationToken)) is { } tokens
            ? new(tokens.Account) : new(Error: AuthError.SessionExpired);

    public async Task LogoutAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            if (await session.GetAsync(cancellationToken) is not null)
                await api.SendAsync<object>(HttpMethod.Post, "auth/logout", cancellationToken);
        }
        finally { await session.SetAsync(null, false, CancellationToken.None); }
    }

    public async Task<AuthResult> ChangePasswordAsync(ChangePasswordRequest request, CancellationToken cancellationToken = default)
    {
        var tokens = await session.GetAsync(cancellationToken);
        if (tokens is null)
            return new(Error: AuthError.SessionExpired);
        var result = await api.SendAsync<AuthResult>(HttpMethod.Put, "me/password", cancellationToken,
            new ServerPasswordRequest(request, tokens.RefreshToken)) ?? throw new RemoteApiException("Сервер не вернул результат.");
        if (result.Succeeded)
            await session.SetAsync(null, false, CancellationToken.None);
        return result;
    }
}
