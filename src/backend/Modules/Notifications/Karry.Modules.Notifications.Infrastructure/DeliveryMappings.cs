using Karry.Modules.Notifications.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Karry.Modules.Notifications.Infrastructure;

/// <summary>An e-mail and its attempts (ADR-0039 §4): the person, never the address; the due ones are read every minute.</summary>
internal sealed class EmailDeliveryMapping : IEntityTypeConfiguration<EmailDelivery>
{
    public void Configure(EntityTypeBuilder<EmailDelivery> builder)
    {
        builder.ToTable("email_deliveries");
        builder.HasKey(d => d.Id);
        builder.Property(d => d.Id).HasConversion(id => id.Value, value => new EmailDeliveryId(value)).ValueGeneratedNever();
        builder.Property(d => d.Kind).HasMaxLength(20);
        builder.Property(d => d.Subject).HasMaxLength(200);
        builder.Property(d => d.Text).HasMaxLength(20_000);
        DeliveryColumns.Map(builder);
    }
}

/// <summary>An SMS or WhatsApp message and its attempts (ADR-0049): the person, never the number.</summary>
internal sealed class MessageDeliveryMapping : IEntityTypeConfiguration<MessageDelivery>
{
    public void Configure(EntityTypeBuilder<MessageDelivery> builder)
    {
        builder.ToTable("message_deliveries");
        builder.HasKey(d => d.Id);
        builder.Property(d => d.Id).HasConversion(id => id.Value, value => new MessageDeliveryId(value)).ValueGeneratedNever();
        builder.Property(d => d.Channel).HasMaxLength(20);
        builder.Property(d => d.Text).HasMaxLength(1_000);
        DeliveryColumns.Map(builder);
    }
}

/// <summary>What every delivery keeps: its key, where it stands and its indexes.</summary>
internal static class DeliveryColumns
{
    public static void Map<T>(EntityTypeBuilder<T> builder)
        where T : OutgoingDelivery
    {
        builder.Property(d => d.Key).HasMaxLength(200);
        builder.Property(d => d.Status).HasConversion<string>().HasMaxLength(10);
        builder.Property(d => d.LastError).HasMaxLength(40);
        builder.HasIndex(d => new { d.TenantId, d.Key }).IsUnique();
        builder.HasIndex(d => new { d.TenantId, d.Status, d.NextAttemptAt });
        builder.HasIndex(d => new { d.TenantId, d.CreatedAt });
    }
}
