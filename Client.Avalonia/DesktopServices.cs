using System.Runtime.Versioning;
using Client.Core;
using Client.Data.Local;
using Client.Data.Remote;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ProgramHub.Desktop;

[SupportedOSPlatform("windows")]
internal sealed class DesktopServices(string root, bool demo, string executable, string? managedEntry)
{
    private readonly ZipPackageValidator validator = new(new ManifestValidator(), new DefaultFileScanner());
    private ProgramCache? cache;

    public SettingsStore Settings { get; } = new(Path.Combine(root, "settings.json"));
    public IHostPlatform Platform { get; } = new HostPlatform();
    public IRuntimeDetector Runtime { get; } = new RuntimeDetector();
    public IDotnetRuntimeDetector Dotnet { get; } = new DotnetRuntimeDetector();
    public ProgramCache Cache => cache ??= new ProgramCache(Path.Combine(root, "Cache", "Runs"), validator);

    public ServiceProvider Build(DesktopSettings settings)
    {
        var services = new ServiceCollection()
            .AddSingleton(TimeProvider.System)
            .AddSingleton<IPackageValidator>(validator)
            .AddSingleton(Platform)
            .AddSingleton(Runtime)
            .AddSingleton(Dotnet)
            .AddSingleton<IProgramRunner, NativeRunner>()
            .AddSingleton<IProgramRunner, JavaRunner>()
            .AddSingleton<IProgramRunner, PythonRunner>()
            .AddSingleton<IProgramRunner, NodeRunner>()
            .AddSingleton<IProgramRunner, DotnetRunner>()
            .AddSingleton<IProgramRunner>(container => new WebRunner(
                container.GetRequiredService<IHostPlatform>(), executable, managedEntry))
            .AddSingleton<IProgramRunnerFactory, ProgramRunnerFactory>()
            .AddSingleton<IProgramCache>(Cache)
            .AddSingleton<IRunningProgramManager, RunningProgramManager>()
            .AddSingleton<IProgramLaunchService, ProgramLaunchService>()
            .AddTransient<AuthViewModel>();

        if (settings.Mode == ConnectionMode.Local)
            AddLocalServices(services);
        else
            AddRemoteServices(services, settings.ServerAddress);

        var provider = services.BuildServiceProvider();
        try
        {
            if (settings.Mode == ConnectionMode.Local)
            {
                var factory = provider.GetRequiredService<IDbContextFactory<CatalogDb>>();
                using (var db = factory.CreateDbContext())
                    db.Database.Migrate();
                if (demo)
                    DemoCatalog.SeedAsync(factory).GetAwaiter().GetResult();
            }

            return provider;
        }
        catch
        {
            provider.Dispose();
            throw;
        }
    }

    private void AddLocalServices(IServiceCollection services)
    {
        Directory.CreateDirectory(root);
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(root, "catalog.db"),
            ForeignKeys = true
        }.ToString();

        services.AddDbContextFactory<CatalogDb>(options => options.UseSqlite(connectionString))
            .AddSingleton<ISessionStore>(new WindowsSessionStore(Path.Combine(root, "session.dat")))
            .AddSingleton<IAuthService, LocalAuthService>()
            .AddSingleton(new PublicationStorage(Path.Combine(root, "Storage", "Programs")))
            .AddSingleton<IPublicationService, LocalPublicationService>()
            .AddSingleton<ILaunchRepository, LocalLaunchRepository>()
            .AddSingleton<IProgramDownloadService, ProgramDownloadService>()
            .AddSingleton<IProgramService, LocalProgramService>()
            .AddSingleton<LocalSocialService>()
            .AddSingleton<ILikeService>(container => container.GetRequiredService<LocalSocialService>())
            .AddSingleton<ISubscriptionService>(container => container.GetRequiredService<LocalSocialService>())
            .AddSingleton<ILibraryService>(container => container.GetRequiredService<LocalSocialService>())
            .AddSingleton<IUserService>(container => new LocalUserService(
                container.GetRequiredService<IDbContextFactory<CatalogDb>>(),
                container.GetRequiredService<IAuthService>(),
                Path.Combine(root, "Storage", "Avatars")));
    }

    private void AddRemoteServices(IServiceCollection services, string address)
    {
        var serverKey = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(address)));
        services.AddSingleton<ISessionStore>(new WindowsSessionStore(Path.Combine(root, "Sessions", serverKey + ".dat")))
            .AddSingleton(_ => new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
            {
                BaseAddress = new Uri(address + "/"), Timeout = TimeSpan.FromMinutes(5)
            })
            .AddSingleton<RemoteSession>()
            .AddSingleton<RemoteApi>()
            .AddSingleton<IAuthService, RemoteAuthService>()
            .AddSingleton<IPublicationService, RemotePublicationService>()
            .AddSingleton<ILaunchRepository, RemoteLaunchRepository>()
            .AddSingleton<IProgramDownloadService, ProgramDownloadService>()
            .AddSingleton<IProgramService, RemoteProgramService>()
            .AddSingleton<RemoteSocialServices>()
            .AddSingleton<ILikeService>(container => container.GetRequiredService<RemoteSocialServices>())
            .AddSingleton<ISubscriptionService>(container => container.GetRequiredService<RemoteSocialServices>())
            .AddSingleton<ILibraryService>(container => container.GetRequiredService<RemoteSocialServices>())
            .AddSingleton<IUserService, RemoteUserService>();
    }

    internal static CatalogViewModel CreateCatalog(IServiceProvider provider) =>
        ActivatorUtilities.CreateInstance<CatalogViewModel>(provider,
            ActivatorUtilities.CreateInstance<MyProgramsViewModel>(provider),
            ActivatorUtilities.CreateInstance<ProcessesViewModel>(provider));
}
