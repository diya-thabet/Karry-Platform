---
title: "Backend: testing"
area: architecture
tags: [tutorial, backend, testing, ci, testcontainers, tenant-isolation]
source: "tests/, .github/workflows"
status: draft
last_updated: 2026-12-11
---

# Testing the backend

> [Docs index](../../README.md) › [09-docs](../README.md) › [backend](README.md)

Rule of the project: **no code is done until it is tested, the tests pass on your machine, and CI runs them.**

## Which test where

```mermaid
flowchart TB
    u["Unit: pure rules, very fast"] --> i["Module tests: API and database, in the module's Tests project"]
    i --> g["Guard suites: tenant isolation, authorization, architecture"]
    g --> n["Nightly: stability, mutation, load, offline, dependency audit"]
```

| Test project | Protects |
|---|---|
| `Modules/X/Karry.Modules.X.Tests` | the module's rules, endpoints and database |
| `tests/Karry.SharedKernel.UnitTests`, `BuildingBlocks.*` | the shared code |
| `tests/Karry.Host.IntegrationTests` | the whole API pipeline |
| `tests/Karry.Workers.IntegrationTests` | jobs and event delivery |
| `tests/Karry.TenantIsolationTests` | **no company can touch another** |
| `tests/Karry.AuthorizationTests` | public and any-member endpoints are reviewed; masking |
| `tests/Karry.ArchitectureTests` | project borders |
| `tests/vectors` | same bytes and numbers in C# and TypeScript |
| `tests/load`, `tests/security` | load (k6) and security scan |

## The helpers in `tests/Karry.Testing`

| Helper | Gives you |
|---|---|
| `PostgresServer` | a real PostgreSQL in Docker |
| `KeycloakServer`, `Mailpit`, `SeaweedFs`, `OpenBaoServer` | the other real services |
| `TestTokens`, `TestAccess` | signed tokens for a chosen user and role |
| `TestTablet` | a fake enrolled tablet that signs commands |
| `InMemoryObjectStore` | storage without Docker |
| `MigrationLinter` | checks migrations |

Tests use a **real database**, not a fake one, because row-level security only exists there. So **Docker must be running**.

## Commands

```bash
dotnet test --solution Karry.slnx                       # everything
dotnet test --project tests/Karry.TenantIsolationTests  # one project
dotnet format Karry.slnx --verify-no-changes            # style, as CI does
```

## When you add an endpoint

```mermaid
flowchart TD
    e["New endpoint"] --> t["Write module tests: success, refused, not found, conflict"]
    t --> iso["Tenant isolation: add the route parameters and seed data"]
    iso --> auth["If anonymous or any-member: authorization review"]
    auth --> con["Build and regenerate the API contract"]
```

The isolation suite finds every operation automatically. If it cannot call yours, add the data in `IsolationHost.cs` and the route values in `TenantIsolationSuite.Attacks.cs`, or add an exemption **with a reason**.

## CI checks on a pull request

`tooling`, `backend` (format, build, tests, coverage, contract), `architecture`, `tenant-isolation`, `authorization`, `openapi-diff`, `frontend`, `local-stack`, `security`, and the documentation link check.

## Traps

- Many failures taking 0 ms usually mean the test **container** failed to start. Run that suite alone before changing code.
- Never say tests pass if you did not run them.
- If a time-dependent test is flaky, inject `TimeProvider`; do not add sleeps.

Strategy: [testing strategy](../../05-quality/testing-strategy.md).
