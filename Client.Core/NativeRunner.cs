using System.Diagnostics;
using System.Reflection.PortableExecutable;
using Shared.Contracts;

namespace Client.Core;

public sealed class NativeRunner(IHostPlatform host) : IProgramRunner
{
    public ProgramType Type => ProgramType.Native;

    public Task<RunnerCompatibility> CheckAsync(LaunchTarget target, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var error = MachineForHost() is null
            ? "В этой версии native-запуск поддерживается на Windows x64, x86 и ARM64."
            : !target.Platforms.Contains(host.RuntimeId, StringComparer.Ordinal)
                ? $"Манифест не включает текущую платформу {host.RuntimeId}."
                : null;
        return Task.FromResult(new RunnerCompatibility(error));
    }

    public ProcessStartInfo Prepare(ProgramManifest manifest, string directory, RunnerCompatibility compatibility)
    {
        var executable = RunnerProcess.EntryPoint(directory, manifest.EntryPoint, ".exe");
        try
        {
            using var stream = File.OpenRead(executable);
            using var pe = new PEReader(stream);
            var headers = pe.PEHeaders;
            var characteristics = headers.CoffHeader.Characteristics;
            if (headers.PEHeader is null || !characteristics.HasFlag(Characteristics.ExecutableImage)
                || characteristics.HasFlag(Characteristics.Dll))
                throw new LaunchException("Точка входа не является исполняемым файлом Windows.");
            if (headers.CoffHeader.Machine != MachineForHost())
                throw new LaunchException($"Архитектура .exe не совпадает с текущей платформой {host.RuntimeId}.");
        }
        catch (BadImageFormatException)
        {
            throw new LaunchException("Не удалось прочитать заголовок исполняемого файла Windows.");
        }

        var start = RunnerProcess.Create(executable, Path.GetFullPath(directory));
        foreach (var argument in manifest.Args)
            start.ArgumentList.Add(argument);
        return start;
    }

    private Machine? MachineForHost() => host.RuntimeId switch
    {
        "win-x64" => Machine.Amd64,
        "win-x86" => Machine.I386,
        "win-arm64" => Machine.Arm64,
        _ => null
    };
}
