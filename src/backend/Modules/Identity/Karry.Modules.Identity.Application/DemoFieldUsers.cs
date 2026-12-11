using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Identity.Domain;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Identity.Application;

/// <summary>A made-up person of a demo company's field crew.</summary>
public sealed record DemoPerson(string FirstName, string LastName, string EmployeeId, string Role);

/// <summary>
/// The field crew of a generated demo company (ADR-0054): people with fictional names and an employee ID, no e-mail address
/// or phone number (so nothing can be sent to them), no sign-in account outside the company. They are the people whose
/// signatures the generated records carry.
/// </summary>
public sealed class DemoFieldUsersSeeder(IIdentityStore store, ITenantContext context, TimeProvider clock)
{
    /// <summary>Creates the people; their user IDs by employee ID.</summary>
    public async Task<IReadOnlyDictionary<string, Guid>> SeedAsync(TenantId tenant, IReadOnlyList<DemoPerson> people, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(people);
        context.Set(tenant);
        var created = new Dictionary<string, Guid>(StringComparer.Ordinal);
        foreach (var person in people)
        {
            var roles = new[] { new RoleAssignment(person.Role, null) };
            var user = UserAccount.CreateFieldUser(clock, tenant, new NewFieldUser(person.FirstName, person.LastName, person.EmployeeId, DemoUsersSeeder.DemoPin, roles, "demo-company")).Value;
            created[person.EmployeeId] = (await store.AddAsync(user, null, cancellationToken).ConfigureAwait(false)).Value.Id.Value;
        }

        return created;
    }
}
