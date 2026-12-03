using Karry.Modules.Weighbridge.Domain;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Weighbridge.Application;

/// <summary>
/// Checks what a corrected ticket says it replaces (ADR-0051 §3, US-P3-WB-02 AC2): an effective reversal of the original,
/// made at the desk's site, not yet corrected by another ticket. The original and its reversal are left as they are.
/// </summary>
public sealed class TicketCorrections(ITicketReversalStore reversals, ITicketStore tickets)
{
    /// <summary>Null when the ticket corrects nothing, or corrects what it may.</summary>
    public async Task<Error?> ProblemAsync(Guid siteId, TicketCorrection? corrects, CancellationToken cancellationToken)
    {
        if (corrects is null)
        {
            return null;
        }

        var reversal = await reversals.FindAsync(new TicketReversalId(corrects.ReversalId), cancellationToken).ConfigureAwait(false);
        if (ReversalRules.Corrects(corrects, reversal, siteId) is { } invalid)
        {
            return invalid;
        }

        return await tickets.CorrectedAsync(corrects.ReversalId, cancellationToken).ConfigureAwait(false) ? ReversalRules.CorrectionExists : null;
    }
}
