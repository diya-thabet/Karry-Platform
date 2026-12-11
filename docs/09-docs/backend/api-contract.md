---
title: "Backend: the API contract"
area: architecture
tags: [tutorial, backend, openapi, api-client, contract]
source: "Karry.Host/openapi/v1.json, packages/api-client, .github/workflows/ci.yml"
status: draft
last_updated: 2026-12-11
---

# The API contract

> [Docs index](../../README.md) › [09-docs](../README.md) › [backend](README.md)

The API is described in one file: `src/backend/Karry.Host/openapi/v1.json`. The frontend types are **generated** from it, so a mismatch fails at compile time instead of in front of a user.

```mermaid
flowchart LR
    cs["C# endpoints"] -- "build Karry.Host" --> json["openapi/v1.json: committed"]
    json -- "pnpm generate" --> ts["packages/api-client/src/schema.ts: committed"]
    ts --> portal["Portal and field app"]
```

## When you change the shape of the API

1. Change the C# code.
2. Build `Karry.Host`. The JSON file is rewritten.
3. Generate the client:

```bash
pnpm --filter @karry/api-client generate
```

4. Commit **both** files with your change.

CI checks that the committed files are current, and the `openapi-diff` check fails on a **breaking** change (a removed field, a new required input, and so on). Prefer adding over changing.

## Writing a good endpoint

| Do | Why |
|---|---|
| `.WithName("CreateThing")` | stable operation name in the contract |
| `.ProducesProblem(409)` and the others | documents the errors |
| `.RequirePermission(...)` | otherwise the call is refused |
| `.RequireIdempotencyKey()` on creates | safe retries |
| `ETag` and `If-Match` on editable records | no lost updates |
| use a clear, unique type name | two types with one name fail a test |

General rules: [API standards](../../02-architecture/api-standards.md).
