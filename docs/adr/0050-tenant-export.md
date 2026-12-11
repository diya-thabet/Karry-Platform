---
title: "ADR-0050: Tenant export"
area: adr
tags: [adr, phase-3, p3-15, tenancy, export, data-portability, privacy]
source: "Phase 3 sub-phase plan (sub-phases.md, P3.15), US-P3-OPS-04"
status: accepted
last_updated: 2026-12-11
---

# ADR-0050: Tenant export

> [Docs index](../README.md) › [ADRs](README.md) · [Phase 3 sub-phases](../04-phases/phase-03-weighbridge-fuel-pilot/sub-phases.md)

- **Status:** Accepted (2026-12-11, P3.15)
- **Date:** 2026-11-27

## Context

A customer may leave, or audit us, at any time; their data must come out complete and readable.

## Decision

### 1. A job, run by the outbox

Asking stores `tenancy.exports` (RLS) and its event in one transaction; the worker reads every table in one
repeatable-read transaction and stores one ZIP in the company's storage prefix: `tables/{schema}.{table}.csv` and
`manifest.csv` (file, rows, SHA-256). CSV for a spreadsheet: UTF-8 with a byte order mark, `;`, CRLF, formulas
neutralised. Documents and evidence are listed with their hashes (`documents.envelopes`, `sync.command_evidence`);
their files are not copied.

### 2. One manifest

`ExportManifest` lists every table with its columns, each column exported or left out by name, and the tables left out
with their reason. A test on the migrated database fails on a table or column that is in neither: a migration cannot
add data the export silently misses, or a secret it silently includes. One list, rather than a contract per module,
because what leaves the company is one security review.

### 3. Access

`tenancy.export.request` (Tenant Admin, privileged); asking needs a recent sign-in. The file is served by the API to a
person with the permission, never by a link into the storage: this is how the "signed link" of US-P3-OPS-04 is met.
It is downloadable for 7 days and then deleted. Asked, ready, each download and deletion are in the ledger. A column
carrying a sensitive field (ADR-0022) is left out when the requester could not read it, and so are the ledger payloads
and unprocessed tablet commands, which can carry the same values.

## Consequences

- Data portability is a feature, not a support ticket. A new table or column must be added to the manifest, or the tests fail.

## Alternatives considered

| Option | Why not |
|---|---|
| Database dump | Not readable by a customer; leaks other tenants' structure |
