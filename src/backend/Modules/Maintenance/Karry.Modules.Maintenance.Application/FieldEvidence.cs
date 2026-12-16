using Karry.BuildingBlocks.Entitlements;
using Karry.BuildingBlocks.Sync;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Identity.Contracts;
using Karry.Modules.Maintenance.Domain;
using Karry.Modules.Trust.Contracts;
using Karry.SharedKernel.Entitlements;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Maintenance.Application;

/// <summary>The envelope Trust keeps for a signed field record, and whether the company's plan has maintenance at all.</summary>
public sealed class FieldEvidence(IEnvelopeRecorder envelopes, IEntitlementResolver entitlements, ITenantContext tenant)
{
    public TenantId Company => tenant.Current ?? throw new InvalidOperationException("A sync command is handled in its tenant.");

    /// <summary>Whether the company's plan has maintenance (US-P4-MNT-08 is a feature of it).</summary>
    public async Task<bool> PlanHasMaintenanceAsync(CancellationToken cancellationToken) =>
        (await entitlements.ResolveAsync(Company, cancellationToken).ConfigureAwait(false)).Features.Contains(Features.Maintenance);

    /// <summary>The envelope with the device's signature; a final rejection when Trust refuses it.</summary>
    public async Task<HandlerOutcome.Rejected?> RecordAsync(VerifiedCommand command, ISyncTransaction transaction, SignedPayload payload, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentNullException.ThrowIfNull(payload);
        var submission = new EnvelopeSubmission(Company.Value, command.DeviceId, command.CommandId, payload.Envelope, payload.DeviceSignature, command.ReceivedAt);
        var outcome = await envelopes.RecordAsync(transaction.Connection, transaction.Transaction, submission, cancellationToken).ConfigureAwait(false);
        return outcome is EnvelopeOutcome.Refused refused ? new HandlerOutcome.Rejected(refused.Code, Retryable: false) : null;
    }
}

/// <summary>Who signed a field record: whether they may sign on the site, whether the work is planned for them, and the name the work order carries for them.</summary>
public sealed class FieldSigners(IFieldSigners signers, IUserNames names, INoticeAudiences audiences, TimeProvider clock)
{
    /// <summary>Whether the signer is one of the people (sign-in subjects) the work is planned for.</summary>
    public async Task<bool> PlannedForAsync(IReadOnlyList<string> planned, Guid signer, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(planned);
        foreach (var subject in planned)
        {
            if (await audiences.UserIdOfAsync(subject, cancellationToken).ConfigureAwait(false) == signer)
            {
                return true;
            }
        }

        return false;
    }

    public async Task<bool> RefusedAsync(Guid signer, Guid siteId, CancellationToken cancellationToken) =>
        await signers.RefusalAsync(signer, siteId, cancellationToken).ConfigureAwait(false) is not null;

    /// <summary>The signer as the one who asked: their name, else their ID.</summary>
    public async Task<Doer> AsDoerAsync(Guid signer, CancellationToken cancellationToken)
    {
        var found = await names.ByIdAsync([signer], cancellationToken).ConfigureAwait(false);
        return new Doer(clock, found.GetValueOrDefault(signer) ?? signer.ToString("D"));
    }
}
