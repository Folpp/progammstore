using Avalonia.Threading;
using Client.Core;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Shared.Contracts;

namespace ProgramHub.Desktop;

public partial class ProcessesViewModel(IRunningProgramManager manager) : ObservableObject, IDisposable
{
    private DispatcherTimer? timer;
    private Guid owner;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRuns))]
    private IReadOnlyList<ProcessRow> runs = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection), nameof(CanStop))]
    private ProcessRow? selected;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStop))]
    private bool stopping;

    [ObservableProperty] private string stdout = "";
    [ObservableProperty] private string stderr = "";
    [ObservableProperty] private string? error;

    public bool HasRuns => Runs.Count != 0;
    public bool HasSelection => Selected is not null;
    public bool CanStop => Selected?.Run.Running == true && !Stopping;

    public void Open(Guid ownerId, Guid? selectedId = null)
    {
        owner = ownerId;
        Error = null;
        Refresh(selectedId);
        timer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        if (!timer.IsEnabled)
        {
            timer.Tick += OnTick;
            timer.Start();
        }
    }

    private void OnTick(object? sender, EventArgs args) => Refresh();

    private void Refresh(Guid? selectedId = null)
    {
        var selection = selectedId ?? Selected?.Run.Id;
        var snapshots = manager.List(owner);
        if (!snapshots.SequenceEqual(Runs.Select(row => row.Run)))
            Runs = snapshots.Select(run => new ProcessRow(run)).ToArray();
        Selected = Runs.FirstOrDefault(row => row.Run.Id == selection) ?? Runs.FirstOrDefault();
        ReadOutput();
    }

    partial void OnSelectedChanged(ProcessRow? value) => ReadOutput();

    private void ReadOutput()
    {
        var result = Selected is { } row ? manager.ReadOutput(owner, row.Run.Id) : null;
        Stdout = result?.Stdout ?? "";
        Stderr = result?.Stderr ?? "";
    }

    [RelayCommand]
    private async Task StopAsync()
    {
        if (!CanStop || Selected is not { } row)
            return;

        Stopping = true;
        Error = null;
        var accountId = owner;
        try { await Task.Run(() => manager.Stop(accountId, row.Run.Id)); }
        catch (LaunchException exception) { Error = exception.Message; }
        finally
        {
            Stopping = false;
            if (timer?.IsEnabled == true)
                Refresh();
        }
    }

    public void Close()
    {
        if (timer is null)
            return;
        timer.Stop();
        timer.Tick -= OnTick;
    }

    public void Dispose() => Close();

    public sealed record ProcessRow(RunSnapshot Run)
    {
        public string Name => $"{Run.Title} · v{Run.Version} · PID {Run.ProcessId}";
        public string Status => Run.Running ? "Работает" : Run.ExitCode is int code ? $"Завершён · код {code}" : "Завершён";
    }
}
