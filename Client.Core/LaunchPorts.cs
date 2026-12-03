using System.Diagnostics;
using Shared.Contracts;

namespace Client.Core;

public interface ILaunchRepository
{
    Task<LaunchTarget?> GetTargetAsync(Guid programId, CancellationToken cancellationToken);
    Task<Stream> OpenArchiveAsync(LaunchTarget target, CancellationToken cancellationToken);
    Task<bool> HasConsentAsync(Guid ownerId, string sha256, CancellationToken cancellationToken);
    Task RecordLaunchAsync(Guid ownerId, LaunchTarget target, CancellationToken cancellationToken, Guid? eventId = null);
}

public interface IHostPlatform
{
    string RuntimeId { get; }
}

public sealed record RunnerCompatibility(string? Error, string? RuntimeExecutable = null, string? Message = null, string? ConfigurationHash = null);

public interface IProgramRunner
{
    ProgramType Type { get; }
    bool StopProcessTree => true;
    Task<RunnerCompatibility> CheckAsync(LaunchTarget target, CancellationToken cancellationToken = default);
    ProcessStartInfo Prepare(ProgramManifest manifest, string directory, RunnerCompatibility compatibility);
}

public interface IProgramRunnerFactory
{
    IProgramRunner? Find(ProgramType type);
}

public interface IProgramCache
{
    Task<ICachedPackage> PrepareAsync(Stream archive, string sha256, CancellationToken cancellationToken);
}

public interface ICachedPackage : IDisposable
{
    string DirectoryPath { get; }
    PackageInfo Info { get; }
}

public interface IRunningProgramManager
{
    RunSnapshot Start(Guid ownerId, LaunchTarget target, ProcessStartInfo startInfo, ICachedPackage package, bool stopProcessTree = true);
    IReadOnlyList<RunSnapshot> List(Guid ownerId);
    RunOutput? ReadOutput(Guid ownerId, Guid runId);
    void Stop(Guid ownerId, Guid runId);
}

public interface IProgramLaunchService
{
    Task<LaunchAvailability> InspectAsync(Guid programId, CancellationToken cancellationToken = default);
    Task<LaunchResult> LaunchAsync(LaunchTarget expected, bool consentGranted, CancellationToken cancellationToken = default);
}

public interface IProgramDownloadService
{
    Task DownloadCurrentAsync(Guid programId, Stream destination, CancellationToken cancellationToken = default);
}

public sealed class LaunchException(string message) : Exception(message);
