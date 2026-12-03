using System.Diagnostics;
using Shared.Contracts;

namespace Client.Core;

public sealed class WebRunner(IHostPlatform host, string executable, string? managedEntry = null) : IProgramRunner
{
    public const string WorkerArgument = "--web-worker";
    public ProgramType Type => ProgramType.Web;
    public bool StopProcessTree => false;

    public Task<RunnerCompatibility> CheckAsync(LaunchTarget target, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(target.Platforms.Contains(host.RuntimeId, StringComparer.Ordinal)
            ? new RunnerCompatibility(null, Message: "Откроется в браузере по умолчанию через локальный HTTP-хост.")
            : new RunnerCompatibility($"Манифест не включает текущую платформу {host.RuntimeId}."));
    }

    public ProcessStartInfo Prepare(ProgramManifest manifest, string directory, RunnerCompatibility compatibility)
    {
        if (Path.GetFileName(manifest.EntryPoint) != "index.html")
            throw new LaunchException("Веб-программе нужен index.html в качестве точки входа.");
        _ = RunnerProcess.EntryPoint(directory, manifest.EntryPoint, ".html");
        var start = RunnerProcess.Create(executable, directory);
        start.RedirectStandardInput = true;
        start.StandardOutputEncoding = System.Text.Encoding.UTF8;
        start.StandardErrorEncoding = System.Text.Encoding.UTF8;
        if (managedEntry is not null)
            start.ArgumentList.Add(managedEntry);
        start.ArgumentList.Add(WorkerArgument);
        start.ArgumentList.Add(directory);
        start.ArgumentList.Add(manifest.EntryPoint);
        return start;
    }

    public static string? ResolveAsset(string root, string relative)
    {
        if (!PackagePath.IsValid(relative))
            return null;

        var directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var target = Path.GetFullPath(Path.Combine(directory, relative));
        if (!target.StartsWith(directory + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            return null;

        try
        {
            if (File.GetAttributes(directory).HasFlag(FileAttributes.ReparsePoint))
                return null;
            var current = directory;
            foreach (var segment in relative.Split('/'))
            {
                current = Path.Combine(current, segment);
                if (File.GetAttributes(current).HasFlag(FileAttributes.ReparsePoint))
                    return null;
            }
            return File.Exists(target) ? target : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
