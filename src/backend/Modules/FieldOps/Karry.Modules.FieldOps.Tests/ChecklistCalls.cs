using Karry.Modules.FieldOps.Application;
using Karry.SharedKernel.Tenancy;
using Karry.Testing;
using Microsoft.Extensions.DependencyInjection;


namespace Karry.Modules.FieldOps.Tests;

/// <summary>Publishes checklists: a version through the API, or the demo's through the seed.</summary>
internal static class ChecklistCalls
{
    /// <summary>Publishes the next version of the asset type's checklist, as the holder of the token.</summary>
    public static Task<HttpResponseMessage> PublishAsync(this FieldOpsHost host, string token, string assetType, object body) =>
        host.SendAsync(ApiCall.Post($"/api/v1/fieldops/checklists/{assetType}/versions", body) with { Token = token });

    /// <summary>Runs the demo seed; the number of checklists it published.</summary>
    public static async Task<int> SeedAsync(this FieldOpsHost host, Guid tenant)
    {
        await using var scope = host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<DemoChecklistsSeeder>().SeedAsync(new TenantId(tenant), TestContext.Current.CancellationToken);
    }
}
