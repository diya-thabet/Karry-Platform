using Karry.BuildingBlocks.Ledger;
using Karry.BuildingBlocks.Outbox;
using Karry.Modules.Trust.Application;
using Karry.Modules.Trust.Domain;
using Karry.Modules.Trust.Infrastructure;
using Karry.SharedKernel.Domain;
using Karry.SharedKernel.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using static Karry.Modules.Trust.Tests.TrustSql;

namespace Karry.Modules.Trust.Tests;

/// <summary>What each entry is about, indexed beside the chain for the audit viewer (US-P1-AUD-04, ADR-0029 §1).</summary>
public sealed partial class LedgerIntegrationTests
{
    [Fact]
    [Trait("Story", "US-P1-AUD-04")]
    public async Task Every_entry_is_indexed_by_its_subject_in_the_same_transaction()
    {
        await SaveBlastAsync(TenantA, 1);
        await SaveBlastAsync(TenantA, 2, Quarry);

        var subjects = await SubjectsAsync(TenantA);
        subjects.Select(s => s.Seq).Should().Equal(1L, 2L);
        subjects.Should().OnlyContain(s => s.EntityType == "blast" && s.Actor == null);
        subjects.Select(s => s.SiteId).Should().Equal(null, Quarry);
        var payloads = (await EntriesAsync(TenantA)).Select(e => e.Payload).ToList();
        subjects.Select(s => s.EntityId).Should().Equal(payloads.Select(p => System.Text.Json.JsonDocument.Parse(p).RootElement.GetProperty("blastId").GetString()));
    }

