using System.Text.Json.Nodes;

namespace Karry.Modules.Identity.Infrastructure;

/// <summary>The account and organization attributes Karry sets in Keycloak.</summary>
internal static class KeycloakAttributes
{
    public const string Tenant = "tenant_id";

    public const string PlatformRole = "platform_role";

    /// <summary>The JSON list contains this value.</summary>
    public static bool Holds(JsonNode? list, string value) =>
        list is JsonArray array && array.Any(item => item?.GetValue<string>() == value);
}
