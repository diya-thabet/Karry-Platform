namespace Karry.Testing;

/// <summary>Who holds which default role in a host under test: <paramref name="Everyone"/>'s, except the subjects named below.</summary>
public sealed record TestRoles(string Everyone)
{
    /// <summary>The token subjects who hold their own default role instead.</summary>
    public IReadOnlyDictionary<string, string> BySubject { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>The site a subject's role is limited to; read at each request, so a test can add a site it just created.</summary>
    public IReadOnlyDictionary<string, Guid> SiteOf { get; init; } = new Dictionary<string, Guid>();

    /// <summary>A second role a subject holds across the company (two assignments).</summary>
    public IReadOnlyDictionary<string, string> AlsoTenantWide { get; init; } = new Dictionary<string, string>();
}
