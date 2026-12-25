using Karry.Modules.Assets.Domain;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Assets.Application;

/// <summary>The meters the caller may read or change, found through their asset.</summary>
internal sealed class CallersMeters(IMeterStore store, AssetOperations assets)
{
    /// <summary>The meter, when it is one of the asset's.</summary>
    public async Task<Meter?> OfAssetAsync(AssetId assetId, MeterId meterId, CancellationToken cancellationToken) =>
        await store.FindAsync(meterId, cancellationToken).ConfigureAwait(false) is { } meter && meter.AssetId == assetId ? meter : null;

    /// <summary>A meter of an asset the caller sees: the asset's own answer when they do not see it, 404 for another asset's meter.</summary>
    public async Task<Result<Meter>> VisibleAsync(AssetId assetId, MeterId meterId, CancellationToken cancellationToken)
    {
        var asset = await assets.GetAsync(assetId, cancellationToken).ConfigureAwait(false);
        if (!asset.IsSuccess)
        {
            return asset.Error;
        }

        return await OfAssetAsync(assetId, meterId, cancellationToken).ConfigureAwait(false) is { } meter ? meter : MeterOperations.NotFound;
    }

    /// <summary>A meter of an asset the caller manages, on an asset that is not disposed.</summary>
    public async Task<Result<Meter>> ManagedAsync(AssetId assetId, MeterId meterId, CancellationToken cancellationToken)
    {
        var asset = await CountingAssetAsync(assetId, cancellationToken).ConfigureAwait(false);
        if (!asset.IsSuccess)
        {
            return asset.Error;
        }

        return await OfAssetAsync(assetId, meterId, cancellationToken).ConfigureAwait(false) is { } meter ? meter : MeterOperations.NotFound;
    }

    public async Task<Result<Asset>> CountingAssetAsync(AssetId assetId, CancellationToken cancellationToken)
    {
        var asset = await assets.ManagedAsync(assetId, cancellationToken).ConfigureAwait(false);
        return !asset.IsSuccess || asset.Value.Status != AssetStatus.Disposed ? asset : AssetRules.Disposed;
    }
}
