using System.Data.Common;
using Karry.Modules.Verification.Contracts;

namespace Karry.Modules.Weighbridge.Application;

/// <summary>
/// What Verification asks Weighbridge about a ticket under review (ADR-0037 §4, ADR-0044 §6). A ticket names no machine,
/// so nobody operated one for it; and a ticket is never corrected in place: a wrong one is reversed and issued again (P3.6),
/// so a controller rejects it with a reason instead.
/// </summary>
public sealed class TicketReviewRecords : IReviewableRecords
{
    /// <summary>The refusal of a correction: a ticket is reversed, never changed.</summary>
    public const string NotCorrectable = "weighbridge.ticket_not_correctable";

    public string RecordType => ReviewRecordTypes.ScaleTicket;

    public Task<bool> OperatedAsync(Guid person, Guid assetId, DateTimeOffset from, DateTimeOffset? to, CancellationToken cancellationToken) =>
        Task.FromResult(false);

    public Task<CorrectionOutcome> CorrectAsync(DbConnection connection, DbTransaction transaction, CorrectionRequest request, CancellationToken cancellationToken) =>
        Task.FromResult<CorrectionOutcome>(new CorrectionOutcome.Refused(NotCorrectable, "A scale ticket is not corrected: reject it, and the site reverses and issues it again."));
}
