using System.Globalization;
using Karry.BuildingBlocks.Persistence;
using Karry.Modules.Identity.Contracts;
using Karry.Modules.Inventory.Domain;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Inventory.Application;

/// <summary>What was found out of where the parts of a signed issue came from; none when the stock itself was put right.</summary>
public sealed record PostUnpostedRequest
{
    public IReadOnlyList<IssueCorrection>? Corrections { get; init; }
}

/// <summary>The issues a store could not post, with the names of who signed, by user ID.</summary>
public sealed record StoreUnposted(IReadOnlyList<SignedUnposted> Items, IReadOnlyDictionary<Guid, string> Names);

/// <summary>Who people are: their names, and the tablet account of someone signed in to the portal.</summary>
public sealed record SignerDirectory(IUserNames Names, IReviewers Accounts);

/// <summary>Signed issues the stock could not post, settled by a person (ADR-0059 §5): posted once the stock is right, or closed with a reason.</summary>
public sealed class IssueSettling(ISignedIssueStore issues, IStockStore stock, IssuePosting posting, StockAccess access, SignerDirectory people, TimeProvider clock)
{
    /// <summary>Closing leaves parts out of the ledger, so it takes who approves corrections.</summary>
    private static readonly (string Permission, Error Refusal) Closers = (InventoryPermissions.StockApproveAdjustment, UnpostedIssue.Forbidden);

    public async Task<Result<StoreUnposted>> ListAsync(WarehouseId warehouse, CancellationToken cancellationToken)
    {
        var store = await access.ReadingAsync(warehouse, cancellationToken).ConfigureAwait(false);
        return store.IsSuccess ? await NamedAsync(await issues.UnpostedAsync(warehouse, cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false) : store.Error;
    }

    /// <summary>Posts it as signed, or from where the parts are now known to have come.</summary>
    public async Task<Result<StoreUnposted>> PostAsync(WarehouseId warehouse, SignedIssueId id, PostUnpostedRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var store = await access.IssuingAsync(warehouse, cancellationToken).ConfigureAwait(false);
        return store.IsSuccess
            ? await stock.PostingAsync(() => PostOneAsync(store.Value, id, request.Corrections ?? [], cancellationToken), cancellationToken).ConfigureAwait(false)
            : store.Error;
    }

    public async Task<Result<StoreUnposted>> CloseAsync(WarehouseId warehouse, SignedIssueId id, string? reason, CancellationToken cancellationToken)
    {
        var store = await access.DecidingAsync(warehouse, Closers, cancellationToken).ConfigureAwait(false);
        return store.IsSuccess
            ? await stock.PostingAsync(() => CloseOneAsync(store.Value, id, reason, cancellationToken), cancellationToken).ConfigureAwait(false)
            : store.Error;
    }

    private async Task<Result<StoreUnposted>> PostOneAsync(Warehouse store, SignedIssueId id, IReadOnlyList<IssueCorrection> corrections, CancellationToken cancellationToken)
    {
        if (await FindAsync(store, id, cancellationToken).ConfigureAwait(false) is not { } found)
        {
            return UnpostedIssue.NotFound;
        }

        var settled = found.Unposted.Post(clock, corrections, access.Subject);
        if (!settled.IsSuccess)
        {
            return settled.Error;
        }

        var lines = UnpostedIssue.Corrected(found.Issue.Lines, corrections);
        if (!lines.IsSuccess)
        {
            return Abandoned(lines.Error);
        }

        var target = await posting.FindAsync(found.Issue.Target, cancellationToken).ConfigureAwait(false);
        if (!target.IsSuccess)
        {
            return Abandoned(target.Error);
        }

        var posted = await posting.PostAsync(store, (target.Value.Target, lines.Value), new IssueWord(found.Issue.IssuerId.ToString("D", CultureInfo.InvariantCulture), id), cancellationToken).ConfigureAwait(false);
        return posted.IsSuccess ? await SavedAsync(found, cancellationToken).ConfigureAwait(false) : Abandoned(posted.Error);
    }

    private async Task<Result<StoreUnposted>> CloseOneAsync(Warehouse store, SignedIssueId id, string? reason, CancellationToken cancellationToken)
    {
        if (await FindAsync(store, id, cancellationToken).ConfigureAwait(false) is not { } found)
        {
            return UnpostedIssue.NotFound;
        }

        if (access.Subject is not { } subject)
        {
            return UnpostedIssue.Forbidden;
        }

        var account = await people.Accounts.FieldAccountOfAsync(subject, cancellationToken).ConfigureAwait(false);
        if (account == found.Issue.IssuerId || account == found.Issue.ReceiverId)
        {
            return UnpostedIssue.ClosedBySigner;
        }

        var closed = found.Unposted.Close(clock, reason, subject);
        return closed.IsSuccess ? await SavedAsync(found, cancellationToken).ConfigureAwait(false) : closed.Error;
    }

    private Error Abandoned(Error error)
    {
        stock.Forget();
        return error;
    }

    private async Task<SignedUnposted?> FindAsync(Warehouse store, SignedIssueId id, CancellationToken cancellationToken) =>
        await issues.FindUnpostedAsync(id, cancellationToken).ConfigureAwait(false) is { } found && found.Unposted.WarehouseId == store.Id ? found : null;

    private async Task<Result<StoreUnposted>> SavedAsync(SignedUnposted settled, CancellationToken cancellationToken) =>
        await stock.TrySaveAsync(cancellationToken).ConfigureAwait(false) ? await NamedAsync([settled], cancellationToken).ConfigureAwait(false) : RecordVersions.Conflict;

    private async Task<StoreUnposted> NamedAsync(IReadOnlyList<SignedUnposted> items, CancellationToken cancellationToken)
    {
        Guid[] signers = [.. items.SelectMany(one => new[] { one.Issue.IssuerId, one.Issue.ReceiverId }).Distinct()];
        return new(items, await people.Names.ByIdAsync(signers, cancellationToken).ConfigureAwait(false));
    }
}
