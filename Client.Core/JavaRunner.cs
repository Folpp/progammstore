using System.Diagnostics;
using Shared.Contracts;

namespace Client.Core;

public sealed class JavaRunner(IHostPlatform host, IRuntimeDetector runtimes) : IProgramRunner
{
    public ProgramType Type => ProgramType.Java;

    public async Task<RunnerCompatibility> CheckAsync(LaunchTarget target, CancellationToken cancellationToken = default)
    {
        if (!target.Platforms.Contains(host.RuntimeId, StringComparer.Ordinal))
            return new($"Манифест не включает текущую платформу {host.RuntimeId}.");
        if (target.Requirements is not { Runtime: "java" } requirement)
            return new("В манифесте отсутствует минимальная версия Java.");

        var result = await runtimes.DetectAsync(requirement, cancellationToken);
        return new(result.Error, result.Executable,
            result.Executable is null ? null : $"Java {result.Version} подходит. Требуется Java {requirement.MinVersion} или новее.");
    }

    public ProcessStartInfo Prepare(ProgramManifest manifest, string directory, RunnerCompatibility compatibility)
    {
        if (compatibility.RuntimeExecutable is not { } executable || !Path.IsPathFullyQualified(executable))
            throw new LaunchException("Проверьте установленную Java перед запуском.");
        var jar = RunnerProcess.EntryPoint(directory, manifest.EntryPoint, ".jar");
        var start = RunnerProcess.Create(executable, directory);
        RunnerProcess.RemoveJavaOptions(start);
        start.ArgumentList.Add("-jar");
        start.ArgumentList.Add(jar);
        foreach (var argument in manifest.Args)
            start.ArgumentList.Add(argument);
        return start;
    }
}
