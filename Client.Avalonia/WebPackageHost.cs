using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Text;
using Client.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace ProgramHub.Desktop;

internal static class WebPackageHost
{
    private static readonly FileExtensionContentTypeProvider ContentTypes = new()
    {
        Mappings = { [".wasm"] = "application/wasm", [".mjs"] = "text/javascript" }
    };

    internal static async Task<(WebApplication App, Uri EntryUrl)> StartAsync(string root, string entryPoint,
        CancellationToken cancellationToken = default)
    {
        if (Path.GetFileName(entryPoint) != "index.html" || WebRunner.ResolveAsset(root, entryPoint) is null)
            throw new LaunchException("Точка входа index.html недоступна в кэше.");

        // Empty builder avoids host configuration from the uploaded package or ambient ASP.NET settings.
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions
        {
            Args = [],
            ApplicationName = typeof(WebPackageHost).Assembly.GetName().Name,
            ContentRootPath = AppContext.BaseDirectory,
            EnvironmentName = Environments.Production
        });
        builder.WebHost.UseKestrelCore().ConfigureKestrel(options =>
        {
            options.AddServerHeader = false;
            options.Listen(IPAddress.Loopback, 0);
        });

        var app = builder.Build();
        app.Run(context => ServeAsync(context, root));
        try
        {
            await app.StartAsync(cancellationToken);
            var addresses = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!;
            var address = new Uri(addresses.Addresses.Single());
            var path = string.Join('/', entryPoint.Split('/').Select(Uri.EscapeDataString));
            return (app, new Uri(address, path));
        }
        catch
        {
            await app.DisposeAsync();
            throw;
        }
    }

    internal static async Task<int> RunWorkerAsync(string root, string entryPoint)
    {
        Console.OutputEncoding = Encoding.UTF8;
        try
        {
            var (app, url) = await StartAsync(root, entryPoint);
            await using var lifetime = app;
            Console.WriteLine($"Веб-программа открыта по адресу {url.AbsoluteUri}");
            try
            {
                using var browser = Process.Start(new ProcessStartInfo(url.AbsoluteUri) { UseShellExecute = true });
            }
            catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
            {
                Console.Error.WriteLine("Не удалось открыть браузер по умолчанию. Откройте адрес из stdout.");
            }

            // The desktop process owns the other end of stdin, so its exit also ends an orphaned host.
            using var input = Console.OpenStandardInput();
            _ = await input.ReadAsync(new byte[1]);
            await app.StopAsync(TimeSpan.FromSeconds(2));
            return 0;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or LaunchException or InvalidOperationException)
        {
            Console.Error.WriteLine($"Не удалось запустить локальный HTTP-хост: {exception.Message}");
            return 1;
        }
    }

    private static async Task ServeAsync(HttpContext context, string root)
    {
        if (context.Request.Host.Host != "127.0.0.1" || context.Request.Host.Port != context.Connection.LocalPort)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }
        if (!HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method))
        {
            context.Response.Headers.Allow = "GET, HEAD";
            context.Response.StatusCode = StatusCodes.Status405MethodNotAllowed;
            return;
        }

        var relative = context.Request.Path.Value is { Length: > 1 } path && path[0] == '/' ? path[1..] : "";
        var file = WebRunner.ResolveAsset(root, relative);
        if (file is null)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers.XContentTypeOptions = "nosniff";
        var type = ContentTypes.TryGetContentType(file, out var contentType) ? contentType : "application/octet-stream";
        await Results.File(file, type, enableRangeProcessing: true).ExecuteAsync(context);
    }
}
