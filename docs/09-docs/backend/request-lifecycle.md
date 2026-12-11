---
title: "Backend: the life of one request"
area: architecture
tags: [tutorial, backend, middleware, errors, authentication, rate-limit, idempotency]
source: "Karry.Host/Program.cs, BuildingBlocks/Tenancy, Api, Authorization, Idempotency"
status: draft
last_updated: 2026-12-11
---

# The life of one request

> [Docs index](../../README.md) › [09-docs](../README.md) › [backend](README.md)

## The pipeline

A **middleware** is a step that every request goes through. It can let the request continue, or answer it and stop. The order is set in `Program.cs`.

```mermaid
flowchart TD
    in["Request arrives"] --> rp["Reverse proxy headers"]
    rp --> ob["Telemetry: trace and correlation ID"]
    ob --> sec["Security headers, error handler, size limits, CORS"]
    sec --> rl1["Rate limit by IP address: 429"]
    rl1 --> authn["Authentication: who are you? Token or device signature"]
    authn --> authz["Authorization policy: 401 or 403"]
    authz --> rl2["Rate limit by person, tablet and company: 429"]
    rl2 --> ten["Tenant resolution: which company?"]
    ten --> perm["Permission check"]
    perm --> ent["Plan check on gated endpoints"]
    ent --> subst["Subscription state: may this company still write?"]
    subst --> idem["Idempotency: seen this request before?"]
    idem --> ep["Endpoint filters, then your handler"]
```

Code to open:

| Step | File (under `src/backend/Karry.BuildingBlocks`) |
|---|---|
| Order of authentication, tenancy and permission | `Tenancy/TenancyExtensions.cs` (`UseKarryTenancy`) |
| Errors, size limits, CORS | `Api/ApiConventions.cs` |
| Rate limits | `Api/RateLimits.cs` |
| Tenant | `Tenancy/TenantResolutionMiddleware.cs` |
| Permission | `Authorization/PermissionMiddleware.cs` |
| Plan | `Entitlements/EntitlementMiddleware.cs` |
| Subscription state | `Entitlements/SubscriptionState.cs` |
| Retries | `Idempotency/IdempotencyMiddleware.cs` |

## Secure by default

When the host maps a module's endpoints, it automatically requires **a signed-in caller and a tenant**. An endpoint must **opt out** on purpose:

- `.AllowAnonymous()`: no sign-in (for example the public document check).
- `.AllowWithoutTenant()`: no company (platform operator screens).
- `.RequireDevice()`: tablets only.

And an endpoint that declares **no permission** at all is refused with `auth.permission_undeclared`. You cannot forget security by accident.

## A normal write, step by step

```mermaid
sequenceDiagram
    participant C as Portal
    participant H as Host pipeline
    participant E as Endpoint
    participant U as Use case
    participant D as Database
    C->>H: POST /api/v1/materials with token and Idempotency-Key
    H->>H: check token, tenant, permission, plan, key
    H->>E: call the handler
    E->>U: CreateAsync(input)
    U->>U: validate and build the aggregate
    U->>D: save material, outbox row and ledger entry in one transaction
    D-->>U: committed
    U-->>E: Result with the material
    E-->>C: 201 Created
```

## Errors are values

Normal failures ("not found", "code already used") are **not exceptions**. The use case returns a `Result<T>` holding an `Error`. The endpoint turns it into a standard JSON answer with `.ToProblem()`.

| `Error` factory | HTTP status |
|---|---|
| `Error.Validation` | 400 |
| `Error.Unauthorized` | 401 |
| `Error.Forbidden` | 403 |
| `Error.NotFound` | 404 |
| `Error.Conflict` | 409 |
| `Error.BusinessRule` | 422 |

Every error has a stable **`code`** such as `materials.material_code_taken`. The frontend translates the code. **Never rename a code that is already used.**

## When something throws

An unexpected exception becomes a 500 with a `traceId`. Search that ID in Grafana to see the whole request. A database or storage that is down for a moment becomes **503** with `Retry-After`, because retrying will work (`Api/Outages.cs`).

## Error codes you will see

| Code | Status | Meaning | Look at |
|---|---|---|---|
| `auth.unauthenticated` | 401 | no token, or a bad or expired one | Keycloak, `Authentication` settings |
| `auth.revoked` | 401 | the user was deactivated | Identity users |
| `auth.step_up_required` | 401 | sign in again for this change | [Permissions](permissions.md#step-up) |
| `devices.revoked` | 401 | the tablet was removed (the upload endpoint answers 403) | Identity devices |
| `devices.clock_skew` | 401 | the tablet clock is wrong; the app corrects and retries | [Devices and sync](devices-and-sync.md) |
| `auth.forbidden` | 403 | you lack the permission (the answer names it) | roles |
| `auth.permission_undeclared` | 403 | **a bug**: the endpoint declares no permission | your endpoint mapping |
| `auth.field_not_writable` | 403 | you set a field you may not write | field levels |
| `tenant.missing` | 403 | the token names no company | the user in Keycloak |
| `tenant.host_mismatch` | 403 | company A's account on company B's web address | the URL |
| `support.read_only` | 403 | a support session tried to change data | expected |
| `billing.feature_not_in_plan` | 403 | the company's plan lacks the feature | Billing |
| `billing.subscription_restricted`, `_suspended`, `_inactive` | 403 | the subscription state stops this kind of work | [Subscription states](permissions.md#subscription-states) |
| `request.rate_limited` | 429 | too many requests | `RateLimits` settings |
| `idempotency.key_reused` | 422 | same key, different request | the client |
| `idempotency.request_in_progress` | 409 | the same request is still running | wait |

## Idempotency: safe retries

Networks fail. A client that did not get the answer sends again. Endpoints marked `.RequireIdempotencyKey()` remember the first answer for each key and **replay** it (header `Idempotency-Replayed: true`). So a double click never creates two records. The typed client adds a key to every write.
