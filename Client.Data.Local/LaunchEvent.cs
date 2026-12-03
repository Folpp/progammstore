namespace Client.Data.Local;

internal sealed class LaunchEvent
{
    public Guid UserId { get; init; }
    public Guid EventId { get; init; }
    public Guid ProgramId { get; init; }
}
