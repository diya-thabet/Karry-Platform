using Karry.SharedKernel.Domain;
using Karry.SharedKernel.Identity;
using Karry.SharedKernel.Results;
using Karry.SharedKernel.Tenancy;
using Karry.SharedKernel.Units;

namespace Karry.Modules.Materials.Domain;

public readonly record struct MaterialId(Guid Value) : IEntityId<MaterialId>
{
    public static MaterialId From(Guid value) => new(value);

    public override string ToString() => Value.ToString("D");
}

/// <summary>What a material is (US-P1-AST-04 AC1): rock as extracted, or a product sold (a fraction such as 8/16).</summary>
public enum MaterialKind
{
    RawRock = 1,
    Product = 2,
}

public enum MaterialStatus
{
    Active = 1,

    /// <summary>No longer produced or sold: kept with its history (past conversions still work), out of the default lists.</summary>
    Archived = 2,
}

/// <summary>
/// The densities valid from a date (US-P1-AST-04 AC2, ADR-0025): dry density in t/m³ per state the material has, and
/// the default moisture (mass fraction). Valid until the next version. Stored in the ledger as it is here: what is
/// derived from it is in <see cref="DensityVersions"/>.
/// </summary>
public sealed record DensityVersion(DateOnly EffectiveFrom, decimal? Bank, decimal? Loose, decimal? Compacted, decimal Moisture);

public static class DensityVersions
{
    /// <summary>The densities to convert with. Never stored: their swell can have 28 digits (2.65 / 1.70 − 1), which the ledger refuses as a number.</summary>
    public static MaterialDensities Densities(this DensityVersion version)
    {
        ArgumentNullException.ThrowIfNull(version);
        return new(version.Bank, version.Loose, version.Compacted) { Moisture = version.Moisture };
    }
}

/// <summary>A material to create, its fields checked, with its first densities.</summary>
public sealed record MaterialDraft(string Code, string Name, MaterialKind Kind, DensityVersion First);

/// <summary>
/// A raw rock or a product of the company (US-P1-AST-04): its code, name, kind and its density versions. Tenant-owned
/// (RLS), the same for every site. Archived, never deleted: past quantities keep the version valid on their date.
/// </summary>
public sealed class Material : AggregateRoot<MaterialId>, ITenantOwned
{
    private IReadOnlyList<DensityVersion> versions = [];

    private Material(MaterialId id)
        : base(id)
    {
    }

    // EF Core
    private Material()
        : base(default)
    {
    }

    public TenantId TenantId { get; private set; }

    /// <summary>Short code, unique in the company for ever (archived materials keep theirs), e.g. "G-8/16".</summary>
    public string Code { get; private set; } = null!;

    public string Name { get; private set; } = null!;

    public MaterialKind Kind { get; private set; }

    /// <summary>Oldest first; never empty.</summary>
    public IReadOnlyList<DensityVersion> Versions
    {
        get => versions;
        private set => versions = [.. value.OrderBy(v => v.EffectiveFrom)];
    }

    public MaterialStatus Status { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset ChangedAt { get; private set; }

    public DateTimeOffset? ArchivedAt { get; private set; }

    /// <summary>The record version (PostgreSQL <c>xmin</c>): changes with every save; a form sends it back as <c>If-Match</c> (H-C1).</summary>
    public uint Version { get; private set; }

    public static Material Create(TimeProvider clock, TenantId tenant, MaterialDraft draft, string? actor)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(draft);
        var at = clock.GetUtcNow();
        var material = new Material(EntityId.New<MaterialId>(clock))
        {
            TenantId = tenant,
            Code = draft.Code,
            Name = draft.Name,
            Kind = draft.Kind,
            Versions = [draft.First],
            Status = MaterialStatus.Active,
            CreatedAt = at,
            ChangedAt = at,
        };
        material.Raise(new MaterialCreated(material.Id.Value, material.Snapshot(), draft.First, actor) { OccurredAt = at });
        return material;
    }

