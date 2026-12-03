using System.Diagnostics;
using System.Text;

namespace Client.Core;

internal static class RunnerProcess
{
    public static string EntryPoint(string directory, string relative, string extension)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        if (!PackagePath.IsValid(relative) || !Path.GetExtension(relative).Equals(extension, StringComparison.OrdinalIgnoreCase))
            throw new LaunchException($"Точка входа должна указывать на файл {extension} внутри архива.");

        var path = Path.GetFullPath(Path.Combine(root, relative));
        if (!path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal) || !File.Exists(path))
            throw new LaunchException("Точка входа недоступна в каталоге распаковки.");
        return path;
    }

    public static ProcessStartInfo Create(string executable, string directory) => new(executable)
    {
        WorkingDirectory = directory,
        UseShellExecute = false,
        CreateNoWindow = true,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        StandardOutputEncoding = Encoding.UTF8,
        StandardErrorEncoding = Encoding.UTF8
    };

    public static void RemoveJavaOptions(ProcessStartInfo process)
    {
        // Keep ambient JVM options from injecting arguments into the version probe or the package launch.
        foreach (var name in new[] { "JDK_JAVA_OPTIONS", "JAVA_TOOL_OPTIONS", "_JAVA_OPTIONS" })
            process.Environment.Remove(name);
    }
}
