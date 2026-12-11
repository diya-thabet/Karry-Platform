---
title: "Backend: tablets, signatures and sync"
area: architecture
tags: [tutorial, backend, sync, devices, signatures, offline, inbox]
source: "Karry.Modules.Sync, BuildingBlocks/Devices, BuildingBlocks/Sync, adr/0028, adr/0031, adr/0032"
status: draft
last_updated: 2026-12-11
---

# Tablets, signatures and sync

> [Docs index](../../README.md) › [09-docs](../README.md) › [backend](README.md)

The tablet works **offline**. It saves records locally and sends them when the network returns. The server must be able to trust them. The tablet side is described in [offline sync](../frontend/offline-sync.md).

## Enrolling a tablet

```mermaid
sequenceDiagram
    participant M as Manager in portal
    participant S as Server
    participant T as Tablet
    M->>S: create enrollment code for a site
    S-->>M: code, shown as a QR
    T->>T: make a key pair, private key cannot leave the tablet
    T->>S: send the code and the public key
    S-->>T: device ID, company, site
```

## How a tablet proves who it is

Each request carries `Authorization: Device <signed text>`. The signed text names the company, the time, a one-time ID, and the method and path. The server checks:

```mermaid
flowchart TD
    a["Assertion arrives"] --> b{"Signature matches the stored public key?"}
    b -- "no" --> x["devices.assertion_invalid"]
    b -- "yes" --> c{"Time close to the server clock?"}
    c -- "no" --> y["devices.clock_skew, server time included"]
    c -- "yes" --> d{"One-time ID already used?"}
    d -- "yes" --> z["devices.assertion_replayed"]
    d -- "no" --> e{"Method and path match this request?"}
    e -- "yes" --> ok["Device accepted, tenant set"]
```

## Two directions

```mermaid
flowchart LR
    t["Tablet"] -- "GET /sync/changes with a cursor" --> s["Server"]
    s -- "reference data that changed" --> t
    t -- "POST /sync/blobs/presign, then PUT the photo to storage" --> s
    t -- "POST /sync/batches with signed commands" --> s
    s -- "one receipt per command" --> t
```

**Down (pull):** sites, shifts, machines, meters, users, checklists, holds, review outcomes, notices, fuel tanks and, for a weighbridge desk, trucks, customers, products, prices and orders. Each module provides its part with a class implementing `ISyncSource`.

**Up (push):** signed commands. Photos go straight to storage first; the command names each photo by its SHA-256 hash, so the signature also covers the photos.

## What happens to an uploaded batch

```mermaid
flowchart TD
    in["Batch of signed commands"] --> lock["Take this tablet's lock, one transaction"]
    lock --> rev{"Tablet revoked?"}
    rev -- "yes" --> quar["Store in quarantine, answer devices.revoked"]
    rev -- "no" --> sig["Check each signature"]
    sig --> seq{"Is the sequence number the next one?"}
    seq -- "gap" --> wait["Keep it waiting, ask for the missing numbers"]
    seq -- "seen before" --> dup["duplicate"]
    seq -- "next" --> hand["Call the handler of the command type"]
    hand --> store["Commit commands, results, ledger and events together"]
```

## Receipt statuses

| Status | Meaning | Tablet does |
|---|---|---|
| `accepted` | stored | marks it sent |
| `conflict` | stored **and flagged** for review | marks it sent |
| `duplicate` | already stored | marks it sent |
| `waiting` | kept until an earlier number arrives | sends the missing ones |
| `rejected` | not stored | keeps it; resends if `retryable` |

**Key idea:** a field fact is almost never refused for a business reason. The thing already happened in the real world. It is stored and **flagged**. `rejected` is only for broken data (wrong shape, missing photo).

## Writing a command handler

```csharp
public interface ISyncCommandHandler
{
    string Type { get; }   // e.g. "fuel.dip.record.v1"
    Task<HandlerOutcome> HandleAsync(VerifiedCommand command,
        ISyncTransaction transaction, CancellationToken cancellationToken);
}
```

Register it with `services.AddSyncCommandHandler<MyHandler>("module.thing.verb.v1")`. Two handlers for one type stop the host at start-up.

**Rules for a handler:** join the given transaction; never commit; never open your own transaction; never call a remote service.

The type has a version. Old tablets keep sending `v1`, so keep `v1` working when you add `v2`.

## Where to look when sync fails

| Symptom | Look at |
|---|---|
| Nothing arrives | tablet outbox status; `devices.revoked`; network |
| Command stuck `waiting` | a lower sequence number is missing; job `sync-gaps`, table in schema `sync` |
| `rejected` | the `code` in the receipt |
| Unknown command type | the host is older than the app; the command is kept as unhandled |
| Signature invalid | payload changed after signing, or JSON canonicalisation differs (`@karry/crypto` and `JsonCanonicalizer`) |

Shared test files in `tests/vectors/` check that C# and TypeScript produce the **same bytes**.
