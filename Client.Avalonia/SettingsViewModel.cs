using System.Collections.ObjectModel;
using System.Data.Common;
using Client.Core;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Shared.Contracts;

namespace ProgramHub.Desktop;

public partial class SettingsViewModel : ObservableObject
{
    private readonly ICacheMaintenance cache;
    private readonly IRuntimeDetector runtime;
    private readonly IDotnetRuntimeDetector dotnet;
    private readonly Func<DesktopSettings, Task> apply;

    public SettingsViewModel(DesktopSettings initial, ICacheMaintenance cache, IRuntimeDetector runtime,
        IDotnetRuntimeDetector dotnet, IHostPlatform host, Func<DesktopSettings, Task> apply)
    {
        this.cache = cache;
        this.runtime = runtime;
        this.dotnet = dotnet;
        this.apply = apply;
        Platform = host.RuntimeId;
        SelectedTheme = Themes.Single(choice => choice.Value == initial.Theme);
        SelectedMode = Modes.Single(choice => choice.Value == initial.Mode);
        ServerAddress = initial.ServerAddress;

    }

    [ObservableProperty] private ThemeChoice? selectedTheme;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowAddress))]
    private ModeChoice? selectedMode;

    [ObservableProperty] private string serverAddress = "";
    [ObservableProperty] private string cacheSize = "";
    [ObservableProperty] private string? notice;
    [ObservableProperty] private string? error;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Ready))]
    private bool busy;

    public bool Ready => !Busy;
    public bool ShowAddress => SelectedMode?.Value == ConnectionMode.Server;
    public string Platform { get; }
    public ObservableCollection<string> Runtimes { get; } = [];
    public IReadOnlyList<ThemeChoice> Themes { get; } =
        [new(ThemeMode.System, "Системная"), new(ThemeMode.Light, "Светлая"), new(ThemeMode.Dark, "Тёмная")];
    public IReadOnlyList<ModeChoice> Modes { get; } = [new(ConnectionMode.Local, "Локальный"), new(ConnectionMode.Server, "Серверный")];

    [RelayCommand]
    private Task SaveAsync() => RunAsync(async () =>
    {
        if (SelectedMode is not { } mode || SelectedTheme is not { } theme)
            return;

        var input = ServerAddress ?? "";
        var valid = DesktopSettings.TryNormalizeAddress(input, out var address);
        if (!valid && mode.Value == ConnectionMode.Server)
        {
            Error = "Введите HTTPS-адрес. HTTP разрешён для localhost и loopback-адресов.";
            return;
        }

        await apply(new(theme.Value, mode.Value, address));

        ServerAddress = address;
        Notice = "Настройки сохранены.";
    });

    [RelayCommand]
    private Task RefreshRuntimesAsync() => RunAsync(async () =>
    {
        var detected = await Task.WhenAll(DescribeAsync("Java", "java"), DescribeAsync("Python", "python"),
            DescribeAsync("Node.js", "node"));
        var labels = detected.ToList();

        var hasDotnet = false;
        await foreach (var install in dotnet.FindAsync(Platform))
        {
            foreach (var (name, versions) in install.Frameworks.OrderBy(pair => pair.Key))
            {
                hasDotnet = true;
                labels.Add($"{name} · {string.Join(", ", versions.Distinct().OrderDescending())} · {install.Executable}");
            }
        }
        if (!hasDotnet)
            labels.Add(".NET Runtime · не найден");
        Runtimes.Clear();
        foreach (var label in labels)
            Runtimes.Add(label);
    });

    [RelayCommand]
    private Task MeasureCacheAsync() => RunAsync(async () => CacheSize = FormatSize((await Task.Run(cache.Measure)).Bytes));

    [RelayCommand]
    private Task ClearCacheAsync() => RunAsync(async () =>
    {
        var result = await Task.Run(cache.Clear);
        CacheSize = FormatSize(result.Bytes);
        Notice = result.Skipped > 0
            ? $"Удалено каталогов: {result.Removed}. Пропущено активных или недоступных: {result.Skipped}."
            : $"Удалено каталогов: {result.Removed}.";
    });

    private async Task<string> DescribeAsync(string name, string key)
    {
        var result = await runtime.DetectAsync(new RuntimeRequirement(key, "1"));
        return result.Executable is null ? $"{name} · не найден" : $"{name} {result.Version} · {result.Executable}";
    }

    private async Task RunAsync(Func<Task> action)
    {
        if (Busy)
            return;
        Busy = true;
        Error = Notice = null;
        try { await action(); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or DbException
            or System.Security.Cryptography.CryptographicException || exception.InnerException is DbException)
        {
            Error = "Операция недоступна. Проверьте доступ к локальным данным и попробуйте ещё раз.";
        }
        finally { Busy = false; }
    }

    private static string FormatSize(long bytes) =>
        bytes < 1024 ? $"{bytes} Б" : $"{bytes / (1024d * 1024):0.00} МиБ ({bytes:N0} Б)";

    public sealed record ThemeChoice(ThemeMode Value, string Label);
    public sealed record ModeChoice(ConnectionMode Value, string Label);
}
