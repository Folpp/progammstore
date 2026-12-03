using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

namespace ProgramHub.Desktop;

public partial class CatalogView : UserControl
{
    private static readonly FilePickerFileType ZipFilter = new("ZIP-архив") { Patterns = ["*.zip"] };

    public CatalogView() => InitializeComponent();

    private async void DownloadProgram(object? sender, RoutedEventArgs args)
    {
        if (DataContext is not CatalogViewModel model || TopLevel.GetTopLevel(this) is not { } topLevel)
            return;
        var title = model.Program?.Summary.Title ?? "ProgramHub";
        var invalid = Path.GetInvalidFileNameChars();
        var safeTitle = string.Concat(title.Select(character => invalid.Contains(character) ? '_' : character));
        var file = await topLevel.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Скачать архив программы",
            SuggestedFileName = $"{safeTitle}.zip",
            FileTypeChoices = [ZipFilter],
            DefaultExtension = "zip"
        });
        if (file is null)
            return;

        try
        {
            await using var destination = await file.OpenWriteAsync();
            await model.DownloadCurrentProgramAsync(destination);
        }
        finally
        {
            file.Dispose();
        }
    }

    private async void PickAvatar(object? sender, RoutedEventArgs args)
    {
        if (DataContext is not CatalogViewModel model || TopLevel.GetTopLevel(this) is not { } topLevel)
            return;

        await model.ChooseAvatarAsync(async () =>
        {
            var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Выберите аватар",
                FileTypeFilter = [ImageImport.Filter]
            });
            if (files.Count == 0)
                return null;

            using var file = files[0];
            return await ImageImport.ReadAsync(file, 256);
        });
    }
}
