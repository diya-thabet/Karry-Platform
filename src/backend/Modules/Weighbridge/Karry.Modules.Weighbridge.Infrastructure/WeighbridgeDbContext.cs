using System.Data.Common;
using Karry.BuildingBlocks.Imports;
using Karry.BuildingBlocks.Outbox;
using Karry.BuildingBlocks.Persistence;
using Karry.BuildingBlocks.Sync;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Integrity.Contracts;
using Karry.Modules.Weighbridge.Application;
using Karry.Modules.Weighbridge.Domain;
using Karry.SharedKernel.Results;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Karry.Modules.Weighbridge.Infrastructure;

/// <summary>
/// Schema <c>weighbridge</c> (tenant-owned, RLS): haulers and trucks (P3.2, ADR-0042), ticket numbering (P3.3, ADR-0043);
/// tickets follow in P3.4. Masses are whole kg in <c>numeric</c> columns named with their unit.
/// </summary>
public sealed class WeighbridgeDbContext(DbContextOptions<WeighbridgeDbContext> options) : ModuleDbContext(options)
{
    public const string SchemaName = "weighbridge";

    public override string Schema => SchemaName;

    public DbSet<Hauler> Haulers => Set<Hauler>();

    public DbSet<Truck> Trucks => Set<Truck>();

    public DbSet<SiteTicketCounter> Counters => Set<SiteTicketCounter>();

    public DbSet<NumberBlock> Blocks => Set<NumberBlock>();

    public DbSet<NumberingSettings> NumberingSettings => Set<NumberingSettings>();

    public DbSet<ScaleTicket> Tickets => Set<ScaleTicket>();

    public DbSet<TicketReversal> Reversals => Set<TicketReversal>();

    public DbSet<DailyClose> Closes => Set<DailyClose>();

    private static readonly System.Text.Json.JsonSerializerOptions SnapshotJson = new(System.Text.Json.JsonSerializerDefaults.Web);

    protected override void OnModuleModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.Entity<Hauler>(hauler =>
        {
            hauler.ToTable("haulers");
            hauler.HasKey(h => h.Id);
            hauler.Property(h => h.Id).HasConversion(id => id.Value, value => new HaulerId(value)).ValueGeneratedNever();
            hauler.Property(h => h.Name).HasMaxLength(TruckRules.NameMaxLength);
            hauler.Property(h => h.NameKey).HasMaxLength(TruckRules.NameMaxLength);
            hauler.HasIndex(h => new { h.TenantId, h.NameKey }).IsUnique();
            hauler.Property(h => h.Phone).HasMaxLength(TruckRules.PhoneMaxLength);
            hauler.Property(h => h.Status).HasConversion<string>().HasMaxLength(20);
            hauler.Property(h => h.Version).IsRecordVersion();
            hauler.Ignore(h => h.DomainEvents);
            hauler.Ignore(h => h.AggregateKey);
        });

        modelBuilder.Entity<Truck>(truck =>
        {
            truck.ToTable("trucks", t =>
            {
                // A tare is complete or absent; masses are whole kg within what a road truck can be.
                t.HasCheckConstraint("ck_trucks_tare", "(tare_kg IS NULL) = (tare_on IS NULL) AND (tare_kg IS NULL) = (tare_method IS NULL)");
                t.HasCheckConstraint("ck_trucks_masses", "(tare_kg IS NULL OR tare_kg > 0) AND (max_payload_kg IS NULL OR max_payload_kg > 0)");
            });
            truck.HasKey(t => t.Id);
            truck.Property(t => t.Id).HasConversion(id => id.Value, value => new TruckId(value)).ValueGeneratedNever();
            truck.Property(t => t.Plate).HasMaxLength(TruckRules.PlateMaxLength);
            truck.Property(t => t.PlateKey).HasMaxLength(TruckRules.PlateMaxLength);

            // TC-P3-WB-016: one truck per plate in the company, however the plate was typed.
            truck.HasIndex(t => new { t.TenantId, t.PlateKey }).IsUnique();
            truck.Property(t => t.TareKg).HasPrecision(9, 0);
            truck.Property(t => t.MaxPayloadKg).HasPrecision(9, 0);
            truck.Property(t => t.TareMethod).HasConversion<string>().HasMaxLength(20);
            truck.Property(t => t.Axles).HasMaxLength(12);
            truck.Property(t => t.Status).HasConversion<string>().HasMaxLength(20);
            truck.Property(t => t.Version).IsRecordVersion();
            truck.Ignore(t => t.Tare);
            truck.Ignore(t => t.Details);
            truck.Ignore(t => t.DomainEvents);
            truck.Ignore(t => t.AggregateKey);
        });

