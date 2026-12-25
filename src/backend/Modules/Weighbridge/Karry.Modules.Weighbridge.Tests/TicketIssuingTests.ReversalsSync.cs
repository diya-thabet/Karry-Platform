using Karry.BuildingBlocks.Sync;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Weighbridge.Domain;
using Karry.Modules.Weighbridge.Infrastructure;
using Karry.SharedKernel.Identity;
using Karry.SharedKernel.Tenancy;
using Karry.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Karry.Modules.Weighbridge.Tests;

/// <summary>
/// The desk's <c>reversals</c> collection (P3.6 slice 5b, ADR-0051 §3): the site's reversals and where each stands, whole
/// at every pull, so the desk shows a controller's decision and offers a corrected ticket once one is effective.
/// </summary>
public sealed partial class TicketIssuingTests
{
    [Fact]
    [Trait("Story", "US-P3-WB-02")]
    public async Task A_desk_gets_its_sites_reversals_and_their_decisions_and_a_field_tablet_gets_nothing()
    {
        var (quarry, original) = await TicketAsync();
        var effective = await EffectiveAsync(quarry, original);
        var other = await IssuedAsync(quarry, Record(quarry, TicketNumber.Final(original.Number!.Value + 1)));
        var pending = (await RequestedAsync(quarry, other)).GetProperty("id").GetGuid();
        var site = await host.CreatedAsync(ApiCall.Post("/api/v1/organization/sites", OtherSite()) with { Token = quarry.Office.Token });

        var desk = await PulledAsync(quarry.Tenant, new SyncScope(quarry.Desk.Id, quarry.Site) { Role = DeviceRoles.Weighbridge });
        var elsewhere = await PulledAsync(quarry.Tenant, new SyncScope(Guid.CreateVersion7(), site) { Role = DeviceRoles.Weighbridge });
        var field = await PulledAsync(quarry.Tenant, new SyncScope(Guid.CreateVersion7(), quarry.Site));

        field.Should().BeEmpty();
        var delta = desk.Should().ContainSingle().Subject;
        (delta.Name, delta.Replace, delta.Removes.Count).Should().Be(("reversals", true, 0));
        delta.Upserts.Cast<ReversalSyncRow>().Should().BeEquivalentTo([
            new ReversalSyncRow(effective, original.Id.Value, "effective"),
            new ReversalSyncRow(pending, other.Id.Value, "pending"),
        ]);
        elsewhere.Should().ContainSingle().Which.Upserts.Should().BeEmpty("another site's desk sees none of them");
    }

    private async Task<IReadOnlyList<SyncDelta>> PulledAsync(Guid tenant, SyncScope scope)
    {
        await using var services = host.Services.CreateAsyncScope();
        services.ServiceProvider.GetRequiredService<ITenantContext>().Set(new TenantId(tenant));
        var source = services.ServiceProvider.GetServices<ISyncSource>().Single(s => s.GetType().Name == "ReversalsSync");
        return await source.ChangesAsync(scope, since: null, Ct);
    }
}
