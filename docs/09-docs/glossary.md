---
title: "Developer glossary"
area: architecture
tags: [tutorial, glossary, concepts]
source: "the source code on main (2026-12-11)"
status: draft
last_updated: 2026-12-11
---

# Developer glossary

> [Docs index](../README.md) › [09-docs](README.md)

Technical words you will meet. For business words in French and English, see the [domain glossary](../03-domain/glossary.md).

## The words and how they connect

```mermaid
flowchart LR
    tenant["Tenant: one company"] --> site["Site: one quarry"]
    site --> asset["Asset: one machine"]
    asset --> meter["Meter: hours or km"]
    tenant --> user["User with roles"]
    role["Role"] --> perm["Permissions"]
    user --> role
    device["Device: enrolled tablet"] --> site
    device --> command["Command: signed record"]
```

## Business and security words

| Word | Simple meaning |
|---|---|
| Tenant | One customer company. Every row of data belongs to one tenant. |
| Operator (platform) | A person from Karry who runs the platform. Not the same as a machine operator. |
| Site | A quarry or plant of a company. |
| Asset | A machine or vehicle. |
| Role | A named group of permissions, for example `site-manager`. |
| Permission | One allowed action, written `module.thing.verb`, for example `materials.catalog.manage`. |
| Privileged permission | A dangerous permission. It needs a second factor, and often a fresh sign-in. |
| Step-up | "Sign in again now" before a sensitive change. |
| Sensitive field | A value some people must not see, for example a price. The API removes it from the answer. |
| Entitlement | What the company's paid plan includes. |
| Feature flag | A switch that turns a feature on or off without a new release. |
| Support session | A limited, read-only, recorded visit of a Karry operator into a company. |

## Backend words

| Word | Simple meaning |
|---|---|
| Module | One business area with its own code, database schema and API path. |
| Modular monolith | One program that is deployed once, but cut into modules with strict borders. |
| Bounded context | The border of one business idea. In Karry it is a module. |
| Aggregate | The main object you load, change and save, for example `Material`. It protects its own rules. |
| Domain event | A fact that happened, in the past tense, for example `MaterialCreated`. |
| Outbox | A database table where events are saved together with the change, and delivered later. |
| Subscriber | Code that reacts to a domain event. |
| Ledger | The audit history. Each entry contains the hash of the one before, so nobody can change the past unnoticed. |
| Hash | A short fingerprint of some bytes. If one byte changes, the fingerprint changes. |
| Anchor | A copy of the newest ledger hash, signed and written to storage that cannot be deleted. |
| RLS (Row-Level Security) | PostgreSQL itself hides rows of other tenants. |
| Migration | A code file that changes the database structure. |
| `Result` / `Error` | How code says "this failed for a normal reason" without throwing an exception. |
| Problem details | The standard JSON shape of an API error (RFC 9457), with a stable `code`. |
| Idempotency key | A unique ID on a request, so sending it twice does the work once. |
| Optimistic concurrency | "Save only if nobody changed the record since I read it." |
| Quartz job | A task that runs on a timetable. |
| Presigned URL | A temporary web address that lets a client upload one file directly to storage. |

## Tablet and frontend words

| Word | Simple meaning |
|---|---|
| PWA | A website that installs like an app and works offline. |
| Service worker | A script in the browser that stores the app files for offline use. |
| IndexedDB / Dexie | A database inside the browser. Dexie is the library we use to talk to it. |
| Enrollment | Pairing a tablet with a company and a site, with a one-time code. |
| Device key | A private key made on the tablet. It cannot be copied out. |
| PIN unlock | How an operator opens the tablet app. |
| Command | One signed field record, for example "shift started". |
| Sequence number | The tablet numbers its commands 1, 2, 3, so the server can notice a missing one. |
| Cursor | A bookmark: "give me only what changed after this point". |
| Canonical JSON (RFC 8785) | One exact way to write JSON, so the same data always gives the same signature. |
