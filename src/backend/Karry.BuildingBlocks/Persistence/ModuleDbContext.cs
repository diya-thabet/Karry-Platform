using System.Linq.Expressions;
using Karry.BuildingBlocks.Ledger;
using Karry.BuildingBlocks.Outbox;
using Karry.BuildingBlocks.Sync;
using Karry.BuildingBlocks.Tenancy;
using Karry.SharedKernel.Domain;
using Karry.SharedKernel.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;

namespace Karry.BuildingBlocks.Persistence;

/// <summary>
/// Base DbContext of a module: its own PostgreSQL schema, snake_case names, and the unit of work. Saving writes the
/// business changes and the outbox rows for every raised domain event in <b>one transaction</b> (ADR-0015); the
/// audit ledger entry joins the same transaction in P1.6.
/// </summary>
public abstract partial class ModuleDbContext : DbContext
{
    protected ModuleDbContext(DbContextOptions options)
        : base(options)
    {
        // Every SaveChanges runs in a transaction, also for a single statement: the tenant interceptor sets RLS once per
        // transaction for writes (see TenantCommandInterceptor), and changes + outbox rows commit together anyway.
        Database.AutoTransactionBehavior = AutoTransactionBehavior.Always;
    }

    /// <summary>The module's schema, e.g. <c>assets</c>. Lowercase letters and underscores only.</summary>
    public abstract string Schema { get; }

    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();

    public DbSet<ProcessedMessage> ProcessedMessages => Set<ProcessedMessage>();

    /// <summary>
    /// Tenant of this unit of work, read by the query filter of every <see cref="ITenantOwned"/> entity (the second
    /// isolation layer after RLS, US-P1-TEN-02 AC4). Null without a tenant: tenant-owned queries then return nothing.
    /// </summary>
    protected Guid? CurrentTenantId => TenantContext?.Current?.Value;

    /// <summary>Used by the query filter: the current tenant, or the empty GUID (matches no tenant) when there is none.</summary>
    protected TenantId CurrentTenantFilter => new(CurrentTenantId ?? Guid.Empty);

    /// <summary>
    /// The unit of work's tenant context, from the scope that created this context (AddDbContext passes the scoped
    /// provider as application service provider). Null for contexts created outside DI (migrations).
    /// </summary>
    private ITenantContext? TenantContext => tenantContext ??= Service<ITenantContext>();

    /// <summary>A service from the scope that created this context (null outside DI, e.g. migrations).</summary>
    private T? Service<T>()
        where T : class =>
        this.GetService<IDbContextOptions>().FindExtension<CoreOptionsExtension>()?.ApplicationServiceProvider?.GetService(typeof(T)) as T;

    private ITenantContext? tenantContext;

    /// <summary>
    /// Makes this context work in a sync upload's transaction (ADR-0031 §2): the same connection, the same transaction,
    /// so what it saves, with its outbox rows and ledger entries, commits or rolls back with the upload. Called by a
    /// sync command handler before its first query. Joining the transaction it is already in does nothing (a module
    /// called twice in one upload, as Integrity is for two rules).
    /// </summary>
    public async Task JoinAsync(ISyncTransaction transaction, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        if (Database.CurrentTransaction?.GetDbTransaction() == transaction.Transaction)
        {
            return;
        }

        if (Database.CurrentTransaction is not null)
        {
            throw new InvalidOperationException("This context already has a transaction of its own.");
        }

        Database.SetDbConnection(transaction.Connection, contextOwnsConnection: false);
        await Database.UseTransactionAsync(transaction.Transaction, cancellationToken).ConfigureAwait(false);
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess) =>
        throw new NotSupportedException("Use SaveChangesAsync: database access is asynchronous in Karry.");

    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        RefuseRowsOfAnotherTenant();
        var aggregates = ChangeTracker.Entries<IHasDomainEvents>()
            .Select(entry => entry.Entity)
            .Where(aggregate => aggregate.DomainEvents.Count > 0)
            .ToList();
        var ledger = aggregates.SelectMany(AddToOutbox).ToList();

