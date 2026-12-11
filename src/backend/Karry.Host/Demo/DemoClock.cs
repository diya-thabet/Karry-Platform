namespace Karry.Host.Demo;

/// <summary>
/// The clock of the demo generator (ADR-0054): the system's own time until the generator pins it to a moment of the past,
/// so that every record is handled, stamped and ledgered as if it had come then. Single-threaded by design: the command
/// runs nothing else.
/// </summary>
internal sealed class DemoClock : TimeProvider
{
    private DateTimeOffset? pinned;

    public void Pin(DateTimeOffset at) => pinned = at;

    public void Release() => pinned = null;

    public override DateTimeOffset GetUtcNow() => pinned ?? base.GetUtcNow();
}
