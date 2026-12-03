using System.Diagnostics;
using Shared.Contracts;

namespace Client.Core;

public sealed class PythonRunner(IHostPlatform host, IRuntimeDetector runtimes) : IProgramRunner
{
    public ProgramType Type => ProgramType.Python;

    public async Task<RunnerCompatibility> CheckAsync(LaunchTarget target, CancellationToken cancellationToken = default)
    {
        if (!target.Platforms.Contains(host.RuntimeId, StringComparer.Ordinal))
            return new($"Манифест не включает текущую платформу {host.RuntimeId}.");
        if (target.Requirements is not { Runtime: "python" } requirement)
            return new("В манифесте отсутствует минимальная версия Python.");

        var result = await runtimes.DetectAsync(requirement, cancellationToken);
        return new(result.Error, result.Executable,
            result.Executable is null ? null : $"Python {result.Version} подходит. Требуется Python {requirement.MinVersion} или новее.");
    }

    public ProcessStartInfo Prepare(ProgramManifest manifest, string directory, RunnerCompatibility compatibility)
    {
        if (compatibility.RuntimeExecutable is not { } executable || !Path.IsPathFullyQualified(executable))
            throw new LaunchException("Проверьте установленный Python перед запуском.");

        var script = RunnerProcess.EntryPoint(directory, manifest.EntryPoint, ".py");
        var start = RunnerProcess.Create(executable, directory);
        start.ArgumentList.Add("-E");
        start.ArgumentList.Add("-u");
        start.ArgumentList.Add("--");
        start.ArgumentList.Add(script);
        foreach (var argument in manifest.Args)
            start.ArgumentList.Add(argument);
        return start;
    }
}
