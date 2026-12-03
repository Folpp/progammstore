using System.Runtime.Versioning;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Styling;
using Avalonia.Threading;
using FluentAvalonia.Styling;
using Microsoft.Extensions.DependencyInjection;

namespace ProgramHub.Desktop;

[SupportedOSPlatform("windows")]
internal sealed class DesktopApp(DesktopServices services) : Application, IDisposable
{
    private DesktopSettings current = null!;
    private ServiceProvider? provider;
    private AuthViewModel? auth;
    private CatalogViewModel? catalog;
    private Control? sessionView;
    private ContentControl surface = null!;
    private bool showSettings;
    private Bitmap? logo;
    private static readonly Uri AssetRoot = new($"avares://{typeof(DesktopApp).Assembly.GetName().Name}/");

    public override void Initialize()
    {
        Styles.Add(new FluentAvaloniaTheme { CustomAccentColor = Color.FromRgb(194, 113, 0) });

        Styles.Add(new StyleInclude(AssetRoot) { Source = new Uri(AssetRoot, "Themes/Palette.axaml") });
        current = services.Settings.Read();
        SetTheme(current.Theme);
        provider = services.Build(current);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            surface = new ContentControl
            {
                HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch
            };
            var settings = new SettingsViewModel(current, services.Cache, services.Runtime, services.Dotnet, services.Platform, ApplyAsync);
            var view = new SettingsView { DataContext = settings };
            var settingsButton = new Button { Content = "Настройки", Margin = new Thickness(12, 8), HorizontalAlignment = HorizontalAlignment.Right };
            settingsButton.Click += async (_, _) =>
            {
                if (settings.Busy || auth?.Busy == true || catalog?.CanNavigate == false)
                    return;
                showSettings = !showSettings;
                settingsButton.Content = showSettings ? "Назад" : "Настройки";
                surface.Content = showSettings ? view : sessionView;
                if (showSettings)
                    await settings.MeasureCacheCommand.ExecuteAsync(null);
            };

            var shell = new DockPanel();
            var header = new DockPanel();
            DockPanel.SetDock(settingsButton, Dock.Right);
            header.Children.Add(settingsButton);
            header.Children.Add(CreateBrand());
            var toolbar = new Border { Child = header, BorderThickness = new Thickness(0, 0, 0, 1) };
            toolbar.Classes.Add("hub-surface");
            DockPanel.SetDock(toolbar, Dock.Top);
            shell.Children.Add(toolbar);
            using var iconStream = AssetLoader.Open(new Uri(AssetRoot, "Assets/ProgramHub.ico"));
            shell.Children.Add(surface);
            var window = new Window
            {
                Title = "ProgramHub", Icon = new WindowIcon(iconStream), Width = 1040, Height = 750, MinWidth = 640, MinHeight = 460,
                WindowStartupLocation = WindowStartupLocation.CenterScreen, Content = shell
            };
            desktop.MainWindow = window;
            window.Opened += async (_, _) =>
            {
                await AttachSessionAsync();
                if (desktop.Args?.Contains("--smoke-window") == true)
                    DispatcherTimer.RunOnce(() => desktop.Shutdown(), TimeSpan.FromMilliseconds(350));
            };
        }

        base.OnFrameworkInitializationCompleted();
    }

    private Control CreateBrand()
    {
        using var stream = AssetLoader.Open(new Uri(AssetRoot, "Assets/ProgramHub.png"));
        logo = new Bitmap(stream);
        return new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(16, 8),
            Spacing = 9,
            Children =
            {
                new Image { Source = logo, Width = 32, Height = 32 },
                new TextBlock { Text = "ProgramHub", FontSize = 19, FontWeight = FontWeight.SemiBold,
                    VerticalAlignment = VerticalAlignment.Center }
            }
        };
    }

    private async Task AttachSessionAsync()
    {
        var servicesForMode = provider!;
        var model = servicesForMode.GetRequiredService<AuthViewModel>();
        auth = model;
        var login = new AuthView { DataContext = model };
        ShowSessionView(login);
        model.PropertyChanged += async (_, change) =>
        {
            if (auth != model || change.PropertyName != nameof(AuthViewModel.Account))
                return;
            catalog?.Dispose();
            catalog = null;
            if (model.Account is { } account)
            {
                catalog = DesktopServices.CreateCatalog(servicesForMode);
                ShowSessionView(new CatalogView { DataContext = catalog });
                await catalog.InitializeAsync(account, model.LogoutCommand);
            }
            else
                ShowSessionView(login);
        };
        await model.InitializeAsync();
    }

    private void ShowSessionView(Control view)
    {
        sessionView = view;
        if (!showSettings)
            surface.Content = view;
    }

    private async Task ApplyAsync(DesktopSettings settings)
    {
        var recompose = current.Mode != settings.Mode ||
            settings.Mode == ConnectionMode.Server && current.ServerAddress != settings.ServerAddress;
        if (recompose)
        {
            var next = await Task.Run(() => services.Build(settings));
            try
            {
                if (auth?.Account is not null)
                {
                    await auth.LogoutCommand.ExecuteAsync(null);
                    if (auth.Account is not null)
                        throw new IOException("Unable to end the current session.");
                }

                await services.Settings.SaveAsync(settings);
            }
            catch
            {
                next.Dispose();
                throw;
            }

            var previous = provider!;
            provider = next;
            catalog?.Dispose();
            catalog = null;
            await Task.Run(previous.Dispose);
            await AttachSessionAsync();
        }
        else
            await services.Settings.SaveAsync(settings);

        current = settings;
        SetTheme(settings.Theme);
    }

    private void SetTheme(ThemeMode theme) => RequestedThemeVariant = theme switch
    {
        ThemeMode.Light => ThemeVariant.Light,
        ThemeMode.Dark => ThemeVariant.Dark,
        _ => ThemeVariant.Default
    };

    public void Dispose()
    {
        catalog?.Dispose();
        provider?.Dispose();
        logo?.Dispose();
    }
}
