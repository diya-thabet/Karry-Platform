using Karry.BuildingBlocks.Sync;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Identity.Contracts;
using Karry.Modules.Inventory.Domain;
using Karry.Modules.Trust.Contracts;

namespace Karry.Modules.Inventory.Application;

/// <summary>From which site, and when, something was signed at a store.</summary>
public sealed record HandedOver(Guid SiteId, DateTimeOffset At);

/// <summary>What a record signed on the store tablet leaves beside itself in the upload's transaction: its envelopes, checked and stored by Trust; and what is off about who signed where.</summary>
public sealed class TabletEvidence(IEnvelopeRecorder envelopes, IFieldSigners signers, KeeperCheck keepers, ITenantContext tenant)
{
    /// <summary>Every envelope, in the order they were signed; a final rejection when Trust refuses one.</summary>
    public async Task<HandlerOutcome.Rejected?> RecordAsync(VerifiedCommand command, ISyncTransaction transaction, IReadOnlyList<SignedPayload> payloads, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentNullException.ThrowIfNull(payloads);
        var company = tenant.Current ?? throw new InvalidOperationException("A sync command is handled in its tenant.");
        foreach (var one in payloads)
        {
            var submission = new EnvelopeSubmission(company.Value, command.DeviceId, command.CommandId, one.Envelope, one.DeviceSignature, command.ReceivedAt);
            if (await envelopes.RecordAsync(transaction.Connection, transaction.Transaction, submission, cancellationToken).ConfigureAwait(false) is EnvelopeOutcome.Refused refused)
            {
                return new HandlerOutcome.Rejected(refused.Code, Retryable: false);
            }
        }

        return null;
    }

    /// <summary>What is off about a storekeeper signing at this store.</summary>
    public async Task<IReadOnlyList<string>> KeeperFlagsAsync(Guid signer, HandedOver handed, Warehouse store, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(handed);
        ArgumentNullException.ThrowIfNull(store);
        var flags = new List<string>();
        if (store.SiteId != handed.SiteId)
        {
            flags.Add(SignedIssueFlags.StoreNotOnSite);
        }

        if (await RefusedAsync(signer, handed.SiteId, cancellationToken).ConfigureAwait(false))
        {
            flags.Add(SignedIssueFlags.SignerNotAllowed);
        }

        if (await keepers.IsOutsiderAsync(store, signer, handed.At, cancellationToken).ConfigureAwait(false))
        {
            flags.Add(SignedIssueFlags.SignerNotKeeper);
        }

        return flags;
    }

    /// <summary>What is off about both people of a hand-over.</summary>
    public async Task<IReadOnlyList<string>> FlagsAsync(IssueSigners people, HandedOver handed, Warehouse store, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(people);
        ArgumentNullException.ThrowIfNull(handed);
        List<string> flags = [.. await KeeperFlagsAsync(people.Issuer, handed, store, cancellationToken).ConfigureAwait(false)];
        if (people.Receiver == people.Issuer)
        {
            flags.Add(SignedIssueFlags.ReceiverIsIssuer);
        }
        else if (await RefusedAsync(people.Receiver, handed.SiteId, cancellationToken).ConfigureAwait(false))
        {
            flags.Add(SignedIssueFlags.ReceiverNotAllowed);
        }

        return flags;
    }

    private async Task<bool> RefusedAsync(Guid person, Guid siteId, CancellationToken cancellationToken) =>
        await signers.RefusalAsync(person, siteId, cancellationToken).ConfigureAwait(false) is not null;
}
