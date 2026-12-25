using Karry.BuildingBlocks.Api;
using Karry.Modules.Billing.Application;
using Karry.Modules.Billing.Domain;
using Karry.SharedKernel.Entitlements;

namespace Karry.Modules.Billing.Api;

public sealed record PlanListResponse(IReadOnlyList<PlanResponse> Items);

/// <summary>
/// One plan version. <c>Limits</c>: a limit not listed is unlimited. <c>Prices</c>: empty for plans quoted by sales.
/// </summary>
public sealed record PlanResponse(Guid Id, string Code, int Version, string Name, IReadOnlyList<string> Features,
    IReadOnlyDictionary<string, int> Limits, IReadOnlyList<PlanPriceDto> Prices, DateTimeOffset PublishedAt);

/// <summary>
/// A tenant's subscription. <c>Status</c>: trial, active, past_due, restricted, suspended, cancelled, expired,
/// deleted. <c>Period</c>: monthly or annual. Limits and features are resolved with the entitlements (slice 3).
/// </summary>
public sealed record SubscriptionResponse(Guid Id, string Status, DateTimeOffset StatusSince, DateTimeOffset? TrialEndsAt, DateTimeOffset? UnpaidSince,
    string PlanCode, int PlanVersion, string Period, int Sites, int ExtraAssets, IReadOnlyDictionary<string, int> AddOns,
    IReadOnlyList<string> ExtraFeatures, IReadOnlyDictionary<string, int> LimitOverrides, string Version);

public sealed record InvoiceListResponse(IReadOnlyList<InvoiceResponse> Items)
{
    public static InvoiceListResponse Of(IReadOnlyList<Invoice> invoices) => new([.. invoices.Select(BillingResponses.ToResponse)]);
}

/// <summary>An invoice Karry issued (decimal amount in its currency's minor units; negative for a credit note).</summary>
public sealed record InvoiceResponse(Guid Id, string Number, decimal Amount, string Currency, DateOnly IssuedOn, DateOnly DueOn, DateOnly? PaidOn);

/// <summary>
/// What the company may use now: plan, state, feature codes and limits (tenant-wide totals; a limit not listed is
/// unlimited). The apps show or lock features with it; the API checks every call.
/// </summary>
public sealed record EntitlementsResponse(string PlanCode, int PlanVersion, string Status, DateTimeOffset? TrialEndsAt, IReadOnlyList<string> Features,
    IReadOnlyDictionary<string, long> Limits);

/// <summary>
/// The company's usage now. <c>State</c>: within, over (above the limit: banner, nothing blocked) or blocked (at the
/// ceiling, the limit plus its 10 % grace: no more creation; field capture never). <c>SnapshotOn</c>: the last daily
/// snapshot.
/// </summary>
public sealed record UsageResponse(IReadOnlyList<UsageLineResponse> Items, DateOnly? SnapshotOn);

/// <summary>One metric: the live count, the tenant-wide limit and ceiling (null: unlimited), and its state.</summary>
public sealed record UsageLineResponse(string Metric, long Usage, long? Limit, long? Ceiling, string State);

/// <summary>The module's records as the API answers them.</summary>
internal static class BillingResponses
{
    public static PlanResponse ToResponse(this Plan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return new(plan.Id.Value, plan.Code, plan.Version, plan.Name, plan.Features, plan.Limits,
            [.. plan.Prices.Select(PlanPriceDto.Of)], plan.PublishedAt);
    }

    public static SubscriptionResponse ToResponse(this Subscription subscription)
    {
        ArgumentNullException.ThrowIfNull(subscription);
        var terms = subscription.Terms;
        return new(subscription.Id.Value, Subscription.Name(subscription.Status), subscription.StatusSince, subscription.TrialEndsAt,
            subscription.UnpaidSince, terms.PlanCode, terms.PlanVersion, PlanPriceDto.PeriodName(terms.Period), terms.Sites, terms.ExtraAssets,
            terms.AddOns, terms.ExtraFeatures, terms.LimitOverrides, RecordVersionHttp.ETag(subscription.Version));
    }

    public static InvoiceResponse ToResponse(this Invoice invoice)
    {
        ArgumentNullException.ThrowIfNull(invoice);
        return new(invoice.Id.Value, invoice.Number, invoice.Amount, invoice.Currency, invoice.IssuedOn, invoice.DueOn, invoice.PaidOn);
    }

    public static EntitlementsResponse ToResponse(this TenantEntitlements entitlements)
    {
        ArgumentNullException.ThrowIfNull(entitlements);
        return new(entitlements.PlanCode, entitlements.PlanVersion, entitlements.Status, entitlements.TrialEndsAt,
            [.. entitlements.Features.Order(StringComparer.Ordinal)],
            entitlements.Limits.Keys.Order(StringComparer.Ordinal).ToDictionary(l => l, l => entitlements.TotalLimit(l)!.Value, StringComparer.Ordinal));
    }
}