        MapNumbering(modelBuilder);
        MapTickets(modelBuilder);
        ReversalMapping.Map(modelBuilder);
        DailyCloseMapping.Map(modelBuilder);
    }

    /// <summary>
    /// ADR-0044: a ticket's passes, parties, amounts and override as columns; the sale (frozen price, density version) as
    /// its snapshot; masses in whole kg. Append-only (migration): only a provisional ticket's final number is ever set.
    /// </summary>
    private static void MapTickets(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ScaleTicket>(ticket =>
        {
            ticket.ToTable("scale_tickets", t =>
            {
                t.HasCheckConstraint("ck_scale_tickets_numbered", "number IS NOT NULL OR provisional_number IS NOT NULL");
                t.HasCheckConstraint("ck_scale_tickets_net", "net_kg >= 0");
            });
            ticket.HasKey(t => t.Id);
            ticket.Property(t => t.Id).HasConversion(id => id.Value, value => new ScaleTicketId(value)).ValueGeneratedNever();

            // ADR-0043: a number once per site, a provisional number once per desk.
            ticket.HasIndex(t => new { t.TenantId, t.SiteId, t.Number }).IsUnique().HasFilter("number IS NOT NULL");
            ticket.HasIndex(t => new { t.TenantId, t.DeviceId, t.ProvisionalNumber }).IsUnique().HasFilter("provisional_number IS NOT NULL");
            ticket.Property(t => t.ProvisionalNumber).HasMaxLength(40);
            ticket.Property(t => t.Direction).HasConversion<string>().HasMaxLength(12);
            ticket.OwnsOne(t => t.Parties, parties =>
            {
                parties.Property(p => p.TruckId).HasColumnName("truck_id");
                parties.Property(p => p.Driver).HasColumnName("driver").HasMaxLength(TicketRules.ReasonMaxLength);
                parties.Property(p => p.CustomerId).HasColumnName("customer_id");
                parties.Property(p => p.ProductId).HasColumnName("product_id");
                parties.Property(p => p.OrderId).HasColumnName("order_id");
                parties.Property(p => p.CustomerSignature).HasColumnName("customer_signature").HasMaxLength(80);
            });
            ticket.OwnsOne(t => t.FirstPass, pass => MapPass(pass, "first"));
            ticket.OwnsOne(t => t.SecondPass, pass => MapPass(pass, "second"));
            ticket.OwnsOne(t => t.Amounts, amounts =>
            {
                amounts.Property(a => a.NetKg).HasColumnName("net_kg").HasPrecision(9, 0);
                amounts.Property(a => a.Tonnes).HasColumnName("tonnes").HasPrecision(12, 3);
                amounts.Property(a => a.CubicMetresLoose).HasColumnName("cubic_metres_loose").HasPrecision(12, 3);
                amounts.Property(a => a.PricedQuantity).HasColumnName("priced_quantity").HasPrecision(12, 3);
                amounts.Property(a => a.Amount).HasColumnName("amount").HasPrecision(18, 3);
            });
            ticket.Property(t => t.Sale).HasColumnType("jsonb").HasConversion(
                sale => System.Text.Json.JsonSerializer.Serialize(sale, SnapshotJson),
                json => System.Text.Json.JsonSerializer.Deserialize<TicketSale>(json, SnapshotJson)!);
            ticket.Property(t => t.Flags).HasColumnType("jsonb").HasConversion(
                flags => System.Text.Json.JsonSerializer.Serialize(flags, SnapshotJson),
                json => System.Text.Json.JsonSerializer.Deserialize<List<string>>(json, SnapshotJson)!,
                new Microsoft.EntityFrameworkCore.ChangeTracking.ValueComparer<IReadOnlyList<string>>(
                    (a, b) => a!.SequenceEqual(b!), list => list.Aggregate(0, (hash, flag) => HashCode.Combine(hash, flag)), list => list.ToList()));
            ticket.OwnsOne(t => t.Override, given =>
            {
                given.Property(o => o.By).HasColumnName("override_by").HasMaxLength(TicketRules.ReasonMaxLength);
                given.Property(o => o.Reason).HasColumnName("override_reason").HasMaxLength(TicketRules.ReasonMaxLength);
            });

            // ADR-0051 §3: what a corrected ticket replaces; one corrected ticket per reversal (index and keys in the migration).
            ticket.OwnsOne(t => t.Corrects, corrects =>
            {
                corrects.Property(c => c.TicketId).HasColumnName("corrects_ticket_id");
                corrects.Property(c => c.ReversalId).HasColumnName("corrects_reversal_id");
            });
            ticket.HasIndex(t => new { t.TenantId, t.SiteId, t.IssuedAt });

            // One signed record, one ticket: an envelope never signs two.
            ticket.HasIndex(t => new { t.TenantId, t.EnvelopeId }).IsUnique();
            ticket.Ignore(t => t.DomainEvents);
            ticket.Ignore(t => t.AggregateKey);
        });
    }

    private static void MapPass(Microsoft.EntityFrameworkCore.Metadata.Builders.OwnedNavigationBuilder<ScaleTicket, Pass> pass, string prefix)
    {
        pass.Property(p => p.Kg).HasColumnName($"{prefix}_kg").HasPrecision(9, 0);
        pass.Property(p => p.At).HasColumnName($"{prefix}_at");
        pass.Property(p => p.Source).HasColumnName($"{prefix}_source").HasConversion<string>().HasMaxLength(12);
        pass.Property(p => p.PhotoSha256).HasColumnName($"{prefix}_photo").HasMaxLength(80);
    }

    /// <summary>ADR-0043: one counter per site, blocks that never overlap (each starts where the counter was), one settings row per company.</summary>
    private static void MapNumbering(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<SiteTicketCounter>(counter =>
        {
            counter.ToTable("site_ticket_counters", t => t.HasCheckConstraint("ck_site_ticket_counters_next", "next >= 1"));
            counter.HasKey(c => new { c.TenantId, c.SiteId });
        });

        modelBuilder.Entity<NumberBlock>(block =>
        {
            block.ToTable("number_blocks", t =>
            {
                t.HasCheckConstraint("ck_number_blocks_range", "first >= 1 AND last >= first AND next >= first AND next <= last + 1");
                t.HasCheckConstraint("ck_number_blocks_closed", "(status = 'Open') = (closed_at IS NULL)");
            });
            block.HasKey(b => b.Id);
            block.Property(b => b.Id).HasConversion(id => id.Value, value => new NumberBlockId(value)).ValueGeneratedNever();

            // Blocks of a site never share a first number: the counter hands each range out once.
            block.HasIndex(b => new { b.TenantId, b.SiteId, b.First }).IsUnique();
            block.HasIndex(b => new { b.TenantId, b.DeviceId, b.Status });
            block.Property(b => b.Status).HasConversion<string>().HasMaxLength(12);
            block.Property(b => b.Version).IsRecordVersion();
            block.Ignore(b => b.Remaining);
            block.Ignore(b => b.DomainEvents);
            block.Ignore(b => b.AggregateKey);
        });

        modelBuilder.Entity<NumberingSettings>(settings =>
        {
            settings.ToTable("numbering_settings");
            settings.Property(n => n.StoredTareAllowed).HasDefaultValue(false);
            settings.HasKey(n => n.Id);
            settings.Property(n => n.Id).HasConversion(id => id.Value, value => new NumberingSettingsId(value)).ValueGeneratedNever();
            settings.HasIndex(n => n.TenantId).IsUnique();
            settings.Property(n => n.Policy).HasConversion<string>().HasMaxLength(24);
            settings.Property(n => n.Version).IsRecordVersion();
            settings.Ignore(n => n.DomainEvents);
            settings.Ignore(n => n.AggregateKey);
        });
    }
}

