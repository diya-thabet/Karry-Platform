using Karry.SharedKernel.Authorization;

namespace Karry.BuildingBlocks.Authorization;

/// <summary>
/// One role a person holds at one scope (US-P1-IAM-06 AC1), resolved to what the role contains: its permissions and
/// its level for every sensitive field. Tenant-wide when both <see cref="SiteId"/> and <see cref="WarehouseId"/> are null.
/// </summary>
public sealed record AccessAssignment(
    string Role, IReadOnlySet<string> Permissions, IReadOnlyDictionary<string, FieldAccess> Fields, Guid? SiteId = null)
{
    public Guid? WarehouseId { get; init; }

    public bool TenantWide => SiteId is null && WarehouseId is null;
}
