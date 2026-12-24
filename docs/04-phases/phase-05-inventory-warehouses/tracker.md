---
title: "Phase 5 Tracker"
area: phases
tags: [phase-5, tracker, status, sub-phases, exit-gate]
source: "Phase 5 execution plan (sub-phases.md)"
status: active
last_updated: 2026-12-17
---

# Phase 5 Tracker

> [Docs index](../../README.md) › [04-phases](../README.md) › [Phase 5 plan](plan.md) · [Sub-phases](sub-phases.md)

Legend: ⬜ not started · 🟡 in progress · ✅ done. The order and content are in the [sub-phase plan](sub-phases.md).

## 1. Sub-phases

| # | Sub-phase | Status | Notes |
|---|---|---|---|
| P5.0 | Entry, carry-overs, order | ✅ | #529 |
| P5.1 | Warehouses and items | ✅ | [slice plan](p5.1-plan.md), [ADR-0056](../../adr/0056-inventory.md): stores (#530), items (#531), item import (#532), store keepers (#533), store screens (#534), item screens (#535), item labels (#536) |
| P5.2 | Stock ledger and receipts | ✅ (owner: accept ADR-0057, decide C-49, native review of Malinké) | [slice plan](p5.2-plan.md), [ADR-0057](../../adr/0057-stock-ledger.md) |
| P5.3 | Issues, returns, adjustments | 🟡 | [slice plan](p5.3-plan.md), [ADR-0058](../../adr/0058-issues-returns-adjustments.md) |
| P5.4 | Store tablet offline | ✅ | [slice plan](p5.4-plan.md), [ADR-0059](../../adr/0059-store-tablet.md) |
| P5.5 | Transfers and waybills | 🟡 | [slice plan](p5.5-plan.md), [ADR-0060](../../adr/0060-stock-transfers.md) |
| P5.6 | Replenishment | ⬜ | |
| P5.7 | Counts and variance | ⬜ | |
| P5.8 | Machine and attachment transfers | ⬜ | |
| P5.9 | Dashboards and group view | ⬜ | |
| P5.10 | Hardening | ⬜ | |

## 2. Carried from Phase 4

The list is in [sub-phases §0](sub-phases.md#carried-from-phase-4-and-before-into-phase-5) (C-14 to C-41).

## 3. Exit gate

From the [plan §12.9](plan.md#129-exit-gate); all wait for customers.

- [ ] A full physical count completed in Karry by a customer.
- [ ] A transfer traced end to end with both signatures; the discrepancy flow used.
- [ ] Stock conservation and the consistency job green in production for two weeks.
- [ ] The Professional plan published; at least three paying customers onboarded.

## 4. Decisions log

| # | Date | Decision |
|---|---|---|
| 2 | 2026-12-17 | Every store stands on a site, and Starter keeps one store per site ([ADR-0056](../../adr/0056-inventory.md), proposed) |
| 1 | 2026-12-17 | Phase 5 build may start before the Phase 3 and 4 exit gates, on the owner's delegation ([sub-phases §0](sub-phases.md#0-can-phase-5-start-entry-decision)) |
