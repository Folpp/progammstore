namespace Shared.Contracts;

public sealed record LaunchTarget(Guid ProgramId, Guid VersionId, string Title, string Version,
    ProgramType Type, IReadOnlyList<string> Platforms, string Sha256, RuntimeRequirement? Requirements = null, string? EntryPoint = null);

public sealed record LaunchAvailability(LaunchTarget? Target, string Message, bool RequiresConsent = false)
{
    public bool CanLaunch => Target is not null;
}

public sealed record LaunchResult(Guid RunId, string? Notice = null);

public sealed record RunSnapshot(Guid Id, string Title, string Version, int ProcessId,
    DateTimeOffset StartedAt, bool Running, int? ExitCode);

public sealed record RunOutput(string Stdout, string Stderr);
