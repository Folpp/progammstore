using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;
using Client.Core;
using Microsoft.EntityFrameworkCore;
using Shared.Contracts;

namespace Client.Data.Local;

public sealed class LocalAuthService(
    IDbContextFactory<CatalogDb> database, ISessionStore sessionStore, TimeProvider clock, bool bootstrapAdmin = true) : IAuthService
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private string? activeToken;
    internal string? ActiveSessionToken => activeToken;

    public AccountDto? CurrentAccount { get; private set; }

    public async Task<AuthResult> RegisterAsync(RegisterRequest request, CancellationToken cancellationToken = default)
    {
        var name = request.UserName?.Trim() ?? "";
        var email = request.Email?.Trim() ?? "";
        if (name.Length is < 3 or > 32 || name.Any(c => !char.IsLetterOrDigit(c) && c is not ('_' or '-')))
            return new(Error: AuthError.InvalidUserName);
        if (email.Length > 254 || !MailAddress.TryCreate(email, out var address) || address.Address != email)
            return new(Error: AuthError.InvalidEmail);
        var validation = CheckPassword(request.Password, request.ConfirmPassword);
        if (validation is not null)
            return new(Error: validation);

        var normalizedName = Normalize(name);
        var normalizedEmail = Normalize(email);
        var passwordHash = await PasswordHasher.HashAsync(request.Password, cancellationToken);
        await using var db = await database.CreateDbContextAsync(cancellationToken);

        // SQLite reserves its writer lock here, so two clients cannot both bootstrap an admin.
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (await db.Users.AnyAsync(x => x.NormalizedUserName == normalizedName, cancellationToken))
            return new(Error: AuthError.DuplicateUserName);
        if (await db.Users.AnyAsync(x => x.NormalizedEmail == normalizedEmail, cancellationToken))
            return new(Error: AuthError.DuplicateEmail);

        var first = bootstrapAdmin && !await db.LocalInstallations.AnyAsync(cancellationToken);
        if (first)
            db.LocalInstallations.Add(new() { Id = 1 });

        var user = new User
        {
            Id = Guid.NewGuid(), UserName = name, NormalizedUserName = normalizedName,
            Email = email, NormalizedEmail = normalizedEmail, PasswordHash = passwordHash,
            Role = first ? UserRole.Admin : UserRole.User, CreatedAtUtc = clock.GetUtcNow().UtcDateTime
        };
        db.Users.Add(user);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new(user.ToAccount());
    }

    public async Task<AuthResult> LoginAsync(LoginRequest request, CancellationToken cancellationToken = default)
    {
        var identifier = request.Identifier?.Trim() ?? "";
        if (identifier.Length is 0 or > 254 || request.Password is not { Length: > 0 and <= 128 })
            return new(Error: AuthError.InvalidCredentials);

        await gate.WaitAsync(cancellationToken);
        try
        {
            var normalized = Normalize(identifier);
            await using var db = await database.CreateDbContextAsync(cancellationToken);
            var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(
                x => x.NormalizedUserName == normalized || x.NormalizedEmail == normalized, cancellationToken);
            if (user is null || !await PasswordHasher.VerifyAsync(request.Password, user.PasswordHash, cancellationToken))
                return new(Error: AuthError.InvalidCredentials);

            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            // Recheck the hash under the writer lock in case another client changed the password.
            if (!await db.Users.AnyAsync(x => x.Id == user.Id && x.PasswordHash == user.PasswordHash, cancellationToken))
                return new(Error: AuthError.InvalidCredentials);

            var previousToken = activeToken ?? await sessionStore.ReadAsync(cancellationToken);
            var previousHash = previousToken is null ? null : TokenHash(previousToken);
            var now = clock.GetUtcNow().UtcDateTime;
            await db.UserSessions.Where(x => x.ExpiresAtUtc <= now || x.TokenHash == previousHash)
                .ExecuteDeleteAsync(cancellationToken);

            var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            db.UserSessions.Add(new()
            {
                Id = Guid.NewGuid(), UserId = user.Id, TokenHash = TokenHash(token),
                ExpiresAtUtc = request.RememberMe ? now.AddDays(30) : now.AddHours(12)
            });
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            CurrentAccount = null;
            activeToken = null;
            if (request.RememberMe)
                await sessionStore.WriteAsync(token, cancellationToken);
            else
                await sessionStore.ClearAsync(cancellationToken);

            activeToken = token;
            CurrentAccount = user.ToAccount();
            return new(CurrentAccount);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<AuthResult> RestoreAsync(CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            var token = activeToken ?? await sessionStore.ReadAsync(cancellationToken);
            if (token is not null)
            {
                await using var db = await database.CreateDbContextAsync(cancellationToken);
                var user = await FindSessionUserAsync(db, token, cancellationToken);
                if (user is not null)
                {
                    activeToken = token;
                    CurrentAccount = user.ToAccount();
                    return new(CurrentAccount);
                }
            }

            activeToken = null;
            CurrentAccount = null;
            await sessionStore.ClearAsync(cancellationToken);
            return new(Error: AuthError.SessionExpired);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task LogoutAsync(CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            var token = activeToken ?? await sessionStore.ReadAsync(cancellationToken);
            if (token is not null)
            {
                await using var db = await database.CreateDbContextAsync(cancellationToken);
                var hash = TokenHash(token);
                await db.UserSessions.Where(x => x.TokenHash == hash).ExecuteDeleteAsync(cancellationToken);
            }

            CurrentAccount = null;
            activeToken = null;
            await sessionStore.ClearAsync(cancellationToken);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<AuthResult> ChangePasswordAsync(ChangePasswordRequest request, CancellationToken cancellationToken = default)
    {
        var validation = CheckPassword(request.NewPassword, request.ConfirmPassword);
        if (validation is not null)
            return new(Error: validation);
        if (request.CurrentPassword is not { Length: > 0 and <= 128 })
            return new(Error: AuthError.InvalidCredentials);

        await gate.WaitAsync(cancellationToken);
        try
        {
            if (activeToken is null)
                return new(Error: AuthError.SessionExpired);

            await using var db = await database.CreateDbContextAsync(cancellationToken);
            var user = await FindSessionUserAsync(db, activeToken, cancellationToken);
            if (user is null)
                return new(Error: AuthError.SessionExpired);
            if (!await PasswordHasher.VerifyAsync(request.CurrentPassword, user.PasswordHash, cancellationToken))
                return new(Error: AuthError.InvalidCredentials);

            var newHash = await PasswordHasher.HashAsync(request.NewPassword, cancellationToken);
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            var freshUser = await FindSessionUserAsync(db, activeToken, cancellationToken);
            if (freshUser is null || freshUser.PasswordHash != user.PasswordHash)
                return new(Error: AuthError.SessionExpired);

            await db.Users.Where(x => x.Id == user.Id)
                .ExecuteUpdateAsync(setters => setters.SetProperty(x => x.PasswordHash, newHash), cancellationToken);
            await db.UserSessions.Where(x => x.UserId == user.Id).ExecuteDeleteAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            activeToken = null;
            CurrentAccount = null;
            await sessionStore.ClearAsync(cancellationToken);
            return new();
        }
        finally
        {
            gate.Release();
        }
    }

    private Task<User?> FindSessionUserAsync(CatalogDb db, string token, CancellationToken cancellationToken)
    {
        var hash = TokenHash(token);
        var now = clock.GetUtcNow().UtcDateTime;
        return (from session in db.UserSessions
                join user in db.Users.AsNoTracking() on session.UserId equals user.Id
                where session.TokenHash == hash && session.ExpiresAtUtc > now
                select user).SingleOrDefaultAsync(cancellationToken);
    }

    private static string TokenHash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
    private static string Normalize(string value) => value.Normalize(NormalizationForm.FormKC).ToUpperInvariant();

    private static AuthError? CheckPassword(string password, string confirmation) =>
        password is not { Length: >= 8 and <= 128 } ? AuthError.InvalidPassword :
        password != confirmation ? AuthError.PasswordMismatch : null;
}
