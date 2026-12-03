using System.Text.Json;
using Client.Core;
using Microsoft.EntityFrameworkCore;
using Shared.Contracts;

namespace Client.Data.Local;

public sealed class LocalLaunchRepository(IDbContextFactory<CatalogDb> database, PublicationStorage storage,
    TimeProvider clock) : ILaunchRepository
{
    private static readonly JsonSerializerOptions ManifestOptions = new(JsonSerializerDefaults.Web);

    public async Task<LaunchTarget?> GetTargetAsync(Guid programId, CancellationToken cancellationToken)
    {
        await using var db = await database.CreateDbContextAsync(cancellationToken);
        var target = await LocalProgramService.Published(db).Where(program => program.Id == programId
            && program.CurrentVersion!.ArchiveKey != null && program.CurrentVersion.Sha256 != null)
            .Select(program => new
            {
                program.Id, program.Title, VersionId = program.CurrentVersion!.Id, program.CurrentVersion.Version,
                program.CurrentVersion.Type, program.CurrentVersion.Platforms, program.CurrentVersion.Sha256, program.CurrentVersion.ManifestJson
            }).SingleOrDefaultAsync(cancellationToken);

        if (target is null)
            return null;

        ProgramManifest? manifest = null;
        if (target.ManifestJson is { } json)
        {
            try { manifest = JsonSerializer.Deserialize<ProgramManifest>(json, ManifestOptions); }
            catch (JsonException) { throw new LaunchException("Не удалось прочитать манифест сохранённой версии."); }
        }

        return new(target.Id, target.VersionId, target.Title, target.Version, target.Type,
            JsonSerializer.Deserialize<string[]>(target.Platforms) ?? [], target.Sha256!, manifest?.Requirements, manifest?.EntryPoint);
    }

    public async Task<Stream> OpenArchiveAsync(LaunchTarget target, CancellationToken cancellationToken)
    {
        await using var db = await database.CreateDbContextAsync(cancellationToken);
        var key = await LocalProgramService.Published(db).Where(program => program.Id == target.ProgramId
            && program.CurrentVersionId == target.VersionId && program.CurrentVersion!.Sha256 == target.Sha256)
            .Select(program => program.CurrentVersion!.ArchiveKey).SingleOrDefaultAsync(cancellationToken);
        return storage.OpenArchive(key);
    }

    public async Task<bool> HasConsentAsync(Guid ownerId, string sha256, CancellationToken cancellationToken)
    {
        await using var db = await database.CreateDbContextAsync(cancellationToken);
        return await db.LaunchConsents.AnyAsync(consent => consent.UserId == ownerId && consent.Sha256 == sha256, cancellationToken);
    }

    public async Task RecordLaunchAsync(Guid ownerId, LaunchTarget target, CancellationToken cancellationToken, Guid? eventId = null)
    {
        await using var db = await database.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (eventId is Guid eventKey)
        {
            if (await db.LaunchEvents.AnyAsync(x => x.UserId == ownerId && x.EventId == eventKey, cancellationToken))
                return;
            db.LaunchEvents.Add(new LaunchEvent { UserId = ownerId, EventId = eventKey, ProgramId = target.ProgramId });
        }
        if (!await db.LaunchConsents.AnyAsync(consent => consent.UserId == ownerId && consent.Sha256 == target.Sha256, cancellationToken))
            db.LaunchConsents.Add(new() { UserId = ownerId, Sha256 = target.Sha256, GrantedAtUtc = clock.GetUtcNow().UtcDateTime });
        await db.Programs.Where(program => program.Id == target.ProgramId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(program => program.LaunchCount, program => program.LaunchCount + 1), cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }
}

internal sealed class LaunchConsent
{
    public Guid UserId { get; init; }
    public required string Sha256 { get; init; }
    public DateTime GrantedAtUtc { get; init; }
}
