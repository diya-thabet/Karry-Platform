using Karry.Modules.Identity.Contracts;

namespace Karry.Modules.Maintenance.Tests;

/// <summary>The company's people, by sign-in subject.</summary>
public sealed class FakeRoster : IUserRoster
{
    public Task<IReadOnlyDictionary<string, string>> PlannableAsync(CancellationToken cancellationToken) => EveryoneAsync(cancellationToken);

    public Task<IReadOnlyDictionary<string, string>> EveryoneAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string> { [MaintenanceHost.Mechanic] = "Mourad Mécano", ["abdel"] = "Abdel Planner", ["someone-else"] = "Someone Else" });
}
