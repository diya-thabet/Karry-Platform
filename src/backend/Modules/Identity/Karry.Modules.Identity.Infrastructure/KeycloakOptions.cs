namespace Karry.Modules.Identity.Infrastructure;

/// <summary>Connection to the realm admin API (section <c>Identity:Keycloak</c>), as the <c>karry-identity</c> service account.</summary>
public sealed class KeycloakOptions
{
    public const string Section = "Identity:Keycloak";

    /// <summary>Keycloak root, e.g. <c>http://localhost:8080</c>.</summary>
    public Uri? BaseUrl { get; set; }

    public string Realm { get; set; } = "karry";

    public string ClientId { get; set; } = "karry-identity";

    public string? ClientSecret { get; set; }

    /// <summary>The app client whose redirect URIs get each tenant's address (field tablets sign in as devices, ADR-0028).</summary>
    public string PortalClientId { get; set; } = "karry-portal";

    public string MfaRole { get; set; } = "mfa-required";
}
