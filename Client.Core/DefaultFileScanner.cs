using System.Security.Cryptography;

namespace Client.Core;

public sealed class DefaultFileScanner : IFileScanner
{
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        "", ".exe", ".dll", ".so", ".dylib", ".jar", ".class", ".py", ".pyc", ".pyd",
        ".js", ".mjs", ".cjs", ".node", ".wasm", ".html", ".css", ".map", ".json", ".xml",
        ".yaml", ".yml", ".toml", ".ini", ".cfg", ".config", ".txt", ".md", ".csv", ".dat",
        ".png", ".jpg", ".jpeg", ".gif", ".webp", ".svg", ".ico", ".bmp", ".woff", ".woff2",
        ".ttf", ".otf", ".mp3", ".wav", ".ogg", ".mp4", ".bin", ".db", ".sqlite", ".sqlite3",
        ".pdb", ".resources", ".properties", ".mf"
    };

    public async Task<string> HashArchiveAsync(Stream archive, CancellationToken cancellationToken = default)
    {
        archive.Position = 0;
        var hash = await SHA256.HashDataAsync(archive, cancellationToken);
        archive.Position = 0;
        return Convert.ToHexString(hash);
    }

    public bool IsAllowedPackagePath(string relativePath) => Extensions.Contains(Path.GetExtension(relativePath));
}
