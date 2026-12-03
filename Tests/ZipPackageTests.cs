using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Client.Core;
using Shared.Contracts;
using Xunit;

namespace Tests;

public sealed class ZipPackageTests
{
    internal static IPackageValidator Validator() => new ZipPackageValidator(new ManifestValidator(), new DefaultFileScanner());

    [Fact]
    public async Task VerifiedExtractionPublishesOnlyCompletePackages()
    {
        var validator = Validator();
        await using var zip = MakeArchive();
        var package = await validator.ValidateAsync(zip);
        Assert.Equal(ProgramType.Web, package.Type);
        Assert.Equal("1.0.0", package.Manifest.Version);
        var parent = Path.Combine(Path.GetTempPath(), "ProgramHub.ExtractionTests", Guid.NewGuid().ToString("N"));
        var output = Path.Combine(parent, "output");
        try
        {
            await Assert.ThrowsAsync<PublicationException>(() => validator.ExtractAsync(zip, new string('0', 64), output));
            Assert.Empty(Directory.GetFileSystemEntries(parent));
            await validator.ExtractAsync(zip, package.Sha256, output);
            Assert.Equal("<h1>Test package</h1>", await File.ReadAllTextAsync(Path.Combine(output, "site", "index.html")));
            Assert.True(Directory.Exists(Path.Combine(output, "empty")));
            await Assert.ThrowsAsync<PublicationException>(() => validator.ExtractAsync(zip, package.Sha256, output));
            Assert.Single(Directory.GetFileSystemEntries(parent));
        }
        finally
        {
            Directory.Delete(parent, recursive: true);
        }
    }

    [Theory]
    [InlineData("../outside.txt")]
    [InlineData("site/../outside.txt")]
    [InlineData("C:/outside.txt")]
    [InlineData("/outside.txt")]
    [InlineData("site\\outside.txt")]
    [InlineData("site/file.txt:stream")]
    [InlineData("site/COM¹.txt")]
    [InlineData("site/NUL.txt")]
    [InlineData("site/index.html.")]
    [InlineData("site/file.ps1")]
    [InlineData("site/start.cmd")]
    [InlineData("site/index.html")]
    [InlineData("Site/second.html")]
    [InlineData("site/index.html/child.txt")]
    public async Task RejectsUnsafePathsAndDuplicateOrConflictingEntries(string path)
    {
        await using var zip = MakeArchive(extra: archive => Write(archive, path, "rejected"));
        await Assert.ThrowsAsync<PublicationException>(() => Validator().ValidateAsync(zip));
    }

    [Fact]
    public async Task RejectsLinksZipBombsAndInvalidCrc()
    {
        await using var link = MakeArchive(extra: archive =>
        {
            var entry = Write(archive, "site/link.txt", "../escaped.txt");
            entry.ExternalAttributes = unchecked((int)0xA1FF0000);
        });
        await Assert.ThrowsAsync<PublicationException>(() => Validator().ValidateAsync(link));

        await using var dense = MakeArchive(extra: archive =>
        {
            using var output = archive.CreateEntry("large.dat", CompressionLevel.SmallestSize).Open();
            output.Write(new byte[8 * 1024 * 1024]);
        });
        await Assert.ThrowsAsync<PublicationException>(() => Validator().ValidateAsync(dense));

        await using var valid = MakeArchive();
        var corrupted = valid.ToArray();
        var position = corrupted.AsSpan().IndexOf("<h1>Test package</h1>"u8);
        Assert.True(position >= 0);
        corrupted[position + 4] ^= 0x20;
        await using var wrongCrc = new MemoryStream(corrupted);
        await Assert.ThrowsAsync<PublicationException>(() => Validator().ValidateAsync(wrongCrc));
    }

    [Theory]
    [InlineData("1.0", "web", "site/index.html", "win-x64")]
    [InlineData("1.0.0-01", "web", "site/index.html", "win-x64")]
    [InlineData("1.0.0", "script", "site/index.html", "win-x64")]
    [InlineData("1.0.0", "web", "site/page.html", "win-x64")]
    [InlineData("1.0.0", "web", "Site/index.html", "win-x64")]
    [InlineData("1.0.0", "python", "site/index.html", "win-x64")]
    [InlineData("1.0.0", "web", "site/index.html", "win-arm128")]
    public async Task RejectsInvalidManifestFields(string version, string type, string entryPoint, string platform)
    {
        var manifest = new ProgramManifest(1, "Test", version, "Description", type, entryPoint, [], [platform], null);
        await using var zip = MakeArchive(manifest);
        await Assert.ThrowsAsync<PublicationException>(() => Validator().ValidateAsync(zip));
    }

    [Theory]
    [InlineData("native", "app.exe", null, null)]
    [InlineData("java", "app.jar", "java", "17")]
    [InlineData("python", "app.py", "python", "3.10")]
    [InlineData("dotnet", "app.dll", "dotnet", "10.0")]
    [InlineData("node", "app.js", "node", "20")]
    public async Task AcceptsAllEnabledPackageTypes(string type, string entryPoint, string? runtime, string? version)
    {
        var requirements = runtime is null ? null : new RuntimeRequirement(runtime, version!);
        var manifest = new ProgramManifest(1, "Test", "1.0.0-rc.1+build", "Description", type, entryPoint, [], ["win-x64"], requirements);
        await using var zip = MakeArchive(manifest, archive => Write(archive, entryPoint, "Test fixture"));
        var result = await Validator().ValidateAsync(zip);
        Assert.Equal(type, result.Type.ToString().ToLowerInvariant());
    }

    [Fact]
    public async Task RejectsAmbiguousJsonAndRuntimeRequirements()
    {
        await using var duplicate = MakeArchive(manifestJson:
            """{"schemaVersion":1,"name":"A","name":"B","version":"1.0.0","description":"Example","type":"web","entryPoint":"site/index.html","args":[],"platforms":["win-x64"],"requirements":null}""");
        await Assert.ThrowsAsync<PublicationException>(() => Validator().ValidateAsync(duplicate));

        var badRuntime = new ProgramManifest(1, "Test", "1.0.0", "Description", "python", "app.py", [], ["win-x64"],
            new("java", "17"));
        await using var package = MakeArchive(badRuntime, zip => Write(zip, "app.py", "test"));
        await Assert.ThrowsAsync<PublicationException>(() => Validator().ValidateAsync(package));
    }

    internal static MemoryStream MakeArchive(ProgramManifest? manifest = null, Action<ZipArchive>? extra = null,
        string? manifestJson = null)
    {
        var stream = new MemoryStream();
        manifest ??= new(1, "Test package", "1.0.0", "Example web package", "web", "site/index.html", [], ["win-x64"], null);
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            Write(archive, "manifest.json", manifestJson ?? JsonSerializer.Serialize(manifest, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
            Write(archive, "site/index.html", "<h1>Test package</h1>");
            archive.CreateEntry("empty/").ExternalAttributes = 0x41ED0010;
            extra?.Invoke(archive);
        }
        stream.Position = 0;
        return stream;
    }

    internal static ZipArchiveEntry Write(ZipArchive zip, string name, string text)
    {
        var item = zip.CreateEntry(name, CompressionLevel.NoCompression);
        using var entry = item.Open();
        entry.Write(Encoding.UTF8.GetBytes(text));
        return item;
    }
}
