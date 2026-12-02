using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Devices;
using Karry.BuildingBlocks.Persistence;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Weighbridge.Domain;
using Karry.SharedKernel.Results;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Weighbridge.Application;

/// <summary>The numbering of a company (RLS: the current company only).</summary>
public interface INumberingStore
{
    /// <summary>
    /// Reserves a block on the site's counter under a row lock (<c>SELECT … FOR UPDATE</c>), in one transaction with the
    /// block and its ledger entry; the counter is created at 1 the first time.
    /// </summary>
    Task<Result<NumberBlock>> ReserveAsync(Guid siteId, Func<SiteTicketCounter, Result<NumberBlock>> reserve, CancellationToken cancellationToken);

    Task<NumberingSettings?> SettingsAsync(CancellationToken cancellationToken);

    Task<NumberBlock?> FindBlockAsync(NumberBlockId id, CancellationToken cancellationToken);

    /// <summary>Blocks of a site or of a desk, newest first; open ones only unless <paramref name="includeClosed"/>.</summary>
    Task<IReadOnlyList<NumberBlock>> BlocksAsync(BlockFilter filter, bool includeClosed, CancellationToken cancellationToken);

    /// <summary>Saves the settings (added the first time) or a block; false when someone changed it meanwhile.</summary>
    Task<bool> TrySaveAsync(object changed, CancellationToken cancellationToken);
}

/// <summary>Which blocks: of one site, of one desk (either may be null for any).</summary>
public sealed record BlockFilter(Guid? SiteId, Guid? DeviceId);

/// <summary>What a desk learns about its numbering: the company's policy and its own open blocks.</summary>
public sealed record DeskNumbering(NumberingPolicy Policy, IReadOnlyList<NumberBlock> Blocks);

/// <summary>
/// Ticket numbering (ADR-0043): desks reserve blocks of their site's numbers while online; the company chooses what a
/// desk with no number left may do; an administrator voids what a block has left (a desk retired). Numbers are never
/// released.
/// </summary>
public sealed class NumberingOperations(INumberingStore store, ICallerAccess caller, ITenantContext tenant, TimeProvider clock)
{
    public static readonly Error BlockNotFound = Error.NotFound("weighbridge.block_not_found", "No such block of numbers in this company.");

    private TenantId Tenant => tenant.Current ?? throw new InvalidOperationException("Weighbridge needs a tenant.");

    /// <summary>
    /// The next block of the desk's own site (never another: the site is the device's, from its signed request), of
    /// <paramref name="size"/> numbers (default <see cref="SiteTicketCounter.DefaultBlockSize"/>).
    /// </summary>
    public Task<Result<NumberBlock>> ReserveAsync(DeviceCaller desk, int? size, CancellationToken cancellationToken)
    {
        var request = new BlockRequest(desk.DeviceId, size ?? SiteTicketCounter.DefaultBlockSize, DeskActor(desk));
        return store.ReserveAsync(desk.SiteId, counter => counter.Reserve(clock, request), cancellationToken);
    }

    public async Task<DeskNumbering> DeskAsync(DeviceCaller desk, CancellationToken cancellationToken)
    {
        var policy = await PolicyAsync(cancellationToken).ConfigureAwait(false);
        var blocks = await store.BlocksAsync(new BlockFilter(desk.SiteId, desk.DeviceId), includeClosed: false, cancellationToken).ConfigureAwait(false);
        return new DeskNumbering(policy, blocks);
    }

    public async Task<NumberingSettings> SettingsAsync(CancellationToken cancellationToken) =>
        await store.SettingsAsync(cancellationToken).ConfigureAwait(false) ?? NumberingSettings.Default(clock, Tenant);

    /// <summary>Sets the company's policy; <paramref name="expectedVersion"/>: the settings version the form was filled from (H-C1).</summary>
    public async Task<Result<NumberingSettings>> SetPolicyAsync(string? policy, uint? expectedVersion, CancellationToken cancellationToken)
    {
        var wanted = NumberingRules.Policy(policy);
        if (!wanted.IsSuccess)
        {
            return wanted.Error;
        }

        var settings = await SettingsAsync(cancellationToken).ConfigureAwait(false);
        if (!RecordVersions.Matches(settings.Version, expectedVersion))
        {
            return RecordVersions.Conflict;
        }

        if (!settings.Change(clock, wanted.Value, caller.Subject))
        {
            return settings;
        }

        return await store.TrySaveAsync(settings, cancellationToken).ConfigureAwait(false) ? settings : RecordVersions.Conflict;
    }

    public Task<IReadOnlyList<NumberBlock>> BlocksAsync(BlockFilter filter, bool includeClosed, CancellationToken cancellationToken) =>
        store.BlocksAsync(filter, includeClosed, cancellationToken);

    /// <summary>Voids what an open block has left (ADR-0043 §1): those numbers are never issued, and the ledger says why.</summary>
    public async Task<Result<VoidRange>> VoidAsync(NumberBlockId id, string? reason, CancellationToken cancellationToken)
    {
        if (await store.FindBlockAsync(id, cancellationToken).ConfigureAwait(false) is not { } block)
        {
            return BlockNotFound;
        }

        var voided = block.VoidRest(clock, reason, caller.Subject);
        if (!voided.IsSuccess)
        {
            return voided;
        }

        return await store.TrySaveAsync(block, cancellationToken).ConfigureAwait(false) ? voided : RecordVersions.Conflict;
    }

    private async Task<NumberingPolicy> PolicyAsync(CancellationToken cancellationToken) =>
        (await store.SettingsAsync(cancellationToken).ConfigureAwait(false))?.Policy ?? NumberingPolicy.OnlineOnly;

    /// <summary>A desk acting on its own (no person signed in): the ledger names the device.</summary>
    private static string DeskActor(DeviceCaller desk) => $"device:{desk.DeviceId:D}";
}
