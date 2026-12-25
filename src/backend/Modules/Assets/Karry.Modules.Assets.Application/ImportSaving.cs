using Karry.BuildingBlocks.Imports;

namespace Karry.Modules.Assets.Application;

/// <summary>The end of an Assets import commit: nothing when an error remains, else the whole file in one save.</summary>
internal static class ImportSaving
{
    public static async Task<ImportCommit> SaveAsync(ImportValidation validation, Action create, IAssetStore store, CancellationToken cancellationToken)
    {
        if (validation.HasErrors)
        {
            return new ImportCommit(validation, 0, 0, 0);
        }

        create();
        return await store.TrySaveAllAsync(cancellationToken).ConfigureAwait(false) ? ImportCommits.Of(validation) : ImportCommits.DataChanged(validation);
    }
}
