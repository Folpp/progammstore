using System.Diagnostics;
using System.Reflection.PortableExecutable;

namespace Client.Core;

public sealed record DotnetInstallation(string Executable, IReadOnlyDictionary<string, IReadOnlyList<Version>> Frameworks);

public interface IDotnetRuntimeDetector
{
    IAsyncEnumerable<DotnetInstallation> FindAsync(string runtimeId, CancellationToken cancellationToken = default);
}

public sealed class DotnetRuntimeDetector : IDotnetRuntimeDetector
{
    public async IAsyncEnumerable<DotnetInstallation> FindAsync(string runtimeId,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var path = Environment.GetEnvironmentVariable("PATH");
        if (OperatingSystem.IsWindows())
            path += Path.PathSeparator + Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet");

        var root = Environment.GetEnvironmentVariable("DOTNET_ROOT")?.Trim().Trim('"');
        foreach (var executable in RuntimeDetector.FindExecutables(path, ["dotnet"], root))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (RuntimeDetector.IsWindowsAlias(executable) || !MatchesArchitecture(executable, runtimeId))
                continue;
            var output = await RuntimeDetector.ProbeOutputAsync(executable, ["--list-runtimes"], ConfigureHost, cancellationToken, 64 * 1024);
            if (output is not null)
                yield return new(executable, ParseFrameworks(output.Stdout));
        }
    }

    internal static IReadOnlyDictionary<string, IReadOnlyList<Version>> ParseFrameworks(string output)
    {
        var frameworks = new Dictionary<string, List<Version>>(StringComparer.Ordinal);
        foreach (var line in output.Split('\n'))
        {
            var fields = line.Trim().Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length != 3 || !fields[2].StartsWith('[') || !fields[2].EndsWith(']')
                || !DotnetConfiguration.TryVersion(fields[1], out var version))
                continue;
            if (!frameworks.TryGetValue(fields[0], out var versions))
                frameworks.Add(fields[0], versions = []);
            versions.Add(version);
        }

        return frameworks.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<Version>)pair.Value, StringComparer.Ordinal);
    }

    internal static void ConfigureHost(ProcessStartInfo start)
    {
        // Use the package roll-forward policy consistently during assessment and launch.
        foreach (var variable in new[] { "DOTNET_ROLL_FORWARD", "DOTNET_ROLL_FORWARD_ON_NO_CANDIDATE_FX", "DOTNET_ROLL_FORWARD_TO_PRERELEASE" })
            start.Environment.Remove(variable);
    }

    private static bool MatchesArchitecture(string executable, string runtimeId)
    {
        if (!OperatingSystem.IsWindows())
            return true;
        var machine = runtimeId switch
        {
            "win-x64" => Machine.Amd64,
            "win-x86" => Machine.I386,
            "win-arm64" => Machine.Arm64,
            _ => Machine.Unknown
        };
        try
        {
            using var stream = File.OpenRead(executable);
            using var pe = new PEReader(stream);
            return machine != Machine.Unknown && pe.PEHeaders.CoffHeader.Machine == machine;
        }
        catch (Exception exception) when (exception is IOException or BadImageFormatException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
