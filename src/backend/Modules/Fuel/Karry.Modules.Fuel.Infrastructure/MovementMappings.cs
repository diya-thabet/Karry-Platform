using Karry.Modules.Fuel.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Karry.Modules.Fuel.Infrastructure;

/// <summary>What the tablets signed on the storages: dips, deliveries, refuels and other uses.</summary>
internal sealed class DipMapping : IEntityTypeConfiguration<FuelDip>
{
    public void Configure(EntityTypeBuilder<FuelDip> dip)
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
    }
}

internal sealed class DeliveryMapping : IEntityTypeConfiguration<FuelDelivery>
{
    public void Configure(EntityTypeBuilder<FuelDelivery> delivery)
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
    }
}

internal sealed class DispenseMapping : IEntityTypeConfiguration<FuelDispense>
{
    public void Configure(EntityTypeBuilder<FuelDispense> dispense)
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
    }
}

internal sealed class OtherUseMapping : IEntityTypeConfiguration<FuelOtherUse>
{
    public void Configure(EntityTypeBuilder<FuelOtherUse> use)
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
    }
}

internal sealed class OtherUseDecisionMapping : IEntityTypeConfiguration<OtherUseDecision>
{
    public void Configure(EntityTypeBuilder<OtherUseDecision> decision)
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
    }
}
