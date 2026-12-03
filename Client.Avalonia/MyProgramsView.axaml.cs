using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

namespace ProgramHub.Desktop;

public partial class MyProgramsView : UserControl
{
    private static readonly FilePickerFileType ExeFilter = new("Программа Windows (.exe)") { Patterns = ["*.exe"] };

    public MyProgramsView() => InitializeComponent();

    private async void PickExecutable(object? sender, RoutedEventArgs args)
    {
        if (DataContext is not MyProgramsViewModel model || TopLevel.GetTopLevel(this) is not { } top)
            return;
        await model.PickExecutableAsync(async () =>
        {
            var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Выберите исполняемую программу", FileTypeFilter = [ExeFilter]
            });
            return files.FirstOrDefault();
        });
    }

    private async void PickIcon(object? sender, RoutedEventArgs args)
    {
        if (DataContext is not MyProgramsViewModel model || TopLevel.GetTopLevel(this) is not { } top)
            return;
        await model.PickIconAsync(async () =>
        {
            var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Выберите иконку", FileTypeFilter = [ImageImport.Filter]
            });
            if (files.Count == 0)
                return null;

            using var file = files[0];
            return await ImageImport.ReadAsync(file, 256);
        });
    }

    private async void PickScreenshots(object? sender, RoutedEventArgs args)
    {
        if (DataContext is not MyProgramsViewModel model || TopLevel.GetTopLevel(this) is not { } top)
            return;
        await model.PickScreenshotsAsync(async () =>
        {
            var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Выберите до пяти скриншотов", FileTypeFilter = [ImageImport.Filter], AllowMultiple = true
            });
            try
            {
                if (files.Count == 0)
                    return null;
                if (files.Count > 5)
                    throw new InvalidDataException("Выберите не более 5 скриншотов.");

                var result = new byte[files.Count][];
                for (var index = 0; index < files.Count; index++)
                    result[index] = await ImageImport.ReadAsync(files[index], 1280);
                return result;
            }
            finally
            {
                foreach (var file in files)
                    file.Dispose();
            }
        });
    }
}
