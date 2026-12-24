using Karry.Modules.Inventory.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Karry.Modules.Inventory.Infrastructure;

/// <summary>Deliveries signed on the store tablet (append-only) and what became of them (ADR-0059 §11).</summary>
internal static class SignedDeliveryMapping
{
    public static void MapSigned(EntityTypeBuilder<SignedDelivery> delivery)
    {
        delivery.ToTable("signed_deliveries");
        delivery.HasKey(d => d.Id);
        delivery.Property(d => d.Id).HasConversion(id => id.Value, value => new SignedDeliveryId(value)).ValueGeneratedNever();
        delivery.Property(d => d.WarehouseId).HasConversion(id => id.Value, value => new WarehouseId(value));
        delivery.Property(d => d.Supplier).HasMaxLength(ReceiptHeader.SupplierMaxLength);
        delivery.Property(d => d.Reference).HasMaxLength(ReceiptHeader.ReferenceMaxLength);
        delivery.Property(d => d.Note).HasMaxLength(ReceiptHeader.NoteMaxLength);
        delivery.Property(d => d.RecordHash).HasMaxLength(100);
        delivery.Property(d => d.Lines).HasColumnType("jsonb").HasConversion(StockMapping.Converter<IReadOnlyList<IssueLineInput>>(), StockMapping.Comparer<IReadOnlyList<IssueLineInput>>());
        delivery.Property(d => d.Flags).HasColumnType("jsonb").HasConversion(StockMapping.Converter<IReadOnlyList<string>>(), StockMapping.Comparer<IReadOnlyList<string>>());
        delivery.HasIndex(d => new { d.TenantId, d.WarehouseId, d.SignedAt });
        delivery.Ignore(d => d.DomainEvents);
        delivery.Ignore(d => d.AggregateKey);
    }

    public static void MapWaiting(EntityTypeBuilder<WaitingDelivery> waiting)
    {
        waiting.ToTable("waiting_deliveries");
        waiting.HasKey(w => w.Id);
        waiting.Property(w => w.Id).HasConversion(id => id.Value, value => new SignedDeliveryId(value)).ValueGeneratedNever();
        waiting.Property(w => w.WarehouseId).HasConversion(id => id.Value, value => new WarehouseId(value));
        waiting.Property(w => w.Status).HasConversion<int>();
        waiting.Property(w => w.ReceiptId).HasConversion(id => id.HasValue ? id.Value.Value : (Guid?)null, value => value.HasValue ? new GoodsReceiptId(value.Value) : null);
        waiting.Property(w => w.ClosedFor).HasMaxLength(WaitingDelivery.ReasonMaxLength);
        waiting.HasOne<SignedDelivery>().WithOne().HasForeignKey<WaitingDelivery>(w => w.Id).OnDelete(DeleteBehavior.Restrict);
        waiting.HasIndex(w => new { w.TenantId, w.WarehouseId, w.Status });
        waiting.Ignore(w => w.DomainEvents);
        waiting.Ignore(w => w.AggregateKey);
    }
}
