using System.Text;

namespace Client.Core;

internal static class PackagePath
{
    private static readonly HashSet<string> Devices = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$",
        "COM0", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT0", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    public static bool IsValid(string path)
    {
        if (path.Length is 0 or > 240 || path.Any(c => char.IsControl(c) || c is '\\' or ':' or '<' or '>' or '"' or '|' or '?' or '*')
            || !path.IsNormalized(NormalizationForm.FormC))
            return false;

        foreach (var part in path.Split('/'))
        {
            if (part.Length is 0 or > 120 || part.EndsWith('.') || part.EndsWith(' '))
                return false;
            var stem = part.Split('.', 2)[0].TrimEnd().Normalize(NormalizationForm.FormKC);
            if (Devices.Contains(stem))
                return false;
        }
        return true;
    }
}
