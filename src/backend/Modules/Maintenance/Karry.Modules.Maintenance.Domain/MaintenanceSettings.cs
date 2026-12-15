using Karry.SharedKernel.Domain;
using Karry.SharedKernel.Identity;
using Karry.SharedKernel.Results;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Maintenance.Domain;

public readonly record struct MaintenanceSettingsId(Guid Value) : IEntityId<MaintenanceSettingsId>
{
    public static MaintenanceSettingsId From(Guid value) => new(value);

    public override string ToString() => Value.ToString("D");
}

[EventType("maintenance.settings_changed.v1")]
[AuditSubject("maintenance_settings", nameof(CompanyId))]
public sealed record MaintenanceSettingsChanged(Guid CompanyId, int BufferDays, string? Actor) : DomainEvent;

/// <summary>A company's own choices for maintenance: one record, created at its first change. Tenant-owned (RLS).</summary>
public sealed class MaintenanceSettings : AggregateRoot<MaintenanceSettingsId>, ITenantOwned
{
    public MaintenanceSettings(TenantId tenantId)
        : base(new MaintenanceSettingsId(tenantId.Value))
    {
        TenantId = tenantId;
        BufferDays = Procurement.DefaultBufferDays;
    }

    // EF Core
    private MaintenanceSettings()
        : base(default)
    {
    }

    public TenantId TenantId { get; private set; }

    /// <summary>Days of margin before the replacement is needed (MNT-12 AC1).</summary>
    public int BufferDays { get; private set; }

    public uint Version { get; private set; }

    public Result<bool> Buffer(TimeProvider clock, int days, string? actor)
    {
        ArgumentNullException.ThrowIfNull(clock);
        if (days is < 0 or > Procurement.MaxBufferDays)
        {
            return Procurement.BufferInvalid;
        }

        if (days == BufferDays)
        {
            return false;
        }

        BufferDays = days;
        Raise(new MaintenanceSettingsChanged(Id.Value, days, actor) { OccurredAt = clock.GetUtcNow() });
        return true;
    }
}
