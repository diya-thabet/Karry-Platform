---
title: "Backend: saving data, outbox, ledger and migrations"
area: architecture
tags: [tutorial, backend, database, ef-core, outbox, ledger, migrations, concurrency]
source: "BuildingBlocks/Persistence, Outbox, Trust module"
status: draft
last_updated: 2026-12-11
---

# Saving data: transaction, outbox, ledger and migrations

> [Docs index](../../README.md) › [09-docs](../README.md) › [backend](README.md)

## One schema per module

```mermaid
flowchart LR
    db[("PostgreSQL database karry")]
    db --> s1["schema materials"]
    db --> s2["schema sales"]
    db --> s3["schema audit: Trust"]
    db --> s4["schema ... one per module"]
```

Each module has its own `...DbContext` that extends `ModuleDbContext`. A module **never** reads another module's tables. It asks through [Contracts](module-communication.md).

## What one save does

You change an aggregate and call save. Three things are written **in one transaction**: all happen, or none.

```mermaid
flowchart TD
    a["Aggregate changed, it raised events"] --> b["SaveChangesAsync"]
    b --> c["1 business rows"]
    b --> d["2 outbox rows: the events"]
    b --> e["3 ledger entries: the audit history"]
    c --> f{"All succeeded?"}
    d --> f
    e --> f
    f -- "yes" --> g["COMMIT"]
    f -- "no" --> h["ROLLBACK: nothing changed"]
```

Why? Imagine the save worked but the event was lost: no notification, no review, no audit. Putting them in one transaction makes that impossible.

Only the **asynchronous** save is allowed; calling `SaveChanges()` throws.

## Domain events

```csharp
[EventType("materials.material_created.v1")]   // stable name stored in the database
[AuditSubject("material", nameof(MaterialId))]  // what the audit entry is about
public sealed record MaterialCreated(Guid MaterialId, MaterialSnapshot Material,
    DensityVersion Densities, string? Actor) : DomainEvent;
```

- The aggregate raises it: `Raise(new MaterialCreated(...) { OccurredAt = clock.GetUtcNow() })`.
- The class name may change; the type name must not. A breaking shape change is a **new version** (`.v2`).
- Time comes from the injected `TimeProvider`, never from `DateTime.Now`, so tests can control it.

## Delivering events: the outbox dispatcher

The workers read the outbox and call the subscribers.

```mermaid
flowchart TD
    p["Poll every second"] --> c["Claim the oldest waiting row, FOR UPDATE SKIP LOCKED"]
    c --> t["Set the tenant of the message"]
    t --> h["Run each subscriber not yet recorded in processed_messages"]
    h --> ok{"Worked?"}
    ok -- "yes" --> m["Mark processed, commit"]
    ok -- "no" --> r["Rollback, retry later: 2s, 4s, 8s, up to 10 minutes"]
    r --> dl["Too many failures or unknown type: dead letter"]
```

Facts to remember:

- Events of one aggregate are delivered **in order**.
- Several workers can run; they do not take the same row.
- A subscriber may run again after a failure, so write it to be **safe to repeat**.
- A stuck subscriber shows as the growing metric `karry.outbox.oldest_pending_age`.
- Look at the table `<schema>.outbox_messages`: `attempts`, `last_error`, `dead_lettered_at`.

## The audit ledger

The Trust module writes each tenant's events into `audit.ledger_entries`. Each entry contains the hash of the one before.

```mermaid
flowchart LR
    g["genesis"] --> e1["entry 1: hash of data plus genesis"]
    e1 --> e2["entry 2: hash of data plus hash 1"]
    e2 --> e3["entry 3: hash of data plus hash 2"]
    e3 --> an["hourly anchor: signed copy of the newest hash, written to storage that cannot be erased"]
```

Changing entry 1 changes its hash, so entry 2 no longer matches, and so on. The audit screen can **verify** the chain. Each company has one chain; writers of the same company wait in a short queue so numbers have no gaps.

**Signed records are never edited.** A correction is a new record that points to the old one.

## Two people save at once

Records that a form edits carry a `Version` (PostgreSQL's `xmin`). The API sends it as the `ETag` header. The client sends it back as `If-Match`.

```mermaid
sequenceDiagram
    participant A as Ana
    participant S as Server
    participant B as Ben
    A->>S: read material, version 7
    B->>S: read material, version 7
    B->>S: save with If-Match 7
    S-->>B: ok, now version 8
    A->>S: save with If-Match 7
    S-->>A: 409, reload before saving
```

Stores return `false` on such a conflict (`Persistence/SaveConflicts.cs`), and the use case returns a `Conflict` error.

## Value rules

| Kind | Rule |
|---|---|
| Money | decimal, with a currency (`Money`); never `double` |
| Quantities | always with an explicit unit (`Quantity`, `Unit`) |
| Time | stored in UTC; "today" depends on the company or site time zone |
| IDs | UUID version 7, which sorts by time |

## Migrations

When you change an entity, create a migration:

```bash
dotnet ef migrations add <Name> \
  --project src/backend/Modules/<X>/Karry.Modules.<X>.Infrastructure \
  --context <X>DbContext --output-dir Migrations
```

Read the generated file before committing. For a new tenant table, add `EnableTenantRls`. Apply with `Karry.Host migrate`. Never edit a migration that is already on `main`; add a new one.
