using System.Security.Cryptography;
using Shared.Contracts;

namespace Client.Core;

public sealed class ProgramDownloadService(ILaunchRepository repository) : IProgramDownloadService
{
    public async Task DownloadCurrentAsync(Guid programId, Stream destination, CancellationToken cancellationToken = default)
    {
        if (!destination.CanWrite)
            throw new LaunchException("Не удалось записать ZIP в выбранное место.");
        var target = await repository.GetTargetAsync(programId, cancellationToken)
            ?? throw new LaunchException("У этой программы пока нет доступной версии для скачивания.");
        await using var source = await repository.OpenArchiveAsync(target, cancellationToken);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[64 * 1024];
        var staging = Path.Combine(Path.GetTempPath(), $"ProgramHub-download-{Guid.NewGuid():N}.zip");
        try
        {
            await using (var verified = new FileStream(staging, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
                64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                long total = 0;
                int read;
                while ((read = await source.ReadAsync(buffer, cancellationToken)) != 0)
                {
                    total += read;
                    if (total > ZipPackageValidator.MaxArchiveBytes)
                        throw new LaunchException("Архив превышает лимит 200 МиБ.");
                    hash.AppendData(buffer, 0, read);
                    await verified.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                }

                var actual = Convert.ToHexString(hash.GetHashAndReset());
                if (!CryptographicOperations.FixedTimeEquals(Convert.FromHexString(actual), Convert.FromHexString(target.Sha256)))
                    throw new LaunchException("SHA-256 скачанного архива не совпадает. Повторите попытку.");
                await verified.FlushAsync(cancellationToken);
                verified.Position = 0;
                await verified.CopyToAsync(destination, 64 * 1024, cancellationToken);
            }
            await destination.FlushAsync(cancellationToken);
        }
        finally
        {
            try { File.Delete(staging); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
