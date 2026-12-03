using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using Client.Core;

namespace ProgramHub.Desktop;

[SupportedOSPlatform("windows")]
internal sealed class WindowsSessionStore(string filePath) : ISessionStore
{
    public async Task<string?> ReadAsync(CancellationToken cancellationToken)
    {
        try
        {
            var encrypted = await File.ReadAllBytesAsync(filePath, cancellationToken);
            var plain = ProtectedData.Unprotect(encrypted, null, DataProtectionScope.CurrentUser);
            try
            {
                return Encoding.UTF8.GetString(plain);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(plain);
            }
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
        catch (CryptographicException) { return null; }
    }

    public async Task WriteAsync(string token, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
        var temporary = filePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var plain = Encoding.UTF8.GetBytes(token);
        try
        {
            var encrypted = ProtectedData.Protect(plain, null, DataProtectionScope.CurrentUser);
            await File.WriteAllBytesAsync(temporary, encrypted, cancellationToken);
            File.Move(temporary, filePath, overwrite: true);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
            File.Delete(temporary);
        }
    }

    public Task ClearAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (Directory.Exists(Path.GetDirectoryName(filePath)))
            File.Delete(filePath);
        return Task.CompletedTask;
    }
}
