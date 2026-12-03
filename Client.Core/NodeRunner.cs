using System.Diagnostics;
using System.Text;
using Shared.Contracts;

namespace Client.Core;

public sealed class NodeRunner(IHostPlatform host, IRuntimeDetector runtimes) : IProgramRunner
{
    public ProgramType Type => ProgramType.Node;

    public async Task<RunnerCompatibility> CheckAsync(LaunchTarget target, CancellationToken cancellationToken = default)
    {
        if (!target.Platforms.Contains(host.RuntimeId, StringComparer.Ordinal))
            return new($"Манифест не включает текущую платформу {host.RuntimeId}.");
        if (target.Requirements is not { Runtime: "node" } requirement)
            return new("В манифесте отсутствует минимальная версия Node.js.");

        var result = await runtimes.DetectAsync(requirement, cancellationToken);
        return new(result.Error, result.Executable,
            result.Executable is null ? null : $"Node.js {result.Version} подходит. Требуется Node.js {requirement.MinVersion} или новее.");
    }

    public ProcessStartInfo Prepare(ProgramManifest manifest, string directory, RunnerCompatibility compatibility)
    {
        if (compatibility.RuntimeExecutable is not { } executable || !Path.IsPathFullyQualified(executable))
            throw new LaunchException("Проверьте установленный Node.js перед запуском.");

        var script = RunnerProcess.EntryPoint(directory, manifest.EntryPoint, ".js");
        var start = RunnerProcess.Create(executable, directory);
        ConfigureHost(start);
        start.StandardOutputEncoding = Encoding.UTF8;
        start.StandardErrorEncoding = Encoding.UTF8;
        start.ArgumentList.Add(script);
        foreach (var argument in manifest.Args)
            start.ArgumentList.Add(argument);
        return start;
    }

    internal static void ConfigureHost(ProcessStartInfo start)
    {
        // Options inherited from the launcher can preload modules before the intended command.
        start.Environment.Remove("NODE_OPTIONS");
    }
}
