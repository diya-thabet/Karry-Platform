using System.Text.Json;
using System.Text.Json.Nodes;
using Karry.BuildingBlocks.Sync;
using Karry.BuildingBlocks.Tenancy;
using Karry.SharedKernel.Tenancy;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Karry.Modules.FieldOps.Tests;

/// <summary>Running a handler, a pull or a piece of work as the host does.</summary>
public sealed partial class ShiftEntryHandlersTests
{
    /// <summary>Runs a handler as the Sync module does: in the tenant, joined to the upload's transaction, rolled back when rejected.</summary>
    /// <summary>The tablet a command came from: this site's, unless the test names another device or site.</summary>
    private sealed record Tablet(Guid? Device = null, Guid? Site = null);

    private async Task<HandlerOutcome> HandleAsync(Guid tenant, string type, JsonObject payload, Tablet? from = null)
    {
        // The signature covers the envelope as built; a test that changes it afterwards gets a bad signature.
        using var document = JsonDocument.Parse(payload.ToJsonString());
        await using var connection = new NpgsqlConnection(database.App);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await using var scope = services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(new TenantId(tenant));
        var handlerType = scope.ServiceProvider.GetRequiredService<SyncCommandTypes>().HandlerOf(type)!;
        var handler = (ISyncCommandHandler)scope.ServiceProvider.GetRequiredService(handlerType);
        var now = DateTimeOffset.UtcNow;
        var command = new VerifiedCommand(Guid.CreateVersion7(), from?.Device ?? Device, from?.Site ?? Site, 1, type, document.RootElement.Clone(), now, now, 0, payload.ToJsonString());

        var outcome = await handler.HandleAsync(command, new Joined(connection, transaction), Ct);
        if (outcome is HandlerOutcome.Rejected)
        {
            await transaction.RollbackAsync(Ct);
        }
        else
        {
            await transaction.CommitAsync(Ct);
        }

        return outcome;
    }

    /// <summary>The <c>meterStates</c> part of a pull by this site's tablet, as the Sync module asks for it (in the tenant).</summary>
    private async Task<SyncDelta> MeterStatesAsync(Guid tenant, DateTimeOffset? since)
    {
        await using var scope = services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(new TenantId(tenant));
        var deltas = new List<SyncDelta>();
        foreach (var source in scope.ServiceProvider.GetServices<ISyncSource>())
        {
            deltas.AddRange(await source.ChangesAsync(new SyncScope(Device, Site), since, Ct));
        }

        return deltas.Single(d => d.Name == "meterStates");
    }

    /// <summary>Runs work as the outbox dispatcher does: in the tenant, in a transaction committed at the end.</summary>
    private async Task InTransactionAsync(Guid tenant, Func<IServiceProvider, NpgsqlConnection, NpgsqlTransaction, Task> work)
    {
        await using var connection = new NpgsqlConnection(database.App);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await using var scope = services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(new TenantId(tenant));
        await SetTenantAsync(connection, transaction, tenant);

        await work(scope.ServiceProvider, connection, transaction);
        await transaction.CommitAsync(Ct);
    }
}
