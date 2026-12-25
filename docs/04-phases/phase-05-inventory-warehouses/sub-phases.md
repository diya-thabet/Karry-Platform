---
title: "Phase 5 Execution Plan: Sub-Phases P5.0 – P5.10"
area: phases
tags: [phase-5, sub-phases, execution-plan, inventory, transfers, counts, carry-overs]
source: "Phase 5 plan (plan.md) broken into executable steps; entry 2026-12-17"
status: draft
last_updated: 2026-12-24
---

# Phase 5 Execution Plan: Sub-Phases P5.0 – P5.10

> [Docs index](../../README.md) › [04-phases](../README.md) › [Phase 5 plan](plan.md) · [Phase 5 tracker](tracker.md)

The [Phase 5 plan](plan.md) says **what** Phase 5 delivers: stop spare parts and material leaking out of the central
store and the site stores. This file says **in which order**. Live status is in the [tracker](tracker.md).

## 0. Can Phase 5 start? (entry decision)

**The build can; the Phase 3 and Phase 4 exit gates are not passed.** Both wait for a pilot site. This follows the
owner's delegation of 2026-12-14: decide, keep building, and list what is carried. The risk is that the store screens
are designed without having watched a storekeeper, so thresholds and lists stay data, and a usability session is held
before the screens are called final. The order below is a proposal the owner can change or cut before P5.1.

### Carried from Phase 4 (and before) into Phase 5

