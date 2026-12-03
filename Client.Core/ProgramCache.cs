using Shared.Contracts;

namespace Client.Core;

public sealed record CacheSummary(long Bytes, int Removed = 0, int Skipped = 0);

public interface ICacheMaintenance
{
    CacheSummary Measure();
    CacheSummary Clear();
}

public sealed class ProgramCache(string root, IPackageValidator validator) : IProgramCache, ICacheMaintenance
{
    private readonly string directory = Path.GetFullPath(root);

    public async Task<ICachedPackage> PrepareAsync(Stream archive, string sha256, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(directory);
        var slot = Path.Combine(directory, Guid.NewGuid().ToString("N"));
        // The lock precedes extraction and remains open for the entire process lifetime.
        var marker = slot + ".lease";
        var handle = new FileStream(marker, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        try
        {
            var target = Path.Combine(slot, "package");
            var info = await validator.ExtractAsync(archive, sha256, target, cancellationToken);
            return new CacheLease(slot, target, info, handle);
        }
        catch
        {
            Release(slot, handle);
            throw;
        }
    }

    public CacheSummary Measure()
    {
        if (!Directory.Exists(directory) || File.GetAttributes(directory).HasFlag(FileAttributes.ReparsePoint))
            return new(0);

        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint
        };
        long size = 0;
        foreach (var path in Directory.EnumerateFiles(directory, "*", options))
        {
            try { size += new FileInfo(path).Length; }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return new(size);
    }

    public CacheSummary Clear()
    {
        if (!Directory.Exists(directory) || File.GetAttributes(directory).HasFlag(FileAttributes.ReparsePoint))
            return new(0);

        var removed = 0;
        var skipped = 0;
        foreach (var slot in Directory.EnumerateDirectories(directory))
        {
            if (!Guid.TryParseExact(Path.GetFileName(slot), "N", out _))
            {
                skipped++;
                continue;
            }

            try
            {
                var marker = slot + ".lease";
                if (File.GetAttributes(slot).HasFlag(FileAttributes.ReparsePoint) || File.GetAttributes(marker).HasFlag(FileAttributes.ReparsePoint))
                {
                    skipped++;
                    continue;
                }

                // Open existing only. Older layouts without a lease may be in use by another client.
                var handle = new FileStream(marker, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                if (Release(slot, handle))
                    removed++;
                else
                    skipped++;
            }
            catch (IOException) { skipped++; }
            catch (UnauthorizedAccessException) { skipped++; }
        }
        return Measure() with { Removed = removed, Skipped = skipped };
    }

    private static bool Release(string slot, FileStream handle)
    {
        var deleted = false;
        try
        {
            if (Directory.Exists(slot))
                Directory.Delete(slot, recursive: !File.GetAttributes(slot).HasFlag(FileAttributes.ReparsePoint));
            deleted = true;
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        finally { handle.Dispose(); }

        if (deleted)
        {
            try { File.Delete(slot + ".lease"); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return deleted;
    }

    private sealed class CacheLease(string slot, string path, PackageInfo info, FileStream handle) : ICachedPackage
    {
        private FileStream? lease = handle;
        public string DirectoryPath => path;
        public PackageInfo Info => info;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref lease, null) is { } acquired)
                Release(slot, acquired);
        }
    }
}
