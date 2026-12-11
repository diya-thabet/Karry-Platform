---
title: "Backend: the platform modules"
area: architecture
tags: [tutorial, backend, modules, identity, tenancy, trust, billing, notifications, documents, sync, imports, flags, organization]
source: "src/backend/Modules"
status: draft
last_updated: 2026-12-11
---

# The platform modules

> [Docs index](../../README.md) › [09-docs](../README.md) › [backend](README.md)

These modules serve every business area. The business modules are on [the next page](modules-business.md).

Each module is in `src/backend/Modules/<Name>/`. Its API starts with `/api/v1/<name>` and its database schema has the same name, **except Trust, which uses `audit` for both**.

## Map

```mermaid
flowchart TB
    Tenancy["Tenancy: companies"] --> Identity["Identity: people, roles, tablets"]
    Identity --> Trust["Trust: audit and signatures"]
    Tenancy --> Billing["Billing: plans and limits"]
    Tenancy --> Flags["Flags: switches"]
    Tenancy --> Organization["Organization: sites and shifts"]
    Imports["Imports: Excel files"]
    Sync["Sync: tablet traffic"]
    Notifications["Notifications: messages"]
    Documents["Documents: signed PDFs"]
    Documents --> Trust
```

## Tenancy

- **Owns:** companies (tenants), company settings and logo, full data exports.
- **Main objects:** `Tenant`, `TenantLogo`, `TenantExport`.
- **Others ask it:** `ITenantDirectory` (list and read companies). `ITenantProvisionedHandler` lets modules set themselves up for a new company.
- **Events:** tenant provisioned, settings changed, logo changed. After provisioning, the workers set up the company in Keycloak and Billing starts a trial.
- **Permissions:** `tenancy.settings.manage`, `tenancy.export.request`.

A company can ask for **all its data** as a zip file (`/api/v1/tenancy/exports`). Asking needs a fresh sign-in. The workers read every table of the company as of one moment, zip it and store it. The file is downloaded through the API, each download is written to the ledger, and the file is deleted after seven days.

```mermaid
flowchart LR
    a["Request export"] --> o["outbox"] --> w["Workers: read, zip, store"]
    w --> r["Ready: download through the API"]
    r --> x["After 7 days: deleted by a job"]
```

The list of exported tables is in `ExportManifest.cs`. **If you add a table with company data, add it there.**

## Identity

- **Owns:** user accounts, invitations, custom roles, field PINs, enrolled tablets, support consent and sessions, failed sign-ins.
- **Main objects:** `UserAccount`, `Invitation`, `CustomRole`, `Device`, `DeviceEnrollment`, `SupportConsent`, `SupportSession`.
- **Others ask it:** `IUserNames`, `IReviewers`, `INoticeAudiences`, `IFieldSigners`, `IFirstAdminInvitation`, `IAppAddresses`.
- **Talks to:** Keycloak (through the `IIdentityProvider` port).
- **Permissions:** `identity.users.*`, `identity.roles.*`, `identity.devices.manage`, `identity.support.manage`.

Two kinds of identity exist: **people** sign in with Keycloak; **tablets** are devices with their own key. A field operator is a user who unlocks a tablet with a PIN.

## Trust (path and schema `audit`)

- **Owns:** the audit ledger, hourly anchors, signature envelopes, server countersignatures, audit exports.
- **Others ask it:** `IEnvelopeRecorder` (store a signature), `IDigestSigner` (sign with the server key).
- **Permissions:** `audit.ledger.read`, `audit.ledger.verify`.
- **Jobs:** ledger anchoring, countersigning, importing sign-in failures.

```mermaid
flowchart LR
    sig["Device signature on a record"] --> env["Signature envelope stored"]
    env --> cs["Workers countersign with the server key"]
    all["Every tenant event"] --> led["Ledger chain"]
    led --> anc["Anchor in locked storage"]
```

## Billing

- **Owns:** plans, subscriptions, invoices, usage snapshots.
- **Decides:** what a company's plan includes and its limits (`EntitlementRules`).
- **Permission:** `billing.subscription.read`. Operator actions are separate (platform policy).
- **Jobs:** subscription lifecycle (hourly), usage snapshot (daily).

## Flags

- **Owns:** platform flags, per-company flags, their history.
- **Use:** turn a feature on or off without a release. The portal reads them in `FlagsProvider`.

## Organization

- **Owns:** sites, shift patterns, non-working days, generated shift instances.
- **Others ask it:** `ISiteDirectory`, `IShiftCalendar`, `ISiteGeofence`, `ISiteHours`.
- **Permissions:** `organization.sites.read`, `organization.sites.manage`, `organization.shifts.manage`.
- **Job:** shift instances for the next 30 days.

Shifts use the **site's own clock**. A night shift that ends before it starts ends the next day.

## Imports

- **Owns:** uploaded spreadsheet jobs, their rows and problems.
- **Permission:** `imports.files.manage`.

```mermaid
flowchart LR
    up["Upload"] --> scan["Virus scan"]
    scan --> val["Workers validate every row"]
    val --> rev["Person reviews the problems"]
    rev --> com["Commit: all rows in one transaction"]
    com --> del["File deleted after 90 days"]
```

The module that owns the data (materials, trucks, assets) provides the "import target" that validates and saves its rows.

## Sync

- **Owns:** the tablet command inbox, processed commands, unknown commands, commands waiting for a missing number, tablet clock offsets.
- **Paths:** `/api/v1/sync/changes`, `/batches`, `/blobs/presign`. Devices only.
- It does not know business rules. It checks the signature and the order, then hands the command to the owning module. See [devices and sync](devices-and-sync.md).

## Notifications

- **Owns:** notices, company rules, personal preferences, e-mail, push and phone message deliveries.
- **Others ask it:** `INotices` ("tell these people this").
- **Channels:** in-app, e-mail, Web Push, SMS, WhatsApp.
- **Permission:** `notifications.rules.manage`.
- **Public endpoint:** `POST /api/v1/notifications/messaging/status` receives delivery reports from the message provider, checked with an HMAC signature.
- **Jobs:** e-mail, push and phone deliveries (every minute), digest, retention.

```mermaid
flowchart LR
    src["Another module: INotices"] --> rule{"Company rule on, and person wants it?"}
    rule -- "yes" --> n["Notification row"]
    n --> e["E-mail"]
    n --> p["Push"]
    n --> m["SMS or WhatsApp"]
    m --> q{"Monthly quota left?"}
    q -- "no" --> e
```

## Documents

- **Owns:** document envelopes, verification keys, monthly reports.
- **Makes:** shift reports, scale tickets, daily close, order delivery notes, monthly reports.
- **Public check:** a QR code on a document opens the public verification page.

```mermaid
flowchart LR
    f["Facts from other modules"] --> r["Render the PDF"]
    r --> h["Hash of the content"]
    h --> l["Ledger entry"]
    l --> s["Workers sign with the server key"]
    s --> v["Anyone scans the QR and checks it"]
```

A document is **never changed** after it is issued. A correction produces a new document.
