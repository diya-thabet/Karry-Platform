namespace Karry.BuildingBlocks.Imports;

/// <summary>What a file would do: its validation, and the sheets of the rows that add something new.</summary>
public sealed record ImportDraft<TSheet>(ImportValidation Validation, IReadOnlyList<TSheet> Adds);

/// <summary>
/// An import that adds what is new and changes what is known, all or nothing. A kind says how its rows are read
/// (<see cref="PrepareAsync"/>, which also applies the changes to what it already has), how a new one is added and how
/// everything is saved; checking and committing are the same for all of them.
/// </summary>
public abstract class AddingImport<TSheet> : IImportTarget
{
    public abstract string Kind { get; }

    public abstract string Permission { get; }

    public abstract IReadOnlyList<ImportColumn> Columns { get; }

    public abstract Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> ListsAsync(CancellationToken cancellationToken);

    public async Task<ImportValidation> ValidateAsync(IReadOnlyList<ImportRow> rows, CancellationToken cancellationToken) =>
        (await PrepareAsync(rows, cancellationToken).ConfigureAwait(false)).Validation;

    public async Task<ImportCommit> CommitAsync(IReadOnlyList<ImportRow> rows, CancellationToken cancellationToken)
    {
        var draft = await PrepareAsync(rows, cancellationToken).ConfigureAwait(false);
        if (draft.Validation.HasErrors)
        {
            return new ImportCommit(draft.Validation, 0, 0, 0);
        }

        foreach (var sheet in draft.Adds)
        {
            Add(sheet);
        }

        return await TrySaveAsync(cancellationToken).ConfigureAwait(false)
            ? ImportCommits.Of(draft.Validation)
            : ImportCommits.DataChanged(draft.Validation);
    }

    protected abstract Task<ImportDraft<TSheet>> PrepareAsync(IReadOnlyList<ImportRow> rows, CancellationToken cancellationToken);

    protected abstract void Add(TSheet sheet);

    /// <summary>Saves everything in one transaction; false when the data changed meanwhile.</summary>
    protected abstract Task<bool> TrySaveAsync(CancellationToken cancellationToken);
}
