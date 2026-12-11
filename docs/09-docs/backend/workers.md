---
title: "Backend: workers and scheduled jobs"
area: architecture
tags: [tutorial, backend, workers, jobs, quartz, outbox]
source: "src/backend/Karry.Workers"
status: draft
last_updated: 2026-12-11
---

# Workers and scheduled jobs

> [Docs index](../../README.md) › [09-docs](../README.md) › [backend](README.md)

## What the workers process does

```mermaid
flowchart TB
    w["Karry.Workers"] --> o["One outbox dispatcher per module"]
    w --> j["Quartz timed jobs"]
    o --> sub["Event subscribers"]
    j --> use["Use cases in Application projects"]
    sub --> db[("PostgreSQL")]
    use --> db
```

A job usually **loops over companies**, sets the tenant, and calls a use case. So tenancy rules still apply.

Every job runs once at start-up (to catch up after downtime) and then on its timetable. Times are **UTC**.

## The jobs

| Job | When | Does |
|---|---|---|
| `countersign` | every 30 s | countersigns stored signatures |
| `document-signing` | every minute | signs issued documents |
| `email-deliveries` | every minute | sends due e-mails, retries failures |
| `phone-messages` | every minute | sends SMS and WhatsApp |
| `push-deliveries` | every minute | sends Web Push |
| `sign-in-failure-import` | every minute | copies failed sign-ins from Keycloak (only if Keycloak is configured) |
| `missing-ends` | every 5 min | flags shifts never ended |
| `review-escalation` | every 5 min | escalates late reviews |
| `sync-gaps` | every 5 min | measures missing tablet commands |
| `unsettled-gaps` | every 15 min | raises a flag for meter gaps unsettled after 48 h |
| `digests` | every 15 min | daily e-mail digest at 07:00 site time |
| `ledger-anchoring` | hourly at :05 | anchors each company's ledger (only if configured) |
| `monthly-reports` | hourly at :05 | last month's report, in the morning local time |
| `subscription-lifecycle` | hourly at :20 | trial end, unpaid, retention |
| `export-retention` | hourly at :20 | deletes export files older than 7 days |
| `shift-instances` | daily 00:15 | shifts for the next 30 days |
| `import-retention` | daily 01:45 | deletes old import files |
| `notice-retention` | daily 02:15 | deletes notices older than 90 days |
| `usage-snapshot` | daily 02:30 | records usage numbers |

Code: `Karry.Workers/*Job.cs`, list in `WorkerServices.cs` (`Jobs`).

## Adding a job

1. Put the work in a use case in your module's Application project.
2. Write a small job class in `Karry.Workers` with a `Schedule` constant (cron).
3. Add it to `WorkerServices.Jobs`.
4. Register the infrastructure your use case needs in `WorkerServices.AddWorkerModules`.
5. Make the job **safe to run twice** and allow only one run at a time.
6. Run the Workers tests: `tests/Karry.Workers.IntegrationTests`.

## The common mistake

The API and the workers register services **separately**. A service that works in the API can be missing in the workers.

```mermaid
flowchart LR
    new["New dependency in a use case"] --> api["Registered by the Api module: works"]
    new --> wk{"Also registered for the Workers?"}
    wk -- "no" --> boom["Workers fail to start or a job fails"]
    wk -- "yes" --> good["Fine"]
```
