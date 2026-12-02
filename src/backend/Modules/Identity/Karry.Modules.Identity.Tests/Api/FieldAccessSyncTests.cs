using Karry.BuildingBlocks.Sync;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Identity.Infrastructure;
using Karry.SharedKernel.Identity;
using Karry.SharedKernel.Tenancy;
using Microsoft.Extensions.DependencyInjection;

namespace Karry.Modules.Identity.Tests.Api;

/// <summary>
/// The desk's <c>fieldAccess</c> collection (P3.5, ADR-0045 §10): per field user who may unlock a desk of the site, the
/// sensitive fields their roles show there, whole at every pull; nothing for a field tablet.
/// </summary>
[Trait("Story", "US-P3-WB-01")]
public sealed class FieldAccessSyncTests(IdentityHost host) : IClassFixture<IdentityHost>
{
    private static readonly Guid Site = Guid.Parse("01970000-0000-7000-8000-000000000d01");
    private static readonly Guid OtherSite = Guid.Parse("01970000-0000-7000-8000-000000000d02");

    [Fact]
    public async Task A_desk_gets_what_each_of_its_field_users_may_read_there_and_a_field_tablet_gets_nothing()
    {
        var members = new TenantMembers(host);
        var tenant = await members.TenantAsync();
        var seesPrices = await members.FieldUserAsync(tenant, ("commercial", Site));
        var companyWide = await members.FieldUserAsync(tenant, ("commercial", null));
        var operatorHere = await members.FieldUserAsync(tenant, ("operator", Site), ("commercial", OtherSite));
        var elsewhere = await members.FieldUserAsync(tenant, ("commercial", OtherSite));

        var desk = await ChangesAsync(tenant, new SyncScope(Guid.CreateVersion7(), Site) { Role = DeviceRoles.Weighbridge });
        var field = await ChangesAsync(tenant, new SyncScope(Guid.CreateVersion7(), Site));

        field.Should().BeEmpty();
        var delta = desk.Should().ContainSingle().Subject;
        (delta.Name, delta.Replace, delta.Removes.Count).Should().Be(("fieldAccess", true, 0));
        var rows = delta.Upserts.Cast<FieldAccessSyncRow>().ToDictionary(r => r.Id, r => r.Reads);
        rows.Keys.Should().BeEquivalentTo([seesPrices, companyWide, operatorHere], "the field users who may unlock a desk of the site");
        rows[seesPrices].Should().Equal(ProbeModule.UnitPrice);
        rows[companyWide].Should().Equal(ProbeModule.UnitPrice);
        rows[operatorHere].Should().BeEmpty("a role on another site shows nothing here");
        rows.Should().NotContainKey(elsewhere);
    }

    private async Task<IReadOnlyList<SyncDelta>> ChangesAsync(Guid tenant, SyncScope scope)
    {
        await using var services = host.Services.CreateAsyncScope();
        services.ServiceProvider.GetRequiredService<ITenantContext>().Set(new TenantId(tenant));
        var source = services.ServiceProvider.GetServices<ISyncSource>().Single(s => s.GetType().Name == "FieldAccessSync");
        return await source.ChangesAsync(scope, since: null, TestContext.Current.CancellationToken);
    }
}
