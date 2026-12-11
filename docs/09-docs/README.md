---
title: "Developer tutorial: start here"
area: architecture
tags: [tutorial, onboarding, developer, map, junior]
source: "the source code on main (2026-12-11)"
status: draft
last_updated: 2026-12-11
---

# Developer tutorial: start here

> [Docs index](../README.md) › 09-docs

This tutorial is for a **new developer**. It uses simple English. It explains how Karry works, where each thing lives, and **where to look when something breaks**.

It describes the code that exists today. Some documents in [02-architecture](../02-architecture/README.md) describe plans for later phases (plant, maintenance, finance, AI). If a document and the code disagree, **trust the code**.

## What is Karry?

Karry is software for **quarries** (places where rock is cut and sold). Many companies use the same system. Each company is called a **tenant**. A tenant must never see another tenant's data.

People use Karry in two ways:

- **Office people** use the **portal** (a website). They are online.
- **Field people** (machine operators, the weighbridge clerk, fuel attendants) use the **field app** on a tablet. They are often **offline**.

## The whole system on one page

```mermaid
flowchart TB
    subgraph people["People"]
        office["Office user: browser"]
        field["Field user: tablet"]
        public["Anyone with a printed QR code"]
    end

    subgraph front["Frontend (src/frontend)"]
        portal["apps/portal (React)"]
        fieldapp["apps/field (React, works offline)"]
        packages["packages: api-client, auth, crypto, offline, i18n, ui, observability"]
    end

    subgraph back["Backend (src/backend)"]
        host["Karry.Host: the HTTP API"]
        workers["Karry.Workers: background jobs"]
        modules["18 modules: one per business area"]
        blocks["Karry.BuildingBlocks and Karry.SharedKernel"]
    end

    subgraph services["Services (deploy/docker/compose.yaml)"]
        pg[("PostgreSQL")]
        kc["Keycloak: sign-in"]
        s3["S3 storage: SeaweedFS"]
        bao["OpenBao: server signing key"]
        mail["Mailpit: local e-mail"]
        grafana["Grafana: logs, traces, metrics"]
    end

    office --> portal
    field --> fieldapp
    public --> portal
    portal --> packages
    fieldapp --> packages
    portal -- "HTTPS with a user token" --> host
    portal -- "sign in" --> kc
    fieldapp -- "HTTPS with a device signature" --> host
    fieldapp -- "upload photos" --> s3
    host --> modules
    workers --> modules
    modules --> blocks
    modules --> pg
    modules --> s3
    host --> kc
    workers --> bao
    workers --> mail
    host --> grafana
    workers --> grafana
```

## How to read this tutorial

```mermaid
flowchart LR
    start["You are here"] --> g["glossary: learn the words"]
    g --> b["backend/ in order"]
    b --> f["frontend/ in order"]
    f --> t["troubleshooting pages: keep them open"]
```

| Part | Start with | What you learn |
|---|---|---|
| Words | [Glossary](glossary.md) | Every special word, in one line each |
| Tools | [Tools and CI](repo-tooling-and-ci.md) | Checks on pull requests, nightly runs, scripts, dashboards |
| Backend | [Backend index](backend/README.md) | The API, the modules, the database, security, jobs, tests |
| Frontend | [Frontend index](frontend/README.md) | The portal, the field app, offline sync, shared packages |

## Something is broken: where do I look?

Find your symptom. Open the page. Then search the code.

| Symptom | Likely area | Read |
|---|---|---|
| API answers 401 | sign-in token, device signature, step-up | [Request lifecycle](backend/request-lifecycle.md#error-codes-you-will-see) |
| API answers 403 | permission, tenant, plan, support session | [Permissions](backend/permissions.md) |
| API answers 404 for a record that exists | wrong tenant (the database hides it) | [Tenancy](backend/tenancy.md) |
| API answers 409 | someone else saved first, or a unique value is taken | [Saving data](backend/saving-data.md#two-people-save-at-once) |
| API answers 429 | rate limit | [Request lifecycle](backend/request-lifecycle.md#the-pipeline) |
| API answers 503 | a service is down (database, storage) | [Request lifecycle](backend/request-lifecycle.md#when-something-throws) |
| Something should happen later and never does | outbox or job | [Workers](backend/workers.md), [Backend troubleshooting](backend/troubleshooting.md#something-never-happens) |
| Tablet data does not arrive | sync | [Devices and sync](backend/devices-and-sync.md), [Offline sync](frontend/offline-sync.md) |
| A field shows as `•••` | field masking | [Permissions](backend/permissions.md#sensitive-fields) |
| A portal screen is empty or a button is missing | permission, plan or flag | [Frontend troubleshooting](frontend/troubleshooting.md) |
| Wrong or missing text | translations | [UI and languages](frontend/ui-and-i18n.md) |
| CI check is red | tests or checks | [Tools and CI](repo-tooling-and-ci.md), [Backend testing](backend/testing.md), [Frontend testing](frontend/testing.md) |

## The footprint: every business area and its folder

All backend modules are in `src/backend/Modules/<Name>/`. Portal screens are in `src/frontend/apps/portal/src/<folder>/`.

| Business area | Backend module | API path | Portal folder | Field app |
|---|---|---|---|---|
| Companies (tenants), company settings | `Tenancy` | `/api/v1/tenancy` | `settings`, `operator` | no |
| Users, roles, tablets, support access | `Identity` | `/api/v1/identity` | `settings` | enroll, unlock |
| Audit ledger, signatures | `Trust` | `/api/v1/audit` | `audit` | signs records |
| Plans, invoices, limits | `Billing` | `/api/v1/billing` | `billing`, `operator` | no |
| Feature flags | `Flags` | `/api/v1/flags` | `app` | no |
| Sites, shifts, holidays | `Organization` | `/api/v1/organization` | `sites` | start of shift |
| Materials and densities | `Materials` | `/api/v1/materials` | `materials` | reference data |
| Customers, products, prices, orders | `Sales` | `/api/v1/sales` | `sales` | desk |
| Trucks, scale tickets, daily close | `Weighbridge` | `/api/v1/weighbridge` | `weighbridge` | desk |
| Tanks, deliveries, refuels | `Fuel` | `/api/v1/fuel` | `fuel` | fuel screens |
| Machines and meters | `Assets` | `/api/v1/assets` | `assets` | machine finder |
| Shift entries, checklists, safety holds | `FieldOps` | `/api/v1/fieldops` | `checklists`, `holds` | shift screens |
| Fraud flags and cases | `Integrity` | `/api/v1/integrity` | `integrity` | no |
| Review and approval | `Verification` | `/api/v1/verification` | `verification` | sees outcomes |
| Notices, e-mail, push, SMS, WhatsApp | `Notifications` | `/api/v1/notifications` | `notifications` | notices |
| Signed PDF documents, public check | `Documents` | `/api/v1/documents` | `reports`, `verify` | ticket print |
| Excel imports | `Imports` | `/api/v1/imports` | `imports` | no |
| Tablet upload and download | `Sync` | `/api/v1/sync` | no | all sync |

> Watch out: the `Trust` module's API path and database schema are both called **`audit`**, not `trust`.
