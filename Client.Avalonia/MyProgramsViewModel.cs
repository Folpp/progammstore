using Client.Data.Remote;
using System.Data.Common;
using Avalonia.Platform.Storage;
using Client.Core;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Shared.Contracts;

namespace ProgramHub.Desktop;

public partial class MyProgramsViewModel(IPublicationService publications, IProgramService catalog) : ObservableObject, IDisposable
{
    private string? packagePath;
    private PackageInfo? package;
    private OwnedProgram? current;
    private byte[]? icon;
    private byte[][] screenshots = [];
    private bool mediaChanged;
    private CancellationTokenSource? activeUpload;

    [ObservableProperty] private IReadOnlyList<OwnedProgram> programs = [];
    [ObservableProperty] private IReadOnlyList<CategoryDto> categories = [];
    [ObservableProperty] private CategoryDto? category;
    [ObservableProperty] private string title = "";
    [ObservableProperty] private string description = "";
    [ObservableProperty] private string tags = "";
    [ObservableProperty] private string? executableName;
    [ObservableProperty] private string? packageDescription;
    [ObservableProperty] private string mediaDescription = "Иконка и скриншоты не выбраны";
    [ObservableProperty] private string? error;
    [ObservableProperty] private string? notice;
    [ObservableProperty] private string? progressLabel;
    [ObservableProperty] private double progressValue;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Ready))]
    private bool busy;

    [ObservableProperty] private bool uploading;
    [ObservableProperty] private bool determinateProgress;
    [ObservableProperty] private bool confirmingDelete;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowList), nameof(ShowMetadata), nameof(ShowPackage), nameof(Heading), nameof(SubmitLabel), nameof(CanDelete))]
    private EditorMode mode;

    public bool Ready => !Busy;
    public bool ShowList => Mode == EditorMode.List;
    public bool ShowMetadata => Mode is EditorMode.Publish or EditorMode.Edit;
    public bool ShowPackage => Mode is EditorMode.Publish or EditorMode.Version;
    public bool CanDelete => Mode == EditorMode.Edit;
    public string Heading => Mode switch
    {
        EditorMode.Publish => "Новая программа",
        EditorMode.Edit => "Редактирование программы",
        EditorMode.Version => "Новая версия",
        _ => "Мои программы"
    };
    public string SubmitLabel => Mode == EditorMode.Edit ? "Сохранить" : "Опубликовать";

    public Task OpenAsync() => RunAsync(async () =>
    {
        ResetEditor();
        Categories = await catalog.GetCategoriesAsync();
        Programs = await publications.ListMineAsync();
    });

    [RelayCommand]
    private void NewProgram()
    {
        ResetEditor();
        Mode = EditorMode.Publish;
    }

    [RelayCommand]
    private Task EditProgramAsync(OwnedProgram? program) => program is null ? Task.CompletedTask : RunAsync(async () =>
    {
        var detail = await catalog.GetAsync(program.Id)
            ?? throw new PublicationException("Программа не найдена.");
        ResetEditor();
        current = program;
        Title = program.Title;
        Description = program.Description;
        Tags = string.Join(", ", program.Tags);
        Category = Categories.FirstOrDefault(x => x.Id == program.CategoryId);
        icon = detail.Media?.Icon;
        screenshots = detail.Media?.Screenshots.ToArray() ?? [];
        DescribeMedia();
        Mode = EditorMode.Edit;
    });

    [RelayCommand]
    private void NewVersion(OwnedProgram? program)
    {
        if (program is null)
            return;
        ResetEditor();
        current = program;
        Title = program.Title;
        Mode = EditorMode.Version;
    }

    [RelayCommand] private void CancelEdit() => ResetEditor();
    [RelayCommand] private void RequestDelete() => ConfirmingDelete = true;
    [RelayCommand] private void CancelDelete() => ConfirmingDelete = false;
    [RelayCommand] private void CancelUpload() => activeUpload?.Cancel();

    [RelayCommand]
    private Task DeleteAsync() => !ConfirmingDelete || current is not { } selected ? Task.CompletedTask : RunAsync(async () =>
    {
        await publications.DeleteAsync(selected.Id);
        await FinishAsync("Программа удалена.");
    });

    public Task PickExecutableAsync(Func<Task<IStorageFile?>> pick) => RunAsync(async () =>
    {
        var file = await pick();
        if (file is null)
            return;
        DeletePackage();
        package = null;
        ExecutableName = PackageDescription = null;
        var keepFile = false;
        try
        {
            if (!file.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                throw new PublicationException("Выберите исполняемый файл с расширением .exe.");

            if (string.IsNullOrWhiteSpace(Title))
                Title = Path.GetFileNameWithoutExtension(file.Name);
            if (string.IsNullOrWhiteSpace(Description))
                Description = "Программа для Windows.";
            var version = Mode == EditorMode.Version && current is { } selected
                ? NextVersion(selected.CurrentVersion) : "1.0.0";

            await UploadAsync("Проверка .exe", async (progress, token) =>
            {
                await using var stream = await file.OpenReadAsync();
                var path = await NativeExePackageBuilder.BuildAsync(stream, file.Name, Title, Description, version, token);
                packagePath = path;
                try
                {
                    await using var generated = File.OpenRead(path);
                    var result = await Task.Run(() => publications.PreviewAsync(generated, progress, token), token);
                    package = result;
                    PackageDescription = $"Windows · {result.Manifest.Platforms[0]} · версия {result.Manifest.Version}";
                }
                catch
                {
                    DeletePackage();
                    throw;
                }

                ExecutableName = file.Name;
                keepFile = true;
            });
        }
        finally
        {
            if (!keepFile)
                file.Dispose();
        }
    });

    public Task PickIconAsync(Func<Task<byte[]?>> pick) => RunAsync(async () =>
    {
        if (await pick() is { } image)
        {
            icon = image;
            mediaChanged = true;
            DescribeMedia();
        }
    });

    public Task PickScreenshotsAsync(Func<Task<byte[][]?>> pick) => RunAsync(async () =>
    {
        if (await pick() is { } images)
        {
            screenshots = images;
            mediaChanged = true;
            DescribeMedia();
        }
    });

    [RelayCommand]
    private void ClearIcon()
    {
        icon = null;
        mediaChanged = true;
        DescribeMedia();
    }

    [RelayCommand]
    private void ClearScreenshots()
    {
        screenshots = [];
        mediaChanged = true;
        DescribeMedia();
    }

    [RelayCommand]
    private Task SubmitAsync() => RunAsync(async () =>
    {
        if (Mode == EditorMode.List || ConfirmingDelete)
            return;

        if (ShowMetadata && Category is null)
            throw new PublicationException("Выберите категорию программы.");

        var metadata = new ProgramMetadata(Title ?? "", Description ?? "", Category?.Id ?? 0,
            (Tags ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            mediaChanged ? new ProgramMedia(icon, screenshots) : null);

        if (Mode == EditorMode.Edit && current is { } edited)
        {
            await publications.UpdateAsync(edited.Id, metadata);
            await FinishAsync("Изменения сохранены.");
            return;
        }

        if (packagePath is not { } file || package is not { } chosen)
            throw new PublicationException("Выберите и проверьте файл .exe.");

        var target = Mode == EditorMode.Version ? current?.Id : null;
        await UploadAsync("Подготовка пакета", async (progress, token) =>
        {
            await using var stream = File.OpenRead(file);
            if (target is Guid id)
                await Task.Run(() => publications.AddVersionAsync(id, stream, chosen.Sha256, progress, token), token);
            else
                await Task.Run(() => publications.PublishAsync(stream, chosen.Sha256, metadata, progress, token), token);
        }, chosen.CompressedBytes);
        await FinishAsync(target is null ? "Программа опубликована." : "Новая версия опубликована.");
    });

    private async Task UploadAsync(string initialStage, Func<IProgress<UploadProgress>, CancellationToken, Task> action,
        long size = 0)
    {
        using var source = new CancellationTokenSource();
        activeUpload = source;
        ProgressLabel = initialStage;
        ProgressValue = 0;
        DeterminateProgress = size > 0;
        Uploading = true;
        var progress = new Progress<UploadProgress>(value =>
        {
            if (activeUpload != source)
                return;

            var copied = value.Stage == "Копирование ZIP" && size > 0;
            DeterminateProgress = copied;
            ProgressValue = copied ? Math.Min(100, 100d * value.BytesProcessed / size) : 0;
            ProgressLabel = value.BytesProcessed > 0
                ? $"{value.Stage} · {value.BytesProcessed / (1024d * 1024):0.0} МиБ"
                : value.Stage;
        });
        try { await action(progress, source.Token); }
        finally
        {
            activeUpload = null;
            Uploading = false;
        }
    }

    private async Task FinishAsync(string message)
    {
        ResetEditor();
        Notice = message;
        Programs = await publications.ListMineAsync();
    }

    private async Task RunAsync(Func<Task> action)
    {
        if (Busy)
            return;
        Busy = true;
        Error = Notice = null;
        try { await action(); }
        catch (RemoteApiException exception) { Error = exception.Message; }
        catch (PublicationException exception) { Error = exception.Message; }
        catch (InvalidDataException exception) { Error = exception.Message; }
        catch (OperationCanceledException) { Notice = "Операция отменена."; }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or DbException
            || exception.InnerException is DbException)
        {
            Error = "Не удалось прочитать или сохранить данные. Проверьте доступ и свободное место.";
        }
        finally { Busy = false; }
    }

    private void DescribeMedia() => MediaDescription = $"Иконка: {(icon is null ? "нет" : "выбрана")}. Скриншоты: {screenshots.Length} из 5.";

    private void ResetEditor()
    {
        DeletePackage();
        package = null;
        current = null;
        icon = null;
        screenshots = [];
        mediaChanged = false;
        Title = Description = Tags = "";
        Category = null;
        ExecutableName = PackageDescription = Error = Notice = null;
        ConfirmingDelete = false;
        DescribeMedia();
        Mode = EditorMode.List;
    }

    public void Dispose()
    {
        activeUpload?.Cancel();
        DeletePackage();
    }

    private void DeletePackage()
    {
        if (packagePath is { } path)
        {
            try { File.Delete(path); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        packagePath = null;
    }

    private static string NextVersion(string currentVersion)
    {
        var core = currentVersion.Split('-', '+')[0].Split('.');
        if (core.Length == 3 && int.TryParse(core[2], out var patch) && patch < int.MaxValue)
            return $"{core[0]}.{core[1]}.{patch + 1}";
        return "1.0.0";
    }

    public enum EditorMode { List, Publish, Edit, Version }
}
