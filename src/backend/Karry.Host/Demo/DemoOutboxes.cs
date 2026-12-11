using System.Reflection;
using Karry.BuildingBlocks.Outbox;

namespace Karry.Host.Demo;

/// <summary>
/// The modules' outbox dispatchers, run by hand (ADR-0054): after each batch of generated records the generator lets every
/// module handle its events while the clock still says when they happened, instead of leaving them to the workers, which
/// would stamp them with today.
/// </summary>
internal sealed class DemoOutboxes(IReadOnlyList<Type> dispatchers)
{
    private const string Method = "DispatchPendingAsync";

    /// <summary>Handles events until a full round finds none (one module's handler raises events for another).</summary>
    public async Task<int> DrainAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        var handled = 0;
        int round;
        do
        {
            round = 0;
            foreach (var type in dispatchers)
            {
                var dispatcher = services.GetRequiredService(type);
                var work = (Task<int>)type.GetMethod(Method, BindingFlags.Public | BindingFlags.Instance)!.Invoke(dispatcher, [int.MaxValue, cancellationToken])!;
                round += await work.ConfigureAwait(false);
            }

            handled += round;
        }
        while (round > 0);

        return handled;
    }

    /// <summary>The dispatcher types among the registered services.</summary>
    public static DemoOutboxes Of(IEnumerable<ServiceDescriptor> services) =>
        new([.. services.Select(d => d.ServiceType).Where(t => t.IsGenericType && t.GetGenericTypeDefinition() == typeof(OutboxDispatcher<>)).Distinct()]);
}
