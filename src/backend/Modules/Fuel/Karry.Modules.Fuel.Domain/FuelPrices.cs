using Karry.SharedKernel.Domain;
using Karry.SharedKernel.Identity;
using Karry.SharedKernel.Results;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Fuel.Domain;

public readonly record struct FuelPriceId(Guid Value) : IEntityId<FuelPriceId>
{
    public static FuelPriceId From(Guid value) => new(value);

    public override string ToString() => Value.ToString("D");
}

[EventType("fuel.price_set.v1")]
[AuditSubject("fuel_price", nameof(PriceId))]
public sealed record FuelPriceSet : DomainEvent
{
    public required Guid PriceId { get; init; }

    public required DateOnly Month { get; init; }

    public required decimal PricePerLitre { get; init; }

    public required string Currency { get; init; }

    public string? Actor { get; init; }
}

/// <summary>A price as a person gives it: for which month, how much a litre, in what money.</summary>
public sealed record PriceDraft
{
    public DateOnly? Month { get; init; }

    public decimal? PricePerLitre { get; init; }

    public string? Currency { get; init; }
}

/// <summary>
/// What the company paid for a litre of fuel in a month (ADR-0053 §3). Never changed: a correction is a new entry, and
/// the latest one for a month counts.
/// </summary>
public sealed class FuelPrice : AggregateRoot<FuelPriceId>, ITenantOwned
{
    public const decimal HighestPrice = 1_000_000m;

    public static readonly Error MonthRequired = Error.Validation("fuel.price_month_invalid", "Give a month from 2020 on, not after next month.");

    public static readonly Error PriceInvalid = Error.Validation("fuel.price_invalid", $"A price per litre is above 0 and at most {HighestPrice}, with at most 4 decimals.");

    public static readonly Error CurrencyInvalid = Error.Validation("fuel.price_currency_invalid", "Give a supported currency code.");

    private FuelPrice(FuelPriceId id)
        : base(id)
    {
    }

    // EF Core
    private FuelPrice()
        : base(default)
    {
    }

    public TenantId TenantId { get; private set; }

    /// <summary>The first day of the month the price is for.</summary>
    public DateOnly Month { get; private set; }

    public decimal PricePerLitre { get; private set; }

    public string Currency { get; private set; } = null!;

    public DateTimeOffset SetAt { get; private set; }

    public string? SetBy { get; private set; }

    public static Result<FuelPrice> Set(TimeProvider clock, TenantId tenant, PriceDraft draft, string? actor)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(draft);
        var now = clock.GetUtcNow();
        if (MonthOf(draft.Month, DateOnly.FromDateTime(now.UtcDateTime)) is not { } month)
        {
            return MonthRequired;
        }

        if (draft.PricePerLitre is not (> 0 and <= HighestPrice) || decimal.Round(draft.PricePerLitre.Value, 4) != draft.PricePerLitre)
        {
            return PriceInvalid;
        }

        if (CodeOf(draft.Currency) is not { } currency)
        {
            return CurrencyInvalid;
        }

        var price = new FuelPrice(EntityId.New<FuelPriceId>(clock))
        {
            TenantId = tenant,
            Month = month,
            PricePerLitre = draft.PricePerLitre.Value,
            Currency = currency,
            SetAt = now,
            SetBy = actor,
        };
        price.Raise(new FuelPriceSet { PriceId = price.Id.Value, Month = month, PricePerLitre = price.PricePerLitre, Currency = currency, Actor = actor, OccurredAt = now });
        return price;
    }

    /// <summary>The price a month is valued at: the latest set for that month or the nearest earlier one.</summary>
    public static FuelPrice? InForce(IEnumerable<FuelPrice> prices, DateOnly month) =>
        prices.Where(p => p.Month <= month).OrderByDescending(p => p.Month).ThenByDescending(p => p.SetAt).FirstOrDefault();

    private static DateOnly? MonthOf(DateOnly? given, DateOnly today)
    {
        if (given is not { Year: >= 2020 } day)
        {
            return null;
        }

        var month = new DateOnly(day.Year, day.Month, 1);
        return month <= today.AddMonths(1) ? month : null;
    }

    private static string? CodeOf(string? currency)
    {
        try
        {
            return SharedKernel.Monetary.Currency.Of(currency?.Trim().ToUpperInvariant() ?? string.Empty).Code;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }
}
