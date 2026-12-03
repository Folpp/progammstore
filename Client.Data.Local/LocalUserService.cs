using System.Buffers.Binary;
using Client.Core;
using Microsoft.EntityFrameworkCore;
using Shared.Contracts;

namespace Client.Data.Local;

public sealed class LocalUserService(
    IDbContextFactory<CatalogDb> database, IAuthService auth, string avatarDirectory) : IUserService
{
    private const int MaxAvatarBytes = 512 * 1024;

    public async Task<AuthorProfile?> GetProfileAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var db = await database.CreateDbContextAsync(cancellationToken);
        var user = await db.Users.AsNoTracking().Where(x => x.Id == id)
            .Select(x => new { x.UserName, x.Bio, x.AvatarKey }).SingleOrDefaultAsync(cancellationToken);
        if (user is null)
            return null;

        var subscribers = await db.Subscriptions.CountAsync(x => x.AuthorId == id, cancellationToken);
        var programs = await LocalProgramService.Published(db).Where(x => x.AuthorId == id)
            .OrderByDescending(x => x.CreatedAtUtc).ThenBy(x => x.Id).Select(LocalProgramService.Summary)
            .ToListAsync(cancellationToken);

        var avatar = user.AvatarKey is not null ? await ReadAvatarAsync(user.AvatarKey, cancellationToken) : null;
        return new(id, user.UserName, user.Bio, subscribers, avatar, programs);
    }

    public async Task<ProfileError?> UpdateMyProfileAsync(UpdateProfile update, CancellationToken cancellationToken = default)
    {
        var bio = update.Bio?.Trim() ?? "";
        if (bio.Length > 500)
            return ProfileError.BioTooLong;
        if (update.Avatar is { } avatar && !IsAvatar(avatar))
            return ProfileError.InvalidAvatar;

        // Revalidate the active session before a write, including a session revoked by another client.
        if (auth.CurrentAccount is not { } current)
            return ProfileError.SessionExpired;
        var session = await auth.RestoreAsync(cancellationToken);
        if (session.Account is not { } account || account.Id != current.Id)
            return ProfileError.SessionExpired;

        await using var db = await database.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var user = await db.Users.SingleOrDefaultAsync(x => x.Id == account.Id, cancellationToken);
        if (user is null)
            return ProfileError.SessionExpired;

        var previousKey = user.AvatarKey;
        var nextKey = update.Avatar is null ? null : Guid.NewGuid().ToString("N") + ".png";
        try
        {
            if (nextKey is not null)
            {
                Directory.CreateDirectory(avatarDirectory);
                await File.WriteAllBytesAsync(Path.Combine(avatarDirectory, nextKey), update.Avatar!, cancellationToken);
            }

            user.Bio = bio;
            user.AvatarKey = nextKey;
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch
        {
            DeleteAvatar(nextKey);
            throw;
        }

        DeleteAvatar(previousKey);
        return null;
    }

    private async Task<byte[]?> ReadAvatarAsync(string key, CancellationToken cancellationToken)
    {
        if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(key), "N", out var id) || key != id.ToString("N") + ".png")
            return null;

        try
        {
            await using var stream = File.OpenRead(Path.Combine(avatarDirectory, key));
            if (stream.Length is < 33 or > MaxAvatarBytes)
                return null;
            var bytes = new byte[(int)stream.Length];
            await stream.ReadExactlyAsync(bytes, cancellationToken);
            return IsAvatar(bytes) ? bytes : null;
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    private void DeleteAvatar(string? key)
    {
        if (key is null || !Guid.TryParseExact(Path.GetFileNameWithoutExtension(key), "N", out var id)
            || key != id.ToString("N") + ".png")
            return;
        try { File.Delete(Path.Combine(avatarDirectory, key)); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static bool IsAvatar(byte[] data)
    {
        ReadOnlySpan<byte> pngSignature = [137, 80, 78, 71, 13, 10, 26, 10];
        return data.Length is >= 33 and <= MaxAvatarBytes
            && data.AsSpan().StartsWith(pngSignature)
            && data.AsSpan(12, 4).SequenceEqual("IHDR"u8)
            && BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(16, 4)) is > 0 and <= 256
            && BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(20, 4)) is > 0 and <= 256;
    }
}
