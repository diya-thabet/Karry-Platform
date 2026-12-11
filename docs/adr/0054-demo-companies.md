---
title: "ADR-0054: Demo companies"
area: adr
tags: [adr, phase-3, p3-15, demo, tenancy, deletion, security]
source: "US-P3-GRW-01, TC-P3-GRW-001/002"
status: proposed
last_updated: 2026-12-11
---

# ADR-0054: Demo companies

> [Docs index](../README.md) › [ADRs](README.md) · [P3.15 plan](../04-phases/phase-03-weighbridge-fuel-pilot/p3.15-plan.md)

- **Status:** Proposed (2026-12-11, P3.15)

## Context

Sales needs a company full of believable history, made with one command, that disappears after 30 days. Everything in
Karry is built so that a company's records are never changed or deleted, so erasing one is the exception to design
with the most care.

## Decision

### 1. What makes a company a demo

`tenancy.tenants.demo_expires_at`, set only by the generator on the company it has just created. No API reads or writes
it. A company without it can never be erased.

### 2. The generator is a command, not an endpoint

History is made by the real pipeline (enrolled demo devices, signed commands, the module handlers), so rules, flags and
the ledger behave as for a customer. Dashboards group some figures by the time the server received a record, so the
generator runs in its own process with a clock it moves through the past. No endpoint can do either.

### 3. Erasing: `Karry.Host purge-demos`

- Needs `ConnectionStrings:KarryOwner`. The API and the workers never hold it, so nothing running can erase a company.
- Refuses any company that is not a demo past its date, and locks its catalogue row while it works.
- One transaction. It empties every table owned by that role that has a `tenant_id`; row-level security is forced on
  the owner too, so another company's rows are out of reach. The append-only triggers are disabled inside the
  transaction only (a failure rolls that back with the rest).
- Before the database: the demo's sign-in accounts are disabled and signed out, and its export files deleted.
- Run daily as an operations task. Its output is the record of what was erased.

### 4. What stays behind

- Disabled sign-in accounts (fictional addresses) remain in the identity provider.
- A file someone uploaded into a demo during its life (photos, documents) is under object lock until its retention
  ends and cannot be deleted before that. The generator uploads none.
- Database backups keep the demo until they rotate.

## Consequences

- A new tenant table is erased without being listed: the purge reads the catalogue. A test erases a company that holds
  data in every module and looks for its id in every `uuid` column of the database.
- A table with company data keyed by something other than `tenant_id` would be missed; that test would fail.
