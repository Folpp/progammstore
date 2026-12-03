namespace Client.Data.Local;

internal sealed class ProgramScreenshot
{
    public Guid Id { get; init; }
    public Guid ProgramId { get; init; }
    public required string StorageKey { get; init; }
    public int SortOrder { get; init; }
}
