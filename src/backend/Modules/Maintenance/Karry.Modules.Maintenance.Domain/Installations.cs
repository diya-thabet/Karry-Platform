using Karry.SharedKernel.Domain;
using Karry.SharedKernel.Identity;
using Karry.SharedKernel.Monetary;
using Karry.SharedKernel.Results;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Maintenance.Domain;

public readonly record struct InstallationId(Guid Value) : IEntityId<InstallationId>
{
    public static InstallationId From(Guid value) => new(value);

    public override string ToString() => Value.ToString("D");
}

/// <summary>What a part cost, in its currency.</summary>
public sealed record PartCost(decimal Amount, string Currency);

/// <summary>What is recorded when a part is put on a machine (US-P4-MNT-02 AC1).</summary>
public sealed record FittedPart
{
    public required Guid AssetId { get; init; }

    public required Guid ComponentTypeId { get; init; }

    /// <summary>The catalogue's name for the part, as it was then.</summary>
    public required string PartName { get; init; }

    /// <summary>Where on the machine, e.g. "left jaw plate".</summary>
    public required string Position { get; init; }

    public string? SerialNumber { get; init; }

    public required DateTimeOffset InstalledAt { get; init; }

    public required IReadOnlyList<MeterReading> Readings { get; init; }

    /// <summary>The lives this fitting is rated at: its own, or the catalogue's at the time.</summary>
    public required IReadOnlyList<RatedLife> RatedLives { get; init; }

    /// <summary>The date or readings were not measured (a part already on the machine when the company started).</summary>
    public bool Estimated { get; init; }
}

/// <summary>A fitting and what the part cost, kept apart: not everyone who sees the fitting may see the cost.</summary>
public sealed record NewInstallation(FittedPart Part, PartCost? Cost);

public enum RemovalReason
{
    Worn = 1,
    Failure = 2,
    Preventive = 3,
}

/// <summary>A removal as asked (US-P4-MNT-02 AC2).</summary>
public sealed record RemovalFacts
{
    public required DateTimeOffset RemovedAt { get; init; }

    public required string Reason { get; init; }

    public decimal? WearMm { get; init; }

    public required IReadOnlyList<MeterReading> Readings { get; init; }
}

/// <summary>A removal with what the part lasted (US-P4-MNT-03).</summary>
public sealed record Removal
{
    public required RemovalFacts Facts { get; init; }

    public required IReadOnlyList<AchievedLife> Achieved { get; init; }
}

[EventType("maintenance.component_installed.v1")]
[AuditSubject("installation", nameof(InstallationId))]
public sealed record ComponentInstalled(Guid InstallationId, FittedPart Part, PartCost? Cost, string? Actor) : DomainEvent;

[EventType("maintenance.component_removed.v1")]
[AuditSubject("installation", nameof(InstallationId))]
public sealed record ComponentRemoved(Guid InstallationId, Guid AssetId, Removal Removal, string? Actor) : DomainEvent;

/// <summary>One part on one machine, from its fitting to its removal. Tenant-owned (RLS), never deleted.</summary>
public sealed class Installation : AggregateRoot<InstallationId>, ITenantOwned
{
    public const int PositionMaxLength = 60;
    public const int SerialMaxLength = 60;
    public const decimal MaxWearMm = 1_000m;

    public static readonly Error PositionInvalid = Error.Validation("maintenance.position_invalid", $"A position is 1 to {PositionMaxLength} characters.");

    public static readonly Error SerialInvalid = Error.Validation("maintenance.serial_invalid", $"A serial number is at most {SerialMaxLength} characters.");

    public static readonly Error ReadingInvalid = Error.Validation("maintenance.reading_invalid", "A reading is zero or more, with at most one decimal.");

    public static readonly Error CostInvalid = Error.Validation("maintenance.cost_invalid", "A cost is zero or more, in a known currency and its decimals.");

    public static readonly Error InFuture = Error.Validation("maintenance.time_in_future", "A fitting or a removal cannot be later than now.");

    public static readonly Error ReasonInvalid = Error.Validation("maintenance.reason_invalid", "The reason is worn, failure or preventive.");

    public static readonly Error WearInvalid = Error.Validation("maintenance.wear_invalid", "Wear is 0 to 1000 mm, with at most two decimals.");

    public static readonly Error RemovedBeforeFitted = Error.Validation("maintenance.removed_before_fitted", "A part is removed after it was fitted.");

    public static readonly Error AlreadyRemoved = Error.Conflict("maintenance.already_removed", "This part has already been removed.");

    private Installation(InstallationId id, TenantId tenantId, NewInstallation fitting)
        : base(id)
    {
        var part = fitting.Part;
        TenantId = tenantId;
        Part = part;
        Cost = fitting.Cost;
        AssetId = part.AssetId;
        PositionKey = KeyOf(part.Position);
    }

