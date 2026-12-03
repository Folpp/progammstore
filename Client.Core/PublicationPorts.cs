using Shared.Contracts;

namespace Client.Core;

public interface IPackageValidator
{
    Task<PackageInfo> ValidateAsync(Stream archive, IProgress<UploadProgress>? progress = null, CancellationToken cancellationToken = default);
    Task<byte[]?> ReadSmallFileAsync(Stream archive, string relativePath, CancellationToken cancellationToken);
    Task<PackageInfo> ExtractAsync(Stream archive, string sha256, string destination, CancellationToken cancellationToken = default);
}

public interface IFileScanner
{
    Task<string> HashArchiveAsync(Stream archive, CancellationToken cancellationToken = default);
    bool IsAllowedPackagePath(string relativePath);
}

public interface IPublicationService
{
    Task<IReadOnlyList<OwnedProgram>> ListMineAsync(CancellationToken cancellationToken = default);
    Task<PackageInfo> PreviewAsync(Stream archive, IProgress<UploadProgress>? progress = null, CancellationToken cancellationToken = default);
    Task<Guid> PublishAsync(Stream archive, string expectedHash, ProgramMetadata metadata,
        IProgress<UploadProgress>? progress = null, CancellationToken cancellationToken = default);
    Task UpdateAsync(Guid id, ProgramMetadata metadata, CancellationToken cancellationToken = default);
    Task AddVersionAsync(Guid id, Stream archive, string expectedHash, IProgress<UploadProgress>? progress = null,
        CancellationToken cancellationToken = default);
    Task DeleteAsync(Guid id, CancellationToken cancellationToken = default);
}

public sealed class PublicationException(string message) : Exception(message);
