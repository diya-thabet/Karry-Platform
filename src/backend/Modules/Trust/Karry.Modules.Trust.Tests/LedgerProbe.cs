using Karry.BuildingBlocks.Persistence;
using Karry.SharedKernel.Domain;
using Karry.SharedKernel.Identity;
using Karry.SharedKernel.Tenancy;
using Karry.Testing;
using Microsoft.EntityFrameworkCore;

namespace Karry.Modules.Trust.Tests;

// A tenant-owned test aggregate whose unit of work writes the ledger through the real PostgresLedgerWriter.

public readonly record struct BlastId(Guid Value) : IEntityId<BlastId>
{
    public static BlastId From(Guid value) => new(value);
}

[EventType("ledgerprobe.blast_recorded.v1")]
[AuditSubject("blast", nameof(BlastId))]
public sealed record BlastRecorded(Guid BlastId, decimal Tonnes, Guid? SiteId = null, string? Actor = null) : DomainEvent;

public sealed class Blast : AggregateRoot<BlastId>, ITenantOwned
{
    private Blast(BlastId id, TenantId tenantId)
        : base(id) => TenantId = tenantId;

    public TenantId TenantId { get; private set; }

    public decimal Tonnes { get; private set; }

    public static Blast Record(TimeProvider clock, TenantId tenant, decimal tonnes, Guid? site = null)
    {
        var blast = new Blast(EntityId.New<BlastId>(clock), tenant) { Tonnes = tonnes };
        blast.Raise(new BlastRecorded(blast.Id.Value, tonnes, site) { OccurredAt = clock.GetUtcNow() });
        return blast;
    }
}

public sealed class LedgerProbeDbContext(DbContextOptions<LedgerProbeDbContext> options) : ModuleDbContext(options)
{
    public override string Schema => "ledgerprobe";

    public DbSet<Blast> Blasts => Set<Blast>();

    protected override void OnModuleModelCreating(ModelBuilder modelBuilder) =>
        modelBuilder.Entity<Blast>(blast =>
        {
            blast.ToTable("blasts");
            blast.HasKey(b => b.Id);
            blast.Property(b => b.Id).HasConversion(id => id.Value, value => BlastId.From(value));
            blast.Property(b => b.Tonnes).HasPrecision(19, 4);
            blast.Ignore(b => b.DomainEvents);
            blast.Ignore(b => b.AggregateKey);
        });
}

public sealed class LedgerDatabase : IAsyncLifetime
{
    public PostgresServer Server { get; private set; } = null!;

    public async ValueTask InitializeAsync() => Server = await PostgresServer.StartAsync();

    public async ValueTask DisposeAsync() => await Server.DisposeAsync();
}
