using Karry.BuildingBlocks.Modules;
using Karry.SharedKernel.Authorization;
using Karry.SharedKernel.Domain;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Karry.Modules.Trust.Tests;

/// <summary>A stand-in business module declaring one sensitive field, so the audit log's masking can be seen.</summary>
public sealed class AuditProbeModule : IModule
{
    public const string UnitPrice = "ledgerprobe.quote.unit-price";

    public string Name => "ledgerprobe";

    public IReadOnlyList<PermissionDefinition> Permissions => [];

    public IReadOnlyList<SensitiveFieldDefinition> SensitiveFields =>
        [new(UnitPrice, new Dictionary<string, FieldAccess> { [DefaultRoles.TenantAdmin] = FieldAccess.Read })];

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
    }

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
    }
}

public sealed record QuoteTerms(string Customer, [property: Sensitive(AuditProbeModule.UnitPrice)] decimal UnitPrice);

[EventType("ledgerprobe.quote_changed.v1")]
[AuditSubject("quote", nameof(QuoteId))]
public sealed record QuoteChanged(Guid QuoteId, QuoteTerms Before, QuoteTerms After, Guid? SiteId, string? Actor) : DomainEvent;
