---
title: "Backend: the business modules"
area: architecture
tags: [tutorial, backend, modules, materials, sales, weighbridge, fuel, assets, fieldops, integrity, verification]
source: "src/backend/Modules"
status: draft
last_updated: 2026-12-11
---

# The business modules

> [Docs index](../../README.md) › [09-docs](../README.md) › [backend](README.md)

## A day at the quarry

```mermaid
flowchart TD
    a["Operator starts a shift on a machine: FieldOps"] --> b["Checklist answered: FieldOps"]
    b --> c["Machine refuels: Fuel"]
    c --> d["Truck loads rock and is weighed: Weighbridge"]
    d --> e["Price and order: Sales"]
    e --> f["Controller reviews entries: Verification"]
    f --> g["Rules look for fraud: Integrity"]
    g --> h["Day is closed and documents issued: Weighbridge and Documents"]
```

## Materials

- **Owns:** materials (raw rock and products) and **density versions**.
- **Why densities:** to convert between cubic metres and tonnes. A new density starts on a date; old quantities keep the old one.
- **Others ask it:** `IMaterialDirectory`, `IDensityBook`.
- **Permissions:** `materials.catalog.read`, `materials.catalog.manage`.
- **Good first read:** it is the smallest complete module. Use it as your example.

## Sales

- **Owns:** customers, products, price lists, sales orders, settings.
- **Others ask it:** `IPriceBook`, `ISalesDirectory`.
- **Sensitive:** unit price and credit limit are hidden from some roles.
- **Orders:** have a quantity, dates and a tolerance; delivered tickets count against them.

## Weighbridge

- **Owns:** haulers, trucks, scale tickets, ticket reversals, number blocks, daily close.
- **Others ask it:** `ITicketFacts`, `IDayCloseFacts`, `IOrderProgress`.
- **Permissions:** `weighbridge.trucks.*`, `weighbridge.tickets.read`, `weighbridge.reversals.countersign`, `weighbridge.numbering.manage`.

How a ticket is made on the tablet:

```mermaid
flowchart LR
    p1["Pass 1: truck weighed on arrival"] --> p2["Pass 2: weighed again after loading"]
    p2 --> net["Net = gross minus tare"]
    net --> sign["Signed on the tablet"]
    sign --> sync["Synced as weighbridge.ticket.issue.v1"]
```

A company may also allow a **single pass** using the truck's registered tare (empty weight).

Rules to remember:

- A desk gets **blocks of ticket numbers** in advance, so it can number tickets offline.
- A ticket is **never edited**. To fix a mistake you **reverse** it (needs a countersignature).
- The **daily close** sums a day's tickets and is signed.

## Fuel

- **Owns:** storages (tanks, bowsers), calibration tables, opening stock, dips, deliveries, dispenses (refuels), other uses, fuel prices.
- **Calibration table:** converts the height read on the dip stick (cm) into litres.
- **Reconciliation:** expected stock versus measured stock.

```mermaid
flowchart LR
    o["Opening stock"] --> exp["Opening + delivered - dispensed - closing"]
    exp --> cmp{"Above the tolerance and the dip uncertainty?"}
    cmp -- "yes" --> flag["Integrity flag RULE-FUEL-04"]
```

A **positive** result is fuel that cannot be explained. "Dispensed" includes other uses. The default tolerance is 0.5 percent.

- **Field commands:** `fuel.dip.record.v1`, `fuel.delivery.record.v1`, `fuel.dispense.record.v1`, `fuel.other_use.record.v1`.

## Assets

- **Owns:** machines, their labels and photos, meters (hours, km), meter readings and events (a meter was replaced, for example).
- **Others ask it:** `IAssetDirectory`, `IMeterDirectory`, `IMeterEvents`.
- **Permissions:** `assets.registry.read`, `assets.registry.manage`.
- Each machine can have a QR label so the operator finds it by scanning.

## FieldOps

- **Owns:** shift entries (with versions), checklist templates and answers, safety holds and releases.
- **Field commands:** `fieldops.shift_entry.start.v1`, `fieldops.shift_entry.end.v1`, `fieldops.checklist.submit.v1`.
- **Permissions:** `fieldops.checklists.*`, `fieldops.entries.read`, `fieldops.holds.release`.

```mermaid
stateDiagram-v2
    [*] --> Open: start signed
    Open --> Ended: end signed
    Ended --> InReview: sent to Verification
    InReview --> Approved
    InReview --> Rejected
```

If a shift is over and an entry is still open, a job raises a **"missing end" flag**.

A critical "Not OK" answer on a checklist puts a **safety hold** on the machine: no one can start it until a manager releases it.

## Integrity

- **Owns:** flags (something looks wrong), rule settings, cases and comments.
- **Others ask it:** `IIntegrityFlags` to raise or close a flag.
- **Permissions:** `integrity.flags.read`, `integrity.flags.settle`, `integrity.cases.manage`, `integrity.rules.manage`, `integrity.leaderboard.read`.
- Rules are named like `RULE-FO-11`. The list: [detection rules](../../03-domain/catalogues/detection-rules.md).

```mermaid
flowchart LR
    r["A rule sees a problem"] --> f["Flag opened"]
    f --> s["Someone proposes a settlement"]
    s --> a{"Accepted?"}
    a -- "yes" --> c["Flag closed"]
    a -- "no" --> f
    f --> k["Flags grouped into a case to investigate"]
```

## Verification

- **Owns:** review items, review actions, batches, review policies.
- **Idea:** field records are checked by a controller. Some need a second approver.
- **Others ask it:** `IReviewIntake` ("please review this"), `IReviewOutcomes`.
- **Permissions:** `verification.items.read`, `.review`, `.second-approve`, `verification.policies.manage`.
- **Job:** escalate items that waited too long.

```mermaid
flowchart TD
    sub["Record submitted"] --> pol["Policy: who must review, by when"]
    pol --> q["Review queue"]
    q --> ok["Approve"]
    q --> no["Reject with a reason: operator sees a notice"]
    q --> late["Late: escalate"]
```

## Which field command goes where

| Command type | Module |
|---|---|
| `fieldops.shift_entry.start.v1`, `.end.v1` | FieldOps |
| `fieldops.checklist.submit.v1` | FieldOps |
| `fuel.dip.record.v1`, `fuel.delivery.record.v1`, `fuel.dispense.record.v1`, `fuel.other_use.record.v1` | Fuel |
| `weighbridge.ticket.issue.v1`, `weighbridge.ticket.reverse.v1`, `weighbridge.day.close.v1` | Weighbridge |
| `inventory.issue.record.v1`, `inventory.delivery.record.v1` | Inventory |
