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

    public DbSet<FuelPrice> Prices => Set<FuelPrice>();

    protected override void OnModuleModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(FuelDbContext).Assembly);
    }
}

/// <summary>Design-time factory for <c>dotnet ef migrations add</c> (no database connection is opened).</summary>
internal sealed class FuelDbContextFactory : IDesignTimeDbContextFactory<FuelDbContext>
{
    public FuelDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<FuelDbContext>().UseNpgsql("Host=design-time;Database=karry").UseSnakeCaseNamingConvention().Options);
}
