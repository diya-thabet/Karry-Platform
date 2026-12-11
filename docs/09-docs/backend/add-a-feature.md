---
title: "Backend: add a feature, step by step"
area: architecture
tags: [tutorial, backend, howto, recipe]
source: "the Materials module as the worked example"
status: draft
last_updated: 2026-12-11
---

# Add a feature, step by step

> [Docs index](../../README.md) › [09-docs](../README.md) › [backend](README.md)

Example idea: "let a material be marked as **favourite**". The files below are in `src/backend/Modules/Materials/`.

```mermaid
flowchart TD
    s0["0 read the story and acceptance criteria"] --> s1["1 Domain: rule and event"]
    s1 --> s2["2 Application: use case, permission, port"]
    s2 --> s3["3 Infrastructure: mapping, migration, store"]
    s3 --> s4["4 Api: endpoint"]
    s4 --> s5["5 tests"]
    s5 --> s6["6 contract and client"]
    s6 --> s7["7 frontend and translations"]
    s7 --> s8["8 docs, then pull request"]
```

| Step | File | What you add |
|---|---|---|
| 1 | `...Domain/Materials.cs` | a method on `Material` that changes the value and raises `MaterialFavourited` with `[EventType]` and `[AuditSubject]` |
| 2 | `...Application/Materials.cs` | a method on `MaterialOperations`; reuse or add a permission in `MaterialsPermissions` |
| 3 | `...Infrastructure/MaterialsDbContext.cs` | map the column; run `dotnet ef migrations add` |
| 4 | `...Api/MaterialsModule.cs` | `MapPost(".../favourite")` with `.RequirePermission` |
| 5 | `...Tests/` | rule test, API test, refused-permission test |
| 6 | | build the host, `pnpm generate` |
| 7 | `apps/portal/src/materials/` | button, text in all catalogs |
| 8 | `docs/` | update what changed |

## Look at a real use case first

`MaterialOperations.ChangeAsync` shows the usual shape:

```mermaid
flowchart LR
    a["load"] --> b{"found?"}
    b -- "no" --> nf["NotFound"]
    b -- "yes" --> c{"version matches If-Match?"}
    c -- "no" --> cf["Conflict"]
    c -- "yes" --> d["validate input"]
    d --> e["change the aggregate"]
    e --> f["save: row, outbox, ledger"]
```

## Checklist before you open the pull request

- [ ] The tenant is respected (entity is `ITenantOwned`, migration enables RLS).
- [ ] The endpoint has a permission, and creates require an idempotency key.
- [ ] Money is decimal, quantities have units.
- [ ] Signed records are not edited.
- [ ] Offline data cannot be lost.
- [ ] Tests pass locally; API client regenerated; translations complete.
- [ ] Documentation updated; `python3 tools/docs/check_links.py` reports 0 broken links.

The full rules are in the [engineering guidelines](../../00-llm/llm_guidelines.md).

## A whole new module

Run `tools/new-module.sh <Name>`, add the reference to the host, add `new <Name>Module()` to `ModuleCatalog.cs`, and register infrastructure and outbox dispatcher in the workers.
