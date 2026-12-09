using Karry.Modules.Fuel.Domain;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Fuel.Application;

/// <summary>The deliveries of a storage the caller sees (US-P3-FUEL-02).</summary>
public sealed class DeliveryListing(IDeliveryStore deliveries, StorageOperations storages)
{
    public async Task<Result<IReadOnlyList<FuelDelivery>>> ListAsync(StorageId id, CancellationToken cancellationToken)
    {
        var storage = await storages.GetAsync(id, cancellationToken).ConfigureAwait(false);
        return storage.IsSuccess
            ? Result.Success(await deliveries.ListAsync(id, DipListing.MaxTake, cancellationToken).ConfigureAwait(false))
            : storage.Error;
    }
}
