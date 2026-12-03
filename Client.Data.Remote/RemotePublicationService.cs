using System.Net;
using System.Net.Http.Json;
using Client.Core;
using Shared.Contracts;

namespace Client.Data.Remote;

public sealed class RemotePublicationService(RemoteApi api, IPackageValidator validator) : IPublicationService
{
    public async Task<IReadOnlyList<OwnedProgram>> ListMineAsync(CancellationToken cancellationToken = default) =>
        await api.SendAsync<OwnedProgram[]>(HttpMethod.Get, "me/programs", cancellationToken) ?? [];

    public Task<PackageInfo> PreviewAsync(Stream archive, IProgress<UploadProgress>? progress = null,
        CancellationToken cancellationToken = default) => validator.ValidateAsync(archive, progress, cancellationToken);

    public Task<Guid> PublishAsync(Stream archive, string expectedHash, ProgramMetadata metadata,
        IProgress<UploadProgress>? progress = null, CancellationToken cancellationToken = default) =>
        api.SendAsync<Guid>(HttpMethod.Post, "programs", cancellationToken, Form(archive, expectedHash, metadata, progress));

    public Task UpdateAsync(Guid id, ProgramMetadata metadata, CancellationToken cancellationToken = default) =>
        api.SendAsync<object>(HttpMethod.Patch, $"programs/{id}", cancellationToken, metadata);

    public Task AddVersionAsync(Guid id, Stream archive, string expectedHash, IProgress<UploadProgress>? progress = null,
        CancellationToken cancellationToken = default) =>
        api.SendAsync<object>(HttpMethod.Post, $"programs/{id}/versions", cancellationToken, Form(archive, expectedHash, null, progress));

    public Task DeleteAsync(Guid id, CancellationToken cancellationToken = default) =>
        api.SendAsync<object>(HttpMethod.Delete, $"programs/{id}", cancellationToken);

    private static MultipartFormDataContent Form(Stream archive, string hash, ProgramMetadata? metadata, IProgress<UploadProgress>? progress)
    {
        if (archive.CanSeek)
            archive.Position = 0;
        var form = new MultipartFormDataContent();
        form.Add(new StringContent(hash), "hash");
        if (metadata is not null)
            form.Add(JsonContent.Create(metadata), "metadata");
        form.Add(new ArchiveContent(archive, progress), "archive", "package.zip");
        return form;
    }

    private sealed class ArchiveContent(Stream archive, IProgress<UploadProgress>? progress) : HttpContent
    {
        protected override bool TryComputeLength(out long length)
        {
            length = archive.CanSeek ? archive.Length : 0;
            return archive.CanSeek;
        }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken)
        {
            var buffer = new byte[64 * 1024];
            long total = 0;
            int read;
            while ((read = await archive.ReadAsync(buffer, cancellationToken)) > 0)
            {
                total += read;
                if (total > ZipPackageValidator.MaxArchiveBytes)
                    throw new PublicationException("ZIP превышает лимит 200 МиБ.");
                await stream.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                if (total % (4 * 1024 * 1024) < read)
                    progress?.Report(new UploadProgress("Отправка ZIP", total));
            }
        }
    }
}