/// <summary>Design-time factory for <c>dotnet ef migrations add</c> (no database connection is opened).</summary>
internal sealed class WeighbridgeDbContextFactory : IDesignTimeDbContextFactory<WeighbridgeDbContext>
{
    public WeighbridgeDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<WeighbridgeDbContext>().UseNpgsql("Host=design-time;Database=karry").UseSnakeCaseNamingConvention().Options);
}

internal sealed class HaulerStore(WeighbridgeDbContext db) : IHaulerStore
{
    public Task<Hauler?> FindAsync(HaulerId id, CancellationToken cancellationToken) => db.Haulers.SingleOrDefaultAsync(h => h.Id == id, cancellationToken);

    public async Task<IReadOnlyList<Hauler>> ListAsync(bool includeArchived, CancellationToken cancellationToken) =>
        await db.Haulers.AsNoTracking().Where(h => includeArchived || h.Status == RecordStatus.Active).ToListAsync(cancellationToken).ConfigureAwait(false);

    public async Task<bool> TrySaveAsync(Hauler hauler, CancellationToken cancellationToken)
    {
        if (db.Entry(hauler).State == EntityState.Detached)
        {
            db.Haulers.Add(hauler);
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (DbUpdateException ex) when (ex is DbUpdateConcurrencyException || ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            db.ChangeTracker.Clear();
            return false;
        }
    }
}

internal sealed class TruckStore(WeighbridgeDbContext db) : ITruckStore
{
    public async Task<IReadOnlyList<Truck>> FindByKeysAsync(IReadOnlyCollection<string> plateKeys, CancellationToken cancellationToken) =>
        plateKeys.Count == 0 ? [] : await db.Trucks.Where(t => plateKeys.Contains(t.PlateKey)).ToListAsync(cancellationToken).ConfigureAwait(false);

