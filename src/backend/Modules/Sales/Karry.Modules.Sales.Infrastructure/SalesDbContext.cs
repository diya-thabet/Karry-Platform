using System.Globalization;
using System.Text.Json;
using Karry.BuildingBlocks.Persistence;
using Karry.Modules.Sales.Domain;
using Karry.SharedKernel.Monetary;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Karry.Modules.Sales.Infrastructure;

/// <summary>
/// Schema <c>sales</c> (tenant-owned, RLS): customers, products, price list versions (ADR-0042), orders and the company's sales settings (ADR-0051). Addresses, contacts and allowed sites are small lists,
/// always read and written whole with their customer: one JSON document each. The credit limit is stored as exact text
/// ("1500.00 EUR"), never through a floating-point column.
/// </summary>
public sealed class SalesDbContext(DbContextOptions<SalesDbContext> options) : ModuleDbContext(options)
{
    public const string SchemaName = "sales";

    public override string Schema => SchemaName;

    public DbSet<Customer> Customers => Set<Customer>();

    public DbSet<Product> Products => Set<Product>();

    public DbSet<PriceList> PriceLists => Set<PriceList>();

    public DbSet<SalesOrder> Orders => Set<SalesOrder>();

    public DbSet<SalesSettings> Settings => Set<SalesSettings>();

    protected override void OnModuleModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.Entity<Customer>(customer =>
        {
            customer.ToTable("customers", t => t.HasCheckConstraint("ck_customers_blocked", "(status = 'Blocked') = (blocked_reason IS NOT NULL)"));
            customer.HasKey(c => c.Id);
            customer.Property(c => c.Id).HasConversion(id => id.Value, value => new CustomerId(value)).ValueGeneratedNever();
            customer.Property(c => c.Code).HasMaxLength(CustomerRules.CodeMaxLength);
            customer.HasIndex(c => new { c.TenantId, c.Code }).IsUnique();
            customer.Property(c => c.LegalName).HasMaxLength(CustomerRules.NameMaxLength);
            customer.Property(c => c.TaxId).HasMaxLength(CustomerRules.TaxIdMaxLength);
            customer.Property(c => c.Basis).HasConversion<string>().HasMaxLength(30);
            customer.Property(c => c.Status).HasConversion<string>().HasMaxLength(20);
            customer.Property(c => c.BlockedReason).HasMaxLength(CustomerRules.ReasonMaxLength);
            customer.Property(c => c.Addresses).HasColumnType("jsonb").HasConversion(Json<CustomerAddress>.Converter, Json<CustomerAddress>.Comparer);
            customer.Property(c => c.Contacts).HasColumnType("jsonb").HasConversion(Json<CustomerContact>.Converter, Json<CustomerContact>.Comparer);
            customer.Property(c => c.AllowedSiteIds).HasColumnType("jsonb").HasConversion(Json<Guid>.Converter, Json<Guid>.Comparer);
            customer.Property(c => c.CreditLimit).HasMaxLength(40).HasConversion(MoneyText.Converter);
            customer.Property(c => c.Version).IsRecordVersion();
            customer.Ignore(c => c.Details);
            customer.Ignore(c => c.DomainEvents);
            customer.Ignore(c => c.AggregateKey);
        });

        modelBuilder.Entity<Product>(product =>
        {
            product.ToTable("products");
            product.HasKey(p => p.Id);
            product.Property(p => p.Id).HasConversion(id => id.Value, value => new ProductId(value)).ValueGeneratedNever();
            product.Property(p => p.Code).HasMaxLength(ProductRules.CodeMaxLength);
            product.HasIndex(p => new { p.TenantId, p.Code }).IsUnique();
            product.Property(p => p.Name).HasMaxLength(ProductRules.NameMaxLength);
            product.Property(p => p.SaleUnit).HasConversion<string>().HasMaxLength(30);
            product.Property(p => p.Status).HasConversion<string>().HasMaxLength(20);
            product.Property(p => p.Version).IsRecordVersion();
            product.Ignore(p => p.Details);
            product.Ignore(p => p.DomainEvents);
            product.Ignore(p => p.AggregateKey);
        });

        modelBuilder.Entity<PriceList>(list =>
        {
            list.ToTable("price_lists");
            list.HasKey(l => l.Id);
            list.Property(l => l.Id).HasConversion(id => id.Value, value => new PriceListId(value)).ValueGeneratedNever();
            list.Property(l => l.Currency).HasMaxLength(3);
            list.Property(l => l.Status).HasConversion<string>().HasMaxLength(20);

            // One active version of a list (a site's, or a customer's at a site) per first day; the site's own list has no
            // customer, and NULLS NOT DISTINCT makes those collide too.
            list.HasIndex(l => new { l.TenantId, l.SiteId, l.CustomerId, l.EffectiveFrom })
                .IsUnique().AreNullsDistinct(false).HasFilter("status = 'Active'");

            // Lines are read and written whole with their version; amounts stay exact decimals in the JSON document.
            list.Property(l => l.Lines).HasColumnType("jsonb").HasConversion(Json<PriceLine>.Converter, Json<PriceLine>.Comparer);
            list.Property(l => l.Version).IsRecordVersion();
            list.Ignore(l => l.DomainEvents);
            list.Ignore(l => l.AggregateKey);
        });

