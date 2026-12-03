using System.Text.Json;

namespace ProgramHub.Desktop;

public enum ThemeMode { System, Light, Dark }
public enum ConnectionMode { Local, Server }

public sealed record DesktopSettings(ThemeMode Theme = ThemeMode.System, ConnectionMode Mode = ConnectionMode.Local,
    string ServerAddress = "")
{
    public static bool TryNormalizeAddress(string text, out string address)
    {
        address = "";
        if (!Uri.TryCreate(text.Trim(), UriKind.Absolute, out var uri) || string.IsNullOrEmpty(uri.Host)
            || (uri.Scheme != Uri.UriSchemeHttps && (uri.Scheme != Uri.UriSchemeHttp || !uri.IsLoopback))
            || uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0)
            return false;

        address = uri.AbsoluteUri.TrimEnd('/');
        return true;
    }
}

internal sealed class SettingsStore(string path)
{
    public DesktopSettings Read()
    {
        try
        {
            using var stream = File.OpenRead(path);
            if (stream.Length > 16 * 1024)
                return new();
            var settings = JsonSerializer.Deserialize<DesktopSettings>(stream);
            if (settings is null || !Enum.IsDefined(settings.Theme) || !Enum.IsDefined(settings.Mode))
                return new();
            var validAddress = DesktopSettings.TryNormalizeAddress(settings.ServerAddress ?? "", out var address);
            return settings with
            {
                Mode = settings.Mode == ConnectionMode.Server && !validAddress ? ConnectionMode.Local : settings.Mode,
                ServerAddress = address
            };
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return new();
        }
    }

    public async Task SaveAsync(DesktopSettings settings)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        try
        {
            await using (var stream = File.Create(temporary))
                await JsonSerializer.SerializeAsync(stream, settings);
            File.Move(temporary, path, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }
}
