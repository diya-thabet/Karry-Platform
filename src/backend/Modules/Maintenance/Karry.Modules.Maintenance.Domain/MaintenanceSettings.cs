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

[EventType("maintenance.due_window_changed.v1")]
[AuditSubject("maintenance_settings", nameof(CompanyId))]
public sealed record DueWindowChanged(Guid CompanyId, int Days, int SharePercent, string? Actor) : DomainEvent;

/// <summary>A company's own choices for maintenance: one record, created at its first change. Tenant-owned (RLS).</summary>
public sealed class MaintenanceSettings : AggregateRoot<MaintenanceSettingsId>, ITenantOwned
{
    public MaintenanceSettings(TenantId tenantId)
        : base(new MaintenanceSettingsId(tenantId.Value))
    {
        TenantId = tenantId;
        BufferDays = Procurement.DefaultBufferDays;
        DueSoonDays = DueWindow.Default.Days;
        DueSoonSharePercent = DueWindow.Default.SharePercent;
    }

    // EF Core
    private MaintenanceSettings()
        : base(default)
    {
    }

    public TenantId TenantId { get; private set; }

    /// <summary>Days of margin before the replacement is needed (MNT-12 AC1).</summary>
    public int BufferDays { get; private set; }

    /// <summary>Days before the date of a preventive task when it is due soon (US-P4-MNT-07 AC2).</summary>
    public int DueSoonDays { get; private set; }

    /// <summary>The share of a preventive task's use interval before its use when it is due soon.</summary>
    public int DueSoonSharePercent { get; private set; }

    public DueWindow Window => new(DueSoonDays, DueSoonSharePercent);

    public uint Version { get; private set; }

    public static readonly Error WindowInvalid = Error.Validation(
        "maintenance.due_window_invalid", $"Due soon is 0 to {DueWindow.MaxDays} days and 0 to 100 % of the interval.");

    public Result<bool> SetWindow(TimeProvider clock, DueWindow window, string? actor)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(window);
        if (!window.IsValid())
        {
            return WindowInvalid;
        }

        if (window == Window)
        {
            return false;
        }

        DueSoonDays = window.Days;
        DueSoonSharePercent = window.SharePercent;
        Raise(new DueWindowChanged(Id.Value, window.Days, window.SharePercent, actor) { OccurredAt = clock.GetUtcNow() });
        return true;
    }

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
