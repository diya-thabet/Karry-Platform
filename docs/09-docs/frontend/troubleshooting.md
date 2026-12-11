---
title: "Frontend: troubleshooting, where to look"
area: architecture
tags: [tutorial, frontend, troubleshooting, debugging]
source: "apps and packages on main (2026-12-11)"
status: draft
last_updated: 2026-12-11
---

# Troubleshooting: where to look

> [Docs index](../../README.md) › [09-docs](../README.md) › [frontend](README.md)

## Start here

```mermaid
flowchart TD
    p["Problem on screen"] --> c["Open the browser tools: Console and Network"]
    c --> n{"A failed request?"}
    n -- "yes" --> code["Read code and traceId, see the backend error table"]
    n -- "no" --> r{"Screen empty or wrong?"}
    r --> who["Permission, plan, flag, cache"]
```

[Backend error codes](../backend/request-lifecycle.md#error-codes-you-will-see).

## Portal

| Symptom | Check |
|---|---|
| endless redirect to sign-in | Keycloak running; `VITE_AUTH_AUTHORITY`; company address |
| a button or page is missing | `useAccess`, `useEntitlements`, flags |
| old data after a change | the mutation does not invalidate the right query key |
| TypeScript error on a path | regenerate the client |
| text shows as a key | key missing in the catalog |
| layout broken in Arabic | left/right classes instead of start/end |
| works in dev, blocked in build | `security-headers.ts` |
| the dev server shows API errors | is `Karry.Host` running on 5000? |

## Field app

| Symptom | Check |
|---|---|
| cannot enroll | code expired or used; right company address |
| cannot unlock offline | first unlock must be online; too many wrong PINs |
| data does not leave the tablet | outbox status on the home screen; network; revoked |
| old screens after a deploy | accept the update offer; service worker |
| reference data is old | last sync time on the home screen; clock offset |
| data seems gone | browser may have cleared storage; the app warns when storage is not persistent |

To look inside the tablet database: browser tools, **Application**, **IndexedDB**, `karry-field`. Do not delete it on a real tablet: records not yet sent would be lost.

## Search the code

| I am looking for | Search for |
|---|---|
| a screen text | the words in `catalogs/en.json`, then search the key |
| a page | its URL in `router.tsx` |
| who calls an endpoint | the path string, for example `/api/v1/sales/orders` |
| a field rule | `*Rules.ts` in `apps/field/src` |
| a component | `packages/ui/src/components` |
