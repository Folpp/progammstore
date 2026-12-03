using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Client.Core;
using Client.Data.Local;
using Microsoft.IdentityModel.Tokens;
using Shared.Contracts;

namespace Server.Api;

internal sealed class RequestSession : ISessionStore
{
    public string? Token { get; set; }
    public Task<string?> ReadAsync(CancellationToken cancellationToken) => Task.FromResult(Token);
    public Task WriteAsync(string token, CancellationToken cancellationToken) { Token = token; return Task.CompletedTask; }
    public Task ClearAsync(CancellationToken cancellationToken) { Token = null; return Task.CompletedTask; }
}

internal sealed class RequestAccount : IAuthService
{
    public AccountDto? CurrentAccount { get; set; }
    public Task<AuthResult> RestoreAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(CurrentAccount is { } account ? new AuthResult(account) : new AuthResult(Error: AuthError.SessionExpired));
    public Task<AuthResult> RegisterAsync(RegisterRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<AuthResult> LoginAsync(LoginRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task LogoutAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<AuthResult> ChangePasswordAsync(ChangePasswordRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
}

internal sealed class JwtIssuer(SymmetricSecurityKey key, TimeProvider clock)
{
    internal const string Issuer = "ProgramHub";
    internal const string Audience = "ProgramHub.Api";
    internal const string SessionClaim = "sid";

    public SessionTokens Issue(AccountDto account, string refresh)
    {
        var now = clock.GetUtcNow();
        var expires = now.AddMinutes(10);
        var claims = new[]
        {
            new Claim(JwtRegisteredClaimNames.Sub, account.Id.ToString()),
            new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString()),
            new Claim(SessionClaim, ServerSessions.Hash(refresh)),
            new Claim("role", account.Role.ToString())
        };
        var jwt = new JwtSecurityToken(Issuer, Audience, claims, now.UtcDateTime, expires.UtcDateTime,
            new SigningCredentials(key, SecurityAlgorithms.HmacSha256));
        return new(account, new JwtSecurityTokenHandler().WriteToken(jwt), expires, refresh);
    }
}