        MapOrders(modelBuilder);
    }

    /// <summary>Orders (ADR-0051 §5): the terms as plain columns, the quantity exact in its unit; never deleted.</summary>
    private static void MapOrders(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<SalesOrder>(order =>
        {
            order.ToTable("orders", t =>
            {
                t.HasCheckConstraint("ck_orders_window", "deliver_to >= deliver_from");
                t.HasCheckConstraint("ck_orders_quantity", "quantity > 0");
                t.HasCheckConstraint("ck_orders_cancelled", "(status = 'Cancelled') = (cancel_reason IS NOT NULL)");
            });
            order.HasKey(o => o.Id);
            order.Property(o => o.Id).HasConversion(id => id.Value, value => new SalesOrderId(value)).ValueGeneratedNever();
            order.OwnsOne(o => o.Terms, terms =>
            {
                terms.Property(t => t.CustomerId).HasColumnName("customer_id");
                terms.Property(t => t.SiteId).HasColumnName("site_id");
                terms.Property(t => t.ProductId).HasColumnName("product_id");
                terms.Property(t => t.Quantity).HasColumnName("quantity").HasPrecision(12, 3);
                terms.Property(t => t.Unit).HasColumnName("unit").HasMaxLength(12);
                terms.Property(t => t.DeliverFrom).HasColumnName("deliver_from");
                terms.Property(t => t.DeliverTo).HasColumnName("deliver_to");
                terms.Property(t => t.Reference).HasColumnName("reference").HasMaxLength(OrderRules.ReferenceMaxLength);
                terms.HasIndex(t => new { t.SiteId, t.DeliverFrom });
                terms.HasIndex(t => t.CustomerId);
            });
            order.Navigation(o => o.Terms).IsRequired();
            order.Property(o => o.Status).HasConversion<string>().HasMaxLength(20);
            order.Property(o => o.CancelReason).HasMaxLength(OrderRules.ReasonMaxLength);
            order.Property(o => o.Version).IsRecordVersion();
            order.Ignore(o => o.DomainEvents);
            order.Ignore(o => o.AggregateKey);
        });

        modelBuilder.Entity<SalesSettings>(settings =>
        {
            settings.ToTable("settings", t => t.HasCheckConstraint("ck_settings_tolerance", "order_tolerance_percent BETWEEN 0 AND 100"));
            settings.HasKey(s => s.Id);
            settings.Property(s => s.Id).HasConversion(id => id.Value, value => new SharedKernel.Tenancy.TenantId(value)).ValueGeneratedNever();
            settings.HasIndex(s => s.TenantId).IsUnique();
            settings.Property(s => s.OrderTolerancePercent).HasPrecision(4, 1);
            settings.Property(s => s.Version).IsRecordVersion();
            settings.Ignore(s => s.DomainEvents);
            settings.Ignore(s => s.AggregateKey);
        });
    }

    /// <summary>A small list as one JSON document, compared by its JSON (records inside compare by value).</summary>
    private static class Json<T>
    {
        public static readonly ValueConverter<IReadOnlyList<T>, string> Converter = new(list => Write(list), json => Read(json));

        public static readonly ValueComparer<IReadOnlyList<T>> Comparer = new(
            (a, b) => Write(a!) == Write(b!), list => Write(list).GetHashCode(StringComparison.Ordinal), list => Read(Write(list)));

        private static string Write(IReadOnlyList<T> list) => JsonSerializer.Serialize(list);

        private static List<T> Read(string json) => JsonSerializer.Deserialize<List<T>>(json) ?? [];
    }

    /// <summary>Money as "amount currency" (invariant culture): exact, readable, one column.</summary>
    private static class MoneyText
    {
        public static readonly ValueConverter<Money?, string?> Converter = new(money => Write(money), text => Read(text));

        private static string? Write(Money? money) =>
            money is { } value ? string.Create(CultureInfo.InvariantCulture, $"{value.Amount} {value.Currency.Code}") : null;

        private static Money? Read(string? text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return null;
            }

            var parts = text.Split(' ');
            return Money.Of(decimal.Parse(parts[0], NumberStyles.Number, CultureInfo.InvariantCulture), parts[1]);
        }
    }
}

/// <summary>Design-time factory for <c>dotnet ef migrations add</c> (no database connection is opened).</summary>
internal sealed class SalesDbContextFactory : IDesignTimeDbContextFactory<SalesDbContext>
{
    public SalesDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<SalesDbContext>().UseNpgsql("Host=design-time;Database=karry").UseSnakeCaseNamingConvention().Options);
}
