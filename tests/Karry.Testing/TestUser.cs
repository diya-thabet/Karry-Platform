namespace Karry.Testing;

/// <summary>An enabled user a test creates in the realm.</summary>
public sealed record TestUser(string Username, string Password)
{
    public IReadOnlyDictionary<string, string> Attributes { get; init; } = new Dictionary<string, string>();

    public IReadOnlyCollection<string> RealmRoles { get; init; } = [];
}
