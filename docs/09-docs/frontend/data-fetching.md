---
title: "Frontend: data fetching and errors"
area: architecture
tags: [tutorial, frontend, tanstack-query, errors, step-up, concurrency]
source: "apps/portal/src/app, packages/api-client"
status: draft
last_updated: 2026-12-11
---

# Data fetching and errors

> [Docs index](../../README.md) › [09-docs](../README.md) › [frontend](README.md)

## Reading data

We use **TanStack Query**. It caches server answers and reloads them when needed.

```tsx
const api = useApi();
const query = useQuery({
  queryKey: ["materials"],
  queryFn: async () => (await api.GET("/api/v1/materials")).data,
});
```

TypeScript checks the path and the answer shape, because the client is generated from the API contract.

```mermaid
flowchart LR
    c["Component"] --> q["useQuery with a key"]
    q --> cache{"Fresh in cache?"}
    cache -- "yes" --> r["show"]
    cache -- "no" --> a["api.GET"]
    a --> r
```

Defaults (in `app/queryClient.ts`): data is fresh for 30 seconds; a failed read is retried once, but **not** after a 429.

## Changing data

Use `useMutation`. After success, **invalidate** the queries that show the changed data, so they reload.

## Errors

```mermaid
flowchart TD
    r["Response is not 2xx"] --> e["ApiError with status, code and trace ID"]
    e --> h{"Screen handles this code?"}
    h -- "yes" --> f["Show it in the form"]
    h -- "no" --> d["Central error dialog with the support reference"]
```

A form that shows a problem itself says so with `mutation.meta.handledCodes`.

## Version conflicts

An editable record has a version. Send it back as `If-Match`. If someone else saved first, the API answers 409 and the screen keeps your draft and shows a notice (`app/VersionConflict.tsx`, `app/conflicts.ts`).

## Step-up

```tsx
const withStepUp = useWithStepUp();
await withStepUp(() => api.POST("/api/v1/..."));
```

If the API asks for a fresh sign-in, a Keycloak pop-up opens, and the same call is sent once more.

## Showing only what is allowed

| Hook | Tells you |
|---|---|
| `useAccess().can("module.thing.verb")` | does the user hold this permission? |
| `useEntitlements().includes(feature)` | does the plan include it? |
| flags (`FlagsProvider`, `FeatureGate`) | is it switched on? |

These only **hide** things on screen. The API checks everything again. Never rely on the screen for security.
