using System.Text.Json;

namespace Client.Core;

internal enum DotnetRollForward { Disable, LatestPatch, Minor, LatestMinor, Major, LatestMajor }

internal sealed record DotnetFramework(string Name, Version Version, DotnetRollForward Policy);

internal static class DotnetConfiguration
{
    internal const string Core = "Microsoft.NETCore.App";
    internal const int MaxBytes = 64 * 1024;

    public static string FileName(string entryPoint) => Path.ChangeExtension(entryPoint, ".runtimeconfig.json");

    public static IReadOnlyList<DotnetFramework> Read(ReadOnlyMemory<byte> data)
    {
        try
        {
            if (data.Span.StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }))
                data = data[3..];
            using var json = JsonDocument.Parse(data, new JsonDocumentOptions { MaxDepth = 16, AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            var options = json.RootElement.GetProperty("runtimeOptions");
            var policy = ReadPolicy(options, DotnetRollForward.Minor);
            var frameworks = new List<DotnetFramework>();
            if (options.TryGetProperty("framework", out var framework))
                frameworks.Add(ReadFramework(framework, policy));
            if (options.TryGetProperty("frameworks", out var array))
                frameworks.AddRange(array.EnumerateArray().Select(element => ReadFramework(element, policy)));

            if (frameworks.Count == 0 || frameworks.Count != frameworks.Select(x => x.Name).Distinct(StringComparer.Ordinal).Count())
                throw new LaunchException("В .runtimeconfig.json должен быть указан список различных общих сред .NET (framework или frameworks).");
            return frameworks;
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or KeyNotFoundException)
        {
            throw new LaunchException("Не удалось прочитать runtimeOptions в .runtimeconfig.json.");
        }
    }

    private static DotnetFramework ReadFramework(JsonElement element, DotnetRollForward fallback)
    {
        var name = element.GetProperty("name").GetString();
        var version = element.GetProperty("version").GetString();
        if (string.IsNullOrWhiteSpace(name) || version?.Count(character => character == '.') != 2 || !TryVersion(version, out var number))
            throw new LaunchException("В .runtimeconfig.json укажите имя среды и номер стабильного выпуска .NET, например 10.0.0.");
        return new(name, number, ReadPolicy(element, fallback));
    }

    private static DotnetRollForward ReadPolicy(JsonElement element, DotnetRollForward fallback)
    {
        if (element.TryGetProperty("applyPatches", out _) || element.TryGetProperty("rollForwardOnNoCandidateFx", out _))
            throw new LaunchException("В .runtimeconfig.json используйте rollForward вместо applyPatches и rollForwardOnNoCandidateFx.");
        if (!element.TryGetProperty("rollForward", out var policy))
            return fallback;

        var text = policy.GetString();
        if (text is null || !Enum.GetNames<DotnetRollForward>().Contains(text, StringComparer.OrdinalIgnoreCase))
            throw new LaunchException("В .runtimeconfig.json указано неизвестное значение rollForward.");
        return Enum.Parse<DotnetRollForward>(text, ignoreCase: true);
    }

    public static bool TryVersion(string? text, out Version version)
    {
        version = new Version(0, 0, 0);
        if (string.IsNullOrEmpty(text) || !text.All(c => char.IsAsciiDigit(c) || c == '.')
            || !Version.TryParse(text.Contains('.') ? text : text + ".0", out var number)
            || number.Revision > 0)
            return false;
        version = new(number.Major, number.Minor, Math.Max(number.Build, 0));
        return true;
    }

    public static Version? SelectVersion(DotnetFramework framework, IEnumerable<Version> installed)
    {
        var required = framework.Version;
        var versions = installed.Where(version => version >= required);
        versions = framework.Policy switch
        {
            DotnetRollForward.Disable => versions.Where(version => version == required),
            DotnetRollForward.LatestPatch => versions.Where(version => version.Major == required.Major && version.Minor == required.Minor),
            DotnetRollForward.Minor or DotnetRollForward.LatestMinor => versions.Where(version => version.Major == required.Major),
            _ => versions
        };

        // Minor and Major choose the closest feature band, then the highest patch in that band.
        return framework.Policy is DotnetRollForward.Minor or DotnetRollForward.Major
            ? versions.OrderBy(x => x.Major).ThenBy(x => x.Minor).ThenByDescending(x => x.Build).FirstOrDefault()
            : versions.OrderDescending().FirstOrDefault();
    }
}