None of these blocks the Phase 5 build. C-1 to C-13 also stay open
([Phase 4 sub-phases §0](../phase-04-maintenance/sub-phases.md#carried-from-phase-3-and-before-into-phase-4)).

| # | Carried item | What it needs |
|---|---|---|
| C-14 | Default daily use per machine type, under 7 days of verified data | The pilot planner's figures |
| C-15 | Difference between estimate and reading after a meter repair | Stored estimates |
| C-16 | Severity of the material per site (δ is 1) | A setting per site and material |
| C-17 | Recalculate as soon as an entry is approved, not only nightly | A fan-out contract in Verification |
| C-18 | Purchase request as PDF | A PDF library decision |
| C-19, C-32 | Photos, meters and signature of a report on the portal's work order, with verification | A trust-layer decision for the portal |
| C-21 | Cost per asset for finance, the new part's cost | Phase 7 |
| C-22 | Company default hourly rate | A setting |
| C-25 | Plan parts kit as planned parts, prefilling an issue. A kit line is free text and a work order has no planned parts, so the kit must first name items of the stock | With reservations and reorder (P5.6): both need planned parts by item |
| C-26, C-27, C-31 | Separate generation lead; two-meter tasks; assigned-only mechanics | A company asking |
| C-28 | Plan days in the site's time zone | Time zone in the site contracts |
| C-29 | Make a preventive work order now, from the due list | A portal slice |
| C-34, C-35 | PM compliance; criticality filter | Due date on plan work orders; criticality on machines |
| C-36, C-37 | Grouping across a plant line; production loss of a stop | Lines and nominal rates on machines |
| C-38 | Who is told of a new upgrade request (events raised, nothing sent) | **Owner's decision** |
| C-39 | Phase 4 screens not looked at by a person with real data; help articles have no screenshots | A demo session |
| C-40 | KPI golden figures and drafted part lives not checked by an expert | The pilot planner |
| C-41 | The tie-break between two items due the same day in a grouped stop is untested (#525) | A test |
| C-42 | Any person of the company could be named a store's keeper. Now only someone active; whether they may see the store is not asked, because a duty grants nothing and roles change: who may not sign is flagged when they sign | Closed in P5.4 slice 4 |
| C-58 | A store tablet is not told what waits for a price: it says only what it signed for itself, not what another tablet did or what was priced since (P5.4 slice 5b). To send with the stock, by item | When storekeepers ask, or with the transfers (P5.5), which put goods in the same state |
| C-57 | What was off about a signed issue (its flags) is on no screen once the issue is posted: only those that wait show them | With the reviews of stock (P5.6), or when the owner asks |
| C-43 | Printed labels (machines and items) have Latin letters only: an Arabic or N’Ko name prints as question marks (ADR-0056 §11) | Embed a font in the label sheets, before an Arabic-speaking pilot prints |
| C-44 | Stock movements made in the portal are not signed on a device (ADR-0057 §9) | The store tablet (P5.4) |
| C-45 | A receipt, or a delivery signed on the tablet, has no photos and does not close a procurement alert (INV-04 AC1, AC3) | With replenishment (P5.8) |
| C-49 | Only a tenant administrator holds `imports.files.manage`, so a storekeeper cannot use the Excel path to submit an opening balance although INV-03 has the storekeeper submit | The owner decides on the roles matrix whether storekeepers import |
| C-47 | A serial number typed in Maintenance and the same one in stock could be spelled differently: compared without blanks and in capitals (ADR-0058 §11) | Closed in P5.3 slice 7c |
| C-48 | Opening balances per bin (INV-03 AC1): done with the bins in P5.2 slice 4 (the sheet has a bin column) | Closed |
| C-51 | The nightly stock check only logs what it finds (error log); showing differences to the stock manager, or raising an alert, is not decided | When the owner asks for alerts (P5.4 or P5.6) |
| C-56 | `fuel.dispense.record.v1` and its like keep a signed time as written: with an offset other than UTC the database would refuse it and the tablet would retry for ever. The app writes UTC. To check, with a test per command | Next change to a Fuel command |
| C-55 | A refurbished part cannot go from quarantine back to a store for use; scrapped ones are written off with an adjustment (P5.3 slice 5, ADR-0058 §8) | With the transfers (P5.5), which decide what a refurbished part is worth |
| C-54 | A component replacement offers the serial numbers issued to its work order, and says when another one was not issued (ADR-0058 §11) | Closed in P5.3 slice 7c |
| C-53 | A work order shows the cost of issued parts in each currency (closed in P5.3 slice 7c). The machine's total (direct issues and work orders) has no screen | Phase 7 cost per asset (C-21) |
| C-52 | Parts can be issued from any store to any open work order of the company, whatever its site | The owner decides whether a site store is limited to its own site's work orders |
| C-50 | Moving stock between bins, and placing stock that arrived before the store had bins (ADR-0057 §13) | Closed in P5.5 slice 6: a page of the store moves and places stock; ADR-0060 §14 |
| C-46 | Once a store held stock, a change of its site’s or the company’s currency made every later receipt fail, with no way to fix it (ADR-0057 §4) | Closed in P5.5 slice 6: the change is refused while stock, or goods on the road, are worth money in the present currency |

## 1. What already exists

| Phase 5 needs | It is here as |
|---|---|
| Warehouse-scoped permissions | A warehouse scope on role assignments; there is no warehouse record yet |
| Parts and their numbers | The wear-part catalogue of Maintenance (component types); the stock item master is new and links to it |
| Alerts to reserve against | Maintenance procurement alerts and their Excel purchase request |
| Issue target | Work orders, with parts used recorded as text today |
| Fuel stores | Fuel storages and their ledger (not duplicated: a fuel warehouse points at them) |
| Machine moves | Moving a machine to another site keeps the site history; there is no waybill or meter check |
| Offline, signed work | Sync commands, device signatures, evidence photos |
| Imports and labels | Excel import; QR label sheets for machines |

## 2. Order

Each sub-phase is finished, tested and merged before the next. A slice plan (`p5.N-plan.md`) is written when it starts.

| # | Sub-phase | Stories | Done when |
|---|---|---|---|
| P5.0 | Entry, carry-overs, order | — | This file and the tracker are merged |
| P5.1 | ADR for the `Inventory` module; warehouses, bins, item master, import, labels | INV-01, 02 | A storekeeper keeps the list of items and stores |
| P5.2 | Stock ledger, receipts, opening balances, weighted average cost | INV-03, 04, 08 | Stock on hand equals the sum of the ledger |
| P5.3 | Issues to work orders and machines, returns, adjustments | INV-05, 06, 07 | A part issued to a work order is costed there |
| P5.4 | Store tablet: issue and receive offline | INV-05 AC4 | An offline issue never loses data; a shortfall becomes an exception |
| P5.5 | Transfers and waybills, discrepancies, requests | INV-09, 10, 11 | What goes missing on the road is held and assigned |
| P5.6 | Reorder suggestions, reservations from alerts, purchase requests | INV-12, 13, 14 | An alert finds a spare before asking to buy |
| P5.7 | Blind counts, variance and audit cases | INV-15, 16, 17 | A count is done on a tablet and approved by finance |
| P5.8 | Machine and attachment transfers with lifetime history | AST-01, 02 | A machine's timeline shows totals per site |
| P5.9 | Inventory dashboards and the group view | ANA-01, 02 | Figures match the ledger |
| P5.10 | Hardening | — | Stock conservation property tests, mutation checks, browser journeys, help |
