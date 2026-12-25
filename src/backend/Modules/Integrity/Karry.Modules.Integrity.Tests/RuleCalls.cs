using System.Text.Json;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Integrity.Contracts;
using Karry.SharedKernel.Tenancy;
using Karry.Testing;
using Microsoft.Extensions.DependencyInjection;
using static Karry.Modules.Integrity.Tests.IntegrityCalls;

namespace Karry.Modules.Integrity.Tests;

/// <summary>New settings of a rule, and the version the form was filled from.</summary>
internal sealed record RuleForm(string Rule, object Body, string? IfMatch = null);

/// <summary>Reads and changes the rule settings, through the API or as another module does.</summary>
internal static class RuleCalls
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static async Task<List<JsonElement>> RulesAsync(this IntegrityHost host, Guid tenant)
    {
        using var response = await host.RulesPageAsync(Admin(tenant));
        return await response.ItemsAsync();
    }

    public static Task<HttpResponseMessage> RulesPageAsync(this IntegrityHost host, string token) => host.SendAsync(ApiCall.Get("/api/v1/integrity/rules") with { Token = token });

    public static Task<HttpResponseMessage> PutAsync(this IntegrityHost host, string token, RuleForm form) =>
        host.SendAsync(ApiCall.Put($"/api/v1/integrity/rules/{form.Rule}", form.Body) with { Token = token, IfMatch = form.IfMatch });

    /// <summary>The rule's settings as another module reads them (enabled, first threshold or 0).</summary>
    public static async Task<(bool Enabled, decimal Threshold)> SettingsAsync(this IntegrityHost host, Guid tenant, string rule)
    {
        await using var scope = host.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(new TenantId(tenant));
        var settings = await scope.ServiceProvider.GetRequiredService<IIntegrityFlags>().SettingsAsync(rule, Ct);
        return (settings.Enabled, settings.Thresholds.Values.FirstOrDefault());
    }
}
