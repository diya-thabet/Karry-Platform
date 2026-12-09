using Karry.Modules.Fuel.Domain;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Fuel.Application;

/// <summary>The dispenses of a storage the caller sees (US-P3-FUEL-02).</summary>
public sealed class DispenseListing(IDispenseStore dispenses, StorageOperations storages)
{
    public async Task<Result<IReadOnlyList<FuelDispense>>> ListAsync(StorageId id, CancellationToken cancellationToken)
    {
        var storage = await storages.GetAsync(id, cancellationToken).ConfigureAwait(false);
        return storage.IsSuccess
            ? Result.Success(await dispenses.ListAsync(id, DipListing.MaxTake, cancellationToken).ConfigureAwait(false))
            : storage.Error;
    }
}
