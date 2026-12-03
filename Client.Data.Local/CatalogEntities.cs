using Shared.Contracts;

namespace Client.Data.Local;

internal sealed class CatalogProgram
{
    public Guid Id { get; init; }
    public Guid AuthorId { get; init; }
    public User Author { get; init; } = null!;
    public int CategoryId { get; set; }
    public Category Category { get; init; } = null!;
    public required string Title { get; set; }
    public required string NormalizedTitle { get; set; }
    public required string Description { get; set; }
    public string? IconKey { get; set; }
    public Guid? CurrentVersionId { get; set; }
    public ProgramVersion? CurrentVersion { get; set; }
    public List<ProgramTag> Tags { get; } = [];
    public List<ProgramLike> Likes { get; } = [];
    public long LaunchCount { get; set; }
    public DateTime CreatedAtUtc { get; init; }
    public DateTime UpdatedAtUtc { get; set; }
}

internal sealed class ProgramVersion
{
    public Guid Id { get; init; }
    public Guid ProgramId { get; init; }
    public required string Version { get; init; }
    public ProgramType Type { get; init; }
    public required string Platforms { get; init; }
    public string? ManifestJson { get; init; }
    public string? ArchiveKey { get; init; }
    public string? Sha256 { get; init; }
    public long CompressedBytes { get; init; }
    public DateTime CreatedAtUtc { get; init; }
}

internal sealed class Category
{
    public int Id { get; init; }
    public required string Name { get; init; }
}

internal sealed class Tag
{
    public int Id { get; init; }
    public required string Name { get; init; }
    public required string NormalizedName { get; init; }
}

internal sealed class ProgramTag
{
    public Guid ProgramId { get; init; }
    public int TagId { get; init; }
    public Tag Tag { get; init; } = null!;
}

internal sealed class ProgramLike
{
    public Guid ProgramId { get; init; }
    public Guid UserId { get; init; }
    public DateTime CreatedAtUtc { get; init; }
}

internal sealed class Subscription
{
    public Guid SubscriberId { get; init; }
    public Guid AuthorId { get; init; }
    public DateTime CreatedAtUtc { get; init; }
}
