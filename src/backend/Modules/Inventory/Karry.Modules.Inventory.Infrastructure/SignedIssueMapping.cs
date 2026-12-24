using Karry.Modules.Inventory.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Karry.Modules.Inventory.Infrastructure;

/// <summary>Issues signed on the store tablet (append-only) and those not posted (ADR-0059).</summary>
internal static class SignedIssueMapping
{
    public static void MapSigned(EntityTypeBuilder<SignedIssue> issue)
    {
        issue.ToTable("signed_issues");
        issue.HasKey(i => i.Id);
        issue.Property(i => i.Id).HasConversion(id => id.Value, value => new SignedIssueId(value)).ValueGeneratedNever();
        issue.Property(i => i.WarehouseId).HasConversion(id => id.Value, value => new WarehouseId(value));
        issue.Property(i => i.Reason).HasMaxLength(IssueTarget.ReasonMaxLength);
        issue.Property(i => i.RecordHash).HasMaxLength(100);
        issue.Property(i => i.Lines).HasColumnType("jsonb").HasConversion(StockMapping.Converter<IReadOnlyList<IssueLineInput>>(), StockMapping.Comparer<IReadOnlyList<IssueLineInput>>());
        issue.Property(i => i.Flags).HasColumnType("jsonb").HasConversion(StockMapping.Converter<IReadOnlyList<string>>(), StockMapping.Comparer<IReadOnlyList<string>>());
        issue.HasIndex(i => new { i.TenantId, i.WarehouseId, i.SignedAt });
        issue.Ignore(i => i.Target);
        issue.Ignore(i => i.DomainEvents);
        issue.Ignore(i => i.AggregateKey);
    }

    public static void MapUnposted(EntityTypeBuilder<UnpostedIssue> unposted)
    {
        unposted.ToTable("unposted_issues");
        unposted.HasKey(e => e.Id);
        unposted.Property(e => e.Id).HasConversion(id => id.Value, value => new SignedIssueId(value)).ValueGeneratedNever();
        unposted.Property(e => e.WarehouseId).HasConversion(id => id.Value, value => new WarehouseId(value));
        unposted.Property(e => e.Code).HasMaxLength(UnpostedIssue.CodeMaxLength);
        unposted.Property(e => e.ClosedFor).HasMaxLength(UnpostedIssue.ReasonMaxLength);
        unposted.Property(e => e.Status).HasConversion<int>();
        unposted.Property(e => e.Corrections).HasColumnType("jsonb").HasConversion(StockMapping.Converter<IReadOnlyList<IssueCorrection>>(), StockMapping.Comparer<IReadOnlyList<IssueCorrection>>());
        unposted.HasOne<SignedIssue>().WithOne().HasForeignKey<UnpostedIssue>(e => e.Id).OnDelete(DeleteBehavior.Restrict);
        unposted.HasIndex(e => new { e.TenantId, e.WarehouseId, e.Status });
        unposted.Ignore(e => e.DomainEvents);
        unposted.Ignore(e => e.AggregateKey);
    }
}
