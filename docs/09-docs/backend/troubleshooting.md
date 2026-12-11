---
title: "Backend: troubleshooting, where to look"
area: architecture
tags: [tutorial, backend, troubleshooting, debugging, logs]
source: "the source code on main (2026-12-11)"
status: draft
last_updated: 2026-12-11
---

# Troubleshooting: where to look

> [Docs index](../../README.md) › [09-docs](../README.md) › [backend](README.md)

## Start here

```mermaid
flowchart TD
    p["A problem"] --> a{"Is there an HTTP answer?"}
    a -- "yes" --> code["Read the code field and traceId"]
    code --> table["Error code table"]
    a -- "no, something never happened" --> late["Outbox or job"]
    a -- "wrong data shown" --> data["Tenant, permission, masking, versions"]
    a -- "cannot start" --> boot["Configuration, services, migrations"]
```

The error code table is in [request lifecycle](request-lifecycle.md#error-codes-you-will-see).

## How to follow one request

1. Take `traceId` from the error answer (it is also the `X-Correlation-Id` header).
2. Open Grafana at `http://localhost:3000` and search the trace.
3. The logs of that trace show the failing step.

Telemetry removes personal data on purpose (an allow-list of attributes), so do not expect names or e-mails there.

## The program does not start

| Message about | Cause |
|---|---|
| connection string | missing `ConnectionStrings:Karry` |
| a permission declaration | a module declares a wrong permission; the host checks at start-up |
| two sync handlers | two handlers registered for one command type |
| a service cannot be resolved | not registered, often only in the Workers |
| a relation does not exist | migrations not applied: run `Karry.Host migrate` |
| permission denied for table | wrong database user or missing grant in a migration |

## Something never happens

```mermaid
flowchart TD
    x["Expected later work is missing"] --> w{"Are the Workers running?"}
    w -- "no" --> start["Start Karry.Workers"]
    w -- "yes" --> o{"Outbox row for the event?"}
    o -- "no" --> dom["The aggregate raised no event"]
    o -- "yes, with last_error" --> err["Fix the subscriber; check dead_lettered_at"]
    o -- "yes, processed" --> sub["Is a subscriber registered in the Workers?"]
```

Useful query, in `psql` as `karry_owner` (replace `materials` with the module schema):

```sql
SELECT type, attempts, processed_at, dead_lettered_at, last_error
FROM materials.outbox_messages ORDER BY occurred_at DESC LIMIT 20;
```

## My query returns nothing

1. Is a tenant set? Without one the database returns no rows and no error.
2. In `psql`, remember row-level security: first run `SET app.tenant_id = '<uuid>';` in your session.
3. Is the record archived and filtered from the list?

## Search the code

| I am looking for | Search for |
|---|---|
| an endpoint | the path or its `WithName` in `*Module.cs` or `*Endpoints.cs` |
| an error | the `code` string, for example `materials.material_code_taken` |
| a permission | the permission string |
| who raises or consumes an event | the event class name |
| a table | the `...DbContext.cs` of the module, or its migrations |
| a job | `Karry.Workers/<Name>Job.cs` |
| a setting | the section name in `appsettings*.json` |
| why a decision was made | [docs/adr](../../adr/README.md) |
