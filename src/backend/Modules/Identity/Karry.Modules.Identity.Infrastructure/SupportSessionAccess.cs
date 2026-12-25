using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Identity.Application;
using Karry.Modules.Identity.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Karry.Modules.Identity.Infrastructure;

/// <summary>
/// Support sessions for <see cref="TenantResolutionMiddleware"/> (ADR-0029 §4): is this operator's session running,
/// and the ledger entry of each request, written in a scope of its own once the response is known.
/// </summary>
internal sealed partial class SupportSessionAccess(IdentityDbContext db, IServiceScopeFactory scopes, TimeProvider clock, ILogger<SupportSessionAccess> logger)
    : ISupportSessionAccess
{
    public Task<bool> IsActiveAsync(Guid sessionId, string operatorSubject, CancellationToken cancellationToken)
    {
        var id = new SupportSessionId(sessionId);
        var now = clock.GetUtcNow();
        return db.SupportSessions.AsNoTracking()
            .AnyAsync(s => s.Id == id && s.OperatorSubject == operatorSubject && s.EndedAt == null && s.EndsAt > now, cancellationToken);
    }

    public async Task RecordRequestAsync(RecordedSupportRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(request.Tenant);
            var store = scope.ServiceProvider.GetRequiredService<ISupportStore>();
            if (await store.FindSessionAsync(new SupportSessionId(request.SessionId), cancellationToken).ConfigureAwait(false) is not { } session)
            {
                LogNotRecorded(logger, null, request.Tenant.ToString(), request.SessionId, request.Method, request.Path, request.Status);
                return;
            }

            session.RecordRequest(clock, request.Method, request.Path, request.Status);
            await store.SaveAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The response is already sent: say loudly that the ledger misses it.
            LogNotRecorded(logger, ex, request.Tenant.ToString(), request.SessionId, request.Method, request.Path, request.Status);
        }
    }

    [LoggerMessage(EventId = 2205, Level = LogLevel.Error, Message = "Support request {Method} {Path} ({Status}) of session {Session} on tenant {Tenant} was not recorded in the ledger")]
    private static partial void LogNotRecorded(ILogger logger, Exception? exception, string tenant, Guid session, string method, string path, int status);
}
