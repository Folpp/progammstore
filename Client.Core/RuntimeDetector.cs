using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Shared.Contracts;

namespace Client.Core;

public sealed record RuntimeDetection(string? Executable, string? Version, string? Error);

public interface IRuntimeDetector
{
    Task<RuntimeDetection> DetectAsync(RuntimeRequirement requirement, CancellationToken cancellationToken = default);
}

public sealed class RuntimeDetector : IRuntimeDetector
{
    public Task<RuntimeDetection> DetectAsync(RuntimeRequirement requirement, CancellationToken cancellationToken = default)
    {
        var path = Environment.GetEnvironmentVariable("PATH");
        return requirement.Runtime switch
        {
            "java" => DetectJavaAsync(requirement.MinVersion, Environment.GetEnvironmentVariable("JAVA_HOME"), path, cancellationToken),
            "python" => DetectPythonAsync(requirement.MinVersion, path, cancellationToken),
            "node" => DetectNodeAsync(requirement.MinVersion, path, cancellationToken),
            _ => Task.FromResult(new RuntimeDetection(null, null, "Проверка этой среды выполнения пока недоступна."))
        };
    }

    internal static Task<RuntimeDetection> DetectJavaAsync(string minimum, string? javaHome, string? path,
        CancellationToken cancellationToken)
    {
        var home = javaHome?.Trim().Trim('"');
        var bin = !string.IsNullOrEmpty(home) && Path.IsPathFullyQualified(home) ? Path.Combine(home, "bin") : null;
        return DetectAsync("Java", minimum, "JAVA_HOME или PATH", FindExecutables(path, ["java"], bin),
            JavaVersion.TryParse, JavaVersion.TryReadBanner, ["-version"], RunnerProcess.RemoveJavaOptions, cancellationToken);
    }

    internal static Task<RuntimeDetection> DetectPythonAsync(string minimum, string? path, CancellationToken cancellationToken)
    {
        return DetectAsync("Python", minimum, "PATH", FindExecutables(path, ["python3", "python"]).Where(path => !IsWindowsAlias(path)),
            PythonVersion.TryParse, PythonVersion.TryReadBanner, ["-E", "-S", "--version"], null, cancellationToken);
    }

    internal static Task<RuntimeDetection> DetectNodeAsync(string minimum, string? path, CancellationToken cancellationToken)
    {
        return DetectAsync("Node.js", minimum, "PATH", FindExecutables(path, ["node"]).Where(file => !IsWindowsAlias(file)),
            NodeVersion.TryParse, NodeVersion.TryReadBanner, ["--version"], NodeRunner.ConfigureHost, cancellationToken);
    }

    private delegate bool ParseVersion(string text, out RuntimeVersion version);

    private static async Task<RuntimeDetection> DetectAsync(string name, string minimum, string settings, IEnumerable<string> candidates,
        ParseVersion parseMinimum, ParseVersion readBanner, string[] arguments, Action<ProcessStartInfo>? configure,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!parseMinimum(minimum, out var required))
            return new(null, null, $"В манифесте указана некорректная минимальная версия {name}.");

        RuntimeVersion? best = null;
        var found = false;
        foreach (var executable in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            found = true;
            var detected = await ProbeAsync(executable, arguments, configure, readBanner, cancellationToken);
            if (detected is null)
                continue;
            if (detected.Value.CompareTo(required) >= 0)
                return new(executable, detected.Value.Label, null);
            if (best is null || detected.Value.CompareTo(best.Value) > 0)
                best = detected;
        }

