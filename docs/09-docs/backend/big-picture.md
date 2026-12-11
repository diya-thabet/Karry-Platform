---
title: "Backend: the big picture"
area: architecture
tags: [tutorial, backend, architecture, host, workers]
source: "src/backend/Karry.Host/Program.cs, src/backend/Karry.Workers, deploy/docker/compose.yaml"
status: draft
last_updated: 2026-12-11
---

# Backend: the big picture

> [Docs index](../../README.md) › [09-docs](../README.md) › [backend](README.md)

## One codebase, two programs

```mermaid
flowchart LR
    subgraph code["The same modules"]
        m["src/backend/Modules"]
    end
    host["Karry.Host: answers HTTP requests"] --> m
    workers["Karry.Workers: delivers events and runs timed jobs"] --> m
    m --> db[("One PostgreSQL database, one schema per module")]
```

| Program | Folder | Job |
|---|---|---|
| **Host** | `src/backend/Karry.Host` | The API. A person or a tablet is waiting for the answer. |
| **Workers** | `src/backend/Karry.Workers` | Slow or later work: e-mails, signatures, daily jobs, event delivery. |

Why two programs? A slow e-mail server must not make the API slow. If the workers stop, the API still answers; the later work **waits in the database** and runs when they come back.

## Why a "modular monolith"?

A **monolith** is one program. **Microservices** are many small programs that call each other over the network. Karry is in the middle: **one program, strict internal borders**.

- Easy: one thing to deploy, one database, real transactions.
- Safe: a module cannot reach into another module's private code. A test fails if it tries.

The full reason is in [the decision document](../../02-architecture/modular-monolith-decision.md).

## What is inside one module

```mermaid
flowchart TB
    api["Api: HTTP endpoints"] --> app["Application: use cases"]
    app --> dom["Domain: rules, no database, no HTTP"]
    infra["Infrastructure: database, storage, other systems"] --> app
    infra --> dom
    app --> con["Contracts: the public face for other modules"]
```

The next page, [solution layout](solution-layout.md), explains each box.

## The services around the code

All of them run on your machine with Docker (`deploy/docker/compose.yaml`).

| Service | Used for | Local port |
|---|---|---|
| PostgreSQL (TimescaleDB image) | All business data | 5432 |
| Keycloak | Sign-in of people | 8080 |
| SeaweedFS (S3 compatible) | Photos, import files, ledger anchors | 8333 |
| OpenBao | Holds the server's signing key | 8200 |
| Valkey | In the local stack (Redis compatible) | 6379 |
| Mailpit | Catches every local e-mail so you can read it | 8025 |
| Grafana LGTM | Logs, traces, metrics, dashboards | 3000 |

## Where the shared code lives

| Project | Contains | Example |
|---|---|---|
| `Karry.SharedKernel` | Pure basic types, no web, no database | `Result`, `Error`, `TenantId`, `Money`, `Quantity`, `DomainEvent` |
| `Karry.BuildingBlocks` | Technical plumbing every module needs | tenancy, permissions, outbox, idempotency, storage, rate limits |

**Rule of thumb:** if you are writing something that two modules need and it is not business logic, it probably belongs in BuildingBlocks. If it is a basic value type, in SharedKernel.

## Folder map of BuildingBlocks

| Folder | What it does |
|---|---|
| `Api` | error shape, rate limits, size limits, security headers, `ETag`, outages |
| `Authorization` | permissions, masking of sensitive fields |
| `Devices` | tablet authentication |
| `Entitlements` | plan checks |
| `Flags` | feature flags |
| `Idempotency` | safe retries |
| `Imports` | reading spreadsheet rows |
| `Ledger` | the interface to write audit entries |
| `Messaging` | e-mail |
| `Modules` | `IModule`, registration and route mapping |
| `Observability` | logs, traces, metrics, privacy filter on attributes |
| `Outbox` | store and deliver domain events |
| `Persistence` | `ModuleDbContext`, migrations, record versions |
| `Storage` | S3 object store and evidence store |
| `Sync` | the contract for tablet command handlers |
| `Tenancy` | who is the tenant, row-level security |
