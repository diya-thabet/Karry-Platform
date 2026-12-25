using Karry.SharedKernel.Domain;
using Karry.SharedKernel.Identity;
using Karry.SharedKernel.Monetary;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Sales.Domain;

public readonly record struct CustomerId(Guid Value) : IEntityId<CustomerId>
{
    public static CustomerId From(Guid value) => new(value);

    public override string ToString() => Value.ToString("D");
}

/// <summary>How a customer buys (US-P3-SAL-01 AC1): by mass, or by loose volume derived from the ticket's mass (spec review M2).</summary>
public enum InvoicingBasis
{
    Tonnes = 1,
    CubicMetresLoose = 2,
}

public enum CustomerStatus
{
    Active = 1,

    /// <summary>Gets no new ticket (US-P3-SAL-01 AC2) unless the site manager overrides it (RULE-WB-07).</summary>
    Blocked = 2,
}

/// <summary>A postal address; <c>Kind</c> is billing or delivery.</summary>
public sealed record CustomerAddress(string Kind, string Line1, string? Line2, string City, string? Region, string? PostalCode, string Country);

/// <summary>A person to call or write to at the customer.</summary>
public sealed record CustomerContact(string Name, string? Role, string? Phone, string? Email);

/// <summary>Everything a customer is, as entered and as stored in the ledger (no credit limit: it is sensitive, recorded apart).</summary>
public sealed record CustomerDetails(
    string LegalName, string? TaxId, IReadOnlyList<CustomerAddress> Addresses, IReadOnlyList<CustomerContact> Contacts,
    int PaymentTermsDays, InvoicingBasis Basis, IReadOnlyList<Guid> AllowedSiteIds);

/// <summary>A customer to create: its code (given once), its checked details and who creates it.</summary>
public sealed record NewCustomer(string Code, CustomerDetails Details, string? Actor);

[EventType("sales.customer_created.v1")]
[AuditSubject("customer", nameof(CustomerId))]
public sealed record CustomerCreated(Guid CustomerId, string Code, CustomerDetails Customer, string? Actor) : DomainEvent;

[EventType("sales.customer_changed.v1")]
[AuditSubject("customer", nameof(CustomerId))]
public sealed record CustomerChanged(Guid CustomerId, string Code, CustomerDetails Before, CustomerDetails After, string? Actor) : DomainEvent;

[EventType("sales.customer_credit_limit_set.v1")]
[AuditSubject("customer", nameof(CustomerId))]
public sealed record CustomerCreditLimitSet(Guid CustomerId, string Code, string? Before, string? After, string? Actor) : DomainEvent;

[EventType("sales.customer_blocked.v1")]
[AuditSubject("customer", nameof(CustomerId))]
public sealed record CustomerBlocked(Guid CustomerId, string Code, string Reason, string? Actor) : DomainEvent;

[EventType("sales.customer_unblocked.v1")]
[AuditSubject("customer", nameof(CustomerId))]
public sealed record CustomerUnblocked(Guid CustomerId, string Code, string? Actor) : DomainEvent;

/// <summary>
/// A customer of the company (US-P3-SAL-01, ADR-0042): who buys, how they are invoiced, where they may load, and whether
/// they may get tickets at all. Tenant-owned (RLS); never deleted (tickets refer to it for ever).
/// </summary>
public sealed class Customer : AggregateRoot<CustomerId>, ITenantOwned
{
    private Customer(CustomerId id, TenantId tenantId, NewCustomer customer, DateTimeOffset at)
        : base(id)
    {
        TenantId = tenantId;
        Code = customer.Code;
        Apply(customer.Details);
        Status = CustomerStatus.Active;
        CreatedAt = at;
        ChangedAt = at;
    }

    // EF Core
    private Customer()
        : base(default)
    {
    }

    public TenantId TenantId { get; private set; }

    /// <summary>Short code the weighmaster types (e.g. "CLI-0042"), unique in the company for ever.</summary>
    public string Code { get; private set; } = null!;

    public string LegalName { get; private set; } = null!;

    public string? TaxId { get; private set; }

    public IReadOnlyList<CustomerAddress> Addresses { get; private set; } = [];

