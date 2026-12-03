using System.Security.Cryptography;
using System.Text;
using Konscious.Security.Cryptography;

namespace Client.Data.Local;

internal static class PasswordHasher
{
    private const int MemoryKiB = 65_536;
    private const int Iterations = 3;
    private const int Parallelism = 1;

    public static async Task<string> HashAsync(string password, CancellationToken cancellationToken)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = await DeriveAsync(password, salt, cancellationToken);
        return $"argon2id-v1:{Convert.ToBase64String(salt)}:{Convert.ToBase64String(hash)}";
    }

    public static async Task<bool> VerifyAsync(string password, string encoded, CancellationToken cancellationToken)
    {
        var parts = encoded.Split(':');
        if (parts.Length != 3 || parts[0] != "argon2id-v1")
            return false;

        var expected = Convert.FromBase64String(parts[2]);
        var actual = await DeriveAsync(password, Convert.FromBase64String(parts[1]), cancellationToken);
        return CryptographicOperations.FixedTimeEquals(actual, expected);
    }

    private static async Task<byte[]> DeriveAsync(string password, byte[] salt, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var input = Encoding.UTF8.GetBytes(password);
        try
        {
            using var argon = new Argon2id(input)
            {
                Salt = salt,
                MemorySize = MemoryKiB,
                Iterations = Iterations,
                DegreeOfParallelism = Parallelism
            };
            var result = await argon.GetBytesAsync(32);
            cancellationToken.ThrowIfCancellationRequested();
            return result;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(input);
        }
    }
}
