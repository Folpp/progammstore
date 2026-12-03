using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Shared.Contracts;

namespace Client.Data.Local;

public sealed class ServerSessions(IDbContextFactory<CatalogDb> database, TimeProvider clock)
{
    public static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    public async Task<AccountDto?> ResolveAsync(Guid userId, string hash, CancellationToken token)
    {
        await using var db = await database.CreateDbContextAsync(token);
        var now = clock.GetUtcNow().UtcDateTime;
        var user = await (from session in db.UserSessions
                          join account in db.Users on session.UserId equals account.Id
                          where account.Id == userId && session.TokenHash == hash && session.ExpiresAtUtc > now
                          select account).SingleOrDefaultAsync(token);
        return user?.ToAccount();
    }

    public async Task<(AccountDto Account, string Token)?> RotateAsync(string raw, CancellationToken token)
    {
        if (raw is not { Length: 64 })
            return null;
        var hash = Hash(raw);
        await using var db = await database.CreateDbContextAsync(token);
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        var now = clock.GetUtcNow().UtcDateTime;
        var session = await db.UserSessions.SingleOrDefaultAsync(x => x.TokenHash == hash && x.ExpiresAtUtc > now, token);
        if (session is null)
            return null;
        var user = await db.Users.SingleAsync(x => x.Id == session.UserId, token);
        var replacement = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        await db.UserSessions.Where(x => x.Id == session.Id)
            .ExecuteUpdateAsync(setters => setters.SetProperty(x => x.TokenHash, Hash(replacement)), token);
        await transaction.CommitAsync(token);
        return (user.ToAccount(), replacement);
    }

    public async Task RevokeAsync(string hash, CancellationToken token)
    {
        await using var db = await database.CreateDbContextAsync(token);
        await db.UserSessions.Where(x => x.TokenHash == hash).ExecuteDeleteAsync(token);
    }
}