    /// <summary>The version valid on <paramref name="date"/>: the last one starting on or before it, or null before the first.</summary>
    public DensityVersion? VersionOn(DateOnly date) => versions.LastOrDefault(v => v.EffectiveFrom <= date);

    /// <summary>New name and kind; false when nothing changed (no ledger entry). The code never changes.</summary>
    public bool Change(TimeProvider clock, string name, MaterialKind kind, string? actor)
    {
        ArgumentNullException.ThrowIfNull(clock);
        var before = Snapshot();
        if (string.Equals(name, Name, StringComparison.Ordinal) && kind == Kind)
        {
            return false;
        }

        Name = name;
        Kind = kind;
        ChangedAt = clock.GetUtcNow();
        Raise(new MaterialChanged(Id.Value, before, Snapshot(), actor) { OccurredAt = ChangedAt });
        return true;
    }

    /// <summary>
    /// Sets the version starting on its date, which must be after <paramref name="today"/> (the company's clock): a
    /// quantity already converted keeps its densities. A version not yet in effect is replaced; false when unchanged.
    /// </summary>
    public Result<bool> SetVersion(TimeProvider clock, DensityVersion version, DateOnly today, string? actor)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(version);
        if (Status == MaterialStatus.Archived)
        {
            return MaterialRules.Archived;
        }

        if (version.EffectiveFrom <= today)
        {
            return MaterialRules.DateInPast(today);
        }

        var before = versions.SingleOrDefault(v => v.EffectiveFrom == version.EffectiveFrom);
        if (before == version)
        {
            return false;
        }

        Versions = [.. versions.Where(v => v.EffectiveFrom != version.EffectiveFrom), version];
        ChangedAt = clock.GetUtcNow();
        Raise(new DensityVersionSet(Id.Value, Code, before, version, actor) { OccurredAt = ChangedAt });
        return true;
    }

    /// <summary>Removes a version not yet in effect; the material keeps at least one.</summary>
    public Result<bool> RemoveVersion(TimeProvider clock, DateOnly effectiveFrom, DateOnly today, string? actor)
    {
        ArgumentNullException.ThrowIfNull(clock);
        if (Status == MaterialStatus.Archived)
        {
            return MaterialRules.Archived;
        }

        if (versions.SingleOrDefault(v => v.EffectiveFrom == effectiveFrom) is not { } removed)
        {
            return MaterialRules.VersionNotFound;
        }

        if (effectiveFrom <= today)
        {
            return MaterialRules.DateInPast(today);
        }

        if (versions.Count == 1)
        {
            return MaterialRules.LastVersion;
        }

        Versions = [.. versions.Where(v => v != removed)];
        ChangedAt = clock.GetUtcNow();
        Raise(new DensityVersionRemoved(Id.Value, Code, removed, actor) { OccurredAt = ChangedAt });
        return true;
    }

    /// <summary>Takes the material out of use; false when it already is.</summary>
    public bool Archive(TimeProvider clock, string? actor) =>
        Move(clock, MaterialStatus.Archived, at => new MaterialArchived(Id.Value, Code, actor) { OccurredAt = at });

    /// <summary>Puts an archived material back in use; false when it is active.</summary>
    public bool Restore(TimeProvider clock, string? actor) =>
        Move(clock, MaterialStatus.Active, at => new MaterialRestored(Id.Value, Code, actor) { OccurredAt = at });

    /// <summary>Gives the material a status and records it; false, with nothing recorded, when it already has it.</summary>
    private bool Move(TimeProvider clock, MaterialStatus status, Func<DateTimeOffset, DomainEvent> moved)
    {
        ArgumentNullException.ThrowIfNull(clock);
        if (Status == status)
        {
            return false;
        }

        Status = status;
        ChangedAt = clock.GetUtcNow();
        ArchivedAt = status == MaterialStatus.Archived ? ChangedAt : null;
        Raise(moved(ChangedAt));
        return true;
    }

    private MaterialSnapshot Snapshot() => new(Code, Name, MaterialRules.KindCode(Kind));
}
