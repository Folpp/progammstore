using Client.Core;
using Shared.Contracts;

namespace Client.Data.Remote;

public sealed class RemoteLaunchRepository(RemoteApi api) : ILaunchRepository
{
    public Task<LaunchTarget?> GetTargetAsync(Guid programId, CancellationToken cancellationToken) =>
        api.SendAsync<LaunchTarget>(HttpMethod.Get, $"programs/{programId}/launch", cancellationToken, allowMissing: true);

    public async Task<Stream> OpenArchiveAsync(LaunchTarget target, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get,
            $"api/v1/programs/{target.ProgramId}/versions/{target.VersionId}/archive");
        using var response = await api.RequestAsync(request, true, cancellationToken);
        await RemoteSession.RequireSuccessAsync(response, cancellationToken);
        if (response.Content.Headers.ContentLength > ZipPackageValidator.MaxArchiveBytes)
            throw new LaunchException("ZIP на сервере превышает лимит 200 МиБ.");

        var destination = new FileStream(Path.Combine(Path.GetTempPath(), $"ProgramHub-{Guid.NewGuid():N}.zip"),
            FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 64 * 1024, FileOptions.Asynchronous | FileOptions.DeleteOnClose);
        try
        {
            await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
            var buffer = new byte[64 * 1024];
            int read;
            while ((read = await source.ReadAsync(buffer, cancellationToken)) > 0)
            {
                if (destination.Position + read > ZipPackageValidator.MaxArchiveBytes)
                    throw new LaunchException("ZIP на сервере превышает лимит 200 МиБ.");
                await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            }
            destination.Position = 0;
            return destination;
        }
        catch
        {
            await destination.DisposeAsync();
            throw;
        }
    }

    public Task<bool> HasConsentAsync(Guid ownerId, string sha256, CancellationToken cancellationToken) =>
        api.SendAsync<bool>(HttpMethod.Get, $"me/consents/{sha256}", cancellationToken);
    public Task RecordLaunchAsync(Guid ownerId, LaunchTarget target, CancellationToken cancellationToken, Guid? eventId = null) =>
        api.SendAsync<object>(HttpMethod.Post, $"programs/{target.ProgramId}/launches", cancellationToken,
            new LaunchEventRequest(eventId ?? Guid.NewGuid(), target.VersionId, target.Sha256));
}
