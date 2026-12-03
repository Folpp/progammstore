using Avalonia;
using Client.Core;

namespace ProgramHub.Desktop;

internal static class Program
{
    [STAThread]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public static int Main(string[] args)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("The desktop composition root currently supports Windows.");

        if (args is [WebRunner.WorkerArgument, var directory, var entryPoint])
            return WebPackageHost.RunWorkerAsync(directory, entryPoint).GetAwaiter().GetResult();

        var executable = Environment.ProcessPath ?? throw new InvalidOperationException("Application executable is unavailable.");
        var managedEntry = Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase)
            ? Path.Combine(AppContext.BaseDirectory, $"{typeof(Program).Assembly.GetName().Name}.dll") : null;
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ProgramHub");
        var demo = args.Contains("--demo");
        if (demo)
            root = Path.Combine(root, "Demo");

        var services = new DesktopServices(root, demo, executable, managedEntry);
        DesktopApp? app = null;
        try
        {
            return AppBuilder.Configure(() => app = new DesktopApp(services))
                .UsePlatformDetect()
                .StartWithClassicDesktopLifetime(args);
        }
        finally { app?.Dispose(); }
    }
}
