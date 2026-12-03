using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using Shared.Contracts;

namespace Client.Core;

public sealed class RunningProgramManager(TimeProvider clock) : IRunningProgramManager, IDisposable
{
    private const int MaxActive = 12;
    private const int MaxRetained = 24;
    private readonly object sync = new();
    private readonly List<Run> runs = [];
    private bool disposed;

    public RunSnapshot Start(Guid ownerId, LaunchTarget target, ProcessStartInfo startInfo, ICachedPackage package, bool stopProcessTree = true)
    {
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (runs.Count(run => run.Snapshot().Running) >= MaxActive)
                throw new LaunchException("Остановите одну из запущенных программ и попробуйте снова.");

            while (runs.Count >= MaxRetained)
            {
                var old = runs.FindIndex(run => !run.Snapshot().Running);
                if (old < 0)
                    break;
                runs.RemoveAt(old);
            }

            var process = new Process { StartInfo = startInfo };
            try
            {
                if (!process.Start())
                    throw new LaunchException("Windows не запустила программу.");
            }
            catch (Exception exception)
            {
                process.Dispose();
                if (exception is Win32Exception error)
                    throw new LaunchException($"Windows не запустила программу: {error.Message}");
                throw;
            }

            var snapshot = new RunSnapshot(Guid.NewGuid(), target.Title, target.Version, process.Id, clock.GetUtcNow(), true, null);
            var run = new Run(ownerId, process, package, snapshot, stopProcessTree);
            runs.Add(run);
            run.Completion = Task.Run(run.ObserveAsync);
            return snapshot;
        }
    }

    public IReadOnlyList<RunSnapshot> List(Guid ownerId)
    {
        lock (sync)
            return runs.Where(run => run.OwnerId == ownerId).Select(run => run.Snapshot()).Reverse().ToArray();
    }

    public RunOutput? ReadOutput(Guid ownerId, Guid runId) => Find(ownerId, runId)?.ReadOutput();

    public void Stop(Guid ownerId, Guid runId) => Find(ownerId, runId)?.Stop();

    private Run? Find(Guid ownerId, Guid runId)
    {
        lock (sync)
            return runs.Find(run => run.OwnerId == ownerId && run.Id == runId);
    }

    public void Dispose()
    {
        Run[] remaining;
        lock (sync)
        {
            if (disposed)
                return;
            disposed = true;
            remaining = runs.ToArray();
        }

        foreach (var run in remaining)
        {
            try { run.Stop(); }
            catch (LaunchException) { }
        }
        Task.WhenAll(remaining.Select(run => run.Completion)).Wait(TimeSpan.FromSeconds(4));
    }

    private sealed class Run(Guid ownerId, Process process, ICachedPackage package, RunSnapshot initial, bool stopProcessTree)
    {
        // Read chunks so output without line breaks stays bounded as well.
        private const int MaxChars = 32_768;
        private readonly object sync = new();
        private readonly StringBuilder stdout = new();
        private readonly StringBuilder stderr = new();
        private RunSnapshot snapshot = initial;

        public Guid OwnerId => ownerId;
        public Guid Id { get; } = initial.Id;
        public Task Completion { get; set; } = Task.CompletedTask;

        public RunSnapshot Snapshot()
        {
            lock (sync)
                return snapshot;
        }

        public RunOutput ReadOutput()
        {
            lock (sync)
                return new(stdout.ToString(), stderr.ToString());
        }

        public void Stop()
        {
            lock (sync)
            {
                if (!snapshot.Running)
                    return;
                try
                {
                    if (!process.HasExited)
                        process.Kill(entireProcessTree: stopProcessTree);
                }
                catch (InvalidOperationException) when (process.HasExited) { }
                catch (Exception error) when (error is Win32Exception or InvalidOperationException or AggregateException)
                {
                    throw new LaunchException("Не удалось остановить процесс или часть его дочерних процессов.");
                }
            }
        }

        public async Task ObserveAsync()
        {
            using var drain = new CancellationTokenSource();
            int? exitCode = null;
            try
            {
                var output = Task.WhenAll(PumpAsync(process.StandardOutput, stdout, drain.Token),
                    PumpAsync(process.StandardError, stderr, drain.Token));
                await process.WaitForExitAsync();
                exitCode = process.ExitCode;

                // A descendant can inherit the pipe after the entry process exits.
                try { await output.WaitAsync(TimeSpan.FromSeconds(2)); }
                catch (TimeoutException) { drain.Cancel(); }
            }
            catch (Exception exception) when (exception is InvalidOperationException or Win32Exception or IOException)
            {
                Append(stderr, "\nНе удалось получить состояние процесса.\n");
            }
            finally
            {
                lock (sync)
                {
                    snapshot = snapshot with { Running = false, ExitCode = exitCode };
                    process.Dispose();
                }
                package.Dispose();
            }
        }

        private async Task PumpAsync(StreamReader stream, StringBuilder destination, CancellationToken cancellationToken)
        {
            var buffer = new char[2048];
            try
            {
                int read;
                while ((read = await stream.ReadAsync(buffer.AsMemory(), cancellationToken)) > 0)
                    Append(destination, buffer.AsSpan(0, read));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
            catch (IOException) { }
            catch (ObjectDisposedException) { }
        }

        private void Append(StringBuilder destination, ReadOnlySpan<char> text)
        {
            lock (sync)
            {
                destination.Append(text);
                if (destination.Length > MaxChars)
                    destination.Remove(0, destination.Length - MaxChars);
            }
        }
    }
}
