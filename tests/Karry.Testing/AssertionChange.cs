namespace Karry.Testing;

/// <summary>What a test changes in a tablet's assertion; the rest is as the field app sends it.</summary>
public sealed record AssertionChange
{
    public DateTimeOffset? IssuedAt { get; init; }

    public TimeSpan? Lifetime { get; init; }

    public Guid? Tenant { get; init; }

    /// <summary>The whole protected header.</summary>
    public object? Header { get; init; }
}
