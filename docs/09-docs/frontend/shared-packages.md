---
title: "Frontend: the shared packages"
area: architecture
tags: [tutorial, frontend, packages, api-client, auth, crypto, offline, ui]
source: "src/frontend/packages"
status: draft
last_updated: 2026-12-11
---

# The shared packages

> [Docs index](../../README.md) › [09-docs](../README.md) › [frontend](README.md)

All in `src/frontend/packages/`. Import them as `@karry/<name>`. Each `src/index.ts` is the public face.

| Package | Main exports | Use it for |
|---|---|---|
| `api-client` | `createApiClient`, `ApiError`, generated `paths` | every call from the portal |
| `auth` | `createAuth`, `AuthProvider`, `useAuth` | Keycloak sign-in (portal only) |
| `crypto` | `canonicalize`, `sign`, `deviceAssertion`, PIN verifier, signature envelope | tablet signatures |
| `offline` | `openOfflineDb`, `enqueue`, `nextBatch`, `applyReceipts` | the tablet database and outbox |
| `i18n` | `createI18n`, `useTranslation`, `languageDirection` | translations |
| `ui` | `Button`, `DataTable`, `Dialog`, `SignaturePad`, themes | every screen |
| `observability` | `initErrorTracking` | error reports without personal data |

## api-client

```mermaid
flowchart LR
    json["openapi/v1.json"] --> gen["pnpm generate"]
    gen --> s["schema.ts: do not edit"]
    s --> c["createApiClient"]
    c --> m["adds the token and an Idempotency-Key"]
    c --> e["turns errors into ApiError"]
```

## auth

```mermaid
sequenceDiagram
    participant A as App
    participant K as Keycloak
    A->>K: not signed in, redirect with PKCE
    K-->>A: back to /auth/callback with a code
    A->>K: exchange the code
    K-->>A: tokens, kept in memory only
    A->>A: render
```

Tokens are **never** saved in `localStorage`. A page reload does one quick redirect, which Keycloak completes without a form.

## crypto

It must produce the **same bytes** as the C# side. The shared vector files in `tests/vectors/` prove it. If you change `crypto`, also rebuild the load-test bundle (`bundle:k6`) and commit it.

## observability

Error tracking is off until an address (`VITE_ERROR_TRACKING_DSN`) is set. It is configured to collect nothing personal.

## Adding to a package

1. Add the code and a test beside it.
2. Export it from `src/index.ts`.
3. If only one app needs it, keep it in that app instead.
