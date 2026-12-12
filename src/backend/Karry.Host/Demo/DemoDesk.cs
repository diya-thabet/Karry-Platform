using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Devices;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Materials.Contracts;
using Karry.Modules.Sales.Application;
using Karry.Modules.Weighbridge.Application;
using Karry.SharedKernel.Tenancy;

namespace Karry.Host.Demo;

/// <summary>What the weighbridge is set up from: the site that has it, the tablet that is its desk, and the history's tickets.</summary>
internal sealed record DemoDeskSetup(DemoPlace Place, DemoTablet Tablet, DemoHistory History);

/// <summary>
/// The demo company's weighbridge: the price and the trucks its tickets need, and the desk's block of numbers. Made on the
/// demo's clock, before the first record: a price list never starts in the past.
/// </summary>
internal sealed record DemoDesk(Guid Product, IReadOnlyDictionary<string, Guid> Trucks, long FirstNumber)
{
    private const decimal PricePerTonne = 32m;

    public static async Task<DemoDesk> OpenAsync(IServiceProvider services, DemoDeskSetup setup, CancellationToken cancellationToken)
    {
        var (place, tablet, history) = setup;
        var now = services.GetRequiredService<TimeProvider>().GetUtcNow();
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        await using var seeding = services.CreateAsyncScope();
        var trucks = history.Trucks.Select(t => new TruckInput(t.Plate, HaulerId: null, new TareInput(t.TareKg, today, "weighed"), t.MaxPayloadKg, t.Axles)).ToArray();
        await seeding.ServiceProvider.GetRequiredService<DemoTrucksSeeder>().SeedAsync(place.Tenant, trucks, cancellationToken).ConfigureAwait(false);

        await using var admin = services.CreateAsyncScope();
        DemoCaller.ActAsTenantAdmin(admin.ServiceProvider, place.Tenant);
        var product = await SellAsync(admin.ServiceProvider, place.Site, today, cancellationToken).ConfigureAwait(false);

        var registry = admin.ServiceProvider.GetRequiredService<TruckOperations>();
        var ids = new Dictionary<string, Guid>(StringComparer.Ordinal);
        foreach (var truck in history.Trucks)
        {
            var found = await registry.SearchAsync(truck.Plate, status: null, haulerId: null, cancellationToken).ConfigureAwait(false);
            ids[truck.Id] = found.Value.Single().Id.Value;
        }

        var size = history.Events.Count(e => e.Kind == "tickets");
        var caller = new DeviceCaller(tablet.DeviceId, place.Site, Revoked: false, now);
        return new DemoDesk(product, ids, await ReserveAsync(services, (place.Tenant, caller), size, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>
    /// The product sold over the weighbridge and its price from the demo's today. Not <c>DemoSalesSeeder</c>: that one dates
    /// its price list by the real clock, and every ticket of the history would have no price.
    /// </summary>
    private static async Task<Guid> SellAsync(IServiceProvider admin, Guid site, DateOnly today, CancellationToken cancellationToken)
    {
        var material = (await admin.GetRequiredService<IMaterialDirectory>().ListAsync(cancellationToken).ConfigureAwait(false))[0];
        var product = await admin.GetRequiredService<ProductOperations>().CreateAsync(new ProductInput("G-0/31.5", material.Name, material.Id, "t"), cancellationToken).ConfigureAwait(false);
        var id = product.IsSuccess ? product.Value.Id.Value : throw new InvalidOperationException($"Demo product: {product.Error.Code}");
        var price = new PriceListInput(site, CustomerId: null, "TND", today, [new PriceLineInput(id, PricePerTonne)]);
        var listed = await admin.GetRequiredService<PriceListOperations>().CreateAsync(price, cancellationToken).ConfigureAwait(false);
        return listed.IsSuccess ? id : throw new InvalidOperationException($"Demo price list: {listed.Error.Code}");
    }

    private static async Task<long> ReserveAsync(IServiceProvider services, (TenantId Tenant, DeviceCaller Caller) desk, int size, CancellationToken cancellationToken)
    {
        await using var scope = services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(desk.Tenant);
        var block = await scope.ServiceProvider.GetRequiredService<NumberingOperations>().ReserveAsync(desk.Caller, size, cancellationToken).ConfigureAwait(false);
        return block.IsSuccess ? block.Value.First : throw new InvalidOperationException($"Demo number block: {block.Error.Code}");
    }
}
