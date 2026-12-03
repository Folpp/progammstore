using System.Buffers;
using System.Buffers.Binary;
using Client.Core;
using Shared.Contracts;

namespace Client.Data.Local;

public sealed class PublicationStorage(string root)
{
    private readonly string directory = root;
    internal const int MaxIconBytes = 512 * 1024;
    internal const int MaxScreenshotBytes = 5 * 1024 * 1024;
    internal const int MaxScreenshots = 5;

    internal async Task<StagedPackage> StageAsync(Stream archive, string expectedHash, IPackageValidator validator,
        IProgress<UploadProgress>? progress, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(directory);
        var key = Guid.NewGuid().ToString("N") + ".zip";
        var staging = Path.Combine(directory, key + ".upload");
        try
        {
            await using var target = new FileStream(staging, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
                64 * 1024, FileOptions.Asynchronous);
            var buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
            try
            {
                if (archive.CanSeek)
                    archive.Position = 0;
                long bytes = 0;
                long lastReported = 0;
                int read;
                while ((read = await archive.ReadAsync(buffer.AsMemory(), cancellationToken)) != 0)
                {
                    bytes += read;
                    if (bytes > ZipPackageValidator.MaxArchiveBytes)
                        throw new PublicationException("ZIP превышает лимит 200 МиБ.");
                    await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                    if (bytes - lastReported >= 4 * 1024 * 1024)
                    {
                        progress?.Report(new("Копирование ZIP", bytes));
                        lastReported = bytes;
                    }
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }

            var info = await validator.ValidateAsync(target, progress, cancellationToken);
            if (!string.Equals(info.Sha256, expectedHash, StringComparison.OrdinalIgnoreCase))
                throw new PublicationException("Архив изменился после проверки. Выберите его заново.");

            return new(this, staging, key, info);
        }
        catch
        {
            TryDelete(staging);
            throw;
        }
    }

    internal static void ValidateMedia(ProgramMedia media)
    {
        if (media.Screenshots.Count > MaxScreenshots || media.Icon is { } icon && !IsPng(icon, 256, MaxIconBytes)
            || media.Screenshots.Any(image => !IsPng(image, 1280, MaxScreenshotBytes)))
            throw new PublicationException("Иконка или скриншоты выходят за допустимые размеры изображения или файла.");
    }

    internal async Task<string> WriteImageAsync(byte[] bytes, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(directory);
        var key = Guid.NewGuid().ToString("N") + ".png";
        var path = Path.Combine(directory, key);
        try
        {
            await File.WriteAllBytesAsync(path, bytes, cancellationToken);
            return key;
        }
        catch
        {
            TryDelete(path);
            throw;
        }
    }

    internal async Task<byte[]?> ReadImageAsync(string? key, int maxBytes, CancellationToken cancellationToken)
    {
        if (key is null || !IsKey(key, ".png"))
            return null;

        try
        {
            await using var stream = File.OpenRead(Path.Combine(directory, key));
            if (stream.Length is < 33 || stream.Length > maxBytes)
                return null;
            var bytes = new byte[(int)stream.Length];
            await stream.ReadExactlyAsync(bytes, cancellationToken);
            var dimension = maxBytes == MaxIconBytes ? 256 : 1280;
            return IsPng(bytes, dimension, maxBytes) ? bytes : null;
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    internal Stream OpenArchive(string? key)
    {
        if (key is null || !IsKey(key, ".zip"))
            throw new LaunchException("Архив выбранной версии недоступен. Откройте карточку заново.");

        try
        {
            return new FileStream(Path.Combine(directory, key), FileMode.Open, FileAccess.Read, FileShare.Read,
                64 * 1024, FileOptions.Asynchronous);
        }
        catch (FileNotFoundException)
        {
            throw new LaunchException("ZIP выбранной версии отсутствует в хранилище.");
        }
        catch (DirectoryNotFoundException)
        {
            throw new LaunchException("ZIP выбранной версии отсутствует в хранилище.");
        }
    }

    internal void Delete(string? key)
    {
        if (key is not null && (IsKey(key, ".zip") || IsKey(key, ".png")))
            TryDelete(Path.Combine(directory, key));
    }

    private static bool IsKey(string key, string suffix) =>
        key.EndsWith(suffix, StringComparison.Ordinal) && Guid.TryParseExact(key.AsSpan(0, key.Length - suffix.Length), "N", out _);

    private static bool IsPng(byte[] bytes, int maxDimension, int maxBytes) =>
        bytes.Length >= 33 && bytes.Length <= maxBytes
        && bytes.AsSpan().StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })
        && bytes.AsSpan(12, 4).SequenceEqual("IHDR"u8)
        && BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(16, 4)) is > 0 and var width && width <= maxDimension
        && BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(20, 4)) is > 0 and var height && height <= maxDimension;

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    internal sealed class StagedPackage(PublicationStorage storage, string staging, string key, PackageInfo info) : IDisposable
    {
        private bool promoted;
        private bool committed;
        public PackageInfo Info => info;
        public string Key => key;

        public void Promote()
        {
            File.Move(staging, Path.Combine(storage.directory, key));
            promoted = true;
        }

        public void Commit() => committed = true;

        public void Dispose()
        {
            if (promoted && !committed)
                storage.Delete(key);
            TryDelete(staging);
        }
    }
}
