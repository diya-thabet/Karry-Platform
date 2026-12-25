namespace Karry.SharedKernel.Entitlements;

/// <summary>
/// Soft limits (business model §2.4, ADR-0023): up to the limit nothing shows; above it the admin sees a banner and
/// Karry is told, still nothing is blocked; at the ceiling (the limit plus a 10 % grace, at least one) only creating
/// another counted item is refused. Field capture never is.
/// </summary>
public static class SoftLimit
{
    public const string Within = "within";

    public const string Over = "over";

    public const string Blocked = "blocked";

    /// <summary>The limit plus 10 % rounded up: 20 → 22, 15 → 17, 3 → 4, 0 → 0.</summary>
    public static long Ceiling(long limit) => limit + ((limit + 9) / 10);

    /// <summary><see cref="Within"/>, <see cref="Over"/> (banner) or <see cref="Blocked"/> (no more creation); unlimited is always within.</summary>
    public static string State(long usage, long? limit) => limit switch
    {
        null => Within,
        { } l when usage >= Ceiling(l) => Blocked,
        { } l when usage > l => Over,
        _ => Within,
    };

    /// <summary>Whether one more item may be created at <paramref name="usage"/>.</summary>
    public static bool AllowsOneMore(long usage, long? limit) => Allows(usage, limit, 1);

    /// <summary>Whether <paramref name="count"/> more items may be created at <paramref name="usage"/> (all of them within the grace).</summary>
    public static bool Allows(long usage, long? limit, int count) => limit is not { } l || usage + count <= Ceiling(l);
}