    public void Add(Truck truck) => db.Trucks.Add(truck);

    public async Task<bool> TrySaveAllAsync(CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false); // one transaction with the outbox and ledger rows
            return true;
        }
        catch (DbUpdateException ex) when (ex is DbUpdateConcurrencyException || ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            db.ChangeTracker.Clear();
            return false;
        }
    }

    public Task<Truck?> FindAsync(TruckId id, CancellationToken cancellationToken) => db.Trucks.SingleOrDefaultAsync(t => t.Id == id, cancellationToken);

    public async Task<IReadOnlyList<Truck>> SearchAsync(string? plateKey, TruckStatus? status, Guid? haulerId, int limit, CancellationToken cancellationToken)
    {
        var query = db.Trucks.AsNoTracking();
        if (status is { } wanted)
        {
            query = query.Where(t => t.Status == wanted);
        }

        if (haulerId is { } hauler)
        {
            query = query.Where(t => t.HaulerId == hauler);
        }

        if (!string.IsNullOrEmpty(plateKey))
        {
            // The key holds letters and digits only: nothing to escape in the pattern.
            query = query.Where(t => t.PlateKey.Contains(plateKey))
                .OrderBy(t => t.PlateKey == plateKey ? 0 : t.PlateKey.StartsWith(plateKey) ? 1 : 2).ThenBy(t => t.PlateKey);
        }
        else
        {
            query = query.OrderBy(t => t.PlateKey);
        }

        return await query.Take(limit).ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> TrySaveAsync(Truck truck, Func<DbConnection, DbTransaction, Task> alsoInTransaction, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(alsoInTransaction);
        if (db.Entry(truck).State == EntityState.Detached)
        {
            db.Trucks.Add(truck);
        }

        // The truck, its outbox rows and ledger entries, and its review flag: one transaction.
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await alsoInTransaction(db.Database.GetDbConnection(), transaction.GetDbTransaction()).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (DbUpdateException ex) when (ex is DbUpdateConcurrencyException || ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            db.ChangeTracker.Clear();
            return false;
        }
    }
}

internal sealed class NumberingStore(WeighbridgeDbContext db, ITenantContext tenant) : INumberingStore
{
    public async Task<Result<NumberBlock>> ReserveAsync(Guid siteId, Func<SiteTicketCounter, Result<NumberBlock>> reserve, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reserve);
        var company = tenant.Current?.Value ?? throw new InvalidOperationException("Numbering needs a tenant.");

