using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Identity.Contracts;
using Karry.SharedKernel.Tenancy;
using Microsoft.Extensions.DependencyInjection;

namespace Karry.Modules.Identity.Tests.Api;

/// <summary>The names the audit viewer shows for the people in the trail (ADR-0029 §2), on PostgreSQL with row-level security.</summary>
[Trait("Story", "US-P1-AUD-04")]
public sealed class UserNamesTests(IdentityHost host) : IClassFixture<IdentityHost>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Names_come_back_by_subject_and_only_for_people_of_the_current_company()
    {
        var members = new TenantMembers(host);
        var tenant = await members.TenantAsync();
        var other = await members.TenantAsync();
        var mine = $"names-{Guid.NewGuid():N}";
        var theirs = $"names-{Guid.NewGuid():N}";
        await members.InsertAsync(tenant, "Office", [("operator", null)], mine, employeeId: null);
        await members.InsertAsync(tenant, "Office", [("operator", null)], $"names-{Guid.NewGuid():N}", employeeId: null); // not asked for
        await members.InsertAsync(tenant, "Field", [("operator", null)], subject: null, employeeId: $"E-{Guid.NewGuid():N}"[..20]);
        await members.InsertAsync(other, "Office", [("operator", null)], theirs, employeeId: null);

        await using var scope = host.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(new TenantId(tenant));
        var names = await scope.ServiceProvider.GetRequiredService<IUserNames>().BySubjectAsync([mine, theirs, "nobody"], Ct);

        names.Should().BeEquivalentTo(new Dictionary<string, string> { [mine] = "Seeded Member" },
            "another company's people stay hidden and unknown subjects are left out");
    }

    [Fact]
    public async Task Names_come_back_by_user_id_field_people_included_and_only_for_the_current_company()
    {
        var members = new TenantMembers(host);
        var tenant = await members.TenantAsync();
        var other = await members.TenantAsync();
        var office = await members.InsertAsync(tenant, "Office", [("site-manager", null)], $"ids-{Guid.NewGuid():N}", employeeId: null);
        var field = await members.FieldUserAsync(tenant, ("operator", null));
        var theirs = await members.FieldUserAsync(other, ("operator", null));

        await using var scope = host.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(new TenantId(tenant));
        var names = await scope.ServiceProvider.GetRequiredService<IUserNames>().ByIdAsync([office, field, theirs, Guid.CreateVersion7()], Ct);

        names.Should().BeEquivalentTo(new Dictionary<Guid, string> { [office] = "Seeded Member", [field] = "Seeded Member" },
            "operators sign on tablets without an account; another company's people and unknown IDs are left out");
        (await scope.ServiceProvider.GetRequiredService<IUserNames>().ByIdAsync([], Ct)).Should().BeEmpty();
    }

    [Fact]
    public async Task The_roster_is_everyone_of_the_current_company_who_can_sign_in()
    {
        var members = new TenantMembers(host);
        var tenant = await members.TenantAsync();
        var (mine, theirs) = ($"roster-{Guid.NewGuid():N}", $"roster-{Guid.NewGuid():N}");
        await members.InsertAsync(tenant, "Office", [("operator", null)], mine, employeeId: null);
        await members.FieldUserAsync(tenant, ("operator", null));
        await members.InsertAsync(await members.TenantAsync(), "Office", [("operator", null)], theirs, employeeId: null);

        await using var scope = host.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(new TenantId(tenant));
        var everyone = await scope.ServiceProvider.GetRequiredService<IUserRoster>().EveryoneAsync(Ct);

        everyone.Should().BeEquivalentTo(new Dictionary<string, string> { [mine] = "Seeded Member" },
            "a field account has no sign-in of its own, and another company's people stay hidden");
    }

    [Fact]
    [Trait("Story", "US-P4-MNT-09")]
    public async Task Someone_who_only_signs_on_tablets_can_be_planned_and_is_found_by_their_planning_subject()
    {
        var members = new TenantMembers(host);
        var tenant = await members.TenantAsync();
        var mine = $"plan-{Guid.NewGuid():N}";
        var office = await members.InsertAsync(tenant, "Office", [("operator", null)], mine, employeeId: null);
        var mechanic = await members.FieldUserAsync(tenant, ("mechanic", null));
        var theirs = await members.FieldUserAsync(await members.TenantAsync(), ("mechanic", null));

        await using var scope = host.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(new TenantId(tenant));
        var plannable = await scope.ServiceProvider.GetRequiredService<IUserRoster>().PlannableAsync(Ct);

        var subject = $"user:{mechanic:D}";
        plannable.Keys.Should().BeEquivalentTo([mine, subject]);
        var audiences = scope.ServiceProvider.GetRequiredService<INoticeAudiences>();
        (await audiences.UserIdOfAsync(subject, Ct)).Should().Be(mechanic);
        (await audiences.UserIdOfAsync($"user:{office:D}", Ct)).Should().BeNull("an account with a sign-in is named by it alone");
        (await audiences.UserIdOfAsync($"user:{theirs:D}", Ct)).Should().BeNull("another company's people stay hidden");
        var access = scope.ServiceProvider.GetRequiredService<IAccessResolver>();
        (await access.AssignmentsAsync(new TenantId(tenant), subject, Ct)).Should().ContainSingle().Which.Role.Should().Be("mechanic");
    }

    [Fact]
    public async Task No_subjects_ask_nothing()
    {
        await using var scope = host.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(new TenantId(await new TenantMembers(host).TenantAsync()));

        (await scope.ServiceProvider.GetRequiredService<IUserNames>().BySubjectAsync([], Ct)).Should().BeEmpty();
    }
}
