using Karry.BuildingBlocks.Sync;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Identity.Contracts;
using Karry.Modules.Inventory.Domain;
using Karry.Modules.Trust.Contracts;

namespace Karry.Modules.Inventory.Application;

/// <summary>From which site, and when, a signed issue was handed over.</summary>
public sealed record HandedOver(Guid SiteId, DateTimeOffset At);

/// <summary>What a signed issue leaves beside itself in the upload's transaction: both envelopes, checked and stored by Trust; and what is off about who signed where.</summary>
public sealed class IssueEvidence(IEnvelopeRecorder envelopes, IFieldSigners signers, KeeperCheck keepers, ITenantContext tenant)
{
    /// <summary>Both envelopes, the issuer's then the receiver's; a final rejection when Trust refuses either.</summary>
    public async Task<HandlerOutcome.Rejected?> RecordAsync(VerifiedCommand command, ISyncTransaction transaction, CoSignedPayload payload, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentNullException.ThrowIfNull(payload);
        var company = tenant.Current ?? throw new InvalidOperationException("A sync command is handled in its tenant.");
        foreach (var one in new[] { payload.First, payload.Second })
        {
            var submission = new EnvelopeSubmission(company.Value, command.DeviceId, command.CommandId, one.Envelope, one.DeviceSignature, command.ReceivedAt);
            if (await envelopes.RecordAsync(transaction.Connection, transaction.Transaction, submission, cancellationToken).ConfigureAwait(false) is EnvelopeOutcome.Refused refused)
            {
                return new HandlerOutcome.Rejected(refused.Code, Retryable: false);
            }
        }

        return null;
    }

    public async Task<IReadOnlyList<string>> FlagsAsync(IssueSigners people, HandedOver handed, Warehouse store, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(people);
        ArgumentNullException.ThrowIfNull(handed);
        ArgumentNullException.ThrowIfNull(store);
        var flags = new List<string>();
        if (store.SiteId != handed.SiteId)
        {
            flags.Add(SignedIssueFlags.StoreNotOnSite);
        }

        if (await RefusedAsync(people.Issuer, handed.SiteId, cancellationToken).ConfigureAwait(false))
        {
            flags.Add(SignedIssueFlags.SignerNotAllowed);
        }

        if (await keepers.IsOutsiderAsync(store, people.Issuer, handed.At, cancellationToken).ConfigureAwait(false))
        {
            flags.Add(SignedIssueFlags.SignerNotKeeper);
        }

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
