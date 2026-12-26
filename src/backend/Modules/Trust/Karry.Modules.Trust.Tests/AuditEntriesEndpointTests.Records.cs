using Karry.BuildingBlocks.Ledger;
using Karry.BuildingBlocks.Outbox;
using Karry.SharedKernel.Domain;
using Karry.SharedKernel.Tenancy;
using Microsoft.Extensions.DependencyInjection;

namespace Karry.Modules.Trust.Tests;

/// <summary>What the audit log of these tests holds, written through the real ledger writer.</summary>
public sealed partial class AuditEntriesEndpointTests
{
    private static LedgerRecord Blasted(DateTimeOffset at, Guid? site, string actor) =>
        Record(new BlastRecorded(Guid.CreateVersion7(), 12, site, actor) { OccurredAt = at });

    private static LedgerRecord Unknown(DateTimeOffset at) =>
        new(new TenantId(Tenant), Guid.CreateVersion7(), "ledgerprobe.from_the_future.v1", "{}", at);

    private static LedgerRecord Record(DomainEvent domainEvent) =>
        new(new TenantId(Tenant), domainEvent.EventId, EventTypeAttribute.NameOf(domainEvent.GetType()), EventSerializer.Serialize(domainEvent),
            domainEvent.OccurredAt, AuditSubject.Of(domainEvent));

    private Task AppendAsync(params LedgerRecord[] records) =>
        TrustSql.AsTenantAsync(database.App, Tenant, transaction => app.Services.GetRequiredService<ILedgerWriter>().AppendAsync(
            new LedgerTransaction(transaction.Connection!, transaction, new TenantId(Tenant)), records, TestContext.Current.CancellationToken));

    /// <summary>The company's people as Identity would name them: alice is one, bob is not (a departed or system actor).</summary>
    private sealed class People : Identity.Contracts.IUserNames
    {
        public Task<IReadOnlyDictionary<string, string>> BySubjectAsync(IReadOnlyCollection<string> subjects, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<string, string>>(subjects.Contains("alice")
                ? new Dictionary<string, string> { ["alice"] = "Alice Ben Salah" }
                : new Dictionary<string, string>());

        public Task<IReadOnlyDictionary<Guid, string>> ByIdAsync(IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<Guid, string>>(new Dictionary<Guid, string>());
    }
}
