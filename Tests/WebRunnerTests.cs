using System.Net;
using Client.Core;
using ProgramHub.Desktop;
using Shared.Contracts;
using Xunit;

namespace Tests;

public sealed class WebRunnerTests
{
    [Fact]
    public async Task HostServesNestedEntryAndAssetsOnlyUntilStopped()
    {
        var root = Path.Combine(Path.GetTempPath(), "ProgramHub.WebTests", Guid.NewGuid().ToString("N"));
        var site = Path.Combine(root, "site folder");
        Directory.CreateDirectory(site);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(site, "index.html"), "<h1>Test web package</h1>");
            await File.WriteAllTextAsync(Path.Combine(site, "data.json"), "{\"works\":true}");
            await File.WriteAllTextAsync(Path.Combine(site, "script.mjs"), "export const test = true;");
            var (app, url) = await WebPackageHost.StartAsync(root, "site folder/index.html");
            await using var lifetime = app;
            using var browser = new HttpClient(new HttpClientHandler { UseProxy = false });

            Assert.Equal("127.0.0.1", url.Host);
            Assert.EndsWith("/site%20folder/index.html", url.AbsoluteUri);
            Assert.Equal("<h1>Test web package</h1>", await browser.GetStringAsync(url));
            Assert.Equal("{\"works\":true}", await browser.GetStringAsync(new Uri(url, "data.json")));
            using var module = await browser.GetAsync(new Uri(url, "script.mjs"));
            Assert.Equal("text/javascript", module.Content.Headers.ContentType?.MediaType);
            Assert.Equal("no-store", module.Headers.CacheControl?.ToString());

            using var post = await browser.PostAsync(url, new StringContent(""));
            Assert.Equal(HttpStatusCode.MethodNotAllowed, post.StatusCode);
            using var wrongHost = new HttpRequestMessage(HttpMethod.Get, url);
            wrongHost.Headers.Host = "other.local";
            using var rejected = await browser.SendAsync(wrongHost);
            Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
            Assert.Null(WebRunner.ResolveAsset(root, "../outside.txt"));
            Assert.Null(WebRunner.ResolveAsset(root, "site folder/NUL.txt"));
            Assert.Null(WebRunner.ResolveAsset(root, "site folder"));

            await app.StopAsync();
            await Assert.ThrowsAsync<HttpRequestException>(() => browser.GetAsync(url));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task WorkerIsStartedWithRedirectedInputAndHostOnlyTermination()
    {
        var root = Path.Combine(Path.GetTempPath(), "ProgramHub.WebTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(root, "index.html"), "fixture");
            var runner = new WebRunner(new Host(), "desktop.exe");
            var manifest = new ProgramManifest(1, "Web", "1.0.0", "Test", "web", "index.html", [], ["win-x64"], null);
            var target = new LaunchTarget(Guid.NewGuid(), Guid.NewGuid(), "Web", "1.0.0", ProgramType.Web, ["win-x64"], "");
            var compatibility = await runner.CheckAsync(target);
            Assert.Null(compatibility.Error);
            Assert.NotNull((await runner.CheckAsync(target with { Platforms = ["linux-x64"] })).Error);
            var start = runner.Prepare(manifest, root, compatibility);
            Assert.Equal(new[] { WebRunner.WorkerArgument, root, "index.html" }, start.ArgumentList);
            Assert.True(start.RedirectStandardInput);
            Assert.False(runner.StopProcessTree);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private sealed class Host : IHostPlatform
    {
        public string RuntimeId => "win-x64";
    }
}
