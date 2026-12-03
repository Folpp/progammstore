using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Shared.Contracts;

namespace Client.Core;

public interface IManifestValidator
{
    (ProgramManifest Manifest, ProgramType Type) Parse(ReadOnlyMemory<byte> json);
}

public sealed partial class ManifestValidator : IManifestValidator
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = false,
        NumberHandling = JsonNumberHandling.Strict,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 12
    };

    private static readonly IReadOnlyDictionary<string, (ProgramType Type, string Suffix, string? Runtime)> Types =
        new Dictionary<string, (ProgramType, string, string?)>(StringComparer.Ordinal)
        {
            ["native"] = (ProgramType.Native, ".exe", null),
            ["java"] = (ProgramType.Java, ".jar", "java"),
            ["python"] = (ProgramType.Python, ".py", "python"),
            ["dotnet"] = (ProgramType.Dotnet, ".dll", "dotnet"),
            ["node"] = (ProgramType.Node, ".js", "node"),
            ["web"] = (ProgramType.Web, ".html", null)
        };

    public (ProgramManifest Manifest, ProgramType Type) Parse(ReadOnlyMemory<byte> json)
    {
        ProgramManifest manifest;
        if (json.Span.StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }))
            json = json[3..];
        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 12 });
            RejectDuplicateProperties(document.RootElement);
            manifest = document.RootElement.Deserialize<ProgramManifest>(Options)
                ?? throw new JsonException();
        }
        catch (JsonException)
        {
            throw new PublicationException("manifest.json содержит некорректный JSON или поля неизвестного формата.");
        }

        if (manifest.SchemaVersion != 1)
            throw new PublicationException("Укажите schemaVersion: 1 в manifest.json.");
        if (string.IsNullOrWhiteSpace(manifest.Name) || manifest.Name.Trim().Length > 120
            || string.IsNullOrWhiteSpace(manifest.Description) || manifest.Description.Trim().Length > 4000)
            throw new PublicationException("В манифесте нужны название до 120 и описание до 4000 символов.");
        if (manifest.Version is not { Length: > 0 and <= 80 } || !SemVer().IsMatch(manifest.Version))
            throw new PublicationException("Укажите версию в формате SemVer, например 1.0.0.");
        if (manifest.Type == "script")
            throw new PublicationException("Пакеты типа script отключены.");
        if (manifest.Type is null || !Types.TryGetValue(manifest.Type, out var type))
            throw new PublicationException("Тип пакета должен быть native, java, python, dotnet, node или web.");
        if (manifest.Platforms is not { Length: > 0 and <= 12 } || manifest.Platforms.Any(x => x is null || !Platform().IsMatch(x))
            || manifest.Platforms.Distinct(StringComparer.Ordinal).Count() != manifest.Platforms.Length)
            throw new PublicationException("Укажите уникальные платформы, например win-x64, linux-x64 или osx-arm64.");
        if (manifest.EntryPoint is null || !PackagePath.IsValid(manifest.EntryPoint))
            throw new PublicationException("entryPoint должен быть безопасным относительным путём с разделителями /.");

        var extension = Path.GetExtension(manifest.EntryPoint);
        var windows = manifest.Platforms.Any(x => x.StartsWith("win-", StringComparison.Ordinal));
        var unix = manifest.Platforms.Any(x => !x.StartsWith("win-", StringComparison.Ordinal));
        var validEntryPoint = type.Type switch
        {
            ProgramType.Native => !(windows && unix) && extension.Equals(windows ? ".exe" : "", StringComparison.OrdinalIgnoreCase),
            ProgramType.Web => Path.GetFileName(manifest.EntryPoint) == "index.html",
            _ => extension.Equals(type.Suffix, StringComparison.OrdinalIgnoreCase)
        };
        if (!validEntryPoint)
            throw new PublicationException("Имя или расширение entryPoint не соответствует типу программы и заявленным платформам.");
        if (manifest.Args is not { Length: <= 64 } || manifest.Args.Any(x => x is null || x.Length > 1024 || x.Contains('\0')))
            throw new PublicationException("args должен быть массивом из максимум 64 строк без нулевых символов.");
        if (type.Runtime is null ? manifest.Requirements is not null :
            manifest.Requirements is not { } requirement || requirement.Runtime != type.Runtime
            || requirement.MinVersion is not { Length: > 0 and <= 24 } || !RuntimeVersion().IsMatch(requirement.MinVersion))
            throw new PublicationException("Укажите requirements с runtime и minVersion для выбранного типа или null для native и web.");

        return (manifest, type.Type);
    }

    private static void RejectDuplicateProperties(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
            return;
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
        {
            if (!names.Add(property.Name))
                throw new JsonException();
            RejectDuplicateProperties(property.Value);
        }
    }

    [GeneratedRegex(@"\A(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(?:-(?:0|[1-9][0-9]*|[0-9]*[A-Za-z-][0-9A-Za-z-]*)(?:\.(?:0|[1-9][0-9]*|[0-9]*[A-Za-z-][0-9A-Za-z-]*))*)?(?:\+[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?\z", RegexOptions.NonBacktracking)]
    private static partial Regex SemVer();

    [GeneratedRegex(@"\A(win|linux|osx)-(x64|x86|arm64|arm)\z", RegexOptions.NonBacktracking)]
    private static partial Regex Platform();

    [GeneratedRegex(@"\A[0-9]+(?:\.[0-9]+){0,3}\z", RegexOptions.NonBacktracking)]
    private static partial Regex RuntimeVersion();
}
