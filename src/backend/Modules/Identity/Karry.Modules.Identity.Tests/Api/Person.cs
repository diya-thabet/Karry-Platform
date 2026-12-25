namespace Karry.Modules.Identity.Tests.Api;

/// <summary>A user to seed: an office user is known by their Keycloak subject, a field user by their employee ID.</summary>
public sealed record Person
{
    public required string Kind { get; init; }

    public required IReadOnlyList<(string Role, Guid? Site)> Roles { get; init; }

    public string? Subject { get; init; }

    public string? EmployeeId { get; init; }

    public static Person Office(string subject, params (string Role, Guid? Site)[] roles) => new() { Kind = "Office", Subject = subject, Roles = roles };

    public static Person Field(string? employeeId, params (string Role, Guid? Site)[] roles) => new() { Kind = "Field", EmployeeId = employeeId, Roles = roles };
}
