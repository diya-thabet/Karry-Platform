---
title: "Backend: permissions, step-up, plans and hidden fields"
area: architecture
tags: [tutorial, backend, authorization, roles, masking, step-up, entitlements, flags]
source: "BuildingBlocks/Authorization, SharedKernel/Authorization, BuildingBlocks/Entitlements"
status: draft
last_updated: 2026-12-11
---

# Permissions, step-up, plans and hidden fields

> [Docs index](../../README.md) › [09-docs](../README.md) › [backend](README.md)

## Authentication and authorization

- **Authentication**: *who* are you? (Keycloak token, or device signature.)
- **Authorization**: *may you* do this?

## From user to permission

```mermaid
flowchart LR
    u["User"] --> a["Role assignments: role plus scope"]
    a --> r["Role: built-in or custom"]
    r --> p["Permissions"]
    mod["Each module declares its permissions"] --> cat["AuthorizationCatalog built at start-up"]
    cat --> chk["PermissionMiddleware"]
    p --> chk
```

A **scope** says where the role applies: the whole company or one site.

A module declares each permission like this (from Materials):

```csharp
new(CatalogManage, ScopeKind.Tenant, privileged: true, Roles.TenantAdmin)
```

That reads: this permission is company-wide, privileged, and given by default to the tenant admin. An endpoint then asks for it:

```csharp
endpoints.MapPost("", CreateMaterialAsync).RequirePermission(MaterialsPermissions.CatalogManage);
```

The catalog is checked when the host **starts**, so a wrong declaration stops the program at once, not at the first user request.

## The ways to protect an endpoint

| Call | Who may use it |
|---|---|
| `.RequirePermission(code)` | people holding the permission |
| `.AllowAnyTenantMember()` | any signed-in member of the company |
| `.RequireDevice()` | an enrolled tablet only |
| `.RequireRecentSignIn()` | adds step-up |
| `.RequiresFeature(feature)` | the company's plan includes the feature |
| `.AllowAnonymous()` | everybody (rare, and reviewed by tests) |

Roles and who gets what by default: [roles and permissions](../../03-domain/catalogues/roles-and-permissions.md).

## Step-up

Some changes need a **fresh** sign-in, even with a valid session.

```mermaid
sequenceDiagram
    participant P as Portal
    participant A as API
    participant K as Keycloak
    P->>A: change something sensitive
    A-->>P: 401 auth.step_up_required with max_age
    P->>K: pop-up sign-in again
    K-->>P: new token with a recent auth_time
    P->>A: the same change again
    A-->>P: success
```

Privileged roles must also use a **second factor** (an authenticator app).

## Sensitive fields

Some values (a price, a credit limit) are visible only to some roles. A property is marked `[Sensitive]`. When the API writes JSON, it **removes** the value if the caller may not read it, and lists the field name in `maskedFields`. The portal shows `•••` for it. The real value never reaches the browser.

```mermaid
flowchart LR
    obj["Response object"] --> m{"Caller's level for this field on this site?"}
    m -- "Read or Write" --> v["value is sent"]
    m -- "Masked" --> mk["value removed, name listed in maskedFields"]
    m -- "Hidden" --> h["value removed, not listed"]
```

Writing a sensitive field you may not write gives `auth.field_not_writable`. Code: `Authorization/FieldMasking.cs`.

## Plan, flag and permission are three different things

| Question | Mechanism | Owned by |
|---|---|---|
| May this **person** do it? | permission | Identity and each module |
| Did the **company pay** for it? | entitlement (`RequiresFeature`) | Billing |
| Is the feature **switched on**? | feature flag | Flags |

Entitlements are cached for at most 60 seconds, so a plan change takes a moment to show. The permission is checked before the plan, so someone without permission learns nothing about the plan.

## Subscription states

When a company does not pay, the product closes **step by step**. Reading data and getting it out stays possible.

| State | Reads | Writes still allowed |
|---|---|---|
| Trial, Active, PastDue (shows a banner) | yes | all |
| Restricted | yes | field capture, billing, export |
| Suspended | yes | billing, export (field capture stops) |
| Cancelled, Expired, Deleted, or unknown | only billing, export and your own account | billing, export, own account |

```mermaid
flowchart LR
    a["Active"] --> p["PastDue"] --> r["Restricted"] --> s["Suspended"]
```

The arrows show the usual path when invoices stay unpaid. An endpoint says what kind of work it is; without a declaration it counts as office work. Code: `Entitlements/SubscriptionState.cs`.

> The frontend hides buttons using the same information, but that is only for a nice screen. **The API is the only real guard.**
