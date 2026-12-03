using System.Text.Json.Serialization;

namespace Shared.Contracts;

public sealed record RuntimeRequirement(string Runtime, string MinVersion);

public sealed record ProgramManifest(int SchemaVersion, string Name, string Version, string Description,
    string Type, string EntryPoint, string[] Args, string[] Platforms,
    [property: JsonRequired] RuntimeRequirement? Requirements);

public sealed record PackageInfo(ProgramManifest Manifest, ProgramType Type, string Sha256, long CompressedBytes,
    IReadOnlyList<string>? Files = null);
public sealed record ProgramMedia(byte[]? Icon, IReadOnlyList<byte[]> Screenshots);
public sealed record ProgramMetadata(string Title, string Description, int CategoryId, IReadOnlyList<string> Tags,
    ProgramMedia? Media = null);
public sealed record OwnedProgram(Guid Id, string Title, string Description, int CategoryId, IReadOnlyList<string> Tags,
    IReadOnlyList<string> Versions, string CurrentVersion);
public sealed record UploadProgress(string Stage, long BytesProcessed);
