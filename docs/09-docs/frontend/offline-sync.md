---
title: "Frontend: the offline database and sync"
area: architecture
tags: [tutorial, frontend, offline, dexie, indexeddb, outbox, sync, signatures]
source: "packages/offline, apps/field/src/sync.ts, uploads.ts"
status: draft
last_updated: 2026-12-11
---

# The offline database and sync

> [Docs index](../../README.md) › [09-docs](../README.md) › [frontend](README.md)

The server side of this is in [devices and sync](../backend/devices-and-sync.md).

## The local database

`openOfflineDb()` in `packages/offline/src/schema.ts` creates an **IndexedDB** database named `karry-field`, through **Dexie**.

```mermaid
flowchart TB
    db[("karry-field")]
    db --> id["device, settings: who this tablet is"]
    db --> ref["reference: sites, assets, meters, users, checklists, tanks, trucks, prices, orders"]
    db --> out["outbox and blobs: waiting to be sent"]
    db --> work["drafts, openTrucks, numbering, deskTickets"]
    db --> st["syncState and unlocks"]
```

**Changing the schema:** add a **new** `db.version(n).stores(...)`. Never edit an old version: tablets in the field already ran it, and must keep their data.

## From a button press to the server

```mermaid
sequenceDiagram
    participant U as Operator
    participant A as App
    participant D as IndexedDB
    participant S as Server
    U->>A: sign the shift start
    A->>A: build the payload, canonical JSON, sign with the device key
    A->>D: save the command as pending
    A-->>U: saved
    Note over A,S: later, when the network is back
    A->>S: upload photos first
    A->>S: POST batch of commands
    S-->>A: receipts
    A->>D: mark confirmed or rejected
```

## Life of an outbox record

```mermaid
stateDiagram-v2
    [*] --> pending: enqueue
    pending --> confirmed: accepted, conflict or duplicate
    pending --> waiting: server misses an earlier number
    pending --> rejected: not retryable
    pending --> pending: retryable rejection
    waiting --> confirmed: submissions in a later pull
    waiting --> rejected
```

## Limits and timing

| Rule | Value |
|---|---|
| commands per batch | 50 (about 2 MB) |
| photo or signature size | 1 MB |
| confirmed photos kept | 7 days |
| reference refresh | about every 5 minutes |
| full snapshot | at least daily |
| after a 429 or 503 | wait over a minute |

Only one browser tab uploads at a time (Web Locks).

## Downloading changes

```mermaid
flowchart LR
    p["pullChanges"] --> c{"Have a cursor?"}
    c -- "yes" --> d["ask for the changes since then"]
    c -- "no or expired" --> s["ask for a full snapshot"]
    d --> a["apply in one IndexedDB transaction"]
    s --> a
```

If the tablet clock is wrong, the server answers with its own time; the app saves the difference and tries again.

## Adding a new field record type

```mermaid
flowchart LR
    a["1 server handler for module.thing.verb.v1"] --> b["2 payload and rules in the field app"]
    b --> c["3 enqueue with a signature"]
    c --> d["4 new reference collection if needed, plus a schema version"]
    d --> e["5 tests, including offline and resend"]
```

Release the **server first**. An old server keeps an unknown command as unhandled, but a handler must exist to process it.
