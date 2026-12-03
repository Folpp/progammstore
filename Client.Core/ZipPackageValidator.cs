using System.Buffers;
using System.Buffers.Binary;
using System.IO.Compression;
using Shared.Contracts;

namespace Client.Core;

public sealed class ZipPackageValidator(IManifestValidator manifests, IFileScanner scanner) : IPackageValidator
{
    public const long MaxArchiveBytes = 200L * 1024 * 1024;
    private const long MaxExpandedBytes = 1024L * 1024 * 1024;
    private const int MaxEntries = 10_000;
    private const int MaxManifestBytes = 64 * 1024;
    private const int MaxCentralDirectoryBytes = 16 * 1024 * 1024;
    private static readonly uint[] CrcTable = CreateCrcTable();

    public Task<PackageInfo> ValidateAsync(Stream archive, IProgress<UploadProgress>? progress = null,
        CancellationToken cancellationToken = default) =>
        ProcessAsync(archive, null, null, progress, cancellationToken);

    public async Task<byte[]?> ReadSmallFileAsync(Stream archive, string relativePath, CancellationToken cancellationToken)
    {
        if (!archive.CanRead || !archive.CanSeek || archive.Length is < 22 or > MaxArchiveBytes)
            throw InvalidZip();

        try
        {
            var count = await ReadDirectoryCountAsync(archive, cancellationToken);
            using var zip = new ZipArchive(archive, ZipArchiveMode.Read, leaveOpen: true);
            if (zip.Entries.Count != count)
                throw InvalidZip();

            var files = InspectEntries(zip, cancellationToken);
            if (!files.TryGetValue(relativePath, out var entry))
                return null;
            if (entry.Length is 0 or > DotnetConfiguration.MaxBytes)
                throw new PublicationException($"Файл {relativePath} должен содержать не более 64 КиБ.");

            using var output = new MemoryStream((int)entry.Length);
            var buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
            try
            {
                await ReadEntryAsync(entry, output, buffer, 0, cancellationToken);
                return output.ToArray();
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }
        catch (Exception exception) when (exception is InvalidDataException or EndOfStreamException or NotSupportedException)
        {
            throw InvalidZip();
        }
    }

    public async Task<PackageInfo> ExtractAsync(Stream archive, string sha256, string destination,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sha256);
        var target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination));
        var parent = Path.GetDirectoryName(target);
        if (parent is null || Directory.Exists(target) || File.Exists(target))
            throw new PublicationException("Для распаковки выберите новый каталог.");

        // Callers supply a destination in an application-owned directory. Publish it only after verification.
        Directory.CreateDirectory(parent);
        var staging = Path.Combine(parent, ".extract-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            var result = await ProcessAsync(archive, sha256, staging, null, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            Directory.Move(staging, target);
            return result;
        }
        finally
        {
            if (Directory.Exists(staging))
                Directory.Delete(staging, recursive: true);
        }
    }

    private async Task<PackageInfo> ProcessAsync(Stream archive, string? expectedHash, string? staging,
        IProgress<UploadProgress>? progress, CancellationToken cancellationToken)
    {
        if (!archive.CanRead || !archive.CanSeek || archive.Length is < 22 or > MaxArchiveBytes)
            throw new PublicationException("Выберите непустой ZIP-архив размером до 200 МиБ.");

        try
        {
            var sha256 = await scanner.HashArchiveAsync(archive, cancellationToken);
            if (expectedHash is not null && !string.Equals(expectedHash, sha256, StringComparison.OrdinalIgnoreCase))
                throw new PublicationException("Контрольная сумма SHA-256 архива не совпадает.");

            var count = await ReadDirectoryCountAsync(archive, cancellationToken);
            using var zip = new ZipArchive(archive, ZipArchiveMode.Read, leaveOpen: true);
            if (zip.Entries.Count != count)
                throw InvalidZip();

            var files = InspectEntries(zip, cancellationToken);
            if (!files.TryGetValue("manifest.json", out var manifestEntry) || manifestEntry.Length is 0 or > MaxManifestBytes)
                throw new PublicationException("В корне ZIP нужен файл manifest.json размером до 64 КиБ.");

            var buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
            try
            {
                using var json = new MemoryStream((int)manifestEntry.Length);
                var expanded = await ReadEntryAsync(manifestEntry, json, buffer, 0, cancellationToken);
                var (manifest, type) = manifests.Parse(json.GetBuffer().AsMemory(0, (int)json.Length));
                if (!files.ContainsKey(manifest.EntryPoint))
                    throw new PublicationException("Файл entryPoint отсутствует в ZIP. Проверьте путь и регистр букв.");

                if (staging is not null)
                {
                    await File.WriteAllBytesAsync(Path.Combine(staging, "manifest.json"), json.ToArray(), cancellationToken);
                    foreach (var directory in zip.Entries.Where(entry => entry.FullName.EndsWith('/')))
                        Directory.CreateDirectory(GetOutputPath(staging, directory.FullName[..^1]));
                }

                progress?.Report(new("Проверка содержимого", expanded));
                long lastReported = expanded;
                foreach (var (path, entry) in files)
                {
                    if (entry == manifestEntry)
                        continue;

                    await using var output = staging is null ? null : CreateOutput(staging, path);
                    expanded = await ReadEntryAsync(entry, output ?? Stream.Null, buffer, expanded, cancellationToken);
                    if (expanded - lastReported >= 4 * 1024 * 1024)
                    {
                        progress?.Report(new("Проверка содержимого", expanded));
                        lastReported = expanded;
                    }
                }

                return new(manifest, type, sha256, archive.Length,
                    files.Keys.Where(path => !path.Equals("manifest.json", StringComparison.Ordinal)).ToArray());
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }
        catch (Exception exception) when (exception is InvalidDataException or EndOfStreamException or NotSupportedException)
        {
            throw InvalidZip();
        }
    }

    private Dictionary<string, ZipArchiveEntry> InspectEntries(ZipArchive zip, CancellationToken cancellationToken)
    {
        var files = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
        var paths = new Dictionary<string, (string Spelling, bool Directory, bool Explicit)>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        foreach (var entry in zip.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var directory = entry.FullName.EndsWith('/');
            var path = directory ? entry.FullName[..^1] : entry.FullName;
            if (!PackagePath.IsValid(path))
                throw new PublicationException("В архиве найден недопустимый путь.");

            var unixType = (entry.ExternalAttributes >> 16) & 0xF000;
            if ((entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0
                || !directory && (entry.ExternalAttributes & (int)FileAttributes.Directory) != 0
                || unixType != 0 && unixType != (directory ? 0x4000 : 0x8000))
                throw new PublicationException("Ссылки и специальные файлы в ZIP запрещены.");

            if (entry.Length < 0 || entry.CompressedLength < 0 || entry.CompressedLength > MaxArchiveBytes
                || entry.Length > MaxExpandedBytes - total || directory && (entry.Length != 0 || entry.Crc32 != 0)
                || entry.Length > 1024 * 1024 && entry.Length > entry.CompressedLength * 1000)
                throw new PublicationException("Распакованный ZIP превышает лимит 1 ГиБ или допустимую степень сжатия.");

            total += entry.Length;
            for (var separator = path.IndexOf('/'); separator >= 0; separator = path.IndexOf('/', separator + 1))
                TrackPath(path[..separator], directory: true, explicitEntry: false);
            TrackPath(path, directory, explicitEntry: true);
            if (directory)
                continue;
            if (!scanner.IsAllowedPackagePath(path))
                throw new PublicationException($"Расширение файла «{path}» запрещено.");
            files.Add(path, entry);
        }
        return files;

        void TrackPath(string path, bool directory, bool explicitEntry)
        {
            if (paths.TryGetValue(path, out var previous) &&
                (previous.Spelling != path || previous.Directory != directory || previous.Explicit && explicitEntry))
                throw new PublicationException("ZIP содержит дубликаты или конфликтующие пути.");

            paths[path] = (path, directory, explicitEntry || previous.Explicit);
            if (paths.Count > MaxEntries)
                throw new PublicationException("ZIP содержит более 10 000 файлов и каталогов.");
        }
    }

    private static async Task<long> ReadEntryAsync(ZipArchiveEntry entry, Stream output, byte[] buffer,
        long expanded, CancellationToken cancellationToken)
    {
        await using var source = entry.Open();
        uint crc = uint.MaxValue;
        long size = 0;
        int read;
        while ((read = await source.ReadAsync(buffer.AsMemory(), cancellationToken)) != 0)
        {
            size += read;
            expanded += read;
            if (size > entry.Length || expanded > MaxExpandedBytes)
                throw new PublicationException("Фактический размер распакованного ZIP превышает объявленный размер или лимит.");

            for (var i = 0; i < read; i++)
                crc = CrcTable[(crc ^ buffer[i]) & 255] ^ (crc >> 8);
            await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
        }

        if (size != entry.Length || ~crc != entry.Crc32)
            throw InvalidZip();
        return expanded;
    }

    private static Stream CreateOutput(string staging, string relative)
    {
        var path = GetOutputPath(staging, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        return new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024, FileOptions.Asynchronous);
    }

    private static string GetOutputPath(string staging, string relative)
    {
        var path = Path.GetFullPath(Path.Combine(staging, relative));
        if (!path.StartsWith(staging + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new PublicationException("Путь выходит за пределы каталога распаковки.");

        return path;
    }

    private static async Task<int> ReadDirectoryCountAsync(Stream archive, CancellationToken cancellationToken)
    {
        // Bound central-directory allocations before ZipArchive loads any entry objects.
        var tail = new byte[(int)Math.Min(archive.Length, 22 + ushort.MaxValue)];
        var tailStart = archive.Length - tail.Length;
        archive.Position = tailStart;
        await archive.ReadExactlyAsync(tail, cancellationToken);
        for (var index = tail.Length - 22; index >= 0; index--)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(index)) != 0x06054B50
                || BinaryPrimitives.ReadUInt16LittleEndian(tail.AsSpan(index + 20)) != tail.Length - index - 22)
                continue;

            var count = BinaryPrimitives.ReadUInt16LittleEndian(tail.AsSpan(index + 10));
            var size = BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(index + 12));
            var start = BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(index + 16));
            if (BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(index + 4)) != 0
                || BinaryPrimitives.ReadUInt16LittleEndian(tail.AsSpan(index + 8)) != count
                || count is 0 or > MaxEntries || size > MaxCentralDirectoryBytes
                || (long)start + size != tailStart + index)
                throw new PublicationException("Поддерживаются обычные ZIP до 10 000 записей, без ZIP64 и разделения на части.");

            var central = new byte[size];
            archive.Position = start;
            await archive.ReadExactlyAsync(central, cancellationToken);
            ValidateCentralDirectory(central, count, start);
            return count;
        }

        throw InvalidZip();
    }

    private static void ValidateCentralDirectory(ReadOnlySpan<byte> directory, int count, uint start)
    {
        // Check the physical count before allowing ZipArchive to allocate objects from the directory.
        for (var index = 0; index < count; index++)
        {
            if (directory.Length < 46 || BinaryPrimitives.ReadUInt32LittleEndian(directory) != 0x02014B50)
                throw InvalidZip();

            var flags = BinaryPrimitives.ReadUInt16LittleEndian(directory[8..]);
            var method = BinaryPrimitives.ReadUInt16LittleEndian(directory[10..]);
            if ((flags & 0x0041) != 0 || method is not (0 or 8))
                throw new PublicationException("ZIP с шифрованием или нестандартным сжатием не поддерживается.");

            var nameLength = BinaryPrimitives.ReadUInt16LittleEndian(directory[28..]);
            var extraLength = BinaryPrimitives.ReadUInt16LittleEndian(directory[30..]);
            var commentLength = BinaryPrimitives.ReadUInt16LittleEndian(directory[32..]);
            var recordLength = 46 + nameLength + extraLength + commentLength;
            if (nameLength is 0 or > 960 || recordLength > directory.Length
                || BinaryPrimitives.ReadUInt16LittleEndian(directory[34..]) != 0
                || BinaryPrimitives.ReadUInt32LittleEndian(directory[42..]) >= start)
                throw InvalidZip();
            directory = directory[recordLength..];
        }

        if (!directory.IsEmpty)
            throw InvalidZip();
    }

    private static PublicationException InvalidZip() => new("ZIP повреждён или использует неподдерживаемый способ сжатия.");

    private static uint[] CreateCrcTable()
    {
        var table = new uint[256];
        for (uint index = 0; index < table.Length; index++)
        {
            var crc = index;
            for (var bit = 0; bit < 8; bit++)
                crc = (crc >> 1) ^ ((crc & 1) == 1 ? 0xEDB88320u : 0u);
            table[index] = crc;
        }
        return table;
    }
}