    public IReadOnlyList<CustomerContact> Contacts { get; private set; } = [];

    public int PaymentTermsDays { get; private set; }

    public InvoicingBasis Basis { get; private set; }

    /// <summary>The sites where the customer may load; empty = every site of the company.</summary>
    public IReadOnlyList<Guid> AllowedSiteIds { get; private set; } = [];

    /// <summary>Optional; a sensitive field (masked for roles without access).</summary>
    public Money? CreditLimit { get; private set; }

    public CustomerStatus Status { get; private set; }

    public string? BlockedReason { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset ChangedAt { get; private set; }

    /// <summary>The record version (PostgreSQL <c>xmin</c>), sent back as <c>If-Match</c> (H-C1).</summary>
    public uint Version { get; private set; }

    public CustomerDetails Details => new(LegalName, TaxId, Addresses, Contacts, PaymentTermsDays, Basis, AllowedSiteIds);

    public static Customer Create(TimeProvider clock, TenantId tenant, NewCustomer created)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(created);
        var at = clock.GetUtcNow();
        var customer = new Customer(EntityId.New<CustomerId>(clock), tenant, created, at);
        customer.Raise(new CustomerCreated(customer.Id.Value, created.Code, created.Details, created.Actor) { OccurredAt = at });
        return customer;
    }

    /// <summary>May the customer load at <paramref name="siteId"/>? (Allowed sites; empty means every site.)</summary>
    public bool MayLoadAt(Guid siteId) => AllowedSiteIds.Count == 0 || AllowedSiteIds.Contains(siteId);

    /// <summary>New details; false when nothing changed (no ledger entry). The code never changes.</summary>
    public bool Change(TimeProvider clock, CustomerDetails details, string? actor)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(details);
        var before = Details;
        if (CustomerRules.Same(before, details))
        {
            return false;
        }

        Apply(details);
        ChangedAt = clock.GetUtcNow();
        Raise(new CustomerChanged(Id.Value, Code, before, details, actor) { OccurredAt = ChangedAt });
        return true;
    }

    /// <summary>Sets (or clears, with null) the credit limit; false when unchanged.</summary>
    public bool SetCreditLimit(TimeProvider clock, Money? limit, string? actor)
    {
        ArgumentNullException.ThrowIfNull(clock);
        if (limit == CreditLimit)
        {
            return false;
        }

        var before = CreditLimit;
        CreditLimit = limit;
        ChangedAt = clock.GetUtcNow();
        Raise(new CustomerCreditLimitSet(Id.Value, Code, CustomerRules.Text(before), CustomerRules.Text(limit), actor) { OccurredAt = ChangedAt });
        return true;
    }

    /// <summary>Blocks new tickets with a reason the weighmaster sees (AC2); a new reason on a blocked customer replaces it.</summary>
    public bool Block(TimeProvider clock, string reason, string? actor) =>
        MoveTo(clock, CustomerStatus.Blocked, reason, at => new CustomerBlocked(Id.Value, Code, reason, actor) { OccurredAt = at });

    public bool Unblock(TimeProvider clock, string? actor) =>
        MoveTo(clock, CustomerStatus.Active, null, at => new CustomerUnblocked(Id.Value, Code, actor) { OccurredAt = at });

    /// <summary>Moves to <paramref name="status"/> and raises what happened; false when the customer already is so, for that reason.</summary>
    private bool MoveTo(TimeProvider clock, CustomerStatus status, string? reason, Func<DateTimeOffset, DomainEvent> happened)
    {
        ArgumentNullException.ThrowIfNull(clock);
        if ((Status, BlockedReason) == (status, reason))
        {
            return false;
        }

        Status = status;
        BlockedReason = reason;
        ChangedAt = clock.GetUtcNow();
        Raise(happened(ChangedAt));
        return true;
    }

    private void Apply(CustomerDetails details)
    {
        LegalName = details.LegalName;
        TaxId = details.TaxId;
        Addresses = details.Addresses;
        Contacts = details.Contacts;
        PaymentTermsDays = details.PaymentTermsDays;
        Basis = details.Basis;
        AllowedSiteIds = details.AllowedSiteIds;
    }
}
