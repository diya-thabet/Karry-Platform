using Karry.BuildingBlocks.Entitlements;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Billing.Domain;
using Karry.SharedKernel.Entitlements;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Billing.Application;

/// <summary>The current tenant's upgrade requests (tenant-owned, row-level security).</summary>
public interface IUpgradeRequestStore
{
    Task<IReadOnlyList<UpgradeRequest>> ListAsync(CancellationToken cancellationToken);

    Task<UpgradeRequest?> FindAsync(UpgradeRequestId id, CancellationToken cancellationToken);

    void Add(UpgradeRequest request);

    /// <summary>Saves; false, with nothing saved, when the feature already has an open request.</summary>
    Task<bool> TrySaveAsync(CancellationToken cancellationToken);
}

public sealed record RequestUpgrade(string? Feature);

/// <summary>US-P4-GRW-01 AC2: a company asks for a feature; asking again while it is open returns the same request.</summary>
public sealed class UpgradeRequests(IUpgradeRequestStore store, IEntitlementResolver resolver, ITenantContext tenant, TimeProvider clock)
{
    public static readonly Error FeatureUnknown = Error.Validation("billing.feature_unknown", "No plan feature has this code.");

    public static readonly Error AlreadyIncluded = Error.Conflict("billing.feature_included", "Your plan already includes this.");

    public static readonly Error NotFound = Error.NotFound("billing.upgrade_request_not_found", "No such upgrade request for this company.");

    public Task<IReadOnlyList<UpgradeRequest>> ListAsync(CancellationToken cancellationToken) => store.ListAsync(cancellationToken);

    public async Task<Result<UpgradeRequest>> AskAsync(RequestUpgrade command, string? actor, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var company = tenant.Current ?? throw new InvalidOperationException("An upgrade request needs a tenant.");
        if (command.Feature is not { } feature || !Features.All.Contains(feature))
        {
            return FeatureUnknown;
        }

        var entitlements = await resolver.ResolveAsync(company, cancellationToken).ConfigureAwait(false);
        if (entitlements.Features.Contains(feature))
        {
            return AlreadyIncluded;
        }

        if (await OpenAsync(feature, cancellationToken).ConfigureAwait(false) is { } open)
        {
            return open;
        }

        var request = UpgradeRequest.Open(clock, company, feature, actor);
        store.Add(request);

        // Two people asking at once: the second one gets the first one's request.
        return await store.TrySaveAsync(cancellationToken).ConfigureAwait(false)
            ? request
            : (await OpenAsync(feature, cancellationToken).ConfigureAwait(false))!;
    }

    public async Task<Result<UpgradeRequest>> CloseAsync(UpgradeRequestId id, string? actor, CancellationToken cancellationToken)
    {
        if (await store.FindAsync(id, cancellationToken).ConfigureAwait(false) is not { } request)
        {
            return NotFound;
        }

        request.Close(clock, actor);
        await store.TrySaveAsync(cancellationToken).ConfigureAwait(false);
        return request;
    }

    private async Task<UpgradeRequest?> OpenAsync(string feature, CancellationToken cancellationToken) =>
        (await store.ListAsync(cancellationToken).ConfigureAwait(false)).FirstOrDefault(r => r.Feature == feature && r.ClosedAt is null);
}
