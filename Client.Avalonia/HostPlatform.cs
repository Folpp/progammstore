using System.Runtime.InteropServices;
using Client.Core;

namespace ProgramHub.Desktop;

internal sealed class HostPlatform : IHostPlatform
{
    public string RuntimeId { get; } = GetRuntimeId();

    private static string GetRuntimeId()
    {
        var platform = OperatingSystem.IsWindows() ? "win" : OperatingSystem.IsMacOS() ? "osx" : "linux";
        return $"{platform}-{RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant()}";
    }
}
