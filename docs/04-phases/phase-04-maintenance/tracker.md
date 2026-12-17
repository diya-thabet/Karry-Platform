---
title: "Phase 4 Tracker"
area: phases
tags: [phase-4, tracker, status, sub-phases, exit-gate, carry-overs]
source: "Phase 4 execution plan (sub-phases.md)"
status: active
last_updated: 2026-12-17
---

# Phase 4 Tracker

> [Docs index](../../README.md) › [04-phases](../README.md) › [Phase 4 plan](plan.md) · [Sub-phases](sub-phases.md)

Legend: ⬜ not started · 🟡 in progress · ✅ done. The order and content are in the [sub-phase plan](sub-phases.md).

## 1. Sub-phases

| # | Sub-phase | Status | Notes |
|---|---|---|---|
| P4.0 | Entry, carry-overs, ADR-0055 | ✅ | #474 |
| P4.1 | Component catalogue | ✅ | [slice plan](p4.1-plan.md): module and API (#476), library and Excel import (#477), portal screens (#478) |
| P4.2 | Installed base and achieved life | ✅ | [slice plan](p4.2-plan.md): domain and API (#480), screens on the machine page (#481) |
| P4.3 | Remaining life engine | ✅ | [slice plan](p4.3-plan.md): the calculation (#482), verified usage and the screen (#483), failed-meter estimate (#484); severity (MNT-06) carried |
| P4.4 | Procurement alerts | ✅ | [slice plan](p4.4-plan.md): alerts (#485), notices and escalation (#486), screen (#487), Excel purchase request (#488) |
| P4.5 | Work orders | ✅ | [slice plan](p4.5-plan.md) (swapped with plans: a plan reads the last completed work order): domain and API (#490), costs (#491), notices (#492), list, request and steps in the portal (#493), the report of the work and the cost form (#494); not yet looked at in a real browser |
| P4.6 | Preventive plans | ✅ | [slice plan](p4.6-plan.md): plans, tasks, intervals and the due calculation, through the API (#496), what is due, baselines and the window (#497), the work orders made every night and the planners' notice (#498), the portal pages: plans, due list, last-done dates, window (#499) |
| P4.7 | Mechanic flow and breakdown request | ✅ | [slice plan](p4.7-plan.md) |
| P4.8 | Downtime and KPIs | ✅ | [slice plan](p4.8-plan.md), [formulas](../../03-domain/maintenance-kpis.md) |
| P4.9 | Grouped stops | ✅ | [slice plan](p4.9-plan.md), [rule](../../03-domain/maintenance-grouping.md) |
| P4.10 | Wear charts | ✅ | [slice plan](p4.10-plan.md) |
| P4.11 | Starter preview | ✅ | [slice plan](p4.11-plan.md) |
| P4.12 | Hardening | ✅ | [slice plan](p4.12-plan.md): mutation testing (#525), browser tests (#526), tablet-only mechanics (#527), help articles (#528) |

## 2. Carried from Phase 3

The list is in [sub-phases §0](sub-phases.md#carried-from-phase-3-and-before-into-phase-4) (C-1 to C-13).

## 2b. Carried from Phase 4 into the next phase

All of P4.0 to P4.12 is built. None of the items below blocks Phase 5; C-1 to C-13 also stay open. C-20, C-23, C-24,
C-30 and C-33 were delivered during the phase.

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
| C-25 | Plan parts kit as planned parts | Phase 5 (stock) |
| C-26, C-27, C-31 | Separate generation lead; two-meter tasks; assigned-only mechanics | A company asking |
| C-28 | Plan days in the site's time zone | Time zone in the site contracts |
| C-29 | Make a preventive work order now, from the due list | A portal slice |
| C-34, C-35 | PM compliance; criticality filter | Due date on plan work orders; criticality on machines |
| C-36, C-37 | Grouping across a plant line; production loss of a stop | Lines and nominal rates on machines |
| C-38 | Who is told of a new upgrade request (events raised, nothing sent) | **Owner's decision** |
| C-39 | Phase 4 screens not looked at by a person with real data; help articles have no screenshots | A demo session |
| C-40 | KPI golden figures and drafted part lives not checked by an expert | The pilot planner |
| C-41 | The tie-break between two items due the same day in a grouped stop is untested (#525) | A test |

## 3. Exit gate

From the [plan §11.9](plan.md#119-exit-gate); all three wait for a pilot (C-13).

- [ ] The pilot's top 20 wear parts are tracked, and the planner accepts their remaining life.
- [ ] At least one correct procurement alert at the pilot.
- [ ] The mechanic app is used for 80 % of the pilot's work orders over two weeks.

## 4. Decisions log

| # | Date | Decision |
|---|---|---|
| 1 | 2026-12-14 | Phase 4 build starts before the M2 gate, on the owner's delegation ([sub-phases §0](sub-phases.md#0-can-phase-4-start-entry-decision)) |
