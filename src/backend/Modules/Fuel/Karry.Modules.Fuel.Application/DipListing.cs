using Karry.Modules.Fuel.Domain;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Fuel.Application;

/// <summary>The dips of a storage the caller sees (US-P3-FUEL-04 AC1).</summary>
public sealed class DipListing(IDipStore dips, StorageOperations storages)
{
    /// <summary>The most dips one list holds.</summary>
    public const int MaxTake = 200;

    public async Task<Result<IReadOnlyList<FuelDip>>> ListAsync(StorageId id, CancellationToken cancellationToken)
    {
        var storage = await storages.GetAsync(id, cancellationToken).ConfigureAwait(false);
        return storage.IsSuccess
            ? Result.Success(await dips.ListAsync(id, MaxTake, cancellationToken).ConfigureAwait(false))
            : storage.Error;
    }
}
