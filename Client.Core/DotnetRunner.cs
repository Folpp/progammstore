using System.Diagnostics;
using System.Security.Cryptography;
using Shared.Contracts;

namespace Client.Core;

public sealed class DotnetRunner(IHostPlatform host, IDotnetRuntimeDetector runtimes, ILaunchRepository repository,
    IPackageValidator packages) : IProgramRunner
{
    public ProgramType Type => ProgramType.Dotnet;

    public async Task<RunnerCompatibility> CheckAsync(LaunchTarget target, CancellationToken cancellationToken = default)
    {
        if (!target.Platforms.Contains(host.RuntimeId, StringComparer.Ordinal))
            return new($"Манифест не включает текущую платформу {host.RuntimeId}.");
        if (target.Requirements is not { Runtime: "dotnet" } requirement ||
            !DotnetConfiguration.TryVersion(requirement.MinVersion, out var minimum))
            return new("Укажите минимальную версию .NET в manifest.json.");
        if (target.EntryPoint is not { } entryPoint)
            return new("В сохранённой версии отсутствует точка входа .NET.");

        IReadOnlyList<DotnetFramework> frameworks;
        string configHash;
        try
        {
            await using var archive = await repository.OpenArchiveAsync(target, cancellationToken);
            var filename = DotnetConfiguration.FileName(entryPoint);
            var config = await packages.ReadSmallFileAsync(archive, filename, cancellationToken);
            if (config is null)
                return new($"Добавьте {filename} рядом с DLL. Его создаёт dotnet publish --self-contained false.");
            frameworks = DotnetConfiguration.Read(config);
            configHash = Convert.ToHexString(SHA256.HashData(config));
        }
        catch (PublicationException error) { return new(error.Message); }
        catch (LaunchException error) { return new(error.Message); }

        string? reason = null;
        await foreach (var installation in runtimes.FindAsync(host.RuntimeId, cancellationToken))
        {
            var (error, selected) = Assess(frameworks, minimum, installation.Frameworks);
            if (error is null)
                return new(null, installation.Executable, $"Подходит .NET {selected}.", configHash);
            reason ??= error;
        }

        return new(reason ?? $"Установите .NET Runtime {requirement.MinVersion} или новее для {host.RuntimeId} и проверьте PATH.");
    }

    internal static (string? Error, Version? Core) Assess(IReadOnlyList<DotnetFramework> frameworks,
        Version minimum, IReadOnlyDictionary<string, IReadOnlyList<Version>> installed)
    {
        Version? core = null;
        Version? dependent = null;
        foreach (var framework in frameworks)
        {
            var selected = DotnetConfiguration.SelectVersion(framework, installed.GetValueOrDefault(framework.Name) ?? []);
            if (selected is null)
                return ($"Установите {framework.Name} {framework.Version}, совместимый с политикой {framework.Policy}.", null);
            if (framework.Name == DotnetConfiguration.Core)
                core = selected;
            else if (framework.Name is "Microsoft.WindowsDesktop.App" or "Microsoft.AspNetCore.App")
            {
                if (dependent is not null && (dependent.Major != selected.Major || dependent.Minor != selected.Minor))
                    return ("Общие среды из .runtimeconfig.json требуют разные семейства Microsoft.NETCore.App.", null);
                dependent = dependent is null || selected > dependent ? selected : dependent;
            }
        }

        // These platform frameworks depend on a matching .NET base runtime family.
        if (dependent is not null)
        {
            var corePolicy = frameworks.FirstOrDefault(x => x.Name == DotnetConfiguration.Core);
            var inherited = new DotnetFramework(DotnetConfiguration.Core, dependent, DotnetRollForward.LatestPatch);
            var versions = installed.GetValueOrDefault(DotnetConfiguration.Core) ?? [];
            var compatible = corePolicy is null ? versions : versions.Where(version =>
                DotnetConfiguration.SelectVersion(corePolicy, [version]) is not null);
            core = DotnetConfiguration.SelectVersion(inherited, compatible);
        }

        if (core is null || core < minimum)
            return ($"Требуется .NET {minimum} или новее по manifest.json. Проверьте установленный Microsoft.NETCore.App и rollForward в .runtimeconfig.json.", null);
        return (null, core);
    }

    public ProcessStartInfo Prepare(ProgramManifest manifest, string directory, RunnerCompatibility compatibility)
    {
        if (compatibility.RuntimeExecutable is not { } executable || !Path.IsPathFullyQualified(executable))
            throw new LaunchException("Проверьте установленный .NET перед запуском.");
        var assembly = RunnerProcess.EntryPoint(directory, manifest.EntryPoint, ".dll");
        var config = RunnerProcess.EntryPoint(directory, DotnetConfiguration.FileName(manifest.EntryPoint), ".json");
        using var stream = File.OpenRead(config);
        if (stream.Length > DotnetConfiguration.MaxBytes ||
            Convert.ToHexString(SHA256.HashData(stream)) != compatibility.ConfigurationHash)
            throw new LaunchException("Проверенный .runtimeconfig.json отличается от файла в кэше.");

        var start = RunnerProcess.Create(executable, directory);
        DotnetRuntimeDetector.ConfigureHost(start);
        start.ArgumentList.Add("exec");
        start.ArgumentList.Add("--runtimeconfig");
        start.ArgumentList.Add(config);
        start.ArgumentList.Add(assembly);
        foreach (var argument in manifest.Args)
            start.ArgumentList.Add(argument);
        return start;
    }
}
