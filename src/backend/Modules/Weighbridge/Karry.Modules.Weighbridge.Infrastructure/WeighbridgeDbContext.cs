using Karry.BuildingBlocks.Persistence;
using Karry.Modules.Weighbridge.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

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
