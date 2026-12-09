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
    }
}

/// <summary>Design-time factory for <c>dotnet ef migrations add</c> (no database connection is opened).</summary>
internal sealed class FuelDbContextFactory : IDesignTimeDbContextFactory<FuelDbContext>
{
    public FuelDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<FuelDbContext>().UseNpgsql("Host=design-time;Database=karry").UseSnakeCaseNamingConvention().Options);
}
