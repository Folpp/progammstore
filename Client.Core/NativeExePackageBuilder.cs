using System.IO.Compression;
using System.Reflection.PortableExecutable;
using System.Text.Json;
using Shared.Contracts;

namespace Client.Core;

/// <summary>Wraps a single Windows executable in ProgramHub's internal, downloadable package format.</summary>
public static class NativeExePackageBuilder
{
    public const long MaxExecutableBytes = 190L * 1024 * 1024;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static async Task<string> BuildAsync(Stream source, string fileName, string title, string description,
        string version, CancellationToken cancellationToken = default)
    {
        if (!fileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            throw new PublicationException("Можно загружать только файлы .exe.");

        var staging = Path.Combine(Path.GetTempPath(), $"ProgramHub-{Guid.NewGuid():N}.exe");
        var package = Path.Combine(Path.GetTempPath(), $"ProgramHub-{Guid.NewGuid():N}.zip");
        try
        {
            await using (var output = new FileStream(staging, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
                64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                var buffer = new byte[64 * 1024];
                long total = 0;
                int read;
                while ((read = await source.ReadAsync(buffer, cancellationToken)) != 0)
                {
                    total += read;
                    if (total > MaxExecutableBytes)
                        throw new PublicationException("Размер .exe должен быть не более 190 МиБ.");
                    await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                }

                if (total == 0)
                    throw new PublicationException("Выбранный .exe пуст.");
                output.Position = 0;
                var platform = ReadPlatform(output);
                output.Position = 0;
                await WritePackageAsync(output, package, platform, title, description, version, cancellationToken);
            }
            return package;
        }
        catch
        {
            TryDelete(package);
            throw;
        }
        finally
        {
            TryDelete(staging);
        }
    }

    private static string ReadPlatform(Stream stream)
    {
        try
        {
            using var pe = new PEReader(stream, PEStreamOptions.LeaveOpen);
            var headers = pe.PEHeaders;
            var characteristics = headers.CoffHeader.Characteristics;
            if (headers.PEHeader is null || !characteristics.HasFlag(Characteristics.ExecutableImage)
                || characteristics.HasFlag(Characteristics.Dll))
                throw new PublicationException("Выбранный файл не является исполняемой программой Windows.");

            return headers.CoffHeader.Machine switch
            {
                Machine.Amd64 => "win-x64",
                Machine.I386 => "win-x86",
                Machine.Arm64 => "win-arm64",
                _ => throw new PublicationException("Поддерживаются Windows-программы x64, x86 и ARM64.")
            };
        }
        catch (BadImageFormatException)
        {
            throw new PublicationException("Не удалось прочитать формат выбранного .exe.");
        }
    }

    private static async Task WritePackageAsync(Stream executable, string path, string platform, string title,
        string description, string version, CancellationToken cancellationToken)
    {
        var manifest = new ProgramManifest(1, title.Trim(), version, description.Trim(), "native", "program.exe", [],
            [platform], null);
        await using var target = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
            64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        using (var zip = new ZipArchive(target, ZipArchiveMode.Create, leaveOpen: true))
        {
            var metadata = zip.CreateEntry("manifest.json", CompressionLevel.Fastest);
            await using (var stream = metadata.Open())
                await JsonSerializer.SerializeAsync(stream, manifest, JsonOptions, cancellationToken);

            var entry = zip.CreateEntry("program.exe", CompressionLevel.NoCompression);
            await using var output = entry.Open();
            executable.Position = 0;
            await executable.CopyToAsync(output, 64 * 1024, cancellationToken);
        }
        await target.FlushAsync(cancellationToken);
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
