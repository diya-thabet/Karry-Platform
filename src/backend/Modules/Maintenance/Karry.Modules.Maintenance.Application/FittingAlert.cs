using Microsoft.Extensions.Logging;

namespace Karry.Modules.Maintenance.Application;

/// <summary>
/// The look for an alert right after a part is fitted. The fitting is already saved, so a failure here must not turn it
/// into an error: it is logged, and the nightly run is the backstop.
/// </summary>
public sealed partial class FittingAlert(AlertRaiser raiser, ILogger<FittingAlert> logger)
{
    public async Task AfterFittingAsync(Guid assetId, CancellationToken cancellationToken)
    {
        try
        {
            await raiser.RunAsync(assetId, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogFailed(logger, ex, assetId);
        }
    }

    [LoggerMessage(EventId = 7602, Level = LogLevel.Warning, Message = "Looking for a procurement alert after fitting a part on machine {Asset} failed; the nightly run will")]
    private static partial void LogFailed(ILogger logger, Exception exception, Guid asset);
}