    [Theory]
    [Trait("Story", "US-P1-AUD-04")]
    [InlineData("UPDATE audit.ledger_subjects SET entity_id = 'forged'")]
    [InlineData("DELETE FROM audit.ledger_subjects")]
    [InlineData("TRUNCATE audit.ledger_subjects")]
    public async Task Nobody_can_change_or_delete_the_subject_index(string sql)
    {
        await SaveBlastAsync(TenantA, 1);

        foreach (var role in new[] { database.App, database.Owner })
        {
            var act = () => ExecuteAsync(role, $"SET app.tenant_id = '{TenantA}'; {sql}");
            (await act.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be(PostgresErrorCodes.InsufficientPrivilege);
        }

        (await ScalarAsync<long>(database.Admin, "SELECT count(*) FROM audit.ledger_subjects")).Should().Be(1);
    }

    [Fact]
    [Trait("Story", "US-P1-AUD-04")]
    public async Task The_subject_index_is_isolated_per_tenant()
    {
        await SaveBlastAsync(TenantA, 1);
        await SaveBlastAsync(TenantB, 1);

        (await SubjectsAsync(TenantA)).Should().ContainSingle().Which.TenantId.Should().Be(TenantA);
    }

    [Fact]
    [Trait("Story", "US-P1-AUD-04")]
    public async Task The_backfill_indexes_entries_written_before_the_index_existed_and_runs_twice_safely()
    {
        await AppendWithoutSubjectAsync(TenantA, 3);
        await AppendWithoutSubjectAsync(TenantB, 2);
        await SaveBlastAsync(TenantA, 9); // already indexed
        await AppendUnknownEventAsync(TenantA); // a newer version's event: left without a subject

        var backfill = services.GetRequiredService<ILedgerSubjectBackfill>();
        (await backfill.RunAsync([TenantA, TenantB], TestContext.Current.CancellationToken)).Should().Be(5);
        (await backfill.RunAsync([TenantA, TenantB], TestContext.Current.CancellationToken)).Should().Be(0);

        (await SubjectsAsync(TenantA)).Select(s => s.Seq).Should().Equal(1L, 2L, 3L, 4L);
        (await SubjectsAsync(TenantB)).Select(s => s.Seq).Should().Equal(1L, 2L);
        (await SubjectsAsync(TenantA)).Should().OnlyContain(s => s.EntityType == "blast" && s.EntityId != null);
        (await SubjectsAsync(TenantB)).Should().OnlyContain(s => s.SiteId == Quarry);
        LedgerVerifier.Verify(await EntriesAsync(TenantA)).IsValid.Should().BeTrue();
    }

    [Fact]
    [Trait("Story", "US-P1-AUD-04")]
    public async Task An_entry_without_a_site_takes_its_entitys_latest_site()
    {
        var blast = Guid.CreateVersion7();
        var other = Guid.CreateVersion7();
        await AppendAsync(TenantA, [Record(TenantA, blast, Quarry, subject: true), Record(TenantA, blast, null, subject: true)]); // same transaction
        await AppendAsync(TenantA, [Record(TenantA, blast, null, subject: true), Record(TenantA, other, null, subject: true)]);
        await AppendAsync(TenantA, [Record(TenantA, blast, Plant, subject: true), Record(TenantA, blast, null, subject: true)]); // moved
        await AppendAsync(TenantB, [Record(TenantB, blast, null, subject: true)]); // another tenant's entity of the same ID

        (await SubjectsAsync(TenantA)).Select(s => s.SiteId).Should().Equal(Quarry, Quarry, Quarry, null, Plant, Plant);
        (await SubjectsAsync(TenantB)).Select(s => s.SiteId).Should().Equal([null]);
    }

    [Fact]
    [Trait("Story", "US-P1-AUD-04")]
    public async Task The_backfill_gives_entries_their_entitys_latest_site_too()
    {
        var indexed = Guid.CreateVersion7();
        var fresh = Guid.CreateVersion7();
        await AppendAsync(TenantA, [Record(TenantA, indexed, Quarry, subject: true), Record(TenantA, indexed, Plant, subject: true)]); // indexed before
        await AppendAsync(TenantA, [Record(TenantA, indexed, null, subject: false), Record(TenantA, fresh, Quarry, subject: false), Record(TenantA, fresh, null, subject: false)]);

        await services.GetRequiredService<ILedgerSubjectBackfill>().RunAsync([TenantA], TestContext.Current.CancellationToken);

        (await SubjectsAsync(TenantA)).Select(s => s.SiteId).Should().Equal(Quarry, Plant, Plant, Quarry, Quarry);
    }

    private async Task<List<LedgerSubjectRow>> SubjectsAsync(TenantId tenant)
    {
        await using var scope = Scope(tenant);
        var trust = scope.ServiceProvider.GetRequiredService<TrustDbContext>();
        return await trust.LedgerSubjects.AsNoTracking().OrderBy(s => s.Seq).ToListAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>Entries as an older version wrote them: through the real writer, with no subject.</summary>
    private Task AppendWithoutSubjectAsync(TenantId tenant, int count) =>
        AppendAsync(tenant, [.. Enumerable.Range(1, count).Select(i =>
        {
            var blast = new BlastRecorded(Guid.CreateVersion7(), i, Quarry) { OccurredAt = clock.GetUtcNow() };
            return new LedgerRecord(tenant, blast.EventId, EventTypeAttribute.NameOf(typeof(BlastRecorded)), EventSerializer.Serialize(blast), blast.OccurredAt);
        })]);

    /// <summary>A blast entry as the unit of work records it (with its subject) or as an older version did (without).</summary>
    private LedgerRecord Record(TenantId tenant, Guid blast, Guid? site, bool subject)
    {
        var recorded = new BlastRecorded(blast, 1, site) { OccurredAt = clock.GetUtcNow() };
        return new LedgerRecord(tenant, recorded.EventId, EventTypeAttribute.NameOf(typeof(BlastRecorded)), EventSerializer.Serialize(recorded),
            recorded.OccurredAt, subject ? AuditSubject.Of(recorded) : null);
    }

    private Task AppendUnknownEventAsync(TenantId tenant) =>
        AppendAsync(tenant, [new LedgerRecord(tenant, Guid.CreateVersion7(), "future.thing_happened.v1", "{}", clock.GetUtcNow())]);

    private Task AppendAsync(TenantId tenant, IReadOnlyList<LedgerRecord> records) =>
        AsTenantAsync(database.App, tenant.Value, transaction => services.GetRequiredService<ILedgerWriter>().AppendAsync(
            new LedgerTransaction(transaction.Connection!, transaction, tenant), records, TestContext.Current.CancellationToken));
}
