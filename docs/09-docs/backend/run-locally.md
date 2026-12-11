---
title: "Backend: run it on your machine"
area: architecture
tags: [tutorial, backend, local, docker, migrate, seed]
source: "README.md, Karry.Host/Program.cs, Karry.Workers/Program.cs, appsettings.Development.json"
status: draft
last_updated: 2026-12-11
---

# Run it on your machine

> [Docs index](../../README.md) › [09-docs](../README.md) › [backend](README.md)

The exact commands, tool versions and demo accounts are in the [root README](../../../README.md). This page explains **what each step does**.

## The order matters

```mermaid
flowchart TD
    a["1 docker compose up: start the services"] --> b["2 dotnet build"]
    b --> c["3 Karry.Host migrate: create the tables"]
    c --> d["4 Karry.Host seed-demo: demo companies"]
    d --> e["5 Karry.Workers: events and jobs"]
    d --> f["6 Karry.Host: the API on port 5000"]
    f --> g["7 pnpm dev: portal 5173, field app 5174"]
```

## Two database users

| User | Used by | Can |
|---|---|---|
| `karry_owner` | `migrate` only | create and change tables |
| `karry_app` | the running API and workers | read and write rows, **under row-level security** |

If you see "permission denied for table", check which user the connection string uses. The roles come from `deploy/database/roles.sql`, run on the first start of the database.

## Special commands of the Host

| Command (`dotnet run --project src/backend/Karry.Host -- ...`) | Does |
|---|---|
| `migrate` | applies every module's migrations as `karry_owner`, then exits |
| `seed-demo` | creates the two demo companies (refused in production) |
| `demo-import-files [folder]` | writes the two sample Excel files |

## One-shot commands of the Workers

Useful when you do not want to wait for a timer.

| Command | Does now |
|---|---|
| `dispatch-now` | delivers waiting domain events |
| `anchor-now` | anchors the ledger |
| `advance-subscriptions` | applies subscription time rules |
| `snapshot-usage` | records usage numbers |
| `measure-sync-gaps` | checks tablets with missing commands |
| `generate-shifts` | creates shift instances |
| `delete-import-files` | deletes old import files |
| `import-sign-ins` | copies failed sign-ins from Keycloak |

## Configuration

Settings come from `appsettings.json`, then `appsettings.Development.json`, then environment variables. An environment variable replaces a nested key with `__`, for example `ConnectionStrings__Karry`.

| Section | Controls |
|---|---|
| `ConnectionStrings` | `Karry` (app) and `KarryOwner` (migrations) |
| `Authentication` | Keycloak address and API audience |
| `Storage` | S3 address and buckets |
| `Trust` | ledger anchoring and server signing |
| `Identity` | portal and field addresses, Keycloak admin, e-mail and phone messages |
| `RateLimits` | request limits |

The passwords in the local files work only on your machine. Never reuse them anywhere else, and never commit a real secret.

## Quick health check

- `http://localhost:5000/health/live`: the process is running.
- `http://localhost:5000/health/ready`: the database answers too.
- `http://localhost:5000/openapi/v1.json`: the API description (not in production).

## Starting again from zero

`docker compose -f deploy/docker/compose.yaml down` stops the services and **keeps** the data. Adding `-v` **deletes** the data. `deploy/docker/smoke-test.sh` also deletes it, so do not run that script on a stack whose data you want to keep.