        // Its own transaction, unless a sync upload's is joined (a provisional ticket renumbered on sync): then that one's.
        await using var transaction = db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false)
            : null;

        // The site's counter, created at 1 the first time, then locked: two desks never get the same range.
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO weighbridge.site_ticket_counters (tenant_id, site_id, next) VALUES ({company}, {siteId}, 1) ON CONFLICT DO NOTHING",
            cancellationToken).ConfigureAwait(false);
        var counter = await db.Counters
            .FromSqlInterpolated($"SELECT * FROM weighbridge.site_ticket_counters WHERE tenant_id = {company} AND site_id = {siteId} FOR UPDATE")
            .SingleAsync(cancellationToken).ConfigureAwait(false);
        var block = reserve(counter);
        if (!block.IsSuccess)
        {
            await (transaction?.RollbackAsync(cancellationToken) ?? Task.CompletedTask).ConfigureAwait(false);
            db.ChangeTracker.Clear();
            return block;
        }

        db.Blocks.Add(block.Value);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false); // the counter, the block, its outbox and ledger rows
        await (transaction?.CommitAsync(cancellationToken) ?? Task.CompletedTask).ConfigureAwait(false);
        return block;
    }

    public Task<NumberingSettings?> SettingsAsync(CancellationToken cancellationToken) => db.NumberingSettings.SingleOrDefaultAsync(cancellationToken);

    public Task<NumberBlock?> FindBlockAsync(NumberBlockId id, CancellationToken cancellationToken) => db.Blocks.SingleOrDefaultAsync(b => b.Id == id, cancellationToken);

    public async Task<IReadOnlyList<NumberBlock>> BlocksAsync(BlockFilter filter, bool includeClosed, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(filter);
        var blocks = db.Blocks.AsNoTracking();
        if (filter.SiteId is { } site)
        {
            blocks = blocks.Where(b => b.SiteId == site);
        }

        if (filter.DeviceId is { } device)
        {
            blocks = blocks.Where(b => b.DeviceId == device);
        }

        if (!includeClosed)
        {
            blocks = blocks.Where(b => b.Status == NumberBlockStatus.Open);
        }

        return await blocks.OrderByDescending(b => b.First).Take(200).ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> TrySaveAsync(object changed, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(changed);
        if (db.Entry(changed).State == EntityState.Detached)
        {
            db.Add(changed);
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (DbUpdateException ex) when (ex is DbUpdateConcurrencyException || ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            db.ChangeTracker.Clear();
            return false;
        }
    }
}

internal sealed class TicketStore(WeighbridgeDbContext db) : ITicketStore
{
    public Task JoinAsync(ISyncTransaction transaction, CancellationToken cancellationToken) => db.JoinAsync(transaction, cancellationToken);

    public Task<ScaleTicket?> FindAsync(ScaleTicketId id, CancellationToken cancellationToken) =>
        db.Tickets.AsNoTracking().SingleOrDefaultAsync(t => t.Id == id, cancellationToken);

    public async Task<IReadOnlyList<ScaleTicket>> OfOrderAsync(Guid orderId, SiteDay day, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(day);
        return await db.Tickets.AsNoTracking()
            .Where(t => t.Parties.OrderId == orderId && t.SiteId == day.SiteId && t.SecondPass.At >= day.From && t.SecondPass.At < day.To)
            .OrderBy(t => t.SecondPass.At)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<ScaleTicket>> OfPeriodAsync(Guid siteId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken) =>
        await db.Tickets.AsNoTracking()
            .Where(t => t.SiteId == siteId && t.SecondPass.At >= from && t.SecondPass.At < to)
            .OrderBy(t => t.SecondPass.At).ThenBy(t => t.Id)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

    public async Task<IReadOnlyList<ScaleTicket>> DeparturesAsync(Guid truckId, DateTimeOffset at, TimeSpan within, CancellationToken cancellationToken)
    {
        var (from, to) = (at - within, at + within);
        return await db.Tickets.AsNoTracking()
            .Where(t => t.Parties.TruckId == truckId && t.Direction == TicketDirection.Outbound && t.SecondPass.At >= from && t.SecondPass.At <= to)
            .Where(t => !db.Reversals.Any(r => r.TicketId == t.Id && r.Status == ReversalStatus.Effective))
            .OrderBy(t => t.SecondPass.At).ThenBy(t => t.Id)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<ScaleTicket>> SearchAsync(TicketQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var tickets = db.Tickets.AsNoTracking();
        if (query.SiteId is { } site)
        {
            tickets = tickets.Where(t => t.SiteId == site);
        }

        if (query.CustomerId is { } customer)
        {
            tickets = tickets.Where(t => t.Parties.CustomerId == customer);
        }

        if (query.ProductId is { } product)
        {
            tickets = tickets.Where(t => t.Parties.ProductId == product);
        }

        tickets = Issued(tickets, query.From, query.To);
        return await tickets.OrderByDescending(t => t.IssuedAt).Take(query.Take).ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    private static IQueryable<ScaleTicket> Issued(IQueryable<ScaleTicket> tickets, DateTimeOffset? from, DateTimeOffset? to)
    {
        if (from is { } start)
        {
            tickets = tickets.Where(t => t.IssuedAt >= start);
        }

        return to is { } end ? tickets.Where(t => t.IssuedAt < end) : tickets;
    }

    public Task<bool> CorrectedAsync(Guid reversalId, CancellationToken cancellationToken) =>
        db.Tickets.AnyAsync(t => t.Corrects != null && t.Corrects.ReversalId == reversalId, cancellationToken);

    public Task<NumberBlock?> BlockOfAsync(Guid deviceId, long number, CancellationToken cancellationToken) =>
        db.Blocks.SingleOrDefaultAsync(b => b.DeviceId == deviceId && b.Status == NumberBlockStatus.Open && b.First <= number && b.Last >= number, cancellationToken);

    public async Task<bool> TryAddAsync(ScaleTicket ticket, CancellationToken cancellationToken)
    {
        db.Tickets.Add(ticket);
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false); // the ticket, the consumed block, outbox and ledger rows
            return true;
        }
        catch (DbUpdateException ex) when (ex is DbUpdateConcurrencyException || ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            db.ChangeTracker.Clear();
            return false;
        }
    }
}

public static class WeighbridgeInfrastructure
{
    /// <summary>Hauler, truck and numbering storage and operations; the outbox delivers the module's events.</summary>
    public static IServiceCollection AddWeighbridgeInfrastructure(this IServiceCollection services, string connectionString)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddModuleDbContext<WeighbridgeDbContext>(connectionString);
        services.AddOutboxDispatcher<WeighbridgeDbContext>(eventAssemblies: typeof(Truck).Assembly);
        services.AddScoped<IHaulerStore, HaulerStore>();
        services.AddScoped<HaulerOperations>();
        services.AddScoped<ITruckStore, TruckStore>();
        services.AddScoped<Karry.BuildingBlocks.Sync.ISyncSource, TrucksSync>();
        services.AddScoped<TruckOperations>();
        services.AddScoped<DemoTrucksSeeder>();
        services.AddScoped<IImportTarget, TruckImport>();
        services.AddScoped<INumberingStore, NumberingStore>();
        services.AddScoped<NumberingOperations>();
        services.AddScoped<ITicketStore, TicketStore>();
        services.AddScoped<TicketStores>();
        services.AddScoped<TicketSources>();
        services.AddScoped<TicketIssuing>();
        services.AddScoped<TicketReading>();
        services.AddScoped<Karry.Modules.Weighbridge.Contracts.ITicketFacts, TicketFactsReader>();
        services.AddScoped<Karry.Modules.Weighbridge.Contracts.IOrderProgress, OrderProgressReader>();
        services.AddScoped<Karry.Modules.Weighbridge.Contracts.IDayCloseFacts, DayCloseFactsReader>();
        services.AddScoped<TicketEvidence>();
        services.AddScoped<TicketCorrections>();
        services.AddScoped<TicketOrders>();
        services.AddScoped<TicketRuleJudging>();
        services.AddScoped<ReversalRateJudging>();
        services.AddScoped<IDashboardCounts, ReversalCount>();
        services.AddScoped<ILeaderboards, WeighmasterBoard>();
        services.AddScoped<ExportSources>();
        services.AddScoped<TicketExporting>();
        services.AddSingleton<ITicketWorkbook, TicketWorkbook>();
        services.AddScoped<TicketChecks>();
        services.AddScoped<Karry.Modules.Verification.Contracts.IReviewableRecords, TicketReviewRecords>();
        services.AddSyncCommandHandler<IssueTicket>(IssueTicket.Name);
        services.AddScoped<ITicketReversalStore, ReversalStore>();
        services.AddScoped<ReversalStores>();
        services.AddScoped<ReversalDecisions>();
        services.AddScoped<ReversalReading>();
        services.AddSyncCommandHandler<ReverseTicket>(ReverseTicket.Name);
        services.AddScoped<IDailyCloseStore, DailyCloseStore>();
        services.AddScoped<SiteDays>();
        services.AddScoped<DayTotalsReading>();
        services.AddScoped<DayCloseReading>();
        services.AddScoped<DayCloseServices>();
        services.AddSyncCommandHandler<CloseDay>(CloseDay.Name);
        services.AddScoped<Karry.BuildingBlocks.Sync.ISyncSource, ReversalsSync>();
        return services;
    }
}
