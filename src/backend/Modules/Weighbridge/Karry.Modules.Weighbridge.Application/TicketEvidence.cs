using Karry.BuildingBlocks.Sync;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Identity.Contracts;
using Karry.Modules.Trust.Contracts;
using Karry.Modules.Verification.Contracts;
using Karry.Modules.Weighbridge.Domain;

namespace Karry.Modules.Weighbridge.Application;

/// <summary>
/// What a signed ticket leaves beside itself in the upload's transaction (ADR-0044 §3, §6): its envelope, checked and
/// stored by Trust, and once the ticket is issued, its review item, so the ticket, its envelope and its review commit together.
/// </summary>
public sealed class TicketEvidence(IEnvelopeRecorder envelopes, IReviewIntake reviews, IFieldSigners signers, ITenantContext tenant)
{
    /// <summary>Whether the envelope's signer may not sign on the desk's site now (Identity: a field user with a role there).</summary>
    public async Task<bool> SignerRefusedAsync(Guid signer, Guid siteId, CancellationToken cancellationToken) =>
        await signers.RefusalAsync(signer, siteId, cancellationToken).ConfigureAwait(false) is not null;

    /// <summary>The envelope with the device's signature; a final rejection when Trust refuses it.</summary>
    public async Task<HandlerOutcome.Rejected?> RecordAsync(VerifiedCommand command, ISyncTransaction transaction, SignedPayload payload, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentNullException.ThrowIfNull(payload);
        var company = tenant.Current ?? throw new InvalidOperationException("A sync command is handled in its tenant.");
        var submission = new EnvelopeSubmission(company.Value, command.DeviceId, command.CommandId, payload.Envelope, payload.DeviceSignature, command.ReceivedAt);
        var outcome = await envelopes.RecordAsync(transaction.Connection, transaction.Transaction, submission, cancellationToken).ConfigureAwait(false);
        return outcome is EnvelopeOutcome.Refused refused ? new HandlerOutcome.Rejected(refused.Code, Retryable: false) : null;
    }

    /// <summary>
    /// The issued ticket up for review (US-P3-WB-01 AC6): its weighmaster produced it, it covers the two passes, its hash
    /// is the signed record's, and its flags (a stored tare, an override) are the reviewer's to look at. A ticket names no
    /// machine, so nobody is kept from deciding on it for having operated one.
    /// </summary>
    public Task SubmitAsync(ISyncTransaction transaction, ScaleTicket ticket, string recordHash, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentNullException.ThrowIfNull(ticket);
        var submission = new ReviewSubmission(
            ReviewRecordTypes.ScaleTicket, ticket.Id.Value, RecordVersion: 1, recordHash, ticket.SiteId, ticket.Weighmaster, AssetId: null,
            ticket.FirstPass.At, ticket.SecondPass.At, ticket.Flags);
        return reviews.SubmitAsync(transaction.Connection, transaction.Transaction, submission, cancellationToken);
    }
}
