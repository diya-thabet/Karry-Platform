using Karry.BuildingBlocks.Persistence;
using Karry.Modules.Fuel.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Karry.Modules.Fuel.Infrastructure;

/// <summary>Schema <c>fuel</c> (tenant-owned, RLS): the company's tanks and bowsers (ADR-0046).</summary>
public sealed class FuelDbContext(DbContextOptions<FuelDbContext> options) : ModuleDbContext(options)
{
    public const string SchemaName = "fuel";

    public override string Schema => SchemaName;

    public DbSet<FuelStorage> Storages => Set<FuelStorage>();

    public DbSet<CalibrationVersion> Calibrations => Set<CalibrationVersion>();

    public DbSet<OpeningStock> OpeningStocks => Set<OpeningStock>();

    public DbSet<FuelDip> Dips => Set<FuelDip>();

    public DbSet<FuelDelivery> Deliveries => Set<FuelDelivery>();

    public DbSet<FuelDispense> Dispenses => Set<FuelDispense>();

    public DbSet<FuelOtherUse> OtherUses => Set<FuelOtherUse>();

    public DbSet<OtherUseDecision> OtherUseDecisions => Set<OtherUseDecision>();

    protected override void OnModuleModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.Entity<FuelStorage>(storage =>
        {
            storage.ToTable("storages", t => t.HasCheckConstraint("ck_storages_capacity", "capacity_litres > 0"));
            storage.HasKey(s => s.Id);
            storage.Property(s => s.Id).HasConversion(id => id.Value, value => new StorageId(value)).ValueGeneratedNever();
            storage.Property(s => s.Code).HasMaxLength(StorageRules.CodeMaxLength);
            storage.HasIndex(s => new { s.TenantId, s.Code }).IsUnique();
            storage.HasIndex(s => new { s.TenantId, s.SiteId });
            storage.Property(s => s.Name).HasMaxLength(StorageRules.NameMaxLength);
            storage.Property(s => s.Kind).HasConversion<string>().HasMaxLength(20);
            storage.Property(s => s.Product).HasConversion<string>().HasMaxLength(20);
            storage.Property(s => s.Status).HasConversion<string>().HasMaxLength(20);
            storage.Property(s => s.CapacityLitres).HasPrecision(12, 2);
            storage.Property(s => s.MeterSerial).HasMaxLength(StorageRules.MeterSerialMaxLength);
            storage.Property(s => s.Version).IsRecordVersion();
            storage.Ignore(s => s.Identity);
            storage.Ignore(s => s.Details);
            storage.Ignore(s => s.DomainEvents);
            storage.Ignore(s => s.AggregateKey);
        });
        modelBuilder.Entity<CalibrationVersion>(version =>
        {
            version.ToTable("calibrations", t => t.HasCheckConstraint("ck_calibrations_number", "number > 0"));
            version.HasKey(v => v.Id);
            version.Property(v => v.Id).HasConversion(id => id.Value, value => new CalibrationId(value)).ValueGeneratedNever();
            version.Property(v => v.StorageId).HasConversion(id => id.Value, value => new StorageId(value));
            version.HasOne<FuelStorage>().WithMany().HasForeignKey(v => v.StorageId).OnDelete(DeleteBehavior.Restrict);
            version.HasIndex(v => new { v.TenantId, v.StorageId, v.Number }).IsUnique();
            version.Property(v => v.Points).HasColumnType("jsonb").HasConversion(PointsJson.Converter, PointsJson.Comparer);
            version.Ignore(v => v.DomainEvents);
            version.Ignore(v => v.AggregateKey);
        });
        modelBuilder.Entity<OpeningStock>(opening =>
        {
            opening.ToTable("opening_stocks", t => t.HasCheckConstraint("ck_opening_stocks_values", "number > 0 AND litres >= 0"));
            opening.HasKey(o => o.Id);
            opening.Property(o => o.Id).HasConversion(id => id.Value, value => new OpeningStockId(value)).ValueGeneratedNever();
            opening.Property(o => o.StorageId).HasConversion(id => id.Value, value => new StorageId(value));
            opening.HasOne<FuelStorage>().WithMany().HasForeignKey(o => o.StorageId).OnDelete(DeleteBehavior.Restrict);
            opening.HasIndex(o => new { o.TenantId, o.StorageId, o.Number }).IsUnique();
            opening.Property(o => o.On).HasColumnName("measured_on");
            opening.Property(o => o.DipCm).HasPrecision(6, 1);
            opening.Property(o => o.Litres).HasPrecision(12, 2);
            opening.Property(o => o.Reason).HasMaxLength(OpeningStock.ReasonMaxLength);
            opening.Property(o => o.RecordedBy).HasMaxLength(255);
            opening.Ignore(o => o.DomainEvents);
            opening.Ignore(o => o.AggregateKey);
        });
        modelBuilder.Entity<FuelDip>(dip =>
        {
            dip.ToTable("dips", t => t.HasCheckConstraint("ck_dips_values", "dip_mm >= 0"));
            dip.HasKey(d => d.Id);
            dip.Property(d => d.Id).HasConversion(id => id.Value, value => new DipId(value)).ValueGeneratedNever();
            dip.Property(d => d.StorageId).HasConversion(id => id.Value, value => new StorageId(value));
            dip.HasOne<FuelStorage>().WithMany().HasForeignKey(d => d.StorageId).OnDelete(DeleteBehavior.Restrict);
            dip.HasIndex(d => new { d.TenantId, d.StorageId, d.At });
            dip.Property(d => d.Photo).HasMaxLength(71);
            dip.Property(d => d.Litres).HasPrecision(12, 2);
            dip.Property(d => d.RecordHash).HasMaxLength(71);
            dip.Property(d => d.Flags).HasColumnType("jsonb").HasConversion(FlagsJson.Converter, FlagsJson.Comparer);
            dip.Ignore(d => d.DipCm);
            dip.Ignore(d => d.DomainEvents);
            dip.Ignore(d => d.AggregateKey);
        });
        modelBuilder.Entity<FuelDelivery>(delivery =>
        {
            delivery.ToTable("deliveries", t => t.HasCheckConstraint("ck_deliveries_values", "dip_before_mm >= 0 AND dip_after_mm >= 0 AND delivered_litres >= 0 AND ordered_litres >= 0"));
            delivery.HasKey(d => d.Id);
            delivery.Property(d => d.Id).HasConversion(id => id.Value, value => new DeliveryId(value)).ValueGeneratedNever();
            delivery.Property(d => d.StorageId).HasConversion(id => id.Value, value => new StorageId(value));
            delivery.HasOne<FuelStorage>().WithMany().HasForeignKey(d => d.StorageId).OnDelete(DeleteBehavior.Restrict);
            delivery.HasIndex(d => new { d.TenantId, d.StorageId, d.At });
            delivery.Property(d => d.Supplier).HasMaxLength(100);
            delivery.Property(d => d.NoteNumber).HasMaxLength(40);
            delivery.Property(d => d.OrderedLitres).HasPrecision(12, 2);
            delivery.Property(d => d.DeliveredLitres).HasPrecision(12, 2);
            delivery.Property(d => d.TemperatureC).HasPrecision(5, 2);
            delivery.Property(d => d.LitresBefore).HasPrecision(12, 2);
            delivery.Property(d => d.LitresAfter).HasPrecision(12, 2);
            delivery.Property(d => d.MeasuredLitres).HasPrecision(12, 2);
            delivery.Property(d => d.NotePhoto).HasMaxLength(71);
            delivery.Property(d => d.MeterPhoto).HasMaxLength(71);
            delivery.Property(d => d.RecordHash).HasMaxLength(71);
            delivery.Property(d => d.Flags).HasColumnType("jsonb").HasConversion(FlagsJson.Converter, FlagsJson.Comparer);
            delivery.Ignore(d => d.DomainEvents);
            delivery.Ignore(d => d.AggregateKey);
        });
        modelBuilder.Entity<FuelDispense>(dispense =>
        {
            dispense.ToTable("dispenses", t => t.HasCheckConstraint("ck_dispenses_values", "litres > 0 AND totalizer_before >= 0 AND totalizer_after >= 0"));
            dispense.HasKey(d => d.Id);
            dispense.Property(d => d.Id).HasConversion(id => id.Value, value => new DispenseId(value)).ValueGeneratedNever();
            dispense.Property(d => d.StorageId).HasConversion(id => id.Value, value => new StorageId(value));
            dispense.HasOne<FuelStorage>().WithMany().HasForeignKey(d => d.StorageId).OnDelete(DeleteBehavior.Restrict);
            dispense.HasIndex(d => new { d.TenantId, d.StorageId, d.At });
            dispense.HasIndex(d => new { d.TenantId, d.AssetId, d.At });
            dispense.Property(d => d.Litres).HasPrecision(12, 2);
            dispense.Property(d => d.TotalizerBefore).HasPrecision(12, 2);
            dispense.Property(d => d.TotalizerAfter).HasPrecision(12, 2);
            dispense.Property(d => d.MeterReading).HasPrecision(12, 2);
            dispense.Property(d => d.TotalizerBeforePhoto).HasMaxLength(71);
            dispense.Property(d => d.TotalizerAfterPhoto).HasMaxLength(71);
            dispense.Property(d => d.MeterPhoto).HasMaxLength(71);
            dispense.Property(d => d.RecordHash).HasMaxLength(71);
            dispense.Property(d => d.Flags).HasColumnType("jsonb").HasConversion(FlagsJson.Converter, FlagsJson.Comparer);
            dispense.Ignore(d => d.DomainEvents);
            dispense.Ignore(d => d.AggregateKey);
        });
        modelBuilder.Entity<FuelOtherUse>(use =>
        {
            use.ToTable("other_uses", t => t.HasCheckConstraint("ck_other_uses_values", "litres > 0 AND totalizer_before >= 0 AND totalizer_after >= 0"));
            use.HasKey(u => u.Id);
            use.Property(u => u.Id).HasConversion(id => id.Value, value => new OtherUseId(value)).ValueGeneratedNever();
            use.Property(u => u.StorageId).HasConversion(id => id.Value, value => new StorageId(value));
            use.HasOne<FuelStorage>().WithMany().HasForeignKey(u => u.StorageId).OnDelete(DeleteBehavior.Restrict);
            use.HasIndex(u => new { u.TenantId, u.StorageId, u.At });
            use.Property(u => u.Kind).HasConversion<string>().HasMaxLength(20);
            use.Property(u => u.Counterparty).HasMaxLength(OtherUseRules.MaxCounterparty);
            use.Property(u => u.Reason).HasMaxLength(OtherUseRules.MaxReason);
            use.Property(u => u.Litres).HasPrecision(12, 2);
            use.Property(u => u.TotalizerBefore).HasPrecision(12, 2);
            use.Property(u => u.TotalizerAfter).HasPrecision(12, 2);
            use.Property(u => u.PhotoBefore).HasMaxLength(71);
            use.Property(u => u.PhotoAfter).HasMaxLength(71);
            use.Property(u => u.RecordHash).HasMaxLength(71);
            use.Property(u => u.Flags).HasColumnType("jsonb").HasConversion(FlagsJson.Converter, FlagsJson.Comparer);
            use.Ignore(u => u.DomainEvents);
            use.Ignore(u => u.AggregateKey);
        });
        modelBuilder.Entity<OtherUseDecision>(decision =>
        {
            decision.ToTable("other_use_decisions");
            decision.HasKey(d => d.Id);
            decision.Property(d => d.Id).HasConversion(id => id.Value, value => new OtherUseId(value)).ValueGeneratedNever().HasColumnName("other_use_id");
            decision.HasOne<FuelOtherUse>().WithOne().HasForeignKey<OtherUseDecision>(d => d.Id).OnDelete(DeleteBehavior.Restrict);
            decision.Property(d => d.StorageId).HasConversion(id => id.Value, value => new StorageId(value));
            decision.Property(d => d.Verdict).HasConversion<string>().HasMaxLength(20);
            decision.Property(d => d.Note).HasMaxLength(OtherUseRules.MaxReason);
            decision.Property(d => d.DecidedBy).HasMaxLength(200);
            decision.Ignore(d => d.DomainEvents);
            decision.Ignore(d => d.AggregateKey);
        });
    }
}

/// <summary>Design-time factory for <c>dotnet ef migrations add</c> (no database connection is opened).</summary>
internal sealed class FuelDbContextFactory : IDesignTimeDbContextFactory<FuelDbContext>
{
    public FuelDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<FuelDbContext>().UseNpgsql("Host=design-time;Database=karry").UseSnakeCaseNamingConvention().Options);
}