    // EF Core
    private Installation()
        : base(default)
    {
    }

    public TenantId TenantId { get; private set; }

    public Guid AssetId { get; private set; }

    /// <summary>The position without its capitals: one part at a time on each.</summary>
    public string PositionKey { get; private set; } = null!;

    public FittedPart Part { get; private set; } = null!;

    public PartCost? Cost { get; private set; }

    public Removal? Removal { get; private set; }

    public DateTimeOffset? RemovedAt { get; private set; }

    /// <summary>The record version (PostgreSQL <c>xmin</c>).</summary>
    public uint Version { get; private set; }

    public static string KeyOf(string position)
    {
        ArgumentNullException.ThrowIfNull(position);
        return position.Trim().ToUpperInvariant();
    }

    /// <summary>The fitting as recorded, or the first rule it breaks.</summary>
    public static Result<Installation> Fit(TimeProvider clock, TenantId tenant, NewInstallation fitting, string? actor)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(fitting);
        var now = clock.GetUtcNow();
        if (Broken(fitting, now) is { } error)
        {
            return error;
        }

        var installation = new Installation(EntityId.New<InstallationId>(clock), tenant, fitting);
        installation.Raise(new ComponentInstalled(installation.Id.Value, fitting.Part, fitting.Cost, actor) { OccurredAt = now });
        return installation;
    }

    /// <summary>Takes the part off and records what it lasted, from the machine's meter events meanwhile.</summary>
    public Result<bool> Remove(TimeProvider clock, RemovalFacts facts, IReadOnlyList<MeterChange> changes, string? actor)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(facts);
        var now = clock.GetUtcNow();
        if (BrokenRemoval(facts, now) is { } error)
        {
            return error;
        }

        var achieved = AchievedLife.Of(new Fitting
        {
            InstalledAt = Part.InstalledAt,
            RemovedAt = facts.RemovedAt,
            AtInstall = Part.Readings,
            AtRemoval = facts.Readings,
            Changes = changes,
        });
        if (!achieved.IsSuccess)
        {
            return achieved.Error;
        }

        Removal = new Removal { Facts = facts, Achieved = achieved.Value };
        RemovedAt = facts.RemovedAt;
        Raise(new ComponentRemoved(Id.Value, AssetId, Removal, actor) { OccurredAt = now });
        return true;
    }

    private Error? BrokenRemoval(RemovalFacts facts, DateTimeOffset now)
    {
        if (RemovedAt is not null)
        {
            return AlreadyRemoved;
        }

        if (!Enum.GetNames<RemovalReason>().Any(name => string.Equals(name, facts.Reason, StringComparison.OrdinalIgnoreCase)))
        {
            return ReasonInvalid;
        }

        return BrokenWear(facts.WearMm) ?? BrokenTime(facts.RemovedAt, now) ?? (Readable(facts.Readings) ? null : ReadingInvalid);
    }

    private static Error? BrokenWear(decimal? wear) =>
        wear is { } mm && (mm < 0 || mm > MaxWearMm || decimal.Round(mm, 2) != mm) ? WearInvalid : null;

    private Error? BrokenTime(DateTimeOffset removedAt, DateTimeOffset now)
    {
        if (removedAt > now)
        {
            return InFuture;
        }

        return removedAt < Part.InstalledAt ? RemovedBeforeFitted : null;
    }

    private static Error? Broken(NewInstallation fitting, DateTimeOffset now) =>
        BrokenPlace(fitting.Part) ?? BrokenFigures(fitting.Part, now) ?? (fitting.Cost is null || Payable(fitting.Cost) ? null : CostInvalid);

    private static Error? BrokenPlace(FittedPart part)
    {
        if (part.Position.Trim().Length is 0 or > PositionMaxLength)
        {
            return PositionInvalid;
        }

        return part.SerialNumber?.Length > SerialMaxLength ? SerialInvalid : null;
    }

    private static Error? BrokenFigures(FittedPart part, DateTimeOffset now)
    {
        if (part.InstalledAt > now)
        {
            return InFuture;
        }

        return Readable(part.Readings) ? null : ReadingInvalid;
    }

    private static bool Readable(IReadOnlyList<MeterReading> readings) =>
        readings.All(r => r.Value >= 0 && decimal.Round(r.Value, 1) == r.Value);

    private static bool Payable(PartCost cost) =>
        Currency.SupportedCodes.Contains(cost.Currency) && cost.Amount >= 0 && decimal.Round(cost.Amount, Currency.Of(cost.Currency).MinorUnits) == cost.Amount;
}