        return best is { } older
            ? new(null, older.Label, $"Найдена версия {name} {older.Label}. Требуется {name} {minimum} или новее. Обновите среду и проверьте {settings}.")
            : found
                ? new(null, null, $"Не удалось определить версию {name}. Проверьте установку {name} {minimum} или новее и настройки {settings}.")
                : new(null, null, $"{name} не найдена. Установите {name} {minimum} или новее и проверьте {settings}.");
    }

    internal static IEnumerable<string> FindExecutables(string? path, string[] names, string? preferred = null)
    {
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var candidates = new HashSet<string>(comparer);
        var directories = (path ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(directory => directory.Trim().Trim('"'));
        if (preferred is not null)
            directories = directories.Prepend(preferred);

        foreach (var directory in directories)
        {
            if (string.IsNullOrEmpty(directory) || !Path.IsPathFullyQualified(directory))
                continue;

            foreach (var name in names)
            {
                var executable = Path.Combine(directory, OperatingSystem.IsWindows() ? name + ".exe" : name);
                if (File.Exists(executable) && candidates.Add(executable))
                    yield return executable;
            }
        }
    }

    internal static bool IsWindowsAlias(string executable)
    {
        if (!OperatingSystem.IsWindows())
            return false;

        // A standard Store alias can open an installation prompt instead of reporting a Python version.
        var aliases = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps");
        return string.Equals(Path.GetDirectoryName(Path.GetFullPath(executable)), aliases, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<RuntimeVersion?> ProbeAsync(string executable, string[] arguments,
        Action<ProcessStartInfo>? configure, ParseVersion parse, CancellationToken cancellationToken)
    {
        var output = await ProbeOutputAsync(executable, arguments, configure, cancellationToken);
        if (output is not null && (parse(output.Stderr, out var version) || parse(output.Stdout, out version)))
            return version;
        return null;
    }

    internal static async Task<RunOutput?> ProbeOutputAsync(string executable, string[] arguments,
        Action<ProcessStartInfo>? configure, CancellationToken cancellationToken, int maxOutput = 4096)
    {
        var start = RunnerProcess.Create(executable, AppContext.BaseDirectory);
        configure?.Invoke(start);
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);

        using var process = new Process { StartInfo = start };
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(4));
        var started = false;
        try
        {
            started = process.Start();
            if (!started)
                return null;

            var stdout = ReadVersionOutputAsync(process.StandardOutput, maxOutput, timeout.Token);
            var stderr = ReadVersionOutputAsync(process.StandardError, maxOutput, timeout.Token);
            await Task.WhenAll(stdout, stderr, process.WaitForExitAsync(timeout.Token)).WaitAsync(timeout.Token);
            if (process.ExitCode == 0)
                return new(await stdout, await stderr);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { }
        catch (Exception exception) when (exception is IOException or Win32Exception or InvalidOperationException
            or UnauthorizedAccessException) { }
        finally
        {
            timeout.Cancel();
            if (started)
            {
                try
                {
                    if (!process.HasExited)
                        process.Kill(entireProcessTree: true);
                }
                catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or AggregateException) { }
            }
        }

        return null;
    }


    private static async Task<string> ReadVersionOutputAsync(StreamReader reader, int maxOutput, CancellationToken cancellationToken)
    {
        var output = new StringBuilder();
        var buffer = new char[512];
        try
        {
            int read;
            while ((read = await reader.ReadAsync(buffer.AsMemory(), cancellationToken)) != 0)
            {
                var store = Math.Min(read, maxOutput - output.Length);
                if (store > 0)
                    output.Append(buffer, 0, store);
            }
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException) { }
        return output.ToString();
    }
}

internal readonly record struct RuntimeVersion(Version Number, bool PreRelease, string Label) : IComparable<RuntimeVersion>
{
    public int CompareTo(RuntimeVersion other)
    {
        var number = Number.CompareTo(other.Number);
        return number == 0 ? other.PreRelease.CompareTo(PreRelease) : number;
    }

}

internal static partial class JavaVersion
{
    public static bool TryReadBanner(string output, out RuntimeVersion version)
    {
        var match = Banner().Match(output);
        return TryParse(match.Groups["version"].Value, out version);
    }

    public static bool TryParse(string text, out RuntimeVersion version)
    {
        version = default;
        var match = VersionPattern().Match(text);
        if (!match.Success)
            return false;

        var number = match.Groups["number"].Value;
        // Old launchers report 1.8.0_202 for Java 8 update 202.
        if (number.StartsWith("1.", StringComparison.Ordinal))
            number = number[2..].Replace('_', '.');

        var parts = number.Split('.');
        if (parts.Length > 4)
            return false;
        Span<int> values = stackalloc int[4];
        values.Clear();
        for (var index = 0; index < parts.Length; index++)
        {
            if (!int.TryParse(parts[index], out values[index]))
                return false;
        }

        if (values[0] == 0)
            return false;
        version = new(new Version(values[0], values[1], values[2], values[3]), match.Groups["pre"].Success, text);
        return true;
    }

    [GeneratedRegex(@"(?m)^[ \t]*(?:openjdk|java) version ""(?<version>[^""\r\n]{1,100})""", RegexOptions.CultureInvariant)]
    private static partial Regex Banner();

    [GeneratedRegex(@"\A(?<number>[0-9]+(?:\.[0-9]+){0,3}(?:_[0-9]+)?)(?:-(?<pre>[A-Za-z0-9]+))?(?:\+(?:[0-9]+(?:-[A-Za-z0-9.-]+)?|-[A-Za-z0-9.-]+))?\z", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex VersionPattern();
}
