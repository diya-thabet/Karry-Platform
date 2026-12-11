---
title: "Backend tutorial: index"
area: architecture
tags: [tutorial, backend, dotnet]
source: "the source code on main (2026-12-11)"
status: draft
last_updated: 2026-12-11
---

# Backend tutorial

> [Docs index](../../README.md) › [09-docs](../README.md) › backend

The backend is written in **C# on .NET 10**, with **ASP.NET Core** (web), **EF Core** (database access) and **PostgreSQL**.

Read the pages in this order.

```mermaid
flowchart TB
    a["1 big-picture"] --> b["2 solution-layout"] --> c["3 run-locally"]
    c --> d["4 request-lifecycle"] --> e["5 tenancy"] --> f["6 permissions"]
    f --> g["7 saving-data"] --> h["8 module-communication"]
    h --> i["9 modules"] --> j["10 devices-and-sync"] --> k["11 workers"]
    k --> l["12 api-contract"] --> m["13 testing"] --> n["14 add-a-feature"]
    n --> o["15 troubleshooting"]
```

| # | Page | What it answers |
|---|---|---|
| 1 | [Big picture](big-picture.md) | What are the programs and services? |
| 2 | [Solution layout](solution-layout.md) | Where does each file go? What may use what? |
| 3 | [Run it locally](run-locally.md) | How do I start everything? |
| 4 | [Request lifecycle](request-lifecycle.md) | What happens to one HTTP request? |
| 5 | [Tenancy](tenancy.md) | How are companies kept apart? |
| 6 | [Permissions](permissions.md) | Who can do what? What is hidden? |
| 7 | [Saving data](saving-data.md) | Transaction, outbox, ledger, migrations |
| 8 | [Module communication](module-communication.md) | How do modules talk? |
| 9 | [Platform modules](modules-platform.md) and [business modules](modules-business.md) | What does each module own? |
| 10 | [Devices and sync](devices-and-sync.md) | How do tablets talk to the server? |
| 11 | [Workers](workers.md) | What runs in the background? |
| 12 | [API contract](api-contract.md) | OpenAPI and the typed client |
| 13 | [Testing](testing.md) | Which tests exist and what do they protect? |
| 14 | [Add a feature](add-a-feature.md) | A step-by-step recipe |
| 15 | [Troubleshooting](troubleshooting.md) | It is broken. Where do I look? |
