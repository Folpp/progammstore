using System.Data.Common;
using Shared.Contracts;

namespace Client.Core;

public sealed class ProgramRunnerFactory(IEnumerable<IProgramRunner> runners) : IProgramRunnerFactory
{
    private readonly Dictionary<ProgramType, IProgramRunner> byType = runners.ToDictionary(runner => runner.Type);
    public IProgramRunner? Find(ProgramType type) => byType.GetValueOrDefault(type);
}

public sealed class ProgramLaunchService(IAuthService auth, ILaunchRepository repository, IProgramRunnerFactory runners,
    IProgramCache cache, IRunningProgramManager processes) : IProgramLaunchService
{
    public async Task<LaunchAvailability> InspectAsync(Guid programId, CancellationToken cancellationToken = default) =>
        (await AssessAsync(programId, cancellationToken)).Availability;

    private async Task<(LaunchAvailability Availability, RunnerCompatibility? Compatibility)> AssessAsync(
        Guid programId, CancellationToken cancellationToken)
    {
        if (auth.CurrentAccount is not { } account)
            return (new(null, "Войдите в аккаунт, чтобы запускать программы."), null);

        var target = await repository.GetTargetAsync(programId, cancellationToken);
        if (target is null)
            return (new(null, "Для этой программы нет опубликованного ZIP-пакета."), null);
        var runner = runners.Find(target.Type);
        if (runner is null)
            return (new(null, "Запуск этого типа программ будет доступен на следующем этапе."), null);
        var compatibility = await runner.CheckAsync(target, cancellationToken);
        if (compatibility.Error is { } error)
            return (new(null, error), null);

        var consent = !await repository.HasConsentAsync(account.Id, target.Sha256, cancellationToken);
        return (new(target, compatibility.Message ?? "Эта версия подходит для текущей платформы по данным манифеста.", consent),
            compatibility);
    }

    public async Task<LaunchResult> LaunchAsync(LaunchTarget expected, bool consentGranted, CancellationToken cancellationToken = default)
    {
        var owner = await RequireSessionAsync(cancellationToken);
        var (availability, compatibility) = await AssessAsync(expected.ProgramId, cancellationToken);
        var target = availability.Target;
        if (target is null)
            throw new LaunchException(availability.Message);
        if (target.VersionId != expected.VersionId || target.Sha256 != expected.Sha256)
            throw new LaunchException("Версия изменилась. Откройте карточку заново.");
        if (availability.RequiresConsent && !consentGranted)
            throw new LaunchException("Подтвердите запуск этой версии.");

        ICachedPackage package;
        await using (var archive = await repository.OpenArchiveAsync(target, cancellationToken))
            package = await cache.PrepareAsync(archive, target.Sha256, cancellationToken);
        RunSnapshot run;
        try
        {
            var info = package.Info;
            var runner = runners.Find(target.Type)!;
            if (info.Type != target.Type || info.Manifest.Version != target.Version
                || !info.Manifest.Platforms.SequenceEqual(target.Platforms, StringComparer.Ordinal)
                || info.Manifest.Requirements != target.Requirements
                || target.EntryPoint is not null && info.Manifest.EntryPoint != target.EntryPoint)
                throw new LaunchException("Манифест в архиве не соответствует выбранной версии или текущей платформе.");

            var startInfo = runner.Prepare(info.Manifest, package.DirectoryPath, compatibility!);
            if (await RequireSessionAsync(cancellationToken) != owner)
                throw new LaunchException("Аккаунт изменился. Откройте карточку заново.");
            cancellationToken.ThrowIfCancellationRequested();
            run = processes.Start(owner, target, startInfo, package, runner.StopProcessTree);
        }
        catch
        {
            package.Dispose();
            throw;
        }

        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            await repository.RecordLaunchAsync(owner, target, timeout.Token, run.Id);
            return new(run.Id);
        }
        catch (Exception exception) when (exception is DbException or IOException or OperationCanceledException || exception.InnerException is DbException)
        {
            return new(run.Id, "Программа запущена. Не удалось сохранить счётчик запуска или согласие.");
        }
    }

    private async Task<Guid> RequireSessionAsync(CancellationToken cancellationToken)
    {
        if (auth.CurrentAccount is { } current && (await auth.RestoreAsync(cancellationToken)).Account?.Id == current.Id)
            return current.Id;
        throw new LaunchException("Сессия истекла. Войдите в аккаунт заново.");
    }
}