        // Without a ledger entry, one SaveChanges = one transaction (or the caller's): changes and outbox rows commit or
        // roll back together.
        var saved = ledger.Count == 0
            ? await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken).ConfigureAwait(false)
            : await SaveWithLedgerAsync(ledger, acceptAllChangesOnSuccess, cancellationToken).ConfigureAwait(false);
        aggregates.ForEach(aggregate => aggregate.ClearDomainEvents());
        return saved;
    }

    /// <summary>Third check on writes (after the query filter and RLS WITH CHECK): never save a row for another tenant.</summary>
    private void RefuseRowsOfAnotherTenant()
    {
        var foreign = ChangeTracker.Entries<ITenantOwned>()
            .Where(e => e.State is EntityState.Added or EntityState.Modified)
            .FirstOrDefault(e => e.Entity.TenantId.Value != CurrentTenantId);
        if (foreign is not null)
        {
            throw new InvalidOperationException(
                $"{foreign.Entity.GetType().Name} belongs to another tenant than the current unit of work; refusing to save.");
        }
    }

    /// <summary>Adds the outbox rows of an aggregate's events; returns what the ledger of its tenant must record.</summary>
    private List<LedgerRecord> AddToOutbox(IHasDomainEvents aggregate)
    {
        var tenant = AuditTenantOf(aggregate);
        var ledger = new List<LedgerRecord>();
        foreach (var domainEvent in aggregate.DomainEvents)
        {
            var type = EventTypeAttribute.NameOf(domainEvent.GetType());
            var payload = EventSerializer.Serialize(domainEvent);
            OutboxMessages.Add(new OutboxMessage
            {
                Id = domainEvent.EventId,
                Type = type,
                Source = Schema,
                TenantId = tenant?.Value,
                AggregateKey = aggregate.AggregateKey,
                OccurredAt = domainEvent.OccurredAt,
                NextAttemptAt = domainEvent.OccurredAt,
                Payload = payload,
            });
            if (tenant is { } owner)
            {
                ledger.Add(new LedgerRecord(owner, domainEvent.EventId, type, payload, domainEvent.OccurredAt, AuditSubject.Of(domainEvent)));
            }
        }

        return ledger;
    }

    /// <summary>
    /// Business change + outbox rows + ledger entries in ONE transaction (ADR-0008, US-P1-AUD-01 AC1): the ledger is
    /// appended after the change is written and before the commit; any failure rolls all three back.
    /// </summary>
    private async Task<int> SaveWithLedgerAsync(List<LedgerRecord> ledger, bool acceptAllChangesOnSuccess, CancellationToken cancellationToken)
    {
        var writer = Service<ILedgerWriter>()
            ?? throw new InvalidOperationException("Tenant events must be recorded in the audit ledger, but no ILedgerWriter is registered.");
        if (Database.CurrentTransaction is not null)
        {
            return await WriteAsync().ConfigureAwait(false); // the caller's transaction: the caller commits it
        }

        await using var transaction = await Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var saved = await WriteAsync().ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return saved;

        async Task<int> WriteAsync()
        {
            var written = await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken).ConfigureAwait(false);
            var transaction = new LedgerTransaction(Database.GetDbConnection(), Database.CurrentTransaction!.GetDbTransaction(), TenantContext?.Current);
            await writer.AppendAsync(transaction, ledger, cancellationToken).ConfigureAwait(false);
            return written;
        }
    }

    /// <summary>The tenant whose ledger records the aggregate's events; null for platform aggregates (not audited).</summary>
    private static TenantId? AuditTenantOf(IHasDomainEvents aggregate) => aggregate switch
    {
        ITenantOwned owned => owned.TenantId,
        ITenantAudited audited => audited.AuditTenantId,
        _ => null,
    };

    /// <summary>Name of the EF Core migrations history table, kept in the module's own schema.</summary>
    public const string MigrationsHistoryTable = "__ef_migrations_history";

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        ArgumentNullException.ThrowIfNull(optionsBuilder);
        // Keeps the connection configured by AddModuleDbContext / the migration runner and adds the history table.
        optionsBuilder.UseNpgsql(npgsql => npgsql.MigrationsHistoryTable(MigrationsHistoryTable, Schema));
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        if (!SchemaPattern().IsMatch(Schema))
        {
            throw new InvalidOperationException($"Schema '{Schema}' must be lowercase letters and underscores.");
        }

        modelBuilder.HasDefaultSchema(Schema);

        modelBuilder.Entity<OutboxMessage>(outbox =>
        {
            outbox.ToTable("outbox_messages");
            outbox.HasKey(m => m.Id);
            outbox.Property(m => m.Id).ValueGeneratedNever();
            outbox.Property(m => m.Type).HasMaxLength(200);
            outbox.Property(m => m.Source).HasMaxLength(63);
            outbox.Property(m => m.AggregateKey).HasMaxLength(200);
            outbox.Property(m => m.Payload).HasColumnType("jsonb");
            outbox.Property(m => m.LastError).HasMaxLength(2000);
            // Pending messages in dispatch order; the partial index stays small because processed rows drop out.
            outbox.HasIndex(m => new { m.OccurredAt, m.Id }).HasFilter("processed_at IS NULL AND dead_lettered_at IS NULL");
            outbox.HasIndex(m => new { m.AggregateKey, m.OccurredAt }).HasFilter("processed_at IS NULL AND dead_lettered_at IS NULL");
        });

        modelBuilder.Entity<ProcessedMessage>(processed =>
        {
            processed.ToTable("processed_messages");
            processed.HasKey(p => new { p.MessageId, p.Handler });
            processed.Property(p => p.Handler).HasMaxLength(300);
        });

        OnModuleModelCreating(modelBuilder);

        foreach (var entityType in modelBuilder.Model.GetEntityTypes().Where(t => typeof(ITenantOwned).IsAssignableFrom(t.ClrType) && t.BaseType is null))
        {
            modelBuilder.Entity(entityType.ClrType).HasQueryFilter(TenantFilter(entityType.ClrType));
            modelBuilder.Entity(entityType.ClrType).Property(nameof(ITenantOwned.TenantId))
                .HasConversion(new Microsoft.EntityFrameworkCore.Storage.ValueConversion.ValueConverter<TenantId, Guid>(id => id.Value, value => new TenantId(value)));
            modelBuilder.Entity(entityType.ClrType).HasIndex(nameof(ITenantOwned.TenantId));
        }
    }

    /// <summary><c>e => e.TenantId == this.CurrentTenantFilter</c>; EF re-reads the context property for every query.</summary>
    private LambdaExpression TenantFilter(Type entityType)
    {
        var entity = Expression.Parameter(entityType, "e");
        var tenant = Expression.Property(entity, nameof(ITenantOwned.TenantId));
        var current = Expression.Property(Expression.Constant(this), nameof(CurrentTenantFilter));
        return Expression.Lambda(Expression.Equal(tenant, current), entity);
    }

    /// <summary>Configure the module's own entities here.</summary>
    protected abstract void OnModuleModelCreating(ModelBuilder modelBuilder);

    [System.Text.RegularExpressions.GeneratedRegex("^[a-z][a-z_]*$")]
    internal static partial System.Text.RegularExpressions.Regex SchemaPattern();
}
