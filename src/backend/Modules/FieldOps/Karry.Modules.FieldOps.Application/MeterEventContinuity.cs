using System.Data.Common;
using Karry.BuildingBlocks.Sync;
using Karry.Modules.Assets.Contracts;
using Karry.Modules.Integrity.Contracts;

namespace Karry.Modules.FieldOps.Application;

/// <summary>
/// A meter event was recorded in Assets: the meter's continuity is evaluated again (ADR-0036 §4, TC-P2-FO-009), in the
/// Assets dispatcher's transaction: the gap the event explains closes, one it contradicts opens. Idempotent (a
/// redelivery syncs the same findings).
/// </summary>
public sealed class MeterEventContinuity(IShiftEntryStore store, IMeterEvents events, IMeterDirectory meters, IIntegrityFlags integrity) : IMeterEventSubscriber
{
    public async Task HandleAsync(MeterEventSummary meterEvent, DbConnection connection, DbTransaction transaction, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(meterEvent);
        var joined = new Joined(connection, transaction);
        await store.JoinAsync(joined, cancellationToken).ConfigureAwait(false);
        if (await meters.FindAsync(meterEvent.MeterId, cancellationToken).ConfigureAwait(false) is not { } meter)
        {
            return;
        }

        await IntegrityFindings.SyncContinuityAsync(new FindingsTarget(store, integrity, joined), events, new MeterAt(meter.MeterId, meter.Kind, null), cancellationToken)
            .ConfigureAwait(false);
    }

    private sealed record Joined(DbConnection Connection, DbTransaction Transaction) : ISyncTransaction;
}
