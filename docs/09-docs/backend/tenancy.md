---
title: "Backend: tenancy, keeping companies apart"
area: architecture
tags: [tutorial, backend, tenancy, rls, security]
source: "BuildingBlocks/Tenancy, BuildingBlocks/Persistence/ModuleDbContext.cs"
status: draft
last_updated: 2026-12-11
---

# Tenancy: keeping companies apart

> [Docs index](../../README.md) › [09-docs](../README.md) › [backend](README.md)

This is the **most important rule** of the product: company A must never see or change company B's data.

## Where the tenant comes from

```mermaid
flowchart LR
    tok["Signed token: claim tenant_id"] --> mw["TenantResolutionMiddleware"]
    dev["Signed device assertion"] --> mw
    sup["Support session header, operator only"] --> mw
    mw --> ctx["ITenantContext for this request"]
    out["Outbox message with its tenant"] --> ctx
    job["Job: loops over companies"] --> ctx
```

The tenant is **never** read from the request body or the URL. A caller cannot ask for another company.

## Three locks on the same door

```mermaid
flowchart TD
    q["Your query"] --> l1["Lock 1: EF Core query filter adds the tenant condition"]
    l1 --> l2["Lock 2: PostgreSQL Row-Level Security hides other rows"]
    l2 --> rows["Only your company's rows"]
    w["Your save"] --> l3["Lock 3: SaveChanges refuses a row of another tenant"]
    l3 --> l2b["PostgreSQL also checks the written row"]
```

| Lock | Where | Protects against |
|---|---|---|
| Query filter | `ModuleDbContext` | a developer forgetting a `Where` |
| Row-Level Security | the database, set by a migration | raw SQL, a bug in the filter |
| Save check | `ModuleDbContext.SaveChangesAsync` | writing a row for the wrong company |

## How the database knows the tenant

Before running SQL, `TenantCommandInterceptor` sends:

```sql
SET LOCAL app.tenant_id = '<tenant uuid>';
```

`SET LOCAL` lasts only for the current transaction, so a pooled connection can never carry one company's ID into the next request. **If no tenant is set, the database returns no rows and refuses writes.** This is called *fail closed*.

> This explains a common surprise: your query returns nothing and there is no error. Check that a tenant is set (in a job or a test, you must set it yourself).

## Making a new table tenant-safe

1. Your entity implements `ITenantOwned` (it gets a `TenantId` and the query filter).
2. Your migration creates the table, then calls `migrationBuilder.EnableTenantRls("your_schema", "your_table");`.

Step 2 is easy to forget, so tests check it: `tests/Karry.TenantIsolationTests` calls every endpoint with another company's token and expects nothing to leak.

## Two special cases

- **`ITenantAudited`**: an object that is not tenant-owned but whose events belong in a company's audit history (the company record itself).
- **Exceptions**: a few tables do not use the standard row-level security (platform catalogues, public keys, the outbox that only the workers read). Each one is listed with its reason in `deploy/database/global-reference-tables.txt`. A test fails if a table is missing both.

## Company web addresses

Each company can have its own address, `<slug>.<base domain>` (locally `demo-carriere-a.localhost`). A token of company A used on company B's address is refused with `tenant.host_mismatch`.

## Support access

A Karry operator has no company. To help a customer, a company must give **consent**, then the operator opens a **support session** that lasts one hour. It is **read-only**, needs a second factor, and **every request is written into that company's audit ledger**.

## If you suspect a tenancy bug

1. Run `tests/Karry.TenantIsolationTests`.
2. Check the entity implements `ITenantOwned`.
3. Check the migration calls `EnableTenantRls`.
4. Check that no code uses `IgnoreQueryFilters()` without a clear reason.

Treat any real leak as the highest severity. See [the threat model](../../02-architecture/threat-model.md).
