using Karry.BuildingBlocks.Storage;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Karry.Host.Demo;

/// <summary>Registers what the <c>demo-company</c> command needs besides the modules (ADR-0054).</summary>
internal static class DemoCompanies
{
    /// <summary>The movable clock: it must be registered before any module, whose own clock registration then stands aside.</summary>
    public static IServiceCollection AddDemoClock(this IServiceCollection services)
    {
        var clock = new DemoClock();
        services.AddSingleton(clock);
        services.AddSingleton<TimeProvider>(clock);
        return services;
    }

    /// <summary>The stand-in photo store, the outbox dispatchers to run by hand and the generator; after the modules.</summary>
    public static IServiceCollection AddDemoGenerator(this IServiceCollection services)
    {
        services.AddSingleton(DemoOutboxes.Of(services));
        services.AddSingleton<DemoEvidence>();
        services.RemoveAll<IEvidenceStore>();
        services.AddSingleton<IEvidenceStore>(provider => provider.GetRequiredService<DemoEvidence>());
        services.AddSingleton<DemoCompanyGenerator>();
        return services;
    }
}
